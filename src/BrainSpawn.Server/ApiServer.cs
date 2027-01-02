using System.Net;
using System.Text.Json;
using BrainSpawn.Brain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SpawnDev.AI;

namespace BrainSpawn.Server;

/// <summary>
/// The listener for other programs: the Ollama, OpenAI and Anthropic protocols on 127.0.0.1, by default on Ollama's own port, so that a program made for
/// Ollama finds it without being told. Nothing of BrainSpawn's own (/brain) is here. A program on this machine needs no key, as with Ollama, but a
/// website does not get in: a browser says which site a request comes from. Where the user wants it, other devices are answered too. They need a key,
/// and can use the models but not change them.
/// </summary>
public sealed class ApiServer : IAsyncDisposable
{
    public const int OllamasPort = 11434;

    /// <summary>What other programs may ask. The engine knows more, which is for the hive and for our own window.</summary>
    static readonly string[] Routes =
    [
        "/", "/api/version", "/api/tags", "/api/ps", "/api/show", "/api/chat", "/api/generate", "/api/embed", "/api/embeddings", "/api/pull", "/api/delete",
        "/v1/models", "/v1/chat/completions", "/v1/responses", "/v1/completions", "/v1/embeddings", "/v1/messages", "/v1/messages/count_tokens",
        SpeechRoute.Path, HearingRoute.Path, PictureRoute.Path, PictureRoute.Edits,
    ];

    /// <summary>What is not for other devices.</summary>
    static readonly string[] Changes = ["/api/pull", "/api/delete"];

    /// <summary>Where a model reads and writes tokens, which a key can have a limit for. An answer that has begun is finished, also when it goes over the limit. One that the device stops is not counted yet: the engine says nothing about it.</summary>
    static readonly string[] Counted = ["/api/chat", "/api/generate", "/v1/chat/completions", "/v1/responses", "/v1/completions", "/v1/messages"];

    /// <summary>Answers a request, given who asks, the method, the path and the body. False: there is no such route.</summary>
    public delegate Task<bool> Handler(string from, string method, string path, JsonElement? body, IAiServerTransport answer);

    readonly WebApplication _app;

    ApiServer(WebApplication app, string address) => (_app, Address) = (app, address);

    /// <summary>"http://127.0.0.1:11434".</summary>
    public string Address { get; }

    /// <summary>Throws an <see cref="IOException"/> when the port is taken, for example by Ollama itself.</summary>
    /// <param name="network">Also listen here: <see cref="IPAddress.Any"/> for every network there is, or the address of one. Null: only this machine is answered.</param>
    /// <param name="keys">The keys of the devices that may come in. Without this, none may.</param>
    /// <param name="handle">Answers the programs of this machine in the place of the engine.</param>
    public static async Task<ApiServer> StartAsync(NativeBrain brain, int port = OllamasPort, IPAddress? network = null, ApiKeys? keys = null, Handler? handle = null)
    {
        handle ??= brain.HandleProgramAsync;
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(k =>
        {
            if (IPAddress.Any.Equals(network)) k.ListenAnyIP(port);
            else
            {
                k.ListenLocalhost(port); // 127.0.0.1 and ::1, because "localhost" is the second one to some programs
                if (network is not null) k.Listen(network, port);
            }
            k.Limits.MaxRequestBodySize = 256 << 20; // long chats and pictures
        });
        var app = builder.Build();
        app.Run(async context =>
        {
            var request = context.Request;
            var path = request.Path.Value!.Length > 1 ? request.Path.Value.TrimEnd('/') : "/";
            if (!IsThisMachine(context.Connection.RemoteIpAddress))
            {
                if (await LetInAsync(context, path, keys) is not { } device) return;
                Activity.CountWith(tokens => keys!.Count(device.Start, tokens));
                if (path == SpeechRoute.Path) await SpeechRoute.AnswerAsync(context, brain);
                else if (path == HearingRoute.Path) await HearingRoute.AnswerAsync(context, brain);
                else if (path is PictureRoute.Path or PictureRoute.Edits) await PictureRoute.AnswerAsync(context, brain);
                else await BrainRoutes.AnswerAsync(context, path, (method, route, body, answer) => brain.HandleProgramAsync(device.Name, method, route, body, answer));
                return;
            }
            // A page can point its own name at 127.0.0.1, so the name counts, not only where the request arrives.
            if (request.Host.Host is not ("127.0.0.1" or "localhost" or "[::1]")) { context.Response.StatusCode = StatusCodes.Status421MisdirectedRequest; return; }
            if (request.Headers.Origin is [{ Length: > 0 } origin, ..])
            {
                if (!IsLocal(origin)) { context.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
                var headers = context.Response.Headers;
                (headers.AccessControlAllowOrigin, headers.Vary) = (origin, "Origin");
                if (HttpMethods.IsOptions(request.Method)) { AnswerPreflight(context); return; }
            }
            if (!Routes.Contains(path)) { context.Response.StatusCode = StatusCodes.Status404NotFound; return; }
            if (path == SpeechRoute.Path) { await SpeechRoute.AnswerAsync(context, brain); return; }
            if (path == HearingRoute.Path) { await HearingRoute.AnswerAsync(context, brain); return; }
            if (path is PictureRoute.Path or PictureRoute.Edits) { await PictureRoute.AnswerAsync(context, brain); return; }
            var program = NameOf(request.Headers.UserAgent.ToString());
            await BrainRoutes.AnswerAsync(context, path, (method, route, body, answer) => handle(program, method, route, body, answer));
        });
        try { await app.StartAsync(); }
        catch { await app.DisposeAsync(); throw; }
        return new ApiServer(app, $"http://127.0.0.1:{port}");
    }

    /// <summary>What a program calls itself: "ollama/0.40.25 (amd64 windows)" is ollama.</summary>
    static string NameOf(string agent)
    {
        var name = new string([.. agent.Split(' ', '/', '(')[0].Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.').Take(40)]);
        return name switch { "" => "A program", "Mozilla" => "A page in a browser", _ => name };
    }

    /// <summary>Exactly the addresses that "this machine" has for itself. Whoever comes from another one is another device.</summary>
    static bool IsThisMachine(IPAddress? remote) =>
        (remote is { IsIPv4MappedToIPv6: true } ? remote.MapToIPv4() : remote) is { } from && (from.Equals(IPAddress.Loopback) || from.Equals(IPAddress.IPv6Loopback));

    /// <summary>The browser asks before it lets a page send JSON or a key.</summary>
    static void AnswerPreflight(HttpContext context)
    {
        var headers = context.Response.Headers;
        (headers.AccessControlAllowMethods, headers.AccessControlAllowHeaders) = ("GET, POST, DELETE", context.Request.Headers.AccessControlRequestHeaders);
        context.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    /// <summary>Another device: the key decides, and nothing is answered without one. A page may ask from anywhere, because it can only have the key from the user.</summary>
    /// <returns>Its key, or null when it has been turned away.</returns>
    static async Task<ApiKey?> LetInAsync(HttpContext context, string path, ApiKeys? keys)
    {
        var (request, headers) = (context.Request, context.Response.Headers);
        if (request.Headers.Origin is [{ Length: > 0 } origin, ..])
        {
            (headers.AccessControlAllowOrigin, headers.Vary) = (origin, "Origin");
            if (HttpMethods.IsOptions(request.Method)) { AnswerPreflight(context); return null; }
        }
        const string Bearer = "Bearer ";
        var key = request.Headers.Authorization is [{ } given, ..] && given.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase) ? given[Bearer.Length..].Trim() : request.Headers["x-api-key"].ToString();
        if (keys?.Find(key) is not { } device)
        {
            headers.WWWAuthenticate = "Bearer";
            await RefuseAsync(context, path, StatusCodes.Status401Unauthorized, "authentication_error", "This device needs a key. Create one in BrainSpawn on the computer that has the models, under Settings, Other programs.");
            return null;
        }
        if (Changes.Contains(path))
        {
            await RefuseAsync(context, path, StatusCodes.Status403Forbidden, "permission_error", "With a key, a device can use the models but not download or delete them. Do that in BrainSpawn itself.");
            return null;
        }
        if (Counted.Contains(path) && keys.WhyNot(device) is { } why)
        {
            await RefuseAsync(context, path, StatusCodes.Status429TooManyRequests, "rate_limit_error", why); // no Retry-After: some programs would wait for hours without a word
            return null;
        }
        if (Routes.Contains(path)) return device;
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return null;
    }

    /// <summary>In the form that a program of this protocol shows to its user.</summary>
    static Task RefuseAsync(HttpContext context, string path, int status, string type, string sentence)
    {
        context.Response.StatusCode = status;
        object body = path.StartsWith("/v1/messages", StringComparison.Ordinal) ? new { type = "error", error = new { type, message = sentence } }
            : path.StartsWith("/v1/", StringComparison.Ordinal) ? new { error = new { message = sentence, type } }
            : new { error = sentence };
        return context.Response.WriteAsJsonAsync(body, context.RequestAborted);
    }

    /// <summary>Pages served from this machine may ask, as with Ollama. Pages from the internet, and files opened in a browser ("null"), may not.</summary>
    static bool IsLocal(string origin) => Uri.TryCreate(origin, UriKind.Absolute, out var uri) && (uri.Host is "localhost" or "127.0.0.1" or "[::1]");

    public async ValueTask DisposeAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await _app.StopAsync(limit.Token); } catch (OperationCanceledException) { }
        await _app.DisposeAsync();
    }
}
