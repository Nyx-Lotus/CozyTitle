using Microsoft.Data.Sqlite;

namespace CozyTitle.Server;

/// <summary>
/// The one SQLite file everything is kept in, plus small helpers for talking to it. SQLite is a database that lives in a
/// file inside our own process, so there's no separate database server using memory. One connection behind a lock is
/// plenty for this few people.
/// </summary>
public sealed class Database : IDisposable
{
    private readonly SqliteConnection db;
    private readonly Lock gate = new();
    private bool inTransaction;

    public Database(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(dataDir, "cozytitle.db"), Pooling = false }.ToString());
        db.Open();
        // WAL: a crash can't leave the file half written. secure_delete: deleted rows are overwritten, not only marked unused.
        Run("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; PRAGMA secure_delete=ON;");
        Run(Tables);
    }

    // "ON DELETE CASCADE" removes a row together with what it belongs to: deleting an install takes its characters with it,
    // and those take their titles and permissions.
    private const string Tables = """
        CREATE TABLE IF NOT EXISTS installs (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            key_hash TEXT NOT NULL UNIQUE,
            accepting INTEGER NOT NULL DEFAULT 1,
            created INTEGER NOT NULL,
            last_seen INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS characters (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            install_id INTEGER NOT NULL REFERENCES installs(id) ON DELETE CASCADE,
            name TEXT NOT NULL COLLATE NOCASE,
            world INTEGER NOT NULL,
            last_used INTEGER NOT NULL,
            UNIQUE (name, world));
        CREATE INDEX IF NOT EXISTS characters_install ON characters(install_id);
        -- One row per "this install may set titles for that character" (or for every character, when to_character is null).
        -- from_name and from_world are the character that asked, which is the name the other person said yes to.
        CREATE TABLE IF NOT EXISTS permissions (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            from_install INTEGER NOT NULL REFERENCES installs(id) ON DELETE CASCADE,
            from_name TEXT NOT NULL COLLATE NOCASE,
            from_world INTEGER NOT NULL,
            to_install INTEGER NOT NULL REFERENCES installs(id) ON DELETE CASCADE,
            to_character INTEGER REFERENCES characters(id) ON DELETE CASCADE,
            asked_name TEXT NOT NULL,
            asked_world INTEGER NOT NULL,
            status TEXT NOT NULL,
            changed INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS permissions_from ON permissions(from_install);
        CREATE INDEX IF NOT EXISTS permissions_to ON permissions(to_install);
        -- Both the install and the name are blocked. The name stays if that install deletes its data and starts over.
        CREATE TABLE IF NOT EXISTS blocks (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            by_install INTEGER NOT NULL REFERENCES installs(id) ON DELETE CASCADE,
            install_id INTEGER REFERENCES installs(id) ON DELETE SET NULL,
            name TEXT NOT NULL COLLATE NOCASE,
            world INTEGER NOT NULL,
            UNIQUE (by_install, name, world));
        CREATE TABLE IF NOT EXISTS titles (
            character_id INTEGER PRIMARY KEY REFERENCES characters(id) ON DELETE CASCADE,
            revision INTEGER NOT NULL,
            json TEXT NOT NULL,
            from_install INTEGER REFERENCES installs(id) ON DELETE SET NULL,
            from_name TEXT NOT NULL,
            from_world INTEGER NOT NULL,
            set_at INTEGER NOT NULL,
            delivered INTEGER NOT NULL DEFAULT 0);
        -- Recent sends, to recognise a retry. AUTOINCREMENT never reuses a number, so the row's id is the title's revision.
        CREATE TABLE IF NOT EXISTS sends (
            revision INTEGER PRIMARY KEY AUTOINCREMENT,
            install_id INTEGER NOT NULL REFERENCES installs(id) ON DELETE CASCADE,
            send_id TEXT NOT NULL,
            at INTEGER NOT NULL,
            UNIQUE (install_id, send_id));
        """;

    /// <summary>
    /// Runs several steps as one: either all of them are saved or, if something goes wrong in the middle, none are. Nobody
    /// else can read or write in between.
    /// </summary>
    public T Together<T>(Func<T> steps)
    {
        lock (gate)
        {
            if (inTransaction) return steps();
            Run("BEGIN IMMEDIATE");
            inTransaction = true;
            try
            {
                var result = steps();
                Run("COMMIT");
                return result;
            }
            catch { Run("ROLLBACK"); throw; }
            finally { inTransaction = false; }
        }
    }

    /// <summary>Runs a command and returns how many rows it changed.</summary>
    public int Run(string sql, params (string Name, object? Value)[] args)
    {
        lock (gate)
        {
            using var command = Command(sql, args);
            return command.ExecuteNonQuery();
        }
    }

    public List<T> Read<T>(string sql, Func<SqliteDataReader, T> row, params (string Name, object? Value)[] args)
    {
        lock (gate)
        {
            using var command = Command(sql, args);
            using var reader = command.ExecuteReader();
            var rows = new List<T>();
            while (reader.Read()) rows.Add(row(reader));
            return rows;
        }
    }

    /// <summary>A single number, or null when there's no such row.</summary>
    public long? Number(string sql, params (string Name, object? Value)[] args)
    {
        lock (gate)
        {
            using var command = Command(sql, args);
            return command.ExecuteScalar() is long n ? n : null;
        }
    }

    public bool Any(string sql, params (string Name, object? Value)[] args) => Number($"SELECT EXISTS({sql})", args) == 1;

    // Values always travel separately from the SQL text (as $names), so a value can never be read as part of a command.
    private SqliteCommand Command(string sql, (string Name, object? Value)[] args)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in args) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    public void Dispose() => db.Dispose();
}
