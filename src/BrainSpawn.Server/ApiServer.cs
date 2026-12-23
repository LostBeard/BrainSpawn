using BrainSpawn.Brain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace BrainSpawn.Server;

/// <summary>
/// The listener for other programs on this machine: the Ollama, OpenAI and Anthropic protocols on 127.0.0.1, by default on Ollama's own port, so that
/// a program made for Ollama finds it without being told. Nothing of BrainSpawn's own (/brain) is here. A program needs no key, as with Ollama, but a
/// website does not get in: a browser says which site a request comes from.
/// </summary>
public sealed class ApiServer : IAsyncDisposable
{
    public const int OllamasPort = 11434;

    /// <summary>What other programs may ask. The engine knows more, which is for the hive and for our own window.</summary>
    static readonly string[] Routes =
    [
        "/", "/api/version", "/api/tags", "/api/ps", "/api/show", "/api/chat", "/api/generate", "/api/pull", "/api/delete",
        "/v1/models", "/v1/chat/completions", "/v1/messages", "/v1/messages/count_tokens",
    ];

    readonly WebApplication _app;

    ApiServer(WebApplication app, string address) => (_app, Address) = (app, address);

    /// <summary>"http://127.0.0.1:11434".</summary>
    public string Address { get; }

    /// <summary>Throws an <see cref="IOException"/> when the port is taken, for example by Ollama itself.</summary>
    public static async Task<ApiServer> StartAsync(NativeBrain brain, int port = OllamasPort)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.ListenLocalhost(port); // 127.0.0.1 and ::1, because "localhost" is the second one to some programs
            k.Limits.MaxRequestBodySize = 256 << 20; // long chats and pictures
        });
        var app = builder.Build();
        app.Run(async context =>
        {
            var request = context.Request;
            // A page can point its own name at 127.0.0.1, so the name counts, not only where the request arrives.
            if (request.Host.Host is not ("127.0.0.1" or "localhost" or "[::1]")) { context.Response.StatusCode = StatusCodes.Status421MisdirectedRequest; return; }
            if (request.Headers.Origin is [{ Length: > 0 } origin, ..])
            {
                if (!IsLocal(origin)) { context.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
                var headers = context.Response.Headers;
                (headers.AccessControlAllowOrigin, headers.Vary) = (origin, "Origin");
                if (HttpMethods.IsOptions(request.Method)) // the browser asks before it lets a page send JSON
                {
                    (headers.AccessControlAllowMethods, headers.AccessControlAllowHeaders) = ("GET, POST, DELETE", request.Headers.AccessControlRequestHeaders);
                    context.Response.StatusCode = StatusCodes.Status204NoContent;
                    return;
                }
            }
            var path = request.Path.Value!.Length > 1 ? request.Path.Value.TrimEnd('/') : "/";
            if (!Routes.Contains(path)) { context.Response.StatusCode = StatusCodes.Status404NotFound; return; }
            await BrainRoutes.AnswerAsync(context, path, brain.HandleProgramAsync);
        });
        try { await app.StartAsync(); }
        catch { await app.DisposeAsync(); throw; }
        return new ApiServer(app, $"http://127.0.0.1:{port}");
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
