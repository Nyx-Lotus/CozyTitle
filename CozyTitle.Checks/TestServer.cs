using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using CozyTitle.Core;
using CozyTitle.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace CozyTitle.Checks;

/// <summary>A clock the checks can move, so "after 90 days" doesn't take 90 days.</summary>
sealed class MovableClock : TimeProvider
{
    private TimeSpan ahead;
    public void Skip(TimeSpan time) => ahead += time;
    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + ahead;
}

/// <summary>A real server on a free port with its own empty database in a temporary folder, removed afterwards.</summary>
sealed class TestServer : IAsyncDisposable
{
    private readonly WebApplication app;
    private readonly string folder;
    private int players;
    public MovableClock Clock { get; } = new();
    public string Address => app.Urls.First();
    public string Folder => folder;
    public Store Store => app.Services.GetRequiredService<Store>();
    public Waiting Waiting => app.Services.GetRequiredService<Waiting>();

    private TestServer(TimeSpan titleEvery, TimeSpan holdFor)
    {
        folder = Path.Combine(Path.GetTempPath(), "cozytitle-checks-" + Guid.NewGuid().ToString("N"));
        app = Server.Server.Build(new Options { Listen = "http://127.0.0.1:0", DataDir = folder, HoldFor = holdFor, TitleEvery = titleEvery, CallsPerMinute = 100_000 }, Clock);
    }

    public static async Task<TestServer> Start(TimeSpan? titleEvery = null, TimeSpan? holdFor = null)
    {
        var server = new TestServer(titleEvery ?? TimeSpan.Zero, holdFor ?? TimeSpan.FromSeconds(20));
        await server.app.StartAsync();
        return server;
    }

    /// <summary>A simulated player with their own install, each calling from a different made-up internet address.</summary>
    public async Task<Player> Join(string name, int world = 40, string? address = null)
    {
        var player = new Player(this, InstallKey.New(), address ?? $"10.0.0.{Interlocked.Increment(ref players)}");
        await player.Register();
        await player.Play(name, world);
        return player;
    }

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        Directory.Delete(folder, true);
    }
}

/// <summary>What came back: the answer, or which rule said no.</summary>
readonly record struct Reply<T>(int Status, T? Value, string? Error)
{
    public bool Ok => Status is >= 200 and < 300;
}

/// <summary>Plays the part of someone's plugin, over real HTTP. It can also misbehave, like a modified plugin could.</summary>
sealed class Player(TestServer server, string key, string address)
{
    private readonly HttpClient http = new() { BaseAddress = new Uri(server.Address), Timeout = TimeSpan.FromSeconds(40) };
    public string Key => key;
    public string Name { get; private set; } = "";
    public int World { get; private set; }
    public long Id { get; private set; }

    public async Task<Reply<T>> Call<T>(HttpMethod method, string path, object? body = null, CancellationToken stop = default)
    {
        using var request = new HttpRequestMessage(method, path);
        if (key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Add("X-Forwarded-For", address);
        if (body is string raw) request.Content = new StringContent(raw, Encoding.UTF8, "application/json");
        else if (body != null) request.Content = JsonContent.Create(body, body.GetType(), options: Wire.Json);
        using var response = await http.SendAsync(request, stop);
        var status = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(stop);
            return new(status, default, text.StartsWith('{') ? System.Text.Json.JsonSerializer.Deserialize<ErrorResponse>(text, Wire.Json)?.Error : text);
        }
        return new(status, status == 204 ? default : await response.Content.ReadFromJsonAsync<T>(Wire.Json, stop), null);
    }

    public Task<Reply<object>> Register() => Call<object>(HttpMethod.Post, "/v1/register");

    public async Task<Reply<CharacterResponse>> Play(string name, int world = 40)
    {
        var reply = await Call<CharacterResponse>(HttpMethod.Post, "/v1/character", new CharacterRequest(name, world));
        if (reply.Value is { } c) (Name, World, Id) = (name, world, c.Id);
        return reply;
    }

    public Task<Reply<AskResponse>> Ask(string name, int world = 40) => Call<AskResponse>(HttpMethod.Post, "/v1/permissions", new PermissionRequest(Id, name, world));
    public Task<Reply<AskResponse>> Ask(Player who) => Ask(who.Name, who.World);
    public Task<Reply<object>> Answer(long permission, string answer, bool all = false) => Call<object>(HttpMethod.Post, $"/v1/permissions/{permission}", new AnswerRequest(answer, all));
    public Task<Reply<object>> End(long permission) => Call<object>(HttpMethod.Delete, $"/v1/permissions/{permission}");
    public Task<Reply<object>> Unblock(long block) => Call<object>(HttpMethod.Delete, $"/v1/blocks/{block}");
    public Task<Reply<object>> Accepting(bool on) => Call<object>(HttpMethod.Put, "/v1/accepting", new AcceptingRequest(on));
    public Task<Reply<object>> DeleteEverything() => Call<object>(HttpMethod.Delete, "/v1/me");
    public Task<Reply<SendTitleResponse>> Send(long character, TitleDesign title, Guid? id = null) => Call<SendTitleResponse>(HttpMethod.Post, "/v1/titles", new SendTitleRequest(id ?? Guid.NewGuid(), character, title));
    public Task<Reply<SendTitleResponse>> Send(Player who, string text) => Send(who.Id, new TitleDesign(text));
    public Task<Reply<ClearResponse>> Clear(long character, long revision) => Call<ClearResponse>(HttpMethod.Delete, $"/v1/titles/{character}?revision={revision}");
    public Task<Reply<object>> Delivered(long revision) => Call<object>(HttpMethod.Post, $"/v1/titles/{Id}/delivered", new DeliveredRequest(revision));
    public Task<Reply<StateResponse>> Wait(string? version, CancellationToken stop = default) => Call<StateResponse>(HttpMethod.Get, $"/v1/state/{Id}?version={version}", null, stop);

    public async Task<StateResponse> State()
    {
        var reply = await Wait(null);
        return reply.Value ?? throw new InvalidOperationException($"{Name} got no state: {reply.Status} {reply.Error}");
    }
    public async Task<string?> Wearing() => (await State()).Title?.Title.Text;

    /// <summary>Asks and gets a yes, the way two friends would set things up.</summary>
    public async Task Befriend(Player who, bool all = false)
    {
        await Ask(who);
        await who.Answer((await who.State()).Requests.Single(r => r.Name == Name).Id, Answers.Approve, all);
    }
}
