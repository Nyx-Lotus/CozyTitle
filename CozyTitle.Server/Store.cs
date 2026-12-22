using System.Security.Cryptography;
using System.Text.Json;
using CozyTitle.Core;
using Microsoft.Data.Sqlite;

namespace CozyTitle.Server;

/// <summary>A request the rules say no to. Whatever was half done is undone, and the caller gets the message.</summary>
public sealed class Refused(int status, string error, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Error { get; } = error;
}

/// <summary>
/// The rules: who may do what, and what happens when they do. Every method takes the install that's asking, which has already
/// proved who it is with its key, and checks everything else itself. Nothing the plugin claims about permission is believed.
/// </summary>
public sealed class Store(Database db, Waiting waiting, Limits limits, TimeProvider clock, string dataDir)
{
    public const int UnansweredDays = 7, UnusedDays = 90, BackupDays = 7;
    private const int MaxCharacters = 60, RememberSendsDays = 2;
    private const long Day = 86400;
    /// <summary>A blocked person's request. They see it as pending; the person who blocked them never sees it.</summary>
    private const string Ignored = "ignored";

    private long Now => clock.GetUtcNow().ToUnixTimeSeconds();

    // ───────────── installs and characters ─────────────

    public long? FindInstall(string key) =>
        InstallKey.IsValid(key) ? db.Number("SELECT id FROM installs WHERE key_hash=$h", ("$h", InstallKey.Hash(key))) : null;

    /// <summary>Adds an install. Registering the same key again is harmless, so a plugin that missed the answer can retry.</summary>
    public void Register(string key)
    {
        if (!InstallKey.IsValid(key)) throw new Refused(400, Errors.Invalid, "That isn't a valid key.");
        db.Run("INSERT INTO installs(key_hash, created, last_seen) VALUES($h,$t,$t) ON CONFLICT(key_hash) DO NOTHING", ("$h", InstallKey.Hash(key)), ("$t", Now));
    }

    /// <summary>Claims a character for this install, or confirms it already has it. Returns the character's id.</summary>
    public long Play(long me, CharacterRequest r) => Change(_ =>
    {
        CheckName(r.Name, r.World);
        if (FindCharacter(r.Name, r.World) is { } found)
        {
            if (found.Install == me)
            {
                Seen(me, found.Id);
                return found.Id;
            }
            if (found.LastUsed > Now - UnusedDays * Day) throw new Refused(409, Errors.NameTaken, "Another CozyTitle install already uses this character.");
            db.Run("DELETE FROM characters WHERE id=$c", ("$c", found.Id));
        }
        if (db.Number("SELECT COUNT(*) FROM characters WHERE install_id=$i", ("$i", me)) >= MaxCharacters)
            throw new Refused(409, Errors.Invalid, "This install has too many characters.");
        db.Run("INSERT INTO characters(install_id, name, world, last_used) VALUES($i,$n,$w,$t)", ("$i", me), ("$n", r.Name), ("$w", r.World), ("$t", Now));
        Seen(me, null);
        return FindCharacter(r.Name, r.World)!.Value.Id;
    });

    public void SetAccepting(long me, bool accepting) => Change(changed =>
    {
        changed.Add(me);
        return db.Run("UPDATE installs SET accepting=$a WHERE id=$i", ("$a", accepting ? 1 : 0), ("$i", me));
    });

    /// <summary>Removes the install and everything that came from it, including titles it set for other people.</summary>
    public void DeleteEverything(long me) => Change(changed =>
    {
        changed.UnionWith(db.Read("""
            SELECT from_install FROM permissions WHERE to_install=$i
            UNION SELECT to_install FROM permissions WHERE from_install=$i
            UNION SELECT c.install_id FROM titles t JOIN characters c ON c.id=t.character_id WHERE t.from_install=$i
            """, x => x.GetInt64(0), ("$i", me)));
        db.Run("DELETE FROM titles WHERE from_install=$i", ("$i", me));
        return db.Run("DELETE FROM installs WHERE id=$i", ("$i", me));
    });

    // ───────────── asking and answering ─────────────

    public string Ask(long me, PermissionRequest r) => Change(changed =>
    {
        CheckName(r.Name, r.World);
        var from = Mine(me, r.From);
        if (FindCharacter(r.Name, r.World) is not { } to) throw new Refused(404, Errors.NoCozyTitle, "That player doesn't have CozyTitle.");
        if (to.Install == me) throw new Refused(400, Errors.Invalid, "That's one of your own characters.");
        if (MaySet(me, to.Id)) return PermissionStatus.Approved;

        var status = IsBlocked(me, to.Install) ? Ignored : PermissionStatus.Pending;
        var args = new (string, object?)[] { ("$f", me), ("$c", to.Id) };
        // Asking again while the first request waits changes nothing. After a "no", it's a new request.
        if (db.Any("SELECT 1 FROM permissions WHERE from_install=$f AND to_character=$c AND status IN ('pending','ignored')", args)) return PermissionStatus.Pending;
        db.Run("DELETE FROM permissions WHERE from_install=$f AND to_character=$c", args);
        db.Run("""
            INSERT INTO permissions(from_install, from_name, from_world, to_install, to_character, asked_name, asked_world, status, changed)
            VALUES($f,$fn,$fw,$ti,$c,$n,$w,$s,$t)
            """, ("$f", me), ("$fn", from.Name), ("$fw", from.World), ("$ti", to.Install), ("$c", to.Id), ("$n", to.Name), ("$w", to.World), ("$s", status), ("$t", Now));
        changed.Add(me);
        if (status != Ignored) changed.Add(to.Install);
        return PermissionStatus.Pending;
    });

    public void Answer(long me, long permission, AnswerRequest r) => Change(changed =>
    {
        var p = FindPermission(permission);
        if (p == null || p.To != me || p.Status == Ignored) throw NoSuchRequest();
        changed.UnionWith([me, p.From]);
        switch (r.Answer)
        {
            case Answers.Approve when p.Status is PermissionStatus.Pending:
                if (r.AllCharacters) db.Run("DELETE FROM permissions WHERE from_install=$f AND to_install=$i AND id<>$p", ("$f", p.From), ("$i", me), ("$p", p.Id));
                db.Run("UPDATE permissions SET status='approved', to_character=CASE WHEN $all THEN NULL ELSE to_character END, changed=$t WHERE id=$p",
                    ("$all", r.AllCharacters ? 1 : 0), ("$t", Now), ("$p", p.Id));
                break;
            case Answers.Decline when p.Status is PermissionStatus.Pending:
                db.Run("UPDATE permissions SET status='declined', changed=$t WHERE id=$p", ("$t", Now), ("$p", p.Id));
                break;
            // The same answer twice is a retry, so it's fine.
            case Answers.Approve when p.Status is PermissionStatus.Approved:
            case Answers.Decline when p.Status is PermissionStatus.Declined:
                break;
            case Answers.Block:
                Block(me, p);
                break;
            case Answers.Approve or Answers.Decline: throw NoSuchRequest();
            default: throw new Refused(400, Errors.Invalid, "That isn't one of the answers.");
        }
        return 0;
    });

    private void Block(long me, Permission p)
    {
        TakeOffTitles(p.From, me, null);
        db.Run("DELETE FROM permissions WHERE from_install=$f AND to_install=$i AND status<>'pending'", ("$f", p.From), ("$i", me));
        // Requests still waiting stay "pending" for the person who asked, so being blocked looks like not being answered.
        db.Run("UPDATE permissions SET status='ignored' WHERE from_install=$f AND to_install=$i", ("$f", p.From), ("$i", me));
        db.Run("""
            INSERT INTO blocks(by_install, install_id, name, world) VALUES($i,$f,$n,$w)
            ON CONFLICT(by_install, name, world) DO UPDATE SET install_id=excluded.install_id
            """, ("$i", me), ("$f", p.From), ("$n", p.FromName), ("$w", p.FromWorld));
    }

    public void Unblock(long me, long block) => Change(changed =>
    {
        // Forget their hidden requests too, or asking again would keep saying "sent" while never arriving.
        db.Run("""
            DELETE FROM permissions WHERE to_install=$i AND status='ignored' AND EXISTS (
                SELECT 1 FROM blocks b WHERE b.id=$b AND b.by_install=$i
                AND (b.install_id=permissions.from_install OR (b.name=permissions.from_name AND b.world=permissions.from_world)))
            """, ("$i", me), ("$b", block));
        changed.Add(me);
        return db.Run("DELETE FROM blocks WHERE id=$b AND by_install=$i", ("$b", block), ("$i", me));
    });

    /// <summary>
    /// Ends a permission from either side. When the person who gave it takes it back, titles set with it come off. When the
    /// person who asked gives it up, the title stays, because it's the wearer's choice when it goes.
    /// </summary>
    public void EndPermission(long me, long permission) => Change(changed =>
    {
        var p = FindPermission(permission);
        if (p == null || (p.To != me && p.From != me) || (p.To == me && p.Status == Ignored)) return 0; // already gone: nothing to do
        if (p.To == me) TakeOffTitles(p.From, me, p.ToCharacter);
        changed.UnionWith([p.From, p.To]);
        return db.Run("DELETE FROM permissions WHERE id=$p", ("$p", p.Id));
    });

    private void TakeOffTitles(long from, long wearer, long? onlyCharacter) => db.Run("""
        DELETE FROM titles WHERE from_install=$f AND character_id IN (SELECT id FROM characters WHERE install_id=$i AND ($c IS NULL OR id=$c))
        """, ("$f", from), ("$i", wearer), ("$c", onlyCharacter));

    // ───────────── titles ─────────────

    public long Send(long me, SendTitleRequest r) => Change(changed =>
    {
        // A retry of a send that already worked. Checked first, so it still gets its answer if things have changed since, and
        // doesn't bring back a title that has been cleared or replaced in the meantime.
        var sendId = r.SendId.ToString("N");
        if (db.Number("SELECT revision FROM sends WHERE install_id=$i AND send_id=$s", ("$i", me), ("$s", sendId)) is { } before) return before;

        if (Covering(me, r.Character) is not { } permission) throw new Refused(403, Errors.NotAllowed, "You don't have permission to set this title.");
        if (TitleRules.Problem(r.Title) is { } problem) throw new Refused(400, Errors.Invalid, problem);
        if (db.Number("SELECT accepting FROM installs WHERE id=$i", ("$i", permission.To)) != 1)
            throw new Refused(409, Errors.NotAccepting, "They've turned CozyTitle off for now.");
        if (!limits.Title(me)) throw new Refused(429, Errors.TooFast, "Wait a few seconds before changing it again.");

        db.Run("INSERT INTO sends(install_id, send_id, at) VALUES($i,$s,$t)", ("$i", me), ("$s", sendId), ("$t", Now));
        var revision = db.Number("SELECT last_insert_rowid()")!.Value;
        db.Run("""
            INSERT OR REPLACE INTO titles(character_id, revision, json, from_install, from_name, from_world, set_at, delivered)
            VALUES($c,$r,$j,$i,$n,$w,$t,0)
            """, ("$c", r.Character), ("$r", revision), ("$j", JsonSerializer.Serialize(r.Title, Wire.Json)), ("$i", me),
            ("$n", permission.FromName), ("$w", permission.FromWorld), ("$t", Now));
        changed.UnionWith([me, permission.To]);
        // Whoever's title this replaced should see that theirs is gone.
        changed.UnionWith(db.Read("SELECT from_install FROM permissions WHERE to_install=$i AND status='approved'", x => x.GetInt64(0), ("$i", permission.To)));
        return revision;
    });

    /// <summary>
    /// Takes a title off, for the person wearing it or the one who set it. Only that exact title: if it has been replaced
    /// since, a late "clear" must not remove the new one.
    /// </summary>
    public bool Clear(long me, long character, long revision) => Change(changed =>
    {
        var wearer = db.Number("SELECT install_id FROM characters WHERE id=$c", ("$c", character));
        if (wearer == null || (wearer != me && !MaySet(me, character))) throw new Refused(403, Errors.NotAllowed, "You can't clear this title.");
        const string which = "character_id=$c AND revision=$r AND (from_install=$i OR $i=$wearer)";
        var args = new (string, object?)[] { ("$c", character), ("$r", revision), ("$i", me), ("$wearer", wearer) };
        var setBy = db.Number($"SELECT from_install FROM titles WHERE {which}", args);
        if (db.Run($"DELETE FROM titles WHERE {which}", args) == 0) return false;
        changed.Add(wearer.Value);
        if (setBy is { } s) changed.Add(s);
        return true;
    });

    public void Delivered(long me, long character, long revision) => Change(changed =>
    {
        Mine(me, character);
        var args = new (string, object?)[] { ("$c", character), ("$r", revision) };
        if (db.Run("UPDATE titles SET delivered=1 WHERE character_id=$c AND revision=$r AND delivered=0", args) == 0) return 0;
        if (db.Number("SELECT from_install FROM titles WHERE character_id=$c AND revision=$r", args) is { } from) changed.Add(from);
        return 0;
    });

    // ───────────── the whole picture for one player ─────────────

    public StateResponse State(long me, long character) => db.Together(() =>
    {
        Mine(me, character);
        Seen(me, character);
        var title = db.Read("SELECT revision, json, from_name, from_world, set_at FROM titles WHERE character_id=$c",
            x => new CurrentTitle(x.GetInt64(0), Design(x.GetString(1)), x.GetString(2), x.GetInt32(3), x.GetInt64(4)), ("$c", character)).FirstOrDefault();
        List<IncomingPermission> Incoming(string status) => db.Read("""
            SELECT p.id, p.from_name, p.from_world, c.name, p.changed FROM permissions p LEFT JOIN characters c ON c.id=p.to_character
            WHERE p.to_install=$i AND p.status=$s ORDER BY p.id
            """, x => new IncomingPermission(x.GetInt64(0), x.GetString(1), x.GetInt32(2), x.IsDBNull(3) ? null : x.GetString(3), x.GetInt64(4)), ("$i", me), ("$s", status));
        var blocked = db.Read("SELECT id, name, world FROM blocks WHERE by_install=$i ORDER BY id",
            x => new BlockedPlayer(x.GetInt64(0), x.GetString(1), x.GetInt32(2)), ("$i", me));
        var friends = db.Read("SELECT * FROM permissions WHERE from_install=$i ORDER BY id", ReadPermission, ("$i", me))
            .Select(p => new Friend(p.Id, p.AskedName, p.AskedWorld, p.Status == Ignored ? PermissionStatus.Pending : p.Status,
                p.Status == PermissionStatus.Approved ? FriendCharacters(me, p) : [])).ToList();
        var accepting = db.Number("SELECT accepting FROM installs WHERE id=$i", ("$i", me)) == 1;

        var state = new StateResponse("", accepting, title, Incoming(PermissionStatus.Pending), Incoming(PermissionStatus.Approved), blocked, friends);
        // The version is a fingerprint of the contents, so two equal states always have the same one, even after a restart.
        var fingerprint = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(state, Wire.Json));
        return state with { Version = Convert.ToHexString(fingerprint, 0, 8) };
    });

    private List<FriendCharacter> FriendCharacters(long me, Permission p) => db.Read("""
        SELECT c.id, c.name, c.world, t.revision, t.json, t.delivered FROM characters c
        LEFT JOIN titles t ON t.character_id=c.id AND t.from_install=$me
        WHERE c.install_id=$to AND ($c IS NULL OR c.id=$c) ORDER BY c.id
        """, x => new FriendCharacter(x.GetInt64(0), x.GetString(1), x.GetInt32(2),
            x.IsDBNull(3) ? null : new SentTitle(x.GetInt64(3), Design(x.GetString(4)), x.GetInt64(5) == 1)),
        ("$me", me), ("$to", p.To), ("$c", p.ToCharacter));

    // ───────────── upkeep and the owner's commands ─────────────

    /// <summary>Drops what's too old to keep. Titles stay when the person who set them is gone; it's the wearer's to clear.</summary>
    public void Expire()
    {
        db.Together(() =>
        {
            db.Run("DELETE FROM permissions WHERE status<>'approved' AND changed<$t", ("$t", Now - UnansweredDays * Day));
            db.Run("DELETE FROM sends WHERE at<$t", ("$t", Now - RememberSendsDays * Day));
            db.Run("DELETE FROM characters WHERE last_used<$t", ("$t", Now - UnusedDays * Day));
            return db.Run("DELETE FROM installs WHERE last_seen<$t", ("$t", Now - UnusedDays * Day));
        });
        waiting.WakeAll();
    }

    /// <summary>Saves today's copy of the database, if there isn't one yet, and deletes copies older than a week.</summary>
    public string Backup()
    {
        var folder = Path.Combine(dataDir, "backups");
        Directory.CreateDirectory(folder);
        var today = clock.GetUtcNow().UtcDateTime.Date;
        string FileFor(DateTime day) => Path.Combine(folder, $"cozytitle-{day:yyyyMMdd}.db");
        var file = FileFor(today);
        if (!File.Exists(file))
        {
            // Written under another name first, so a copy that stopped halfway never looks like a good one.
            var unfinished = file + ".unfinished";
            File.Delete(unfinished);
            db.Run("VACUUM INTO $f", ("$f", unfinished));
            using (var check = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = unfinished, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            {
                check.Open();
                using var command = check.CreateCommand();
                command.CommandText = "PRAGMA quick_check";
                if (command.ExecuteScalar() as string != "ok") throw new IOException("Today's backup didn't pass its check.");
            }
            File.Move(unfinished, file);
        }
        var oldest = Path.GetFileName(FileFor(today.AddDays(1 - BackupDays)));
        foreach (var old in Directory.GetFiles(folder, "cozytitle-*.db").Where(f => string.CompareOrdinal(Path.GetFileName(f), oldest) < 0)) File.Delete(old);
        return file;
    }

    public List<(long Id, string Name, int World, long LastUsed)> Claims(string name) =>
        db.Read("SELECT id, name, world, last_used FROM characters WHERE name=$n ORDER BY world", x => (x.GetInt64(0), x.GetString(1), x.GetInt32(2), x.GetInt64(3)), ("$n", name));

    /// <summary>Frees a character for someone who lost their settings. Its title and permissions go with it.</summary>
    public void Release(long character) => db.Run("DELETE FROM characters WHERE id=$c", ("$c", character));

    public (long Installs, long Characters, long Titles) Counts() =>
        (db.Number("SELECT COUNT(*) FROM installs")!.Value, db.Number("SELECT COUNT(*) FROM characters")!.Value, db.Number("SELECT COUNT(*) FROM titles")!.Value);

    // ───────────── small parts used above ─────────────

    private sealed record Permission(long Id, long From, string FromName, int FromWorld, long To, long? ToCharacter, string AskedName, int AskedWorld, string Status);

    /// <summary>Makes a change as one unit, then wakes the installs it matters to, once it's safely saved.</summary>
    private T Change<T>(Func<HashSet<long>, T> steps)
    {
        var changed = new HashSet<long>();
        var result = db.Together(() => steps(changed));
        foreach (var install in changed) waiting.Wake(install);
        return result;
    }

    private static Refused NoSuchRequest() => new(404, Errors.NotFound, "That request isn't there anymore.");

    private static void CheckName(string name, int world)
    {
        if (!PlayerNames.IsValid(name) || world is < 1 or > ushort.MaxValue) throw new Refused(400, Errors.Invalid, "That isn't a character name and world.");
    }

    private void Seen(long install, long? character)
    {
        db.Run("UPDATE installs SET last_seen=$t WHERE id=$i", ("$t", Now), ("$i", install));
        if (character != null) db.Run("UPDATE characters SET last_used=$t WHERE id=$c", ("$t", Now), ("$c", character));
    }

    private (long Id, long Install, string Name, int World, long LastUsed)? FindCharacter(string name, int world)
    {
        var found = db.Read("SELECT id, install_id, name, world, last_used FROM characters WHERE name=$n AND world=$w",
            x => (x.GetInt64(0), x.GetInt64(1), x.GetString(2), x.GetInt32(3), x.GetInt64(4)), ("$n", name), ("$w", world));
        return found.Count > 0 ? found[0] : null;
    }

    private (string Name, int World) Mine(long me, long character)
    {
        var found = db.Read("SELECT name, world FROM characters WHERE id=$c AND install_id=$i", x => (x.GetString(0), x.GetInt32(1)), ("$c", character), ("$i", me));
        return found.Count > 0 ? found[0] : throw new Refused(404, Errors.NotFound, "That character isn't registered to this install.");
    }

    private bool IsBlocked(long from, long by) => db.Any("""
        SELECT 1 FROM blocks b WHERE b.by_install=$by AND (b.install_id=$f
            OR EXISTS (SELECT 1 FROM characters c WHERE c.install_id=$f AND c.name=b.name AND c.world=b.world))
        """, ("$by", by), ("$f", from));

    private bool MaySet(long from, long character) => Covering(from, character) != null;

    /// <summary>The approved permission that lets this install set this character's title, if there is one.</summary>
    private Permission? Covering(long from, long character) => db.Read("""
        SELECT p.* FROM permissions p JOIN characters c ON c.id=$c
        WHERE p.from_install=$f AND p.to_install=c.install_id AND p.status='approved' AND (p.to_character=c.id OR p.to_character IS NULL)
        """, ReadPermission, ("$f", from), ("$c", character)).FirstOrDefault();

    private Permission? FindPermission(long id) => db.Read("SELECT * FROM permissions WHERE id=$p", ReadPermission, ("$p", id)).FirstOrDefault();

    private static Permission ReadPermission(SqliteDataReader x) => new(x.GetInt64(x.GetOrdinal("id")), x.GetInt64(x.GetOrdinal("from_install")),
        x.GetString(x.GetOrdinal("from_name")), x.GetInt32(x.GetOrdinal("from_world")), x.GetInt64(x.GetOrdinal("to_install")),
        x.IsDBNull(x.GetOrdinal("to_character")) ? null : x.GetInt64(x.GetOrdinal("to_character")),
        x.GetString(x.GetOrdinal("asked_name")), x.GetInt32(x.GetOrdinal("asked_world")), x.GetString(x.GetOrdinal("status")));

    private static TitleDesign Design(string json) => JsonSerializer.Deserialize<TitleDesign>(json, Wire.Json)!;
}
