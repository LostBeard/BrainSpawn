using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using SpawnDev.RTC.Server;
using SpawnDev.RTC.Server.Extensions;

namespace BrainSpawn.TestTools;

/// <summary>A hub of our own, where the devices of a hive find each other: the same server as hub.spawndev.com, on this computer only. It can serve the web app, too, for a browser that plays the phone.</summary>
sealed class LocalHub : IAsyncDisposable
{
    readonly WebApplication _app;
    LocalHub(WebApplication app, string address, TrackerSignalingServer server) => (_app, Address, Server) = (app, address, server);

    /// <summary>"ws://127.0.0.1:50123/announce".</summary>
    public string Address { get; }
    public TrackerSignalingServer Server { get; }
    public string Site => Address.Replace("ws://", "http://").Replace("/announce", "/");

    /// <param name="web">The folder of the web app.</param>
    /// <param name="port">That of a hub that was there before, for one that comes back. 0: any free one.</param>
    public static async Task<LocalHub> StartAsync(string? web = null, int port = 0)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var app = builder.Build();
        app.Urls.Add($"http://127.0.0.1:{port}");
        if (web is not null)
        {
            var types = new FileExtensionContentTypeProvider();
            types.Mappings[".dat"] = types.Mappings[".bcmap"] = "application/octet-stream";
            var files = new PhysicalFileProvider(web);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = files, ContentTypeProvider = types });
        }
        app.UseWebSockets();
        var server = app.UseRtcSignaling("/announce", new TrackerServerOptions { AnnounceIntervalSeconds = 5 });
        await app.StartAsync();
        return new(app, app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().Replace("http://", "ws://") + "/announce", server);
    }

    public async ValueTask DisposeAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { await _app.StopAsync(limit.Token); } catch (OperationCanceledException) { }
        await _app.DisposeAsync();
    }
}
