using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using BrainSpawn.TestTools;
using Microsoft.Playwright;
using SpawnDev.AI;
using SpawnDev.AI.Server;
using SpawnDev.SpawnJS.Cryptography;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Things that one device of the hive makes for another one.</summary>
public sealed partial class HiveTests(ITestOutputHelper output)
{
    /// <summary>A device whose models make what a test wants. Everything between the two devices is real.</summary>
    sealed class TestLender(Func<Creation, IReadOnlyList<IPiece>, Func<IPiece, Task>, JobReport, CancellationToken, Task<Made>> make) : ILender, IMaker
    {
        public List<string>? Makes = ["flux2-klein", "ltx-video", "trellis2", "kokoro-82m", "zipvoice-distill"];
        /// <summary>Why it cannot say what it offers.</summary>
        public string? Broken;
        /// <summary>A model for chats, and what it says when it is asked something: a line in Ollama's words.</summary>
        public (ModelInfo Model, Func<string, string> Says)? Chats;
        /// <summary>An answer breaks off after its first words.</summary>
        public volatile bool BreaksOff;
        public Task<DeviceOffer> OfferAsync() => Broken is { } why ? throw new IOException(why) : Task.FromResult(new DeviceOffer("A test", true, Chats is { } chats ? [chats.Model] : [], Makes: Makes, Doubtful: Doubtful));
        public Task ServeAsync(string from, string method, string path, string? body, Action<AiWireFrame> onFrame, CancellationToken stop)
        {
            if (body is null) { onFrame(new() { T = "json", Status = 200, Data = """{"models":[]}""" }); return Task.CompletedTask; } // what is loaded
            onFrame(new() { T = "event", Data = Chats!.Value.Says(body) });
            if (BreaksOff) throw new IOException("The chip is gone.");
            onFrame(new() { T = "event", Data = """{"message":{"role":"assistant","content":""},"done":true,"done_reason":"stop"}""" });
            return Task.CompletedTask;
        }
        public List<string>? Doubtful;
        public DeviceWork? Work;
        public Task<DeviceWork> WorkAsync() => Work is { } work ? Task.FromResult(work) : throw new NotSupportedException();
        public Task TakeAsync(ModelInfo model) => throw new NotSupportedException();
        public Task StopTakingAsync(ModelInfo model) => throw new NotSupportedException();
        public IMaker? Maker => this;
        public Task<Made> MakeAsync(Creation wish, IReadOnlyList<IPiece> sources, Func<IPiece, Task> write, JobReport report, CancellationToken stop) => make(wish, sources, write, report, stop);
    }

    sealed class Records : IHiveRecords
    {
        HiveRecord? _record;
        int _written;
        /// <summary>How long it takes to save something.</summary>
        public TimeSpan Takes { get; set; }
        /// <summary>One is being saved just now.</summary>
        public bool Busy { get; private set; }
        public int Written => Volatile.Read(ref _written);
        public int Read { get; private set; }
        public Task<HiveRecord?> ReadAsync() { Read++; return Task.FromResult(_record); }

        public async Task WriteAsync(HiveRecord? record)
        {
            Busy = true;
            if (Takes > TimeSpan.Zero) await Task.Delay(Takes);
            _record = record;
            Interlocked.Increment(ref _written);
            Busy = false;
        }
    }

    /// <summary>Lets something else happen between the moment in which a device begins to sign and its signature.</summary>
    sealed class LateCrypto : DotNetCrypto, IPortableCrypto
    {
        sealed class Once { public Func<Task>? First; }
        readonly AsyncLocal<Once?> _once = new(); // a device signs other things as well, all the time

        /// <summary>Before the next signature of what the caller does from now on.</summary>
        public void BeforeNext(Func<Task> first) => _once.Value = new() { First = first };

        Task FirstAsync() => _once.Value is { } once && Interlocked.Exchange(ref once.First, null) is { } first ? first() : Task.CompletedTask;

        async Task<byte[]> IPortableCrypto.Sign(PortableEd25519Key key, byte[] data) { await FirstAsync(); return await Sign(key, data); }
        async Task<byte[]> IPortableCrypto.Sign(PortableECDSAKey key, byte[] data, string hashName) { await FirstAsync(); return await Sign(key, data, hashName); }
    }

    static TestLender Nothing => new((_, _, _, _, _) => throw new NotSupportedException());

    /// <summary>The other owner is quicker, and its list comes while this device signs its own. Both changes count, and the user is not told that something went wrong.</summary>
    /// <param name="first">It is the device that began the hive. Of two lists with the same number its own counts, so the other owner's change would be gone. Any other device's own does not.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_change_is_made_on_top_of_a_list_that_comes_while_it_is_signed(bool first, bool owner)
    {
        await using var hub = await LocalHub.StartAsync();
        var late = new LateCrypto();
        await using var pc = new Device("The PC", hub, lender: Nothing, crypto: first ? late : null);
        await using var laptop = new Device("The laptop", hub, lender: Nothing, crypto: first ? null : late);
        await using var tablet = new Device("The tablet", hub);
        await using var phone = new Device("The phone", hub);
        foreach (var device in new[] { laptop, tablet, phone }) await LetInAsync(pc, device);
        await pc.Hive.MakeOwnerAsync(pc.Sees(laptop)!.Id);
        await laptop.UntilAsync(s => s.Owner && s.Devices.Count == 4, "being an owner of four");

        var (here, other, came) = (first ? pc : laptop, first ? laptop : pc, false);
        late.BeforeNext(async () =>
        {
            await other.Hive.MakeOwnerAsync(other.Sees(tablet)!.Id);
            await here.UntilAsync(_ => here.Sees(tablet)!.Owner, "the other owner's list");
            came = true;
        });
        var id = here.Sees(phone)!.Id;
        await (owner ? here.Hive.MakeOwnerAsync(id) : here.Hive.RemoveAsync(id));
        Assert.True(came);
        Assert.Equal(owner ? "The phone can now add and remove devices too." : "The phone is no longer in the hive.", here.Hive.State.Said);
        foreach (var device in new[] { pc, laptop, tablet })
            await device.UntilAsync(_ => device.Sees(tablet) is { Owner: true } && (owner ? device.Sees(phone) is { Owner: true } : device.Sees(phone) is null), "both changes");
    }

    /// <summary>An invitation is open for minutes. The device that another owner has removed in that time stays removed, and the new one is let in all the same.</summary>
    /// <param name="first">The device that began the hive invites.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_another_owner_changes_while_an_invitation_is_open_counts(bool first)
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub);
        await using var laptop = new Device("The laptop", hub);
        await using var tablet = new Device("The tablet", hub);
        await using var phone = new Device("The phone", hub);
        foreach (var device in new[] { laptop, tablet }) await LetInAsync(pc, device);
        await pc.Hive.MakeOwnerAsync(pc.Sees(laptop)!.Id);
        await laptop.UntilAsync(s => s.Owner && s.Devices.Count == 3, "being an owner of three");

        var (here, other) = first ? (pc, laptop) : (laptop, pc);
        await here.Hive.InviteAsync();
        await phone.Hive.JoinAsync(here.Hive.State.Invite!.Link, phone.Name);
        await here.UntilAsync(s => s.Invite?.Code is not null, "a device that wants to join");
        await other.Hive.RemoveAsync(other.Sees(tablet)!.Id);
        await here.UntilAsync(_ => here.Sees(tablet) is null, "the other owner's list");
        await here.Hive.AnswerAsync(true);
        try
        {
            foreach (var device in new[] { pc, laptop, phone })
                await device.UntilAsync(s => s.In && s.Devices.Select(d => d.Name).Order(StringComparer.Ordinal).SequenceEqual(["The PC", "The laptop", "The phone"]) && s.Devices.TrueForAll(d => d.Here), "both changes");
        }
        catch (Exception ex) { throw new InvalidOperationException($"{ex.Message}\n{Logs(pc, laptop, phone)}", ex); }
        await tablet.UntilRemovedAsync();
    }

    /// <summary>In a browser another tab takes over then. If the first one still saved something, the list of devices would be the older one again.</summary>
    [Fact]
    public async Task Nothing_is_saved_any_more_once_a_device_has_stopped()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub);
        await using var phone = new Device("The phone", hub, lender: new TestLender((_, _, _, _, _) => throw new NotSupportedException()));
        await LetInAsync(pc, phone);
        phone.Kept.Takes = TimeSpan.FromMilliseconds(400);
        await pc.Hive.LendAsync(!pc.Hive.State.Lends); // what the PC offers is saved on the phone, which nobody waits for
        for (var until = Pulse.Ran + (long)Long.TotalMilliseconds; !phone.Kept.Busy; await Task.Delay(10)) Assert.True(Pulse.Ran < until, "Nothing was saved.\n" + Logs(phone));
        await phone.Hive.StopAsync();
        var (busy, written) = (phone.Kept.Busy, phone.Kept.Written);
        await Task.Delay(1000);
        Assert.Equal((false, written), (busy, phone.Kept.Written));

        phone.Kept.Takes = TimeSpan.Zero;
        await phone.Hive.StartAsync(); // in again, it saves as before
        await pc.Hive.LendAsync(!pc.Hive.State.Lends);
        for (var until = Pulse.Ran + (long)Long.TotalMilliseconds; phone.Kept.Written == written; await Task.Delay(10)) Assert.True(Pulse.Ran < until, "Nothing was saved after the start.\n" + Logs(phone));
    }

    /// <summary>It is started beside everything else, and the app may be closed again before that has its turn. It would stay in the hive then, with nobody left to stop it.</summary>
    [Fact]
    public async Task A_device_that_was_closed_does_not_go_in_any_more()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub);
        await using var phone = new Device("The phone", hub, lender: new TestLender((_, _, _, _, _) => throw new NotSupportedException()));
        await LetInAsync(pc, phone);
        var read = phone.Kept.Read;
        await phone.Hive.DisposeAsync();
        await phone.Hive.StartAsync();
        Assert.Equal(read, phone.Kept.Read);
        lock (phone.Log) Assert.Single(phone.Log, l => l.Contains("hive: in, "));
    }

    static Workshop WorkshopOf(Device device) => new(device.Models.Brain, Path.Combine(device.Data.Path, "library"), line => { lock (device.Log) device.Log.Add(line); }) { Elsewhere = device.Hive.MakerOn };

    /// <summary>Starts it, and waits until it is made or has failed. Gives what was said meanwhile.</summary>
    static async Task<(Creation? Made, string? Error, List<string> Said)> HaveMadeAsync(Workshop workshop, Creation wish)
    {
        var said = new List<string>();
        workshop.Start(wish);
        using var limit = new CancellationTokenSource(Long);
        while (true)
        {
            limit.Token.ThrowIfCancellationRequested();
            var state = await workshop.LookAsync();
            if (state.Made.Find(c => c.Id == wish.Id) is { } made) return (made, null, said);
            var now = state.Making.Find(m => m.What.Id == wish.Id)!.State;
            if (now.Doing is { } doing && said.LastOrDefault() != doing) said.Add(doing);
            if (now.Error is { } why)
            {
                await workshop.StopAsync(wish.Id);
                return (null, why, said);
            }
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Files_go_to_the_device_that_makes_something_and_come_back()
    {
        // It gives back what it got, in small pieces, after a beginning that is only known at the end.
        Creation? asked = null;
        Func<Task<string?>> shown = () => Task.FromResult<string?>(null); // what the laptop says about it now
        var lender = new TestLender(async (wish, sources, write, report, stop) =>
        {
            asked = wish;
            report(1, 5, "Looking at your picture");
            await Task.Delay(300, stop); // so that there is a time to be measured
            await write(new Bytes(new byte[8]));
            foreach (Bytes source in sources) foreach (var piece in source.Data.Chunk(100_000)) await write(new Bytes(piece));
            report(4, 5, "Finishing");
            // It goes on when the other side shows that. After a fixed time a busy computer may not have looked yet.
            for (var tries = 0; await shown() != "Finishing"; tries++)
            {
                if (tries == 500) throw new IOException("How far it is was not told to the other device.");
                await Task.Delay(20, stop);
            }
            return new(wish with { Seed = 42 }, "BEGINNER"u8.ToArray());
        });
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub, lender: lender);
        await using var laptop = new Device("The laptop", hub);
        await LetInAsync(pc, laptop);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer!.Makes is not null, "what the PC makes");
        Assert.Equal(["flux2-klein", "ltx-video", "trellis2", "kokoro-82m", "zipvoice-distill"], laptop.Sees(pc)!.Offer!.Makes!);
        Assert.Empty(pc.Sees(laptop)!.Offer!.Makes!); // no model is on it

        await using var workshop = WorkshopOf(laptop);
        shown = async () => (await workshop.LookAsync()).Making.FirstOrDefault()?.State.Doing;
        var pixels = new byte[4 * 400 * 300];
        new Random(7).NextBytes(pixels); // so it cannot be packed: about half a megabyte
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        byte[][] files = [PngEncoder.EncodeRgba(pixels, 400, 300), PngEncoder.EncodeRgba(pixels.AsSpan(0, 4 * 400 * 200).ToArray(), 400, 200)];
        var first = await workshop.KeepAsync(files[0], "one.png");
        var second = await workshop.KeepAsync(files[1], "two.png");
        var wish = Creation.Draw("Both of them", "flux2-klein", 512, 512) with { From = $"{first.Id} {second.Id}", On = laptop.Sees(pc)!.Id };
        for (var round = 0; round < 3; round++) // one after the other on the same connection
        {
            wish = wish with { Id = Guid.NewGuid().ToString("N") };
            var (made, error, _) = await HaveMadeAsync(workshop, wish);
            Assert.Null(error);
            byte[] all = [.. "BEGINNER"u8, .. files[0], .. files[1]];
            Assert.Equal((all.Length, 42, wish.On), (made!.Bytes, made.Seed, made.On));
            Assert.InRange(made.Took, 0.2, 60);
            Assert.Equal(SHA256.HashData(all), SHA256.HashData(await File.ReadAllBytesAsync((await workshop.FileOfAsync(made.Id))!.Value.Path)));
            Assert.Equal((wish.Id, wish.Prompt, null), (asked!.Id, asked.Prompt, asked.On));
        }
        Assert.Contains(pc.Log, line => line.EndsWith(" hive: The laptop has asked for a picture", StringComparison.Ordinal));
    }

    /// <summary>The recording goes there with the words that are said in it, and only for this one piece of work.</summary>
    [Fact]
    public async Task Another_device_speaks_with_the_voice_of_a_person()
    {
        (Creation Wish, float[] Sound)? got = null;
        var old = false;
        var lender = new TestLender(async (wish, sources, write, _, _) =>
        {
            got = (wish, sources.Count == 0 ? [] : Wave.Read(((Bytes)sources.Single()).Data).Sound);
            var sound = Wave.Short(new float[NaturalVoice.Rate]);
            await write(new Bytes(Wave.Header(0)));
            await write(new Bytes(sound));
            return new((old ? wish with { Cast = null } : wish) with { Seconds = 1 }, Wave.Header(sound.Length));
        });
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub, lender: lender);
        await using var laptop = new Device("The laptop", hub);
        await LetInAsync(pc, laptop);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer!.Makes is not null, "what the PC makes");
        await using var workshop = WorkshopOf(laptop);
        var recording = await OwnVoiceTests.PutAsync(workshop.Folder, "Anna");
        var wish = Creation.SayAs("Good evening.", recording) with { On = laptop.Sees(pc)!.Id };
        var (made, error, _) = await HaveMadeAsync(workshop, wish);
        Assert.Null(error);
        Assert.Equal(("Anna", recording.Id, 1.0, wish.On), (made!.Voice, made.From, made.Seconds, made.On));
        Assert.Equal((RecordedVoice.ToRead, "Good evening."), (got!.Value.Wish.Words, got.Value.Wish.Prompt));
        Assert.Equal(Wave.Read(await File.ReadAllBytesAsync((await workshop.FileOfAsync(recording.Id))!.Value.Path)).Sound, got.Value.Sound);

        // A conversation keeps its voices on the way. A device that gives it back without them does not know them, and has said all of it with one.
        Role[] cast = [new("Ann", "kokoro:af_bella"), new("Ben", "kokoro:am_michael")];
        var talk = Creation.Say("Ann: Hello.\nBen: Hi.", NaturalVoice.Default, cast) with { On = wish.On };
        Assert.Equal(cast, (await HaveMadeAsync(workshop, talk)).Made!.Cast);
        Assert.Equal(cast, got.Value.Wish.Cast);
        old = true;
        Assert.Contains("older version", (await HaveMadeAsync(workshop, talk with { Id = Guid.NewGuid().ToString("N") })).Error);
        old = false;

        // A picture has no voice, whatever the wish says.
        var picture = await workshop.KeepAsync(PngEncoder.EncodeRgba(new byte[4 * 16 * 16], 16, 16), "a.png");
        Assert.Equal("The recording of this voice is no longer in the library.", (await HaveMadeAsync(workshop, wish with { Id = Guid.NewGuid().ToString("N"), From = picture.Id })).Error);
    }

    [Fact]
    public async Task What_goes_wrong_while_another_device_makes_something_is_said()
    {
        const string Greedy = "greedy", Sorry = "sorry", Broken = "broken", Endless = "endless", Short = "short";
        var (begun, stopped) = (new SemaphoreSlim(0), new SemaphoreSlim(0));
        var lender = new TestLender(async (wish, _, write, report, stop) =>
        {
            switch (wish.Prompt)
            {
                case Greedy: while (true) await write(new Bytes(new byte[1 << 20]));
                case Sorry: throw new IOException("There is no paper left.");
                case Broken: throw new InvalidOperationException("The pen is broken.");
                case Endless:
                    begun.Release();
                    try { while (true) { await write(new Bytes(new byte[10])); await Task.Delay(20, stop); } }
                    finally { stopped.Release(); }
                default: await write(new Bytes([1, 2, 3])); return new(wish);
            }
        });
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub, lender: lender);
        await using var laptop = new Device("The laptop", hub);
        await LetInAsync(pc, laptop);
        var there = laptop.Sees(pc)!.Id;
        await using var workshop = WorkshopOf(laptop);
        Creation Wish(string words) => Creation.Draw(words, "flux2-klein", 512, 512) with { On = there };
        async Task<string?> WhyAsync(Creation wish) { var (_, error, said) = await HaveMadeAsync(workshop, wish); output.WriteLine($"{wish.Prompt}: {error} ({string.Join(", ", said)})"); return error; }

        Assert.Equal("The other device sent more data than expected.", await WhyAsync(Wish(Greedy)));
        Assert.Equal("There is no paper left.", await WhyAsync(Wish(Sorry)));
        Assert.Equal("The pen is broken.", await WhyAsync(Wish(Broken)));
        Assert.Equal("That model is no longer on the other device.", await WhyAsync(Creation.Draw("A fox", "sd-turbo", 512, 512) with { On = there }));
        Assert.Null(await WhyAsync(Wish(Short))); // the connection has survived all that

        // The user stops it: then nobody there goes on, and the next one is not disturbed by what was still on its way.
        var endless = Wish(Endless);
        workshop.Start(endless);
        Assert.True(await begun.WaitAsync(Long));
        await workshop.StopAsync(endless.Id);
        Assert.True(await stopped.WaitAsync(Long));
        Assert.Null(await WhyAsync(Wish(Short)));

        await pc.Hive.LendAsync(false);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer is { Lends: false, Makes: null }, "the PC's no");
        Assert.Equal("That device isn't creating anything for others right now.", await WhyAsync(Wish(Short)));
        await pc.Hive.LendAsync(true);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer is { Makes: not null }, "the PC's yes");

        endless = Wish(Endless);
        workshop.Start(endless);
        Assert.True(await begun.WaitAsync(Long));
        await pc.Hive.StopAsync();
        Assert.True(await stopped.WaitAsync(Long));
        string? why = null;
        for (var i = 0; i < 400 && why is null; i++, await Task.Delay(100)) why = (await workshop.LookAsync()).Making.Find(m => m.What.Id == endless.Id)!.State.Error;
        Assert.Equal("The PC disconnected, so it wasn't finished.", why);
        Assert.Equal(2, (await workshop.LookAsync()).Made.Count); // the short ones
        Assert.Equal(2, Directory.GetFiles(workshop.Folder).Length); // and no half of another one
    }

    /// <summary>The disk with the models may be away for a while.</summary>
    [Fact]
    public async Task A_device_that_cannot_look_offers_nothing_until_it_can()
    {
        var lender = new TestLender((_, _, _, _, _) => throw new NotSupportedException());
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub, lender: lender);
        await using var laptop = new Device("The laptop", hub, lender: new TestLender((_, _, _, _, _) => throw new NotSupportedException()));
        await LetInAsync(pc, laptop);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer is { Lends: true, Makes: not null }, "what the PC offers");
        lender.Broken = "The disk is away.";
        pc.Hive.OfferChanged();
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer is { Lends: false, Models: [] }, "an offer of nothing");
        pc.Hive.OfferChanged(); // the same again is not worth a second line
        lender.Broken = null;
        pc.Hive.OfferChanged();
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer is { Lends: true, Makes: not null }, "the offer from before");
        lock (pc.Log) Assert.Single(pc.Log, line => line.EndsWith(" hive: this device cannot say what it offers: The disk is away.", StringComparison.Ordinal));
    }

    /// <summary>The page in the app's window, in a hive with a device that draws and speaks. This one has no model for either.</summary>
    [WindowFact]
    public async Task The_window_offers_what_another_device_can_make()
    {
        var go = new SemaphoreSlim(0);
        var film = (await VideoTests.Crossing.Value).File; // on a processor it takes longer than the page is waited for
        var lender = new TestLender(async (wish, sources, write, report, stop) =>
        {
            report(2, 5, wish.Kind == Creation.Picture ? "Drawing, step 3 of 4" : null);
            await go.WaitAsync(stop);
            if (wish.Kind == Creation.Video)
            {
                Assert.Equal([0x89, 0x50, 0x4E, 0x47], ((Bytes)Assert.Single(sources)).Data[..4]); // it begins with the picture
                await write(new Bytes(film));
                return new(wish with { Seed = 99 });
            }
            if (wish.Kind == Creation.Object)
            {
                Assert.Equal([0x89, 0x50, 0x4E, 0x47], ((Bytes)Assert.Single(sources)).Data[..4]);
                await write(new Bytes(Globe.File()));
                return new(wish with { Seed = 5 });
            }
            if (wish.Kind == Creation.Picture)
            {
                var pixels = new byte[4 * wish.Width * wish.Height];
                for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)(i / 4 % wish.Width / 4), (byte)(90 + i / 4 / wish.Width / 8), 180, 255);
                await write(new Bytes(PngEncoder.EncodeRgba(pixels, wish.Width, wish.Height)));
                return new(wish with { Seed = wish.Seed ?? 1234 });
            }
            var sound = Wave.Short([.. Enumerable.Range(0, 2 * NaturalVoice.Rate).Select(i => 0.2f * MathF.Sin(i * 0.05f))]);
            await write(new Bytes(Wave.Header(0)));
            await write(new Bytes(sound));
            return new(wish with { Seconds = 2 }, Wave.Header(sound.Length));
        });
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub, lender: lender);
        await using var laptop = new Device("The laptop", hub);
        await LetInAsync(pc, laptop);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer!.Makes is not null, "what the PC makes");
        await using var workshop = WorkshopOf(laptop);
        await using var server = await AppServer.StartAsync(WindowFactAttribute.Web, laptop.Data, new ServerRig.Desktop(), brain: laptop.Models.Brain, hive: laptop.Hive, assistants: laptop.People, workshop: workshop);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
        var context = await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } });
        var page = await context.NewPageAsync();
        var said = new List<string>();
        page.Console += (_, m) => { lock (said) said.Add($"{m.Type}: {m.Text}"); };
        page.PageError += (_, e) => { lock (said) said.Add("error: " + e); };
        await page.GotoAsync(server.WindowAddress);
        await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
        await page.EvaluateAsync("location.hash = '#/create'");
        ILocatorAssertions Expect(string what) => Assertions.Expect(page.Locator(what));
        var slow = 20_000f;
        try
        {
            await Expect("#create-painter").ToHaveCountAsync(1, new() { Timeout = slow });
            Assert.Equal(["FLUX.2 klein on The PC"], await page.Locator("#create-painter option").AllInnerTextsAsync());
            await Expect("#create-where").ToHaveTextAsync("Created on The PC. The picture is saved on this device.");
            await Expect("#create-needs").ToHaveCountAsync(0); // nothing has to be downloaded for it
            await page.Locator("#create-words").FillAsync("A quiet sea in the evening");
            await page.Locator("#create-start").ClickAsync();
            await Expect("#making").ToContainTextAsync("Drawing, step 3 of 4, on The PC", new() { Timeout = slow });
            await ShotAsync("create-elsewhere-window");
            go.Release();
            await Expect(".made[data-kind=picture] .note").ToHaveTextAsync(new Regex("^FLUX.2 klein, 512 x 512, seed 1234, made by The PC, "), new() { Timeout = slow });
            await Expect(".made[data-kind=picture] img").ToHaveJSPropertyAsync("naturalWidth", 512, new() { Timeout = slow });
            await page.Locator(".made[data-kind=picture] [aria-label='Reuse the description']").ClickAsync();
            Assert.Equal("flux2-klein@" + laptop.Sees(pc)!.Id[..8], await page.Locator("#create-painter").InputValueAsync());

            await page.EvaluateAsync("location.hash = '#/library'");
            await page.Locator(".made[data-kind=picture] [aria-label='Make a video starting with this picture']").ClickAsync();
            await Expect("#create-from .source").ToHaveCountAsync(1);
            await Expect("#create-size").ToHaveValueAsync("576x576"); // as square as the picture
            await Expect("#create-where").ToHaveTextAsync("Created on The PC. The video is saved on this device.");
            await page.Locator("#create-size").SelectOptionAsync("704x480");
            await page.Locator("#create-seconds").SelectOptionAsync("1");
            await page.Locator("#create-words").FillAsync("The sea gets rough");
            await page.RouteAsync("**/brain/made", async route => { await Task.Delay(1000); await route.ContinueAsync(); }); // it is done when the page looks for the first time
            await ShotAsync("create-video-elsewhere-window");
            await page.Locator("#create-start").ClickAsync();
            go.Release();
            await Expect(".made[data-kind=video] .note").ToHaveTextAsync(new Regex("^LTX-Video, 704 x 480, 1 s, seed 99, made by The PC, "), new() { Timeout = slow });
            await Expect("#create-from .source").ToHaveCountAsync(0);
            await page.UnrouteAsync("**/brain/made");
            await page.WaitForFunctionAsync("document.querySelector('.made[data-kind=video] video').readyState > 0");
            await page.Locator(".made[data-kind=video] video").EvaluateAsync("v => { v.muted = true; v.loop = false; return v.play(); }");
            await Expect(".made[data-kind=video] video").ToHaveJSPropertyAsync("ended", true, new() { Timeout = slow });
            Assert.Equal(0.375, await page.Locator(".made[data-kind=video] video").EvaluateAsync<double>("v => v.duration"), 0.01);
            await page.EvaluateAsync("location.hash = '#/library'");
            await Expect("#library .made[data-kind=video] video").ToHaveJSPropertyAsync("videoWidth", 256);
            await ShotAsync("library-video-window");
            await page.EvaluateAsync("location.hash = '#/create'");
            await page.Locator(".made[data-kind=video] [aria-label='Reuse the description']").ClickAsync();
            await Expect("#create-words").ToHaveValueAsync("The sea gets rough");
            await page.WaitForFunctionAsync("(form => form.top >= 0 && form.top < innerHeight / 2)(document.querySelector('#create-form').getBoundingClientRect())"); // and the form is in sight
            Assert.Equal(("704x480", "1"), (await page.Locator("#create-size").InputValueAsync(), await page.Locator("#create-seconds").InputValueAsync()));
            await Expect("#create-from .source").ToHaveCountAsync(1);

            await page.EvaluateAsync("location.hash = '#/library'");
            await page.Locator(".made[data-kind=picture] [aria-label='Turn it into a 3D object']").ClickAsync();
            await Expect("#create-where").ToHaveTextAsync("Created on The PC. The object is saved on this device.");
            await Expect("#create-from .source").ToHaveCountAsync(1); // one of the two that were chosen
            await page.Locator("#create-start").ClickAsync();
            go.Release();
            await Expect(".made[data-kind=object] .note").ToHaveTextAsync(new Regex("^TRELLIS.2, seed 5, made by The PC, "), new() { Timeout = slow });
            await page.Locator(".made[data-kind=object] [aria-label='View from all sides']").ClickAsync();
            await Expect(".turning").ToHaveAttributeAsync("data-state", "shown", new() { Timeout = slow });
            await Expect(".turning").ToHaveAttributeAsync("data-triangles", $"{Globe.Triangles}");
            await ShotAsync("create-object-elsewhere-window");
            await page.Locator("[aria-label='Close the 3D object']").ClickAsync();

            await page.Locator("#make-speech").ClickAsync();
            await Expect("#create-where").ToHaveTextAsync("Created on The PC. The audio is saved on this device.");
            await Expect("#create-speaker").ToHaveCountAsync(0); // there is nothing to choose
            await Expect("#create-listen").ToHaveCountAsync(0); // the voice is not here
            await page.Locator("#create-text").FillAsync("Good evening.");
            await page.Locator("#create-start").ClickAsync();
            go.Release();
            await Expect(".made[data-kind=speech] .note").ToContainTextAsync("0:02, made by The PC", new() { Timeout = slow });
            Assert.Equal(2.0, await page.EvaluateAsync<double>("new Promise(done => { const a = document.querySelector('.made[data-kind=speech] audio'); if (a.duration) done(a.duration); a.onloadedmetadata = () => done(a.duration); })"), 0.01);
            await ShotAsync("create-elsewhere-done-window");

            var recording = await OwnVoiceTests.PutAsync(workshop.Folder, "Anna");
            await page.EvaluateAsync("location.hash = '#/library'");
            await Expect(".made[data-kind=recording] .note").ToHaveTextAsync(new Regex("^The voice of Anna, 0:08, "), new() { Timeout = slow });
            await page.Locator(".made[data-kind=recording] [aria-label='Use this voice']").ClickAsync();
            await Expect("#create-voice").ToHaveValueAsync(recording.Id);
            await Expect("#create-where").ToHaveTextAsync("Created on The PC. The audio is saved on this device. The recording is sent there for this but isn't stored there.");
            await Expect("#create-recording").ToHaveJSPropertyAsync("duration", 8);
            await page.Locator("#create-text").FillAsync("Good night, everyone.");
            await ShotAsync("create-own-voice-window");
            await page.Locator("#create-start").ClickAsync();
            go.Release();
            await Expect(".made[data-kind=speech] .note >> nth=0").ToContainTextAsync("The voice of Anna, 0:02, made by The PC", new() { Timeout = slow });

            await pc.Hive.StopAsync(); // without it there is nothing to make anything with
            await Expect("#create-where").ToHaveCountAsync(0, new() { Timeout = slow });
            await Assertions.Expect(page.Locator("#create-start")).ToBeDisabledAsync();
            await Expect(".made[data-kind=object] .note").ToContainTextAsync("made by The PC"); // what it has made stays
            lock (said) Assert.DoesNotContain(said, line => line.StartsWith("error"));
        }
        catch (Exception ex)
        {
            string told;
            lock (said) told = string.Join("\n", said.TakeLast(20));
            throw new Exception($"{ex.Message}\n[on the page] {(await page.Locator("main").InnerTextAsync(new() { Timeout = 5000 })).ReplaceLineEndings(" | ")}\n[the console] {told}", ex);
        }

        async Task ShotAsync(string name)
        {
            if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder) await page.ScreenshotAsync(new() { Path = Path.Combine(folder, name + ".png") });
        }
    }

    /// <summary>One chat over three devices: the assistant is on the laptop, its model on one PC, and what it wants drawn is drawn by another one.</summary>
    [WindowFact]
    public async Task What_an_assistant_wants_drawn_is_drawn_by_another_device()
    {
        var wished = new List<Creation>();
        var painter = new TestLender(async (wish, _, write, _, _) =>
        {
            lock (wished) wished.Add(wish);
            var pixels = new byte[4 * wish.Width * wish.Height];
            for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = (220, (byte)(i / 4 / wish.Width / 3), 60, 255);
            await write(new Bytes(PngEncoder.EncodeRgba(pixels, wish.Width, wish.Height)));
            return new(wish with { Seed = 7 });
        });
        var asked = new List<string>();
        var talker = new TestLender((_, _, _, _, _) => throw new NotSupportedException()) { Makes = null, Chats = (ModelCatalogue.Find("qwen3:0.6b-q8_0")!, body =>
        {
            lock (asked) asked.Add(body);
            if (body.LastIndexOf("over and over", StringComparison.Ordinal) > body.LastIndexOf("please.", StringComparison.Ordinal))
                return """{"message":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"draw_picture","arguments":{"description":"A blue fox"}}}]},"done":false}""";
            return body.LastIndexOf("tool_response", StringComparison.Ordinal) > body.LastIndexOf("please.", StringComparison.Ordinal) ? """{"message":{"role":"assistant","content":"There it is, your fox."},"done":false}"""
                : """{"message":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"draw_picture","arguments":{"description":"A red fox in the snow","shape":"wide"}}}]},"done":false}""";
        }) };
        await using var hub = await LocalHub.StartAsync();
        await using var studio = new Device("The studio", hub, lender: painter);
        await using var pc = new Device("The PC", hub, lender: talker);
        await using var laptop = new Device("The laptop", hub);
        await LetInAsync(studio, laptop);
        await LetInAsync(studio, pc);
        await laptop.UntilAsync(_ => laptop.Sees(studio)?.Offer?.Makes is not null && laptop.Sees(pc) is { Here: true, Offer.Models.Count: 1 }, "what the two others have");
        await laptop.People.Assistants.SaveAsync(new Assistant(new string('a', 32), "Ann", "", new(), ModelInfo.NameAt("qwen3:0.6b-q8_0", laptop.Sees(pc)!.Id), Tools: ["draw_picture"]));
        await using var workshop = WorkshopOf(laptop);
        await using var server = await AppServer.StartAsync(WindowFactAttribute.Web, laptop.Data, new ServerRig.Desktop(), brain: laptop.Models.Brain, hive: laptop.Hive, assistants: laptop.People, workshop: workshop);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
        var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
        await page.GotoAsync(server.WindowAddress);
        await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
        await page.EvaluateAsync("location.hash = '#/assistants'");
        await page.GetByRole(AriaRole.Button, new() { Name = "Chat with Ann" }).ClickAsync();
        await page.Locator("#composer").FillAsync("Draw a red fox in the snow, please.");
        await page.Locator("#composer").PressAsync("Enter");

        await Assertions.Expect(page.Locator(".message.assistant .prose").Last).ToHaveTextAsync("There it is, your fox.", new() { Timeout = 30_000 });
        await Assertions.Expect(page.Locator(".step summary")).ToHaveTextAsync("Drew a picture: A red fox in the snow");
        await Assertions.Expect(page.Locator(".drawn img")).ToHaveJSPropertyAsync("naturalWidth", 768, new() { Timeout = 20_000 });
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder) await page.ScreenshotAsync(new() { Path = Path.Combine(folder, "chat-draws-elsewhere-window.png") });
        lock (wished) Assert.Equal(("A red fox in the snow", "flux2-klein", 768, 512), (Assert.Single(wished).Prompt, wished[0].Model, wished[0].Width, wished[0].Height));
        lock (asked) Assert.Equal(2, asked.Count(body => body.Contains("red fox in the snow, please")));
        var made = Assert.Single((await workshop.LookAsync()).Made); // kept where the chat is
        Assert.Equal((laptop.Sees(studio)!.Id, 7), (made.On, made.Seed));

        await page.Locator("#composer").FillAsync("Draw a blue fox, over and over"); // a model that does not come to an end
        await page.Locator("#composer").PressAsync("Enter");
        await Assertions.Expect(page.Locator(".message.assistant .prose").Last).ToHaveTextAsync("Here is the picture.", new() { Timeout = 30_000 });
        await Assertions.Expect(page.Locator(".drawn img")).ToHaveCountAsync(2);
        lock (wished) Assert.Equal(["A red fox in the snow", "A blue fox"], wished.Select(w => w.Prompt));
        // Each came in one piece, and the chat has followed. It stays where a reader has scrolled to.
        const string Below = "(e => e.scrollHeight - e.scrollTop - e.clientHeight)(document.getElementById('transcript'))";
        try { await page.WaitForFunctionAsync(Below + " < 3 && document.getElementById('transcript').scrollTop > 300", null, new() { Timeout = 10_000 }); }
        catch (TimeoutException) { Assert.Fail("the chat has not followed: " + await page.EvaluateAsync<string>("(e => `at ${e.scrollTop}, ${e.scrollHeight} high, ${e.clientHeight} of it seen`)(document.getElementById('transcript'))")); }
        await page.EvaluateAsync("document.getElementById('transcript').scrollTop = 40");

        await studio.Hive.StopAsync();
        await laptop.UntilAsync(_ => laptop.Sees(studio) is { Here: false }, "that the studio is away");
        await page.Locator("#composer").FillAsync("Draw another red fox in the snow, please.");
        await page.Locator("#composer").PressAsync("Enter");
        await Assertions.Expect(page.Locator(".step").Last).ToContainTextAsync("There is no model that draws, neither here nor on a connected device.", new() { Timeout = 30_000 });
        Assert.Equal(2, (await workshop.LookAsync()).Made.Count);
        Assert.Equal(40, await page.EvaluateAsync<double>("document.getElementById('transcript').scrollTop"), 1.0);
    }

    /// <summary>A model that may not fit is lent all the same. The hive takes that device only when no other one surely has room, however quick it says it is.</summary>
    [Fact]
    public async Task A_device_with_room_is_asked_before_one_where_the_model_may_not_fit()
    {
        const string Model = "qwen3:0.6b-q8_0";
        static TestLender Has(bool room, double speed) => new((_, _, _, _, _) => throw new NotSupportedException()) { Makes = null, Doubtful = room ? null : [Model], Work = new(1, 0, [], new() { [Model] = speed }), Chats = (ModelCatalogue.Find(Model)!, _ => "") };
        await using var hub = await LocalHub.StartAsync();
        await using var small = new Device("The small one", hub, lender: Has(false, 300));
        await using var large = new Device("The large one", hub, lender: Has(true, 20));
        await using var laptop = new Device("The laptop", hub);
        await LetInAsync(large, laptop);
        await LetInAsync(large, small);
        await laptop.UntilAsync(_ => laptop.Sees(large) is { Here: true, Offer.Models.Count: 1 } && laptop.Sees(small) is { Here: true, Offer.Models.Count: 1 }, "what the two others have");
        Assert.Equal(laptop.Sees(large)!.Id, await laptop.Hive.ChooseAsync(Model, [], default));
        Assert.Equal(laptop.Sees(small)!.Id, await laptop.Hive.ChooseAsync(Model, [laptop.Sees(large)!.Id], default)); // nothing is forbidden
    }

    /// <summary>In a group each has its model on another device. When one of them goes, those after it get their turn all the same.</summary>
    [WindowFact]
    public async Task The_others_of_a_group_go_on_when_a_device_goes()
    {
        static TestLender Talks(string words) => new((_, _, _, _, _) => throw new NotSupportedException()) { Makes = null, Chats = (ModelCatalogue.Find("qwen3:0.6b-q8_0")!, _ => $$"""{"message":{"role":"assistant","content":"{{words}}"},"done":false}""") };
        var (first, second) = (Talks("The PC says hello."), Talks("The studio says hello."));
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub, lender: first);
        await using var studio = new Device("The studio", hub, lender: second);
        await using var laptop = new Device("The laptop", hub);
        await LetInAsync(studio, laptop);
        await LetInAsync(studio, pc);
        await laptop.UntilAsync(_ => laptop.Sees(studio)?.Offer?.Models.Count == 1 && laptop.Sees(pc) is { Here: true, Offer.Models.Count: 1 }, "what the two others have");
        foreach (var (name, on) in new[] { ("Ann", pc), ("Ben", studio), ("Cleo", studio) })
            await laptop.People.Assistants.SaveAsync(new Assistant(new string(char.ToLowerInvariant(name[0]), 32), name, "", new(), ModelInfo.NameAt("qwen3:0.6b-q8_0", laptop.Sees(on)!.Id)));
        await using var workshop = WorkshopOf(laptop);
        await using var server = await AppServer.StartAsync(WindowFactAttribute.Web, laptop.Data, new ServerRig.Desktop(), brain: laptop.Models.Brain, hive: laptop.Hive, assistants: laptop.People, workshop: workshop);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
        var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
        await page.GotoAsync(server.WindowAddress);
        await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
        await page.EvaluateAsync("location.hash = '#/assistants'");
        await page.Locator("#group-chat").ClickAsync();
        foreach (var name in new[] { "Ann", "Ben", "Cleo" }) await page.Locator("#group-members .tick", new() { HasText = name }).Locator("input").CheckAsync();
        await page.Locator("#group-done").ClickAsync();
        var (names, error) = (page.Locator(".message.assistant .speaker"), page.Locator("#chat-error"));
        async Task AskAsync(string words)
        {
            await page.Locator("#composer").FillAsync(words);
            await page.Locator("#composer").PressAsync("Enter");
        }

        // It breaks off in the middle. Tried again, it answers, and nobody has lost their turn by that.
        first.BreaksOff = true;
        await AskAsync("Say hello, all of you.");
        await Assertions.Expect(error).ToBeVisibleAsync(new() { Timeout = 30_000 });
        first.BreaksOff = false;
        await error.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();
        await Assertions.Expect(names).ToContainTextAsync(["Ann", "Ben", "Cleo"], new() { Timeout = 30_000 });
        await Assertions.Expect(page.Locator("#talk-on")).ToBeVisibleAsync();

        // It is gone for good: the others go on without it.
        await pc.StopAsync();
        await laptop.UntilAsync(_ => laptop.Sees(pc) is { Here: false }, "that the PC is away");
        await AskAsync("And now say goodbye.");
        await Assertions.Expect(page.Locator("#go-on")).ToHaveTextAsync("Continue without Ann", new() { Timeout = 30_000 });
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder) await page.ScreenshotAsync(new() { Path = Path.Combine(folder, "group-goes-on-without.png") });
        await page.Locator("#go-on").ClickAsync();
        await Assertions.Expect(names).ToContainTextAsync(["Ann", "Ben", "Cleo", "Ben", "Cleo"], new() { Timeout = 30_000 });
        await Assertions.Expect(error).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#talk-on")).ToHaveTextAsync("Let them keep talking");

        // It stays away: nobody has to say that again in each round. Asked by name it is asked all the same.
        await Assertions.Expect(page.Locator("#left-out")).ToHaveTextAsync("Ann will sit out until The PC is back.");
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(shots, "group-left-out.png") });
        await AskAsync("One more word.");
        await Assertions.Expect(names).ToContainTextAsync(["Ann", "Ben", "Cleo", "Ben", "Cleo", "Ben", "Cleo"], new() { Timeout = 30_000 });
        await Assertions.Expect(error).ToHaveCountAsync(0);
        await AskAsync("Ann, are you there?");
        await Assertions.Expect(error).ToContainTextAsync("The PC isn't connected", new() { Timeout = 30_000 });
    }

    /// <summary>The PC has a model that draws, and the laptop has none.</summary>
    [PicturesFact]
    public async Task Another_device_draws_the_picture_that_it_would_draw_for_itself()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub);
        await using var laptop = new Device("The laptop", hub);
        await ToyPainter.PutAsync(pc.Models.Brain.Folder);
        await LetInAsync(pc, laptop);
        await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer!.Makes is { Count: > 0 }, "a model that draws on the PC");
        Assert.Equal(["sd-turbo"], laptop.Sees(pc)!.Offer!.Makes!);
        await using var there = WorkshopOf(pc);
        await using var here = WorkshopOf(laptop);
        var wish = Creation.Draw("A red fox in the snow", "sd-turbo", 512, 512, 7);
        var (own, wrong, _) = await HaveMadeAsync(there, wish);
        Assert.Null(wrong);
        var (made, error, said) = await HaveMadeAsync(here, wish with { Id = Guid.NewGuid().ToString("N"), On = laptop.Sees(pc)!.Id });
        output.WriteLine(string.Join(", ", said));
        Assert.Null(error);
        Assert.Equal(own!.Bytes, made!.Bytes);
        Assert.Equal(await File.ReadAllBytesAsync((await there.FileOfAsync(own.Id))!.Value.Path), await File.ReadAllBytesAsync((await here.FileOfAsync(made.Id))!.Value.Path));
        Assert.Single((await there.LookAsync()).Made); // the PC has kept only its own
        Assert.Equal("SD-Turbo isn't on this device yet.", (await HaveMadeAsync(here, wish with { Id = Guid.NewGuid().ToString("N") })).Error);
    }
}
