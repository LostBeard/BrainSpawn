using System.Text.Json;
using BrainSpawn.Hive;
using BrainSpawn.TestTools;
using SpawnDev.SpawnJS.Cryptography;
using SpawnDev.Swarm.Identity;

namespace BrainSpawn.Server.Tests;

/// <summary>Several devices on this computer, each with its own data, key and engine, and real connections between them. Only the hub that introduces them is our own.</summary>
public sealed class HiveTests
{
    const string Toy = "tinystories:260k";
    static readonly string? Chip = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;
    static readonly TimeSpan Long = TimeSpan.FromSeconds(40);

    sealed class Device : IAsyncDisposable
    {
        readonly string _folder = Path.Combine(Path.GetTempPath(), "brainspawn-test-" + Guid.NewGuid().ToString("N"));
        readonly string _hub;
        public string Name { get; }
        public DataFolder Data { get; }
        public ModelsHost Models { get; private set; } = null!;
        public HiveHome Hive { get; private set; } = null!;
        public List<string> Log { get; } = [];

        public Device(string name, LocalHub hub, bool toy = false)
        {
            (Name, _hub, Data) = (name, hub.Address, new DataFolder(Path.Combine(_folder, "data")));
            Start();
            if (toy) Models.Brain.DownloadAsync(Toy).Wait();
        }

        public void Start()
        {
            void Write(string line) { lock (Log) Log.Add(line); }
            Models = new ModelsHost(Data, Write, Chip, () => []);
            Hive = HiveHost.Create(Data, Models.Brain, Write, _hub);
        }

        public async Task StopAsync()
        {
            await Hive.DisposeAsync();
            await Models.DisposeAsync();
        }

        public async Task<HiveState> UntilAsync(Func<HiveState, bool> so, string what)
        {
            using var limit = new CancellationTokenSource(Long);
            var state = Hive.State;
            while (!so(state))
            {
                if (limit.IsCancellationRequested) Assert.Fail($"{Name}: {what} did not happen. It says: {JsonSerializer.Serialize(state, HiveJson.Default.HiveState)}\n{string.Join('\n', Log)}");
                state = await Hive.AfterAsync(state.Version, TimeSpan.FromSeconds(2), limit.Token);
            }
            return state;
        }

        public HiveDevice? Sees(Device other) => Hive.State.Devices.Find(d => d.Name == other.Name);

        /// <summary>The words of the answer.</summary>
        public async Task<string> AskAsync(Device other, string model = Toy, string prompt = "Once upon a time", int words = 30, Action<string>? onLine = null)
        {
            var text = new System.Text.StringBuilder();
            await Hive.AskAsync(Sees(other)!.Id, "POST", "/api/chat", $$$"""{"model":"{{{model}}}","messages":[{"role":"user","content":"{{{prompt}}}"}],"options":{"num_predict":{{{words}}},"temperature":0}}""", line =>
            {
                onLine?.Invoke(line);
                using var json = JsonDocument.Parse(line);
                text.Append(json.RootElement.TryGetProperty("error", out var error) ? "ERROR " + error : json.RootElement.GetProperty("message").GetProperty("content").GetString());
            }, default);
            return text.ToString();
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
            await SwarmKey.DeleteAsync(new DotNetCrypto(), HiveHost.KeyFor(Data.Path));
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>The first begins a hive if it has none, and lets the second one in.</summary>
    static async Task LetInAsync(Device host, Device guest)
    {
        var beginning = host.Hive.State.In ? Task.CompletedTask : host.Hive.BeginAsync(host.Name);
        await host.UntilAsync(s => s.In, "a hive");
        await host.Hive.InviteAsync(); // as soon as the page offers it
        await beginning;
        await guest.Hive.JoinAsync(host.Hive.State.Invite!.Link, guest.Name);
        var there = await host.UntilAsync(s => s.Invite?.Code is not null, "a device that wants to join");
        var here = await guest.UntilAsync(s => s.Joining?.Code is not null, "a code to compare");
        Assert.Equal((guest.Name, here.Joining!.Code), (there.Invite!.Name, there.Invite.Code));
        Assert.Matches("^[0-9]{6}$", here.Joining.Code!);
        Assert.False(guest.Hive.State.In); // not before the user has said yes
        await host.Hive.AnswerAsync(true);
        await guest.UntilAsync(s => s is { In: true, Joining: null }, "being let in");
        await host.UntilAsync(s => s.Devices.Exists(d => d.Name == guest.Name && d.Here && d.Offer is not null), "a connection to the new device");
        await guest.UntilAsync(s => s.Devices.Exists(d => d.Name == host.Name && d.Here && d.Offer is not null), "a connection to the first device");
    }

    [Fact]
    public async Task A_device_is_invited_and_uses_the_models_of_the_other()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub, toy: true);
        await using var laptop = new Device("The laptop", hub);
        await LetInAsync(pc, laptop);
        Assert.Equal(("The laptop belongs to the hive now.", false), (pc.Hive.State.Said, pc.Hive.State.Wrong));
        Assert.Equal([("The PC", true, true), ("The laptop", false, false)], pc.Hive.State.Devices.Select(d => (d.Name, d.Me, d.Owner)));
        Assert.Equal([("The laptop", true, false), ("The PC", false, true)], laptop.Hive.State.Devices.Select(d => (d.Name, d.Me, d.Owner)));

        // The model may still be on its way to the PC. The laptop hears of it when it is there.
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer!.Models.Count > 0, "a model on the PC");
        Assert.Equal([Toy], laptop.Sees(pc)!.Offer!.Models.Select(m => m.Name));
        Assert.Empty(pc.Sees(laptop)!.Offer!.Models);
        Assert.False(laptop.Sees(pc)!.Relayed);

        var lines = new List<string>();
        var there = await laptop.AskAsync(pc, onLine: lines.Add);
        Assert.True(there.Length > 20 && !there.StartsWith("ERROR"), there);
        Assert.True(lines.Count > 5, "It came in one piece, not as it was written.");
        Assert.Contains("\"done\":true", lines[^1]);
        Assert.Equal([("The laptop", "/api/chat", Toy)], (await pc.Models.Brain.ActivityAsync()).Requests.Select(r => (r.From, r.Route, r.Model)));
        Assert.Empty((await laptop.Models.Brain.ActivityAsync()).Requests);
    }

    /// <summary>The codes are different when somebody is in between.</summary>
    [Fact]
    public async Task A_device_that_is_refused_stays_outside_and_the_invitation_is_used_up()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub);
        await using var stranger = new Device("A stranger", hub);
        await pc.Hive.BeginAsync(pc.Name);
        await pc.Hive.InviteAsync();
        var link = pc.Hive.State.Invite!.Link;
        await stranger.Hive.JoinAsync(link, stranger.Name);
        await pc.UntilAsync(s => s.Invite?.Code is not null, "a device that wants to join");
        await pc.Hive.AnswerAsync(false);
        await pc.UntilAsync(s => s is { Invite: null, Said: "A stranger was not let in." }, "the end of the invitation");
        var outside = await stranger.UntilAsync(s => s is { Joining: null, Wrong: true }, "the refusal");
        Assert.False(outside.In);
        Assert.Equal("The other device has refused. Nothing has changed.", outside.Said);
        Assert.Single(pc.Hive.State.Devices);

        await Assert.ThrowsAsync<IOException>(() => stranger.Hive.JoinAsync("https://brain.spawndev.com/#/join/nonsense", stranger.Name));
        await Assert.ThrowsAsync<IOException>(() => stranger.Hive.JoinAsync("", stranger.Name));
    }

    /// <summary>Another device gets answers of models that were offered, and nothing else.</summary>
    [Fact]
    public async Task Nothing_else_is_open_to_the_other_devices()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub, toy: true);
        await using var laptop = new Device("The laptop", hub);
        await LetInAsync(pc, laptop);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer!.Models.Count > 0, "a model on the PC");
        var id = laptop.Sees(pc)!.Id;
        async Task<string> TryAsync(string method, string path, string? body = null)
        {
            var lines = new List<string>();
            await laptop.Hive.AskAsync(id, method, path, body, lines.Add, default);
            return Assert.Single(lines);
        }
        foreach (var (method, path) in new[] { ("GET", "/api/tags"), ("POST", "/api/pull"), ("DELETE", "/api/delete"), ("GET", "/hive/other"), ("POST", "/v1/chat/completions"), ("GET", "/ai/progress?x=1"), ("POST", "/ai/hive/load") })
            Assert.Equal("{\"error\":\"This is not for other devices.\"}", await TryAsync(method, path, method == "GET" ? null : $$"""{"model":"{{Toy}}"}"""));
        Assert.StartsWith("ERROR That model is no longer on the other device", await laptop.AskAsync(pc, model: "qwen3:0.6b-q8_0")); // and it is not fetched
        Assert.Single((await pc.Models.Brain.StateAsync()).Models, m => m.Bytes > 0 || m.Download is not null);

        await pc.Hive.LendAsync(false);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer is { Lends: false, Models.Count: 0 }, "the end of the lending");
        Assert.StartsWith("ERROR That device does not lend its models", await laptop.AskAsync(pc));
        await pc.Hive.LendAsync(true);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer is { Lends: true, Models.Count: 1 }, "the lending");
        Assert.True(await pc.Models.Brain.DeleteAsync(Toy));
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer is { Lends: true, Models.Count: 0 }, "the end of the model");
    }

    [Fact]
    public async Task After_a_restart_they_find_each_other_again()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub, toy: true);
        await using var laptop = new Device("The laptop", hub);
        await LetInAsync(pc, laptop);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer!.Models.Count > 0, "a model on the PC");

        await pc.StopAsync();
        await laptop.UntilAsync(_ => laptop.Sees(pc) is { Here: false }, "the PC's goodbye");
        Assert.Equal([Toy], laptop.Sees(pc)!.Offer!.Models.Select(m => m.Name)); // what it had is still known
        await laptop.StopAsync();
        laptop.Start();
        await laptop.Hive.Known;
        Assert.Equal((true, false, 1), (laptop.Hive.State.In, laptop.Sees(pc)!.Here, laptop.Sees(pc)!.Offer!.Models.Count)); // after a restart too
        pc.Start();
        await laptop.UntilAsync(_ => laptop.Sees(pc) is { Here: true }, "the PC again");
        Assert.NotEmpty(await laptop.AskAsync(pc, words: 5));
    }

    [Fact]
    public async Task A_device_is_removed_and_another_leaves()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub);
        await using var laptop = new Device("The laptop", hub);
        await using var tablet = new Device("The tablet", hub);
        await LetInAsync(pc, laptop);
        await LetInAsync(pc, tablet);
        await pc.UntilAsync(s => s.Devices.Count == 3 && s.Devices.TrueForAll(d => d.Here), "all three");
        await tablet.UntilAsync(s => s.Devices.Count == 3 && s.Devices.TrueForAll(d => d.Here), "all three");
        Assert.Equal(["The PC"], tablet.Hive.State.Devices.Where(d => d.Owner).Select(d => d.Name));
        await Assert.ThrowsAsync<IOException>(() => tablet.Hive.RemoveAsync(tablet.Sees(pc)!.Id)); // it is no owner
        await Assert.ThrowsAsync<IOException>(() => tablet.Hive.InviteAsync());

        await pc.Hive.RemoveAsync(pc.Sees(tablet)!.Id);
        var gone = await tablet.UntilAsync(s => !s.In, "its removal");
        Assert.Equal(("This device was removed from the hive.", true), (gone.Said, gone.Wrong));
        await laptop.UntilAsync(s => s.Devices.Count == 2, "the shorter list");
        await tablet.StopAsync();
        tablet.Start(); // it does not come back by itself
        await tablet.Hive.Known;
        Assert.False(tablet.Hive.State.In);
        await LetInAsync(pc, tablet); // but with an invitation

        await laptop.Hive.LeaveAsync();
        Assert.Equal((false, 0), (laptop.Hive.State.In, laptop.Hive.State.Devices.Count));
        await pc.UntilAsync(_ => pc.Sees(laptop) is { Here: false }, "the laptop's goodbye");
        await laptop.Hive.BeginAsync(laptop.Name); // free for another one
        Assert.True(laptop.Hive.State.Owner);
    }

    [Fact]
    public async Task Who_goes_in_the_middle_of_an_answer_is_missed_in_words()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub, toy: true);
        await using var laptop = new Device("The laptop", hub);
        await LetInAsync(pc, laptop);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer!.Models.Count > 0, "a model on the PC");
        var begun = new TaskCompletionSource();
        var asking = laptop.AskAsync(pc, words: 2000, onLine: _ => begun.TrySetResult());
        await begun.Task.WaitAsync(Long);
        await pc.Hive.StopAsync();
        var broken = await Assert.ThrowsAsync<IOException>(() => asking.WaitAsync(Long));
        Assert.Equal("The PC has gone, so the answer broke off.", broken.Message);
        await Task.Delay(TimeSpan.FromSeconds(15)); // now it is not just being looked for
        var missing = await Assert.ThrowsAsync<IOException>(() => laptop.AskAsync(pc));
        Assert.Equal("The PC is not connected. Open BrainSpawn there, or choose another model.", missing.Message);
    }

    /// <summary>Stop reaches the other device: it does not write on for nobody.</summary>
    [Fact]
    public async Task Stop_ends_the_answer_there()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub, toy: true);
        await using var laptop = new Device("The laptop", hub);
        await LetInAsync(pc, laptop);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer!.Models.Count > 0, "a model on the PC");
        using var stop = new CancellationTokenSource();
        var lines = 0;
        await laptop.Hive.AskAsync(laptop.Sees(pc)!.Id, "POST", "/api/chat", $$$"""{"model":"{{{Toy}}}","messages":[{"role":"user","content":"Once"}],"options":{"num_predict":2000}}""", _ => { if (++lines == 5) stop.Cancel(); }, stop.Token).WaitAsync(Long);
        Assert.InRange(lines, 5, 400);
        using var limit = new CancellationTokenSource(Long);
        while ((await pc.Models.Brain.ActivityAsync()).Requests is not [{ State: "stopped" }]) await Task.Delay(100, limit.Token);
    }
}
