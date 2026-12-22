using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using CozyTitle.Core;

namespace CozyTitle.Client;

/// <summary>The server understood and said no. Trying the same thing again won't help, except after <see cref="Errors.TooFast"/>.</summary>
public sealed class RefusedException(string error, string message) : Exception(message)
{
    public string Error { get; } = error;
}

/// <summary>
/// No usable answer: no internet, the server is down, or the connection dropped. The server may still have done what was
/// asked, because the answer can be what got lost. That's why everything sent here is safe to send twice.
/// </summary>
public sealed class NoAnswerException(string reason, bool serverFault = false) : Exception(reason)
{
    /// <summary>The server answered that it failed while working on this message.</summary>
    public bool ServerFault { get; } = serverFault;
}

/// <summary>Which server to talk to, and the key that says who we are.</summary>
public sealed class Access(string address, string key)
{
    public Uri Server { get; } = new(address);
    public string Key { get; } = key;

    /// <summary>
    /// The key goes along with every message, so the address has to be encrypted (https). Plain http is only fine for a
    /// server on this same PC, where nothing leaves the machine.
    /// </summary>
    public static bool IsSafe(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && uri is { PathAndQuery: "/", Fragment: "", UserInfo: "" } && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));
}

/// <summary>
/// One method for each thing the server offers. It only sends and reads messages. Deciding when, and what to do after a
/// failure, is <see cref="TitleClient"/>'s job.
/// </summary>
public sealed class ServerApi(HttpMessageHandler? handler = null) : IDisposable
{
    private static readonly TimeSpan Quick = TimeSpan.FromSeconds(15);
    /// <summary>The server holds "anything new?" open for 50 seconds, so giving up has to take longer than that.</summary>
    private static readonly TimeSpan Held = TimeSpan.FromSeconds(75);

    private readonly HttpClient http = new(handler ?? Handler()) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 1024 * 1024 };

    public Task Register(Access me, CancellationToken stop) => Tell(me, HttpMethod.Post, "/v1/register", null, stop);

    public async Task<long> Play(Access me, string name, int world, CancellationToken stop) =>
        (await Ask<CharacterResponse>(me, HttpMethod.Post, "/v1/character", new CharacterRequest(name, world), stop)).Id;

    /// <summary>Waits for something newer than this version. Null means nothing changed for a while.</summary>
    public Task<StateResponse?> State(Access me, long character, string? version, CancellationToken stop) =>
        Call<StateResponse>(me, HttpMethod.Get, $"/v1/state/{character}?version={version}", null, Held, stop);

    public async Task<string> AskPermission(Access me, long from, string name, int world, CancellationToken stop) =>
        (await Ask<AskResponse>(me, HttpMethod.Post, "/v1/permissions", new PermissionRequest(from, name, world), stop)).Status;

    public Task Answer(Access me, long permission, string answer, bool all, CancellationToken stop) =>
        Tell(me, HttpMethod.Post, $"/v1/permissions/{permission}", new AnswerRequest(answer, all), stop);

    public Task EndPermission(Access me, long permission, CancellationToken stop) => Tell(me, HttpMethod.Delete, $"/v1/permissions/{permission}", null, stop);
    public Task Unblock(Access me, long block, CancellationToken stop) => Tell(me, HttpMethod.Delete, $"/v1/blocks/{block}", null, stop);

    public async Task<long> Send(Access me, Guid sendId, long character, TitleDesign title, CancellationToken stop) =>
        (await Ask<SendTitleResponse>(me, HttpMethod.Post, "/v1/titles", new SendTitleRequest(sendId, character, title), stop)).Revision;

    public Task Clear(Access me, long character, long revision, CancellationToken stop) =>
        Ask<ClearResponse>(me, HttpMethod.Delete, $"/v1/titles/{character}?revision={revision}", null, stop);

    public Task Delivered(Access me, long character, long revision, CancellationToken stop) =>
        Tell(me, HttpMethod.Post, $"/v1/titles/{character}/delivered", new DeliveredRequest(revision), stop);

    public Task SetAccepting(Access me, bool accepting, CancellationToken stop) => Tell(me, HttpMethod.Put, "/v1/accepting", new AcceptingRequest(accepting), stop);
    public Task DeleteEverything(Access me, CancellationToken stop) => Tell(me, HttpMethod.Delete, "/v1/me", null, stop);

    // ───────────── how a message goes out and an answer comes back ─────────────

    /// <summary>For messages whose answer is only "done".</summary>
    private async Task Tell(Access me, HttpMethod method, string path, object? body, CancellationToken stop)
    {
        if (await Call<JsonElement?>(me, method, path, body, Quick, stop) != null) throw NotOurServer();
    }

    private async Task<T> Ask<T>(Access me, HttpMethod method, string path, object? body, CancellationToken stop) where T : class =>
        await Call<T>(me, method, path, body, Quick, stop) ?? throw NotOurServer();

    private async Task<T?> Call<T>(Access me, HttpMethod method, string path, object? body, TimeSpan patience, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(patience);
        try
        {
            using var request = new HttpRequestMessage(method, new Uri(me.Server, path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", me.Key);
            if (body != null) request.Content = JsonContent.Create(body, body.GetType(), options: Wire.Json);
            using var response = await http.SendAsync(request, limit.Token);
            if (response.StatusCode == HttpStatusCode.NoContent) return default;
            if (response.IsSuccessStatusCode) return await response.Content.ReadFromJsonAsync<T>(Wire.Json, limit.Token);
            var status = (int)response.StatusCode;
            if (status is < 400 or >= 500) throw new NoAnswerException($"the server answered with status {status}", serverFault: status == 500);
            var no = await response.Content.ReadFromJsonAsync<ErrorResponse>(Wire.Json, limit.Token) ?? throw NotOurServer();
            throw new RefusedException(no.Error, no.Message);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; } // we hung up ourselves
        catch (OperationCanceledException) { throw new NoAnswerException("the server didn't answer in time"); }
        // A hotel or phone login page can answer in the server's place. That isn't readable as one of our messages.
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { throw NotOurServer(); }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { throw new NoAnswerException(ex.Message); }
    }

    private static NoAnswerException NotOurServer() => new("something other than the CozyTitle server answered");

    private static SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10), // now and then look up the address again, in case the server moved
        ConnectCallback = Connect,
    };

    /// <summary>
    /// Connects like normal, but has Windows check a quiet connection every 15 seconds. When a phone tether drops, nothing
    /// says so; without this, a held question would sit on a dead connection until its 75 seconds are up.
    /// </summary>
    private static async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken stop)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 15);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 5);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 3);
            await socket.ConnectAsync(context.DnsEndPoint, stop);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    public void Dispose() => http.Dispose();
}
