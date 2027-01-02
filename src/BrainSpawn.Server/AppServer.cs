using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

namespace BrainSpawn.Server;

/// <summary>
/// The listener for BrainSpawn's own window: the web app and /brain/*, on 127.0.0.1 only. Any web page and any program on this machine can send
/// requests to a local port, so /brain/* needs the key that only the window was given (a cookie), the right Host (a page cannot point its own
/// name at this port) and, for a change, the right Origin.
/// </summary>
public sealed class AppServer : IAsyncDisposable
{
    const string Cookie = "brainspawn";
    readonly WebApplication _app;
    readonly AssistantsHost? _own;
    readonly Coach? _coach;
    readonly string _key;

    AppServer(WebApplication app, AssistantsHost? own, Coach? coach, string address, string key) => (_app, _own, _coach, Address, _key) = (app, own, coach, address, key);

    /// <summary>"http://127.0.0.1:50123".</summary>
    public string Address { get; }

    /// <summary>The address the window opens. It holds the key, so it is never logged.</summary>
    public string WindowAddress => $"{Address}/brain/open?key={_key}";

    /// <param name="web">The published web app (its wwwroot).</param>
    /// <param name="opened">Called when a window has opened the app with the key.</param>
    /// <param name="brain">The engine the window uses. The caller owns it.</param>
    /// <param name="hive">This computer's place in the hive. The caller owns it, too.</param>
    /// <param name="workshop">Where things are made. The caller owns it, too.</param>
    /// <param name="school">Where models learn. The caller owns it, too.</param>
    /// <param name="assistants">Those of this computer, when the hive has them too. The caller owns them. Null: it makes them itself, from the data folder.</param>
    /// <param name="tasks">What is asked by itself. The caller owns it, too.</param>
    public static async Task<AppServer> StartAsync(string web, DataFolder data, IDesktopHost? desktop = null, Action? opened = null, NativeBrain? brain = null, HiveHome? hive = null, AssistantsHost? assistants = null, Workshop? workshop = null, School? school = null, TaskDesk? tasks = null)
    {
        if (!File.Exists(Path.Combine(web, "index.html"))) throw new InvalidOperationException($"The web app is missing: no index.html in '{web}'.");
        var saved = data.Settings.AppPort;
        if (saved != 0 && IsFree(saved) && await TryStartAsync(saved) is { } same) return same;
        for (var left = 5; ; left--)
        {
            var port = FreePort(data.Settings.ApiPort);
            if (await TryStartAsync(port) is not { } server) { if (left == 0) throw new IOException("No port is available for the window."); continue; }
            data.Change(s => s.AppPort = port);
            return server;
        }

        // Another program may have taken the port in this moment. Then there is no server.
        async Task<AppServer?> TryStartAsync(int port)
        {
            try { return await StartAsync(web, port, data.Path, desktop, opened, brain, hive, assistants, workshop, school, tasks); }
            catch (IOException ex) when (ex.InnerException is AddressInUseException) { return null; }
        }
    }

    static async Task<AppServer> StartAsync(string web, int port, string data, IDesktopHost? desktop, Action? opened, NativeBrain? brain, HiveHome? hive, AssistantsHost? assistants, Workshop? workshop, School? school, TaskDesk? tasks)
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        var app = builder.Build();
        var address = $"http://127.0.0.1:{port}";
        void Log(string line) => app.Logger.LogWarning("{Line}", line);
        var own = assistants is null ? new AssistantsHost(data, Log) : null;
        var coach = school is null ? null : new Coach((assistants ?? own!).Assistants, school, Path.Combine(data, "marks"), Log);
        Map(app, web, address, key, desktop, opened, brain, assistants ?? own!, hive, workshop, school, coach, tasks);
        try { await app.StartAsync(); }
        catch { coach?.Dispose(); await app.DisposeAsync(); throw; }
        return new AppServer(app, own, coach, address, key);
    }

    static void Map(WebApplication app, string web, string address, string key, IDesktopHost? desktop, Action? opened, NativeBrain? brain, AssistantsHost assistants, HiveHome? hive, Workshop? workshop, School? school, Coach? coach, TaskDesk? tasks)
    {
        var host = new Uri(address).Authority;
        var keyBytes = Encoding.ASCII.GetBytes(key);
        bool IsKey(string? value) => value is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(value), keyBytes);

        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (!string.Equals(request.Host.Value, host, StringComparison.OrdinalIgnoreCase)) { context.Response.StatusCode = StatusCodes.Status421MisdirectedRequest; return; }
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.XFrameOptions = "DENY";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (request.Path.StartsWithSegments("/brain") && request.Path != "/brain/open")
            {
                if (!IsKey(request.Cookies[Cookie])) { context.Response.StatusCode = StatusCodes.Status401Unauthorized; return; }
                if (!HttpMethods.IsGet(request.Method) && request.Headers.Origin != address) { context.Response.StatusCode = StatusCodes.Status403Forbidden; return; }
            }
            await next();
        });

        app.MapGet("/brain/open", (HttpContext context, string? key) =>
        {
            if (!IsKey(key)) return Results.Unauthorized();
            context.Response.Cookies.Append(Cookie, key!, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/" });
            opened?.Invoke();
            return Results.Redirect("/");
        });

        if (brain is not null) app.MapBrain(brain);
        if (hive is not null) app.MapHive(hive);
        if (workshop is not null) app.MapWorkshop(workshop);
        if (school is not null) app.MapSchool(school);
        if (coach is not null) app.MapCoach(coach);
        app.MapAssistants(assistants.Assistants, coach);
        app.MapMemories(assistants.Memories, coach);
        app.MapSkills(assistants.Skills);
        if (tasks is not null) app.MapTasks(tasks);
        else app.MapGet("/brain/tasks", () => Results.Json([], BrainJson.Default.ListTaskState)); // the page asks in any case
        app.MapTools(assistants.Tools, assistants.Pages, assistants.Rules, assistants.Search);
        app.MapProviders(assistants.Providers);
        app.MapWayBack(assistants.Back, new Uri(address + "/signed-in"));
        if (desktop is not null)
        {
            app.MapGet("/brain/desktop", () => desktop.State);
            app.MapPost("/brain/desktop", async (DesktopChange change) =>
            {
                if (change.ApiPort is < 1024 or > 65535) return Results.BadRequest(); // the lower ones belong to the system
                if (change.LongestChat is { } chat and not 0 && !ModelCatalogue.ChatLengths.Contains(chat)) return Results.BadRequest();
                if (change.Chip is { Length: > 0 } chip && !desktop.State.Chip.All.Contains(chip)) return Results.BadRequest();
                await desktop.ChangeAsync(change);
                return Results.Ok(desktop.State);
            });
            app.MapPost("/brain/desktop/keys", (NewKey wanted) => new NewKey(wanted.Name, desktop.AddKey(wanted.Name)));
            app.MapPut("/brain/desktop/keys", (KeyLimit limit) => limit.Tokens is < 0 or > ApiKeys.HighestLimit || limit.Tokens > 0 && !ApiKeys.Times.Contains(limit.Per) ? Results.BadRequest() : desktop.LimitKey(limit) ? Results.NoContent() : Results.NotFound());
            app.MapDelete("/brain/desktop/keys", (string start) => desktop.RemoveKey(start) ? Results.NoContent() : Results.NotFound());
            app.MapPost("/brain/desktop/models/browse", () => { desktop.BrowseForModels(); return Results.Accepted(); });
            app.MapPost("/brain/desktop/models/browse-own", () => { desktop.BrowseForOwn(); return Results.Accepted(); });
            app.MapPost("/brain/desktop/claude-code", (string model, int chat) =>
            {
                if (desktop.State is not { ClaudeCode: true, Api.Address: not null }) return Results.Conflict();
                desktop.StartClaudeCode(model, chat);
                return Results.Accepted();
            });
            app.MapPost("/brain/desktop/library", () => { desktop.ShowLibrary(); return Results.Accepted(); });
            app.MapPost("/brain/desktop/check", () => { desktop.CheckForUpdates(); return desktop.State; });
            app.MapPost("/brain/desktop/restart", () => desktop.Restart() ? Results.Accepted() : Results.Conflict());
            app.MapPost("/brain/desktop/link", (DesktopLink link) =>
            {
                // Windows starts whatever it is given, programs too, so nothing but a website gets through.
                if (!Uri.TryCreate(link.Url, UriKind.Absolute, out var target) || (target.Scheme != Uri.UriSchemeHttps && target.Scheme != Uri.UriSchemeHttp)) return Results.BadRequest();
                desktop.OpenLink(target);
                return Results.Accepted();
            });
        }

        // The page learns what serves it from its own HTML: the same files on GitHub Pages have no such line, and need no failed request to find out.
        var index = File.ReadAllText(Path.Combine(web, "index.html"))
            .Replace("<head>", $"<head>\n    <meta name=\"brainspawn-host\" content=\"{(desktop is null ? "server" : "desktop")}\" />");
        IResult Index(HttpContext context)
        {
            context.Response.Headers.CacheControl = "no-cache";
            return Results.Text(index, "text/html", Encoding.UTF8);
        }
        app.MapGet("/", Index);
        app.MapGet("/index.html", Index);

        var types = new FileExtensionContentTypeProvider();
        types.Mappings[".dat"] = types.Mappings[".bcmap"] = "application/octet-stream";
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(web),
            ContentTypeProvider = types,
            // An update replaces these files at the same address. Only the fingerprinted ones never change.
            OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = c.Context.Request.Path.StartsWithSegments("/_framework") ? "max-age=31536000, immutable" : "no-cache",
        });
    }

    static bool IsFree(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            listener.Start();
            return true;
        }
        catch (SocketException) { return false; }
    }

    /// <param name="not">The port for other programs. Nobody listens there yet, so Windows may offer it.</param>
    static int FreePort(int not)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return port != not ? port : FreePort(not); // the first one is still held, so this is another
    }

    public async ValueTask DisposeAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await _app.StopAsync(limit.Token); } catch (OperationCanceledException) { }
        _coach?.Dispose();
        if (_own is not null) await _own.DisposeAsync();
        await _app.DisposeAsync();
    }
}
