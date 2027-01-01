using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using SpawnDev.AI;
using SpawnDev.AI.Server;
using SpawnDev.SpawnJS.Cryptography;

namespace BrainSpawn.Server;

/// <summary>This computer's place in the hive: it stays there while no window is open.</summary>
public static class HiveHost
{
    static readonly HttpClient Web = new() { DefaultRequestHeaders = { { "User-Agent", "local-ai-chat/1.0" } } }; // Wikipedia refuses programs without any name

    /// <param name="hub">Where a hive that begins here meets. Null: the usual one.</param>
    /// <param name="assistants">Those the others may talk with once the user has allowed it. The caller owns them.</param>
    /// <param name="pictures">What draws for them.</param>
    /// <param name="notesAfter">How long nobody must have asked anything before notes are taken of what was. Null: the usual time.</param>
    public static HiveHome Create(DataFolder data, NativeBrain brain, Action<string> log, string? hub = null, AssistantsHost? assistants = null, IPictures? pictures = null, TimeSpan? notesAfter = null)
    {
        var lender = new BrainLender(brain);
        var desk = assistants is null ? null : DeskOf(assistants, lender, pictures, log);
        if (desk is not null && notesAfter is { } wait) desk.NotesAfter = wait;
        var home = new HiveHome(new DotNetCrypto(), new HiveFile(Path.Combine(data.Path, "hive.json"), log), lender, desk, KeyFor(data.Path), Environment.MachineName, log, hub, new BytesWire());
        brain.ModelsChanged += home.OfferChanged;
        lender.ModelsChanged += home.OfferChanged;
        if (desk is not null) desk.Changed += home.OfferChanged;
        _ = Task.Run(async () =>
        {
            try { await home.StartAsync(); }
            catch (Exception ex) { log($"hive: not in it: {ex}"); }
        });
        return home;
    }

    static AssistantDesk DeskOf(AssistantsHost assistants, ILender lender, IPictures? pictures, Action<string> log) =>
        new(assistants.Assistants, new MemoryBook(assistants.Memories), new AllTools(new OwnTools(TimeProvider.System, pictures, new Wikipedia(Web, System.Globalization.CultureInfo.CurrentUICulture.Name), assistants.Pages, assistants.Search, code: assistants.Code), assistants.Tools), lender, log) { LooksThingsUp = true };

    /// <summary>The scheduled tasks of this computer. They need no hive: what answers other devices answers them, too.</summary>
    /// <param name="clock">Null: the one of this computer.</param>
    public static TaskDesk TasksOf(DataFolder data, NativeBrain brain, Action<string> log, AssistantsHost assistants, IPictures? pictures = null, TimeProvider? clock = null, TimeSpan? quiet = null, TimeSpan? patience = null)
    {
        var lender = new BrainLender(brain);
        return new(new TaskFiles(Path.Combine(data.Path, "tasks"), log), brain, lender, DeskOf(assistants, lender, pictures, log), clock ?? TimeProvider.System, log) { Quiet = quiet ?? TimeSpan.FromMinutes(1), Patience = patience ?? TimeSpan.FromHours(1) };
    }

    /// <summary>Windows keeps the key, by name. Another data folder is another device.</summary>
    public static string KeyFor(string data) => "brainspawn-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(data)).ToUpperInvariant())))[..16].ToLowerInvariant();

    /// <summary>The hive, for BrainSpawn's own window.</summary>
    public static void MapHive(this WebApplication app, HiveHome hive)
    {
        // The page always has one of these under way. It is answered when something has changed.
        app.MapGet("/brain/hive", async (int? after, HttpContext context) =>
        {
            using var over = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, app.Lifetime.ApplicationStopping); // or the app would wait for this before it ends
            return Results.Json(after is { } known ? await hive.AfterAsync(known, TimeSpan.FromSeconds(25), over.Token) : hive.State, HiveJson.Default.HiveState);
        });
        app.MapPost("/brain/hive/{what}", async (string what, HiveWish wish) =>
        {
            try
            {
                await (what switch
                {
                    "begin" => hive.BeginAsync(wish.Name ?? ""),
                    "invite" => hive.InviteAsync(),
                    "answer" => hive.AnswerAsync(wish.Yes),
                    "stop-inviting" => hive.StopInvitingAsync(),
                    "join" => hive.JoinAsync(wish.Link ?? "", wish.Name ?? ""),
                    "stop-joining" => hive.StopJoiningAsync(),
                    "leave" => hive.LeaveAsync(),
                    "remove" => hive.RemoveAsync(wish.Id ?? ""),
                    "make-owner" => hive.MakeOwnerAsync(wish.Id ?? ""),
                    "settle" => hive.SettleAsync(wish.Id ?? ""),
                    "lend" => hive.LendAsync(wish.Yes),
                    "lend-assistants" => hive.LendAssistantsAsync(wish.Yes),
                    "take-models" => hive.TakeModelsAsync(wish.Yes),
                    _ => throw new ArgumentException($"There is no {what}."),
                });
                return Results.NoContent();
            }
            catch (IOException ex) { return Results.Text(ex.Message, statusCode: StatusCodes.Status409Conflict); }
            catch (ArgumentException ex) { return Results.Text(ex.Message, statusCode: StatusCodes.Status400BadRequest); }
        });
        app.MapPost("/brain/hive/choose", async (string model, List<string> without, HttpContext context) =>
        {
            try { return Results.Json(await hive.ChooseAsync(model, without, context.RequestAborted), HiveJson.Default.String); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { return Results.Empty; }
        });
        app.MapPost("/brain/hive/ask", async (string device, string method, string path, HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync(context.RequestAborted);
            var lines = System.Threading.Channels.Channel.CreateUnbounded<string>();
            var asking = AskAsync();
            context.Response.ContentType = "application/x-ndjson";
            try
            {
                await foreach (var line in lines.Reader.ReadAllAsync(context.RequestAborted))
                {
                    await context.Response.WriteAsync(line + "\n", context.RequestAborted);
                    await context.Response.Body.FlushAsync(context.RequestAborted);
                }
            }
            catch (OperationCanceledException) { } // the user pressed stop, or left
            await asking;

            async Task AskAsync()
            {
                try { await hive.AskAsync(device, method, path, body.Length > 0 ? body : null, line => lines.Writer.TryWrite(line), context.RequestAborted); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { lines.Writer.TryWrite(JsonSerializer.Serialize(new Dictionary<string, string> { ["error"] = ex.Message })); }
                finally { lines.Writer.Complete(); }
            }
        });
    }
}

/// <summary>What this computer lends to the hive.</summary>
sealed class BrainLender(NativeBrain brain) : ILender
{
    public IMaker? Maker => new NativeMaker(brain);

    public async Task<DeviceOffer> OfferAsync()
    {
        var state = await brain.StateAsync();
        return new(state.Device, true, [.. state.Models.Where(m => m is { Complete: true, Chat: > 0 })
            .Select(m => (m.Other ?? ModelCatalogue.Find(m.Name)) is { } model ? model with { LongestChat = m.Chat } : null).OfType<ModelInfo>()],
            Takes: true, Memory: state.Memory, Coming: [.. state.Models.Where(m => m.Download is not null).Select(m => (m.Other ?? ModelCatalogue.Known(m.Name)) is { } model ? new ComingModel(model, m.Download!) : null).OfType<ComingModel>()],
            Makes: [.. state.Models.Where(m => m is { Complete: true } && ModelCatalogue.Makers.Any(maker => maker.Name == m.Name)).Select(m => m.Name)],
            Doubtful: state.Models.Where(m => m is { Complete: true, TooLarge: true, Chat: > 0 }).Select(m => m.Name).ToList() is { Count: > 0 } doubtful ? doubtful : null,
            Seeing: state.Models.Where(m => m is { Complete: true, Sees: true }).Select(m => m.Name).ToList() is { Count: > 0 } seeing ? seeing : null, Drafts: state.Drafts);
    }

    public Task<DeviceWork> WorkAsync() => brain.WorkAsync();

    public async Task TakeAsync(ModelInfo model)
    {
        async Task<ModelState?> LookAsync() => (await brain.StateAsync()).Models.Find(m => m.Name == model.Name);
        var isNew = ModelCatalogue.Known(model.Name) is null && await LookAsync() is null;
        if (isNew) brain.Add(model);
        var why = await LookAsync() switch
        {
            { Fits: false } => $"There isn't enough disk space on that device: {model.Title} needs {ModelInfo.InWords(model.DownloadOn((await brain.StateAsync()).Drafts))}.",
            _ => null,
        };
        if (why is not null)
        {
            if (isNew) await brain.DeleteAsync(model.Name); // nobody there has asked for it
            throw new IOException(why);
        }
        await brain.DownloadAsync(model.Name);
        ModelsChanged?.Invoke(); // it is on its way
    }

    public async Task StopTakingAsync(ModelInfo model)
    {
        await brain.StopDownloadAsync(model.Name);
        ModelsChanged?.Invoke();
    }

    /// <summary>A download has begun or ended for another device.</summary>
    public event Action? ModelsChanged;

    public async Task ServeAsync(string from, string method, string path, string? body, Action<AiWireFrame> onFrame, CancellationToken stop)
    {
        var answer = new Frames(onFrame, stop);
        try
        {
            // As another program, it uses only what is on the disk. How far a model is loaded, only our own window is told otherwise.
            var known = method == "GET" ? await brain.HandleAsync(method, path, null, answer) : await brain.HandleDeviceAsync(from, method, path, AiWireFrameTransport.ParseBody(body), answer);
            if (!known) await answer.WriteJsonAsync(404, new { error = "This isn't available to other devices." });
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; } // nobody waits for more
        catch (Exception ex) { await answer.ErrorAsync(ex); }
        await answer.EndAsync();
    }

    sealed class Frames(Action<AiWireFrame> onFrame, CancellationToken stop) : AiWireFrameTransport(stop, endAfterTerminal: false)
    {
        protected override Task EmitAsync(AiWireFrame frame)
        {
            stop.ThrowIfCancellationRequested(); // the engine stops writing, as it does for a program that hangs up
            onFrame(frame);
            return Task.CompletedTask;
        }
    }
}

/// <summary>The hive this computer belongs to, in a file.</summary>
sealed class HiveFile(string file, Action<string> log) : IHiveRecords
{
    public async Task<HiveRecord?> ReadAsync()
    {
        if (!File.Exists(file)) return null;
        try { return JsonSerializer.Deserialize(await File.ReadAllBytesAsync(file), HiveJson.Default.HiveRecord); }
        catch (JsonException ex)
        {
            log($"hive: {file} is damaged and was set aside: {ex.Message}");
            File.Move(file, file + ".damaged", overwrite: true);
            return null;
        }
    }

    public async Task WriteAsync(HiveRecord? record)
    {
        if (record is null) await WholeFile.DeleteAsync(file); // or the device would be in it again after a restart
        else await WholeFile.WriteAsync(file, JsonSerializer.SerializeToUtf8Bytes(record, HiveJson.Default.HiveRecord));
    }
}
