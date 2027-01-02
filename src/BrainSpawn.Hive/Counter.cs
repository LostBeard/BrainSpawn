using System.Collections.Concurrent;
using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.AI;
using SpawnDev.AI.Server;

namespace BrainSpawn.Hive;

/// <summary>The models of this device, for the others.</summary>
public interface ILender
{
    /// <summary>What it says of itself. Called again and again, so it must not wake the chip.</summary>
    Task<DeviceOffer> OfferAsync();

    /// <summary>Answers a request in Ollama's words, for a model that was offered, or for an assistant of this device.</summary>
    /// <param name="from">The device that asks, by name.</param>
    Task ServeAsync(string from, string method, string path, string? body, Action<AiWireFrame> onFrame, CancellationToken stop);

    /// <summary>How busy and how fast it is.</summary>
    Task<DeviceWork> WorkAsync();

    /// <summary>Starts a download. What it does not know, it checks itself.</summary>
    /// <exception cref="IOException">With a sentence: it does not fit, for example.</exception>
    Task TakeAsync(ModelInfo model);

    /// <summary>What is there of it stays, and the next start goes on from there.</summary>
    Task StopTakingAsync(ModelInfo model);

    /// <summary>Makes what the others ask for. Null: this device makes nothing for them.</summary>
    IMaker? Maker => null;
}

/// <summary>
/// Where another device of the hive asks for something. It gets what is listed here and nothing else: no lists of files, no tools but those an assistant uses
/// for its answer, and downloads only where the user has allowed them. There is one of these for each device, so none can answer what another one was asked.
/// </summary>
/// <param name="desk">The assistants of this device. Null: it has none to lend.</param>
/// <param name="files">Those that go between the two devices. Null: this device can neither send nor take any.</param>
/// <param name="offer">What this device offers now.</param>
/// <param name="changed">Ends when that may have changed.</param>
sealed class Counter(string from, ILender lender, AssistantDesk? desk, HiveFiles? files, Func<Task<DeviceOffer>> offer, Func<Task> changed, Action<string> log) : IAiFrameChannel
{
    static readonly TimeSpan Look = TimeSpan.FromSeconds(30), LookAtDownload = TimeSpan.FromSeconds(1.5); // a model may have come or gone without a word
    static bool IsOpen(string method, string path) => method == "POST" ? HivePaths.Chats.Contains(path) : (method, path) is ("GET", "/ai/progress" or HivePaths.Work);

    /// <summary>All that can be asked here. SpawnDev.AI lets nothing else through to it, and by itself only chats and what belongs to them.</summary>
    public static bool Knows(string method, string path) =>
        IsOpen(method, path) || (method, path) is ("GET", HivePaths.Offer) or ("POST", AssistantDesk.Ask or AssistantDesk.Allow or AssistantDesk.Look or HivePaths.Take or HivePaths.StopTaking or HivePaths.Make);

    readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _wishes = []; // tools that wait for the user over there

    public async Task SendAsync(string method, string path, string? bodyJson, Action<AiWireFrame> onFrame, CancellationToken ct = default)
    {
        if ((method, path) == ("GET", HivePaths.Offer)) await TellAsync(onFrame, ct);
        else if ((method, path) == ("POST", AssistantDesk.Allow)) Allow();
        else if ((method, path) == ("POST", AssistantDesk.Ask)) await AssistAsync();
        else if ((method, path) == ("POST", AssistantDesk.Look)) await LookAsync();
        else if ((method, path) is ("POST", HivePaths.Take or HivePaths.StopTaking)) await TakeAsync();
        else if ((method, path) == ("POST", HivePaths.Make)) await MakeAsync();
        else if (!IsOpen(method, path)) Refuse(404, "This isn't available to other devices.");
        else if (await offer() is not { Lends: true } now) Refuse(403, "That device isn't sharing its models right now.");
        else if (path == HivePaths.Work) Say(JsonSerializer.Serialize(await lender.WorkAsync(), HiveJson.Default.DeviceWork));
        else if (method == "POST" && !now.Models.Any(m => !m.Private && m.Name == ModelOf(bodyJson))) Refuse(404, "That model is no longer on the other device.");
        else await lender.ServeAsync(from, method, path, bodyJson, onFrame, ct);

        void Refuse(int status, string sentence) => onFrame(new() { T = "json", Status = status, Data = JsonSerializer.Serialize(new(sentence), CounterJson.Default.Refusal) });

        void Say(string json) => onFrame(new() { T = "json", Status = 200, Data = json });

        async Task LookAsync()
        {
            if (await offer() is not { Looks: not null } || desk is null) { Refuse(403, "That device isn't looking things up for others right now."); return; }
            if (Read(BrainJson.Default.ToolCall) is not { Name: not null, Arguments: not null } call) { Refuse(400, "This can't be looked up."); return; }
            try
            {
                if (await desk.LookAsync(from, call, ct) is { } result) Say(JsonSerializer.Serialize(result, BrainJson.Default.ToolResult));
                else Refuse(404, "That device can't do this.");
            }
            catch (Exception) when (ct.IsCancellationRequested) { } // nobody waits for it any more
            catch (Exception ex)
            {
                log($"hive: nothing was looked up for {from}: {ex.Message}");
                Refuse(500, "Something went wrong there.");
            }
        }

        async Task TakeAsync()
        {
            if (await offer() is not { Takes: true }) { Refuse(403, "That device doesn't let others download models to it."); return; }
            if (Read(HiveJson.Default.ModelInfo) is not { Name: not null, Repo: not null, File: not null } model) { Refuse(400, "This isn't a model."); return; }
            try { await (path == HivePaths.Take ? lender.TakeAsync(model) : lender.StopTakingAsync(model)); }
            catch (Exception ex) when (ex is IOException or ArgumentException) { Refuse(409, ex.Message); return; }
            log($"hive: {from} {(path == HivePaths.Take ? "has asked for" : "has stopped")} {model.Name}");
            Say("{}");
        }

        async Task MakeAsync()
        {
            if (await offer() is not { Lends: true, Makes: { } makes } || files is null || lender.Maker is not { } maker) { Refuse(403, "That device isn't creating anything for others right now."); return; }
            if (Read(HiveJson.Default.MakeWish) is not { } wish || Creation.Checked(wish.What) is not { IsBrought: false } what) { Refuse(400, "This can't be created."); return; }
            if (!what.Models().All(makes.Contains)) { Refuse(404, "That model is no longer on the other device."); return; }
            var sizes = wish.Sources ?? [];
            if (sizes.Count != what.Sources().Count || sizes.Exists(s => s is < 1 or > Creation.LargestSource)) { Refuse(400, "The source files are too large to send."); return; }
            void Write(MakeLine line)
            {
                ct.ThrowIfCancellationRequested();
                onFrame(new() { T = "event", Data = JsonSerializer.Serialize(line, HiveJson.Default.MakeLine) });
            }
            onFrame(new() { T = "start", Kind = "ndjson" });
            log($"hive: {from} has asked for a {what.Kind}");
            var (sources, coming) = (new List<IPiece>(), new List<HiveFiles.Arriving>());
            try
            {
                foreach (var size in sizes) coming.Add(files.Expect(wish.Job, coming.Count + 1, size, piece => { sources.Add(piece); return Task.CompletedTask; }));
                Write(new(Ready: true));
                foreach (var (size, one) in sizes.Zip(coming)) await one.WholeAsync(size, ct);
                if (sources.Count != sizes.Count) throw new IOException("What it is to be made from came in pieces.");
                var bytes = 0L;
                var made = await maker.MakeAsync(what with { On = null }, sources, async piece =>
                {
                    using (piece)
                    {
                        bytes += piece.Length;
                        await files.SendAsync(wish.Job, 0, piece, ct);
                    }
                }, (done, total, doing) => Write(new(done, total, doing)), ct);
                Write(new(Made: made.What with { Bytes = bytes }, Start: made.Start));
            }
            catch (Exception) when (ct.IsCancellationRequested) { return; } // nobody waits for it any more
            catch (Exception ex)
            {
                if (ex is not IOException) log($"hive: a {what.Kind} for {from} was not made: {ex}");
                onFrame(new() { T = "event", Data = JsonSerializer.Serialize(new(Error: ex.Message), HiveJson.Default.MakeLine) });
            }
            finally
            {
                foreach (var one in coming) one.Dispose();
                foreach (var one in sources) one.Dispose();
            }
            onFrame(new() { T = "end" });
        }

        void Allow()
        {
            if (Read(DeskJson.Default.ToolAnswer) is not { Id: { } id } answer || !_wishes.TryRemove(id, out var wish)) { Refuse(404, "No one is waiting for this anymore."); return; }
            wish.TrySetResult(answer.Yes);
            Say("{}");
        }

        async Task AssistAsync()
        {
            if (await offer() is not { Assistants: { } lent } now || desk is null) { Refuse(403, "That device isn't sharing its assistants right now."); return; }
            if (Read(DeskJson.Default.AssistantQuestion) is not { } question || lent.All(a => a.Id != question.Assistant)) { Refuse(404, "That assistant is no longer on the other device."); return; }
            void Write(AssistantLine line)
            {
                ct.ThrowIfCancellationRequested(); // the engine stops writing then
                onFrame(new() { T = "event", Data = JsonSerializer.Serialize(line, DeskJson.Default.AssistantLine) });
            }
            onFrame(new() { T = "start", Kind = "ndjson" });
            try { await desk.AnswerAsync(from, question, now, MayItAsync, Write, ct); }
            catch (Exception) when (ct.IsCancellationRequested) { return; } // nobody waits for more
            catch (Exception ex)
            {
                if (ex is not IOException) log($"hive: an assistant could not answer {from}: {ex}");
                onFrame(new() { T = "event", Data = JsonSerializer.Serialize(new(Error: ex.Message), DeskJson.Default.AssistantLine) });
            }
            onFrame(new() { T = "end" });

            async Task<bool> MayItAsync(ToolWish wish)
            {
                var answer = _wishes[wish.Id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
                try
                {
                    Write(new(Wish: wish));
                    return await answer.Task.WaitAsync(ct);
                }
                finally { _wishes.TryRemove(wish.Id, out _); }
            }
        }

        T? Read<T>(System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
        {
            try { return bodyJson is null ? null : JsonSerializer.Deserialize(bodyJson, type); }
            catch (JsonException) { return null; }
        }
    }

    static string? ModelOf(string? body)
    {
        if (string.IsNullOrEmpty(body)) return null;
        using var json = JsonDocument.Parse(body);
        return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String ? model.GetString() : null;
    }

    /// <summary>Says what is offered, and again whenever that changes, until the other one goes.</summary>
    async Task TellAsync(Action<AiWireFrame> onFrame, CancellationToken stop)
    {
        onFrame(new() { T = "start", Kind = "ndjson" });
        string? told = null;
        while (!stop.IsCancellationRequested)
        {
            var change = changed(); // before the look: what changes during it is seen in the next one
            var offered = await offer();
            var now = JsonSerializer.Serialize(offered, HiveJson.Default.DeviceOffer);
            if (now != told) onFrame(new() { T = "event", Data = told = now });
            try { await Task.WhenAny(change, Task.Delay(offered.Coming is { Count: > 0 } ? LookAtDownload : Look, stop)); } catch (OperationCanceledException) { }
        }
        onFrame(new() { T = "end" });
    }
}

sealed record Refusal(string Error);

[System.Text.Json.Serialization.JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[System.Text.Json.Serialization.JsonSerializable(typeof(Refusal))]
sealed partial class CounterJson : System.Text.Json.Serialization.JsonSerializerContext;
