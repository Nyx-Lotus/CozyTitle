using CozyTitle.Core;
using Microsoft.AspNetCore.HttpOverrides;

namespace CozyTitle.Server;

/// <summary>
/// The web side: which address does what. Each one works out who's asking, hands over to <see cref="Store"/> for the rules,
/// and turns the result into an answer.
/// </summary>
public static class Server
{
    public static WebApplication Build(Options options, TimeProvider? clock = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(options.Listen);
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 4 * 1024; // the largest real message is well under 1 KB
            k.Limits.MaxRequestHeadersTotalSize = 8 * 1024;
            k.Limits.MaxConcurrentConnections = 500;
        });
        builder.Logging.ClearProviders().AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "yyyy-MM-dd HH:mm:ss "; });
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning).AddFilter("System", LogLevel.Warning);
        builder.Services.ConfigureHttpJsonOptions(o => Wire.Configure(o.SerializerOptions));
        // Without this, unreadable messages get an empty answer instead of going through the error handling below.
        builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);
        builder.Services.AddSingleton(options).AddSingleton(clock ?? TimeProvider.System).AddSingleton<Waiting>().AddSingleton<Limits>();
        builder.Services.AddSingleton(_ => new Database(options.DataDir));
        builder.Services.AddSingleton(s => new Store(s.GetRequiredService<Database>(), s.GetRequiredService<Waiting>(), s.GetRequiredService<Limits>(),
            s.GetRequiredService<TimeProvider>(), options.DataDir));
        builder.Services.AddHostedService<Upkeep>();

        var app = builder.Build();
        var store = app.Services.GetRequiredService<Store>();
        var waiting = app.Services.GetRequiredService<Waiting>();
        var limits = app.Services.GetRequiredService<Limits>();

        // Caddy, on the same machine, handles HTTPS and passes requests on. It says who's really calling in a header, which is
        // only believed when it comes from this machine.
        app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto });

        app.Use(async (context, next) =>
        {
            try
            {
                // Before anything else, so made-up keys don't get around it.
                if (!limits.Call(context.Connection.RemoteIpAddress)) throw new Refused(429, Errors.TooFast, "Too many requests. Wait a minute.");
                await next();
            }
            catch (Refused no) { await Say(context, no.Status, no.Error, no.Message); }
            catch (BadHttpRequestException bad) { await Say(context, bad.StatusCode, Errors.Invalid, "The server couldn't read that message."); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { } // they hung up
        });

        app.MapGet("/", () => "CozyTitle server");

        app.MapPost("/v1/register", (HttpContext c) =>
        {
            var key = Key(c);
            if (store.FindInstall(key) != null) return Results.NoContent();
            if (!limits.NewInstall(c.Connection.RemoteIpAddress)) throw new Refused(429, Errors.TooFast, "Too many new installs from this connection. Try again in an hour.");
            store.Register(key);
            return Results.NoContent();
        });

        var api = app.MapGroup("/v1");
        long Me(HttpContext c) => store.FindInstall(Key(c)) ?? throw new Refused(401, Errors.UnknownInstall, "The server doesn't know this install.");

        api.MapPost("/character", (HttpContext c, CharacterRequest r) => new CharacterResponse(store.Play(Me(c), r)));
        api.MapPut("/accepting", (HttpContext c, AcceptingRequest r) => { store.SetAccepting(Me(c), r.Accepting); return Results.NoContent(); });
        api.MapDelete("/me", (HttpContext c) => { store.DeleteEverything(Me(c)); return Results.NoContent(); });

        api.MapPost("/permissions", (HttpContext c, PermissionRequest r) =>
        {
            var me = Me(c);
            if (!limits.Ask(me)) throw new Refused(429, Errors.TooFast, "You've asked a lot of people this hour. Try again later.");
            return new AskResponse(store.Ask(me, r));
        });
        api.MapPost("/permissions/{id:long}", (HttpContext c, long id, AnswerRequest r) => { store.Answer(Me(c), id, r); return Results.NoContent(); });
        api.MapDelete("/permissions/{id:long}", (HttpContext c, long id) => { store.EndPermission(Me(c), id); return Results.NoContent(); });
        api.MapDelete("/blocks/{id:long}", (HttpContext c, long id) => { store.Unblock(Me(c), id); return Results.NoContent(); });

        api.MapPost("/titles", (HttpContext c, SendTitleRequest r) => new SendTitleResponse(store.Send(Me(c), r)));
        api.MapDelete("/titles/{character:long}", (HttpContext c, long character, long revision) => new ClearResponse(store.Clear(Me(c), character, revision)));
        api.MapPost("/titles/{character:long}/delivered", (HttpContext c, long character, DeliveredRequest r) => { store.Delivered(Me(c), character, r.Revision); return Results.NoContent(); });

        // "Here's the version I have. Tell me when there's a newer one." Answers at once if there is, and otherwise holds the
        // question open until something changes. 204 means nothing did, and the plugin simply asks again.
        api.MapGet("/state/{character:long}", async (HttpContext c, long character, string? version) =>
        {
            var me = Me(c);
            var until = DateTime.UtcNow + options.HoldFor;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted, app.Lifetime.ApplicationStopping);
            while (true)
            {
                // Start waiting before looking, so a change in between isn't missed.
                var change = waiting.Start(me, character);
                try
                {
                    var state = store.State(me, character);
                    if (state.Version != version) return Results.Json(state, Wire.Json);
                    var left = until - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero || !await change.WaitAsync(left, stop.Token)) return Results.NoContent();
                }
                catch (TimeoutException) { return Results.NoContent(); }
                catch (OperationCanceledException) { return Results.NoContent(); }
                finally { waiting.Stop(me, character, change); }
            }
        });
        return app;
    }

    private static string Key(HttpContext c) =>
        c.Request.Headers.Authorization.ToString() is var header && header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..].Trim() : "";

    private static Task Say(HttpContext c, int status, string error, string message)
    {
        if (c.Response.HasStarted) return Task.CompletedTask;
        c.Response.StatusCode = status;
        return c.Response.WriteAsJsonAsync(new ErrorResponse(error, message), Wire.Json);
    }
}

/// <summary>Every hour: drop what has expired and make sure there's a backup from today.</summary>
public sealed class Upkeep(Store store, ILogger<Upkeep> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { store.Expire(); store.Backup(); }
            catch (Exception ex) { log.LogError(ex, "Upkeep failed; trying again in an hour"); }
            try { await Task.Delay(TimeSpan.FromHours(1), stop); } catch (OperationCanceledException) { }
        }
    }
}
