using System.Text.RegularExpressions;
using BrainSpawn.TestTools;
using Microsoft.Playwright;
using SpawnDev.ILGPU.QR;

namespace BrainSpawn.Web.Tests;

/// <summary>Two browsers become a hive, over a real connection. Only the hub that introduces them is our own. What the devices may ask of each other is tested without a browser, in the server's HiveTests.</summary>
public sealed class HiveTests(Site site, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<Site>
{
    const string Toy = "tinystories:260k";
    static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 180_000 };

    static async Task<AppRig> OpenAsync(Site site, LocalHub hub, bool phone = false, bool chip = true)
    {
        var app = await AppRig.OpenAsync(site, "", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 360 : 1280, phone ? 740 : 860, phone);
        await app.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        if (!chip) await app.Context.AddInitScriptAsync("Object.defineProperty(Navigator.prototype, 'gpu', { get: () => undefined });");
        await app.Page.EvaluateAsync("address => localStorage.setItem('brainspawn.hive.hub', address)", hub.Address);
        await app.ReloadAsync();
        return app;
    }

    /// <summary>With two devices, a failure needs to say what both were doing.</summary>
    static async Task TellingAsync(AppRig pc, AppRig other, Func<Task> test)
    {
        try { await test(); }
        catch (Exception ex) { throw new Exception($"{ex.Message}\n--- the PC\n{await SaysAsync(pc)}\n--- the other\n{await SaysAsync(other)}", ex); }

        static async Task<string> SaysAsync(AppRig app)
        {
            try { return $"{app.Story}\n[on the page] {(await app.Page.Locator("main").InnerTextAsync(new() { Timeout = 2000 })).ReplaceLineEndings(" | ")}"; }
            catch (Exception) { return app.Story; } // closed
        }
    }

    static Task GoAsync(IPage page, string hash) => page.EvaluateAsync("hash => location.hash = hash", hash);
    static ILocator Device(IPage page, string name) => page.Locator($"#devices [data-device='{name}']");
    static Task HereAsync(IPage page, string name, string here = "yes") => Assertions.Expect(Device(page, name)).ToHaveAttributeAsync("data-here", here, new() { Timeout = 60_000 });

    /// <summary>The toy model, so that there is something to lend.</summary>
    static async Task DownloadToyAsync(IPage page)
    {
        await page.Locator("#model").SelectOptionAsync(Toy);
        await page.Locator("#composer").FillAsync("Tell me about a dog");
        await page.Locator("#composer").PressAsync("Enter");
        await page.Locator("#agree").ClickAsync();
        await Assertions.Expect(page.Locator("#again")).ToBeVisibleAsync(Slow);
    }

    static async Task BeginAsync(IPage page, string name)
    {
        await GoAsync(page, "#/hive");
        await page.Locator("#begin #my-name").FillAsync(name);
        await page.Locator("#begin-go").ClickAsync();
        await Assertions.Expect(Device(page, name)).ToContainTextAsync("This device");
    }

    static async Task<string> InviteAsync(IPage page)
    {
        await page.Locator("#invite").ClickAsync();
        await page.Locator("#copy-link").ClickAsync();
        await Assertions.Expect(page.Locator("#copy-link")).ToHaveTextAsync("Copied");
        return await page.EvaluateAsync<string>("navigator.clipboard.readText()");
    }

    /// <summary>Follows the link and gives a name. Both show the same number then.</summary>
    static async Task AskToJoinAsync(AppRig pc, AppRig other, string link, string name)
    {
        var (host, guest) = (pc.Page, other.Page);
        await GoAsync(guest, link[link.IndexOf('#')..]);
        await guest.Locator("#join #my-name").FillAsync(name);
        await guest.Locator("#join-go").ClickAsync();
        await Assertions.Expect(guest.Locator("#join-code")).ToHaveTextAsync(new Regex("^[0-9]{3} [0-9]{3}$"), new() { Timeout = 60_000 });
        await Assertions.Expect(host.Locator("#visitor")).ToContainTextAsync($"{name} wants to join");
        await Assertions.Expect(host.Locator("#invite-code")).ToHaveTextAsync(await guest.Locator("#join-code").InnerTextAsync());
    }

    static async Task LetInAsync(AppRig pc, AppRig other, string name)
    {
        await AskToJoinAsync(pc, other, await InviteAsync(pc.Page), name);
        await pc.Page.Locator("#same").ClickAsync();
        await HereAsync(pc.Page, name);
    }

    /// <summary>What a camera reads in the picture.</summary>
    static async Task<string?> ScanAsync(IPage page)
    {
        var picture = Convert.ToBase64String(await page.Locator(".qr").ScreenshotAsync());
        var read = await page.EvaluateAsync<string>("""
            async picture => {
                const image = await createImageBitmap(await (await fetch('data:image/png;base64,' + picture)).blob());
                const canvas = new OffscreenCanvas(image.width, image.height), context = canvas.getContext('2d');
                context.drawImage(image, 0, 0);
                const pixels = context.getImageData(0, 0, image.width, image.height).data;
                let text = '';
                for (let i = 0; i < pixels.length; i += 4096) text += String.fromCharCode(...pixels.subarray(i, i + 4096));
                return image.width + ' ' + image.height + ' ' + btoa(text);
            }
            """, picture);
        var parts = read.Split(' ');
        return QRCode.Decode(Convert.FromBase64String(parts[2]), int.Parse(parts[0]), int.Parse(parts[1]));
    }

    /// <summary>What it is for: a phone whose browser cannot run any model chats with one of the PC.</summary>
    [Fact]
    public async Task A_phone_without_webgpu_joins_and_chats_with_a_model_of_the_pc()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = await OpenAsync(site, hub);
        await using var phone = await OpenAsync(site, hub, phone: true, chip: false);
        await TellingAsync(pc, phone, async () =>
        {
            await DownloadToyAsync(pc.Page);
            await GoAsync(pc.Page, "#/hive");
            await Assertions.Expect(pc.Page.Locator("#begin #my-name")).ToHaveValueAsync(new Regex("^Chrome on (Windows|Linux|a Mac)$"));
            await pc.ShotAsync("hive-none-desktop");
            await BeginAsync(pc.Page, "The PC");

            await Assertions.Expect(phone.Page.Locator("#crawls-here")).ToContainTextAsync("much faster with the models of another device in a hive", Texts);
            await phone.Page.Locator("#crawls-here a[href='#/hive']").ClickAsync();
            await phone.Page.Locator("#begin").WaitForAsync();
            await phone.ShotAsync("hive-none-phone");

            var link = await InviteAsync(pc.Page);
            Assert.StartsWith("https://brain.spawndev.com/#/join/", link);
            Assert.Equal(link, await ScanAsync(pc.Page));
            await pc.ShotAsync("hive-invite-desktop");
            await phone.Page.Locator("#link").FillAsync("https://example.com/");
            await phone.Page.Locator("#follow-go").ClickAsync();
            await Assertions.Expect(phone.Page.Locator("#hive-problem")).ToContainTextAsync("This isn't an invitation link.");
            await phone.Page.Locator("#link").FillAsync(link);
            await phone.Page.Locator("#follow-go").ClickAsync();
            await phone.Page.Locator("#join").WaitForAsync();
            await phone.ShotAsync("hive-join-phone");

            await AskToJoinAsync(pc, phone, link, "The phone");
            await pc.ShotAsync("hive-code-desktop");
            await phone.ShotAsync("hive-code-phone");
            await pc.Page.Locator("#same").ClickAsync();
            await HereAsync(pc.Page, "The phone");
            await HereAsync(phone.Page, "The PC");
            Assert.EndsWith("#/hive", phone.Page.Url);
            await Assertions.Expect(phone.Page.Locator("#hive-said")).ToHaveTextAsync("This device is now in the hive.");
            await Assertions.Expect(Device(phone.Page, "The PC")).ToContainTextAsync("Connected. 1 model");
            await Assertions.Expect(Device(pc.Page, "The phone")).ToContainTextAsync("Connected. It has no models yet");
            await pc.ShotAsync("hive-desktop");
            await phone.ShotAsync("hive-phone");

            await GoAsync(phone.Page, "#/"); // the only model it can use is chosen already
            await Assertions.Expect(phone.Page.Locator("#model option:checked")).ToHaveTextAsync("Story toy on The PC");
            await Assertions.Expect(phone.Page.Locator("#where")).ToHaveTextAsync("The model runs on The PC, one of your devices. What you write is only sent there.");
            await Assertions.Expect(phone.Page.Locator("#cannot-chat")).ToHaveCountAsync(0);
            await phone.ShotAsync("hive-chat-empty-phone");
            await phone.Page.Locator("#composer").FillAsync("Tell me about a bird");
            await phone.Page.Locator("#composer").PressAsync("Enter");
            await Assertions.Expect(phone.Page.Locator("#again")).ToBeVisibleAsync(Slow);
            await Assertions.Expect(phone.Page.Locator(".message.assistant .prose")).ToHaveTextAsync(new Regex("\\w+ \\w+ \\w+"));
            await Assertions.Expect(phone.Page.Locator(".message.assistant")).ToContainTextAsync("Story toy on The PC");
            await Assertions.Expect(phone.Page.Locator("#consent")).ToHaveCountAsync(0);
            await phone.ShotAsync("hive-chat-phone");
            await GoAsync(phone.Page, "#/models");
            await phone.Page.Locator("#hive-models").ScrollIntoViewIfNeededAsync();
            await phone.ShotAsync("hive-models-phone");

            // The PC goes. The phone still knows what it had, also after a reload, and says why there is no answer.
            await pc.Page.CloseAsync();
            await GoAsync(phone.Page, "#/hive");
            await HereAsync(phone.Page, "The PC", "no");
            await phone.ReloadAsync();
            await Assertions.Expect(Device(phone.Page, "The PC")).ToContainTextAsync("Not connected. 1 model");
            await GoAsync(phone.Page, "#/");
            await Assertions.Expect(phone.Page.Locator("#model option:checked")).ToHaveTextAsync("Story toy on The PC, not connected");
            await phone.Page.Locator("#composer").FillAsync("And a cat");
            await phone.Page.Locator("#composer").PressAsync("Enter");
            await Assertions.Expect(phone.Page.Locator("#activity")).ToContainTextAsync("Looking for The PC");
            await Assertions.Expect(phone.Page.GetByText("The PC isn't connected. Open BrainSpawn there or choose another model.")).ToBeVisibleAsync(new() { Timeout = 30_000 });
            await phone.ShotAsync("hive-gone-phone");
            await pc.OpenPageAsync();
            await phone.Page.Locator("#composer").FillAsync("And a fish");
            await GoAsync(phone.Page, "#/hive");
            await HereAsync(phone.Page, "The PC");
            phone.AssertClean();
            pc.AssertClean();
        });
    }

    /// <summary>The hub is away for a minute, and both pages are opened again meanwhile. Then they find each other without another reload. The desktop's side of it is in the server's HiveOutageTests.</summary>
    [Fact]
    public async Task After_an_outage_of_the_hub_the_pages_find_each_other_soon()
    {
        var hub = await LocalHub.StartAsync();
        try
        {
            await using var pc = await OpenAsync(site, hub);
            await using var phone = await OpenAsync(site, hub, phone: true, chip: false);
            await TellingAsync(pc, phone, async () =>
            {
                await BeginAsync(pc.Page, "The PC");
                await LetInAsync(pc, phone, "The phone");
                await HereAsync(phone.Page, "The PC");

                var address = hub.Address;
                await hub.DisposeAsync();
                await pc.ReloadAsync();
                await phone.ReloadAsync();
                await Task.Delay(TimeSpan.FromMinutes(1));
                await HereAsync(pc.Page, "The phone", "no"); // or the hub was not needed, and this shows nothing
                await HereAsync(phone.Page, "The PC", "no");

                hub = await LocalHub.StartAsync(port: new Uri(address).Port);
                var back = System.Diagnostics.Stopwatch.StartNew();
                var soon = new LocatorAssertionsToHaveAttributeOptions { Timeout = 40_000 };
                await Task.WhenAll(Assertions.Expect(Device(pc.Page, "The phone")).ToHaveAttributeAsync("data-here", "yes", soon), Assertions.Expect(Device(phone.Page, "The PC")).ToHaveAttributeAsync("data-here", "yes", soon));
                output.WriteLine($"Together again {back.Elapsed.TotalSeconds:0.0} s after the hub was back.");
                bool HubAway(string problem) => problem.Contains($"WebSocket connection to '{address}") || problem == "warning: MONO_WASM: WebSocket error"; // the browser's word for it, and .NET's
                phone.AssertClean(HubAway);
                pc.AssertClean(HubAway);
            });
        }
        finally { await hub.DisposeAsync(); }
    }

    /// <summary>It lives in the PC's browser and answers there. The phone cannot run any model, and does not learn what the assistant is told.</summary>
    [Fact]
    public async Task A_phone_talks_with_an_assistant_of_the_pc_once_it_is_lent()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = await OpenAsync(site, hub);
        await using var phone = await OpenAsync(site, hub, phone: true, chip: false);
        await TellingAsync(pc, phone, async () =>
        {
            await DownloadToyAsync(pc.Page);
            await GoAsync(pc.Page, "#/assistants/new");
            await pc.Page.Locator("#assistant-name").FillAsync("Rex");
            await pc.Page.Locator("#assistant-about").FillAsync("Tells stories");
            await pc.Page.Locator("#instructions").FillAsync("The key is under the third pot.");
            await pc.Page.Locator("#temperature").FillAsync("0"); // the same answer each time, unless it is told something else
            await pc.Page.Locator("#assistant-model").SelectOptionAsync(Toy);
            await pc.Page.Locator("#assistant-save").ClickAsync();
            await pc.Page.Locator("[data-assistant=Rex]").WaitForAsync();
            await BeginAsync(pc.Page, "The PC");
            await LetInAsync(pc, phone, "The phone");
            await HereAsync(phone.Page, "The PC");
            await Assertions.Expect(Device(phone.Page, "The PC")).ToContainTextAsync("Connected. 1 model");
            await Assertions.Expect(Device(phone.Page, "The PC")).Not.ToContainTextAsync("assistant");
            await GoAsync(phone.Page, "#/assistants");
            await phone.Page.Locator("#assistants[data-looked=yes]").WaitForAsync();
            await Assertions.Expect(phone.Page.Locator("#lent")).ToHaveCountAsync(0);

            await Assertions.Expect(pc.Page.Locator("#lend-assistants")).Not.ToBeCheckedAsync(); // not before the user wants it
            await pc.Page.Locator("#lend-assistants").CheckAsync();
            await pc.ShotAsync("hive-lend-assistants-desktop");
            var rex = phone.Page.Locator("#lent [data-assistant=Rex]");
            await Assertions.Expect(rex).ToContainTextAsync("Tells stories", Texts);
            await Assertions.Expect(rex).ToContainTextAsync("Story toy on The PC");
            await phone.ShotAsync("hive-assistants-phone");
            await rex.GetByRole(AriaRole.Button).ClickAsync();
            await Assertions.Expect(phone.Page.Locator("#lives")).ToHaveTextAsync("Lives on The PC, one of your devices. It answers from there, using its notes and tools.");
            await Assertions.Expect(phone.Page.Locator("#model option")).ToHaveTextAsync(["Story toy on The PC"]); // only that device can answer for it
            await Assertions.Expect(phone.Page.Locator("#assistant-button")).ToHaveCountAsync(0); // and only there it can be changed
            await phone.ShotAsync("hive-assistant-empty-phone");
            await phone.Page.Locator("#composer").FillAsync("Tell me about a bird");
            await phone.Page.Locator("#composer").PressAsync("Enter");
            await Assertions.Expect(phone.Page.Locator("#again")).ToBeVisibleAsync(Slow);
            await Assertions.Expect(phone.Page.Locator(".message.assistant .prose")).ToHaveTextAsync(new Regex("\\w+ \\w+ \\w+"));
            await Assertions.Expect(phone.Page.Locator(".message.assistant")).ToContainTextAsync("Story toy on The PC");
            await Assertions.Expect(phone.Page.Locator(".remember-button")).ToHaveCountAsync(0);
            Assert.DoesNotContain("pot", await phone.Page.EvaluateAsync<string>("JSON.stringify(localStorage)"));

            // A project of the phone: Rex is told its instructions, too.
            var (answer, again) = (phone.Page.Locator(".message.assistant .prose"), phone.Page.Locator("#again"));
            async Task<string> AgainAsync()
            {
                await again.ClickAsync();
                await Assertions.Expect(again).ToHaveCountAsync(0);
                await Assertions.Expect(again).ToBeVisibleAsync(Slow);
                return await answer.Last.InnerTextAsync();
            }
            var plain = await answer.Last.InnerTextAsync();
            Assert.Equal(plain, await AgainAsync());
            await GoAsync(phone.Page, "#/projects");
            await phone.Page.Locator("#project-new-name").FillAsync("Birds");
            await phone.Page.Locator("#project-create").ClickAsync();
            await phone.Page.Locator("#project-instructions").FillAsync("The bird is called Kiki. Kiki likes the sea.");
            await phone.Page.Locator("#project-instructions").PressAsync("Tab");
            await Assertions.Expect(phone.Page.Locator("#project-with option")).ToHaveTextAsync(["With a model", "With Rex on The PC"]);
            await phone.Page.Locator("#project-add-chat").SelectOptionAsync(new SelectOptionValue { Label = "Tell me about a bird" });
            await phone.Page.Locator("#project-chats a").ClickAsync();
            Assert.NotEqual(plain, await AgainAsync());
            Assert.Contains("Rex", await phone.Page.EvaluateAsync<string>("JSON.stringify(localStorage)"));

            await GoAsync(phone.Page, "#/hive");
            await Assertions.Expect(Device(phone.Page, "The PC")).ToContainTextAsync("1 model. 1 assistant");
            await GoAsync(phone.Page, "#/assistants");
            await Assertions.Expect(rex).ToBeVisibleAsync();
            await pc.Page.Locator("#lend-assistants").UncheckAsync();
            await Assertions.Expect(phone.Page.Locator("#lent")).ToHaveCountAsync(0, new() { Timeout = 30_000 });
            phone.AssertClean();
            pc.AssertClean();
        });
    }

    /// <summary>The page of the models remembers which device it showed. Whoever agrees to a download anywhere else means the device in the hand.</summary>
    [Fact]
    public async Task What_is_agreed_to_outside_the_models_page_is_downloaded_here()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = await OpenAsync(site, hub);
        await using var phone = await OpenAsync(site, hub, phone: true);
        await TellingAsync(pc, phone, async () =>
        {
            await phone.GiveRoomAsync(2_000_000_000);
            await BeginAsync(pc.Page, "The PC");
            await LetInAsync(pc, phone, "The phone");
            await HereAsync(phone.Page, "The PC");
            await pc.Page.Locator("#take-models").CheckAsync();
            await GoAsync(phone.Page, "#/models");
            await phone.Page.Locator("#models-of").WaitForAsync(new() { Timeout = 30_000 });
            await phone.Page.Locator("#models-of").SelectOptionAsync("The PC");

            await GoAsync(phone.Page, "#/settings");
            var row = phone.Page.Locator("#natural-voices .switch");
            await row.GetByRole(AriaRole.Button, new() { Name = "Download" }).ClickAsync();
            await row.GetByRole(AriaRole.Button, new() { Name = "Stop" }).ClickAsync();
            await Assertions.Expect(row.GetByRole(AriaRole.Button, new() { NameRegex = new("^(Download|Continue)$") })).ToBeVisibleAsync();

            await GoAsync(phone.Page, "#/");
            await phone.Page.Locator("#dictate").ClickAsync();
            await phone.Page.Locator("#dictation-agree").ClickAsync();
            await Assertions.Expect(phone.Page.Locator("#dictation-title")).ToHaveTextAsync("Whisper tiny is being downloaded");

            await GoAsync(phone.Page, "#/models");
            await Assertions.Expect(phone.Page.Locator("#models-of option:checked")).ToHaveTextAsync("The PC");
            await phone.Page.Locator("#models-of").SelectOptionAsync("here");
            await Assertions.Expect(phone.Page.Locator("#helper-models [data-model='whisper-tiny']")).ToHaveAttributeAsync("data-here", new Regex("^(part|yes)$"), new() { Timeout = 30_000 }); // a fast connection has all of it by now
            await GoAsync(pc.Page, "#/models");
            await Assertions.Expect(pc.Page.Locator("#helper-models [data-model='whisper-tiny']")).ToHaveAttributeAsync("data-here", "no"); // the PC was asked for nothing
            await Assertions.Expect(pc.Page.Locator("#helper-models .switch:not([data-here='no'])")).ToHaveCountAsync(0);
            phone.AssertClean();
            pc.AssertClean();
        });
    }

    /// <summary>From the phone, with a model nobody has yet.</summary>
    [Fact]
    public async Task A_phone_has_the_pc_download_a_model_and_chats_with_it()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = await OpenAsync(site, hub);
        await using var phone = await OpenAsync(site, hub, phone: true, chip: false);
        await TellingAsync(pc, phone, async () =>
        {
            await BeginAsync(pc.Page, "The PC");
            await LetInAsync(pc, phone, "The phone");
            await HereAsync(phone.Page, "The PC");
            await GoAsync(phone.Page, "#/models");
            await phone.Page.Locator("#models").WaitForAsync();
            await Assertions.Expect(phone.Page.Locator("#models-of")).ToHaveCountAsync(0);
            await Assertions.Expect(pc.Page.Locator("#take-models")).Not.ToBeCheckedAsync(); // not before the user wants it
            await pc.Page.Locator("#take-models").CheckAsync();
            await pc.ShotAsync("hive-take-models-desktop");

            await phone.Page.Locator("#models-of").WaitForAsync(new() { Timeout = 30_000 });
            await phone.Page.Locator("#models-of").SelectOptionAsync("The PC");
            await Assertions.Expect(phone.Page.Locator(".lead")).ToContainTextAsync("These run on The PC");
            var toy = phone.Page.Locator($"#models [data-model='{Toy}']");
            await Assertions.Expect(toy).ToHaveAttributeAsync("data-here", "no");
            await phone.ShotAsync("hive-models-of-pc-phone");
            await toy.GetByRole(AriaRole.Button, new() { Name = "Download" }).ClickAsync();
            await Assertions.Expect(toy).ToHaveAttributeAsync("data-here", "yes", new() { Timeout = 60_000 });
            await Assertions.Expect(toy).ToContainTextAsync("on The PC");
            await Assertions.Expect(toy.GetByRole(AriaRole.Button, new() { Name = "Delete" })).ToHaveCountAsync(0); // that is for the user of the PC
            await Assertions.Expect(toy).ToContainTextAsync("Selected"); // by itself: the phone cannot run any, and the hive has no other
            await toy.ScrollIntoViewIfNeededAsync();
            await phone.ShotAsync("hive-model-on-pc-phone");
            await GoAsync(phone.Page, "#/");
            await Assertions.Expect(phone.Page.Locator("#model option:checked")).ToHaveTextAsync("Story toy on The PC");
            await phone.Page.Locator("#composer").FillAsync("Tell me about a bird");
            await phone.Page.Locator("#composer").PressAsync("Enter");
            await Assertions.Expect(phone.Page.Locator("#again")).ToBeVisibleAsync(Slow);

            await GoAsync(phone.Page, "#/models");
            await Assertions.Expect(phone.Page.Locator("#models-of option:checked")).ToHaveTextAsync("The PC");
            await pc.Page.Locator("#take-models").UncheckAsync();
            await Assertions.Expect(phone.Page.Locator("#models-of")).ToHaveCountAsync(0, new() { Timeout = 30_000 });
            await Assertions.Expect(phone.Page.Locator(".lead")).ToContainTextAsync("These run on this device");
            phone.AssertClean();
            pc.AssertClean();
        });
    }

    /// <summary>Two devices have the model. The one that writes goes away in the middle of it.</summary>
    [Fact]
    public async Task An_answer_goes_on_when_its_device_goes_away()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = await OpenAsync(site, hub);
        await using var laptop = await OpenAsync(site, hub);
        await using var phone = await OpenAsync(site, hub, phone: true, chip: false);
        await TellingAsync(pc, phone, async () =>
        {
            await DownloadToyAsync(pc.Page);
            await DownloadToyAsync(laptop.Page);
            await BeginAsync(pc.Page, "The PC");
            await LetInAsync(pc, laptop, "The laptop");
            await LetInAsync(pc, phone, "The phone");
            await HereAsync(phone.Page, "The PC");
            await HereAsync(phone.Page, "The laptop");
            await GoAsync(phone.Page, "#/");
            await phone.Page.Locator("#model").SelectOptionAsync(new SelectOptionValue { Label = "Story toy, fastest device" }, new() { Timeout = 30_000 });
            await Assertions.Expect(phone.Page.Locator("#where")).ToHaveTextAsync("Each answer comes from your fastest device that has this model. What you write is only sent there.");
            await phone.ShotAsync("hive-fastest-empty-phone");
            await phone.Page.Locator("#composer").FillAsync("Tell me about a bird");
            await phone.Page.Locator("#composer").PressAsync("Enter");
            await Assertions.Expect(phone.Page.Locator(".writing .prose")).ToHaveTextAsync(new Regex("\\w+ \\w+ \\w+"), new() { Timeout = 180_000 });
            var first = await phone.Page.Locator("#writer").InnerTextAsync();
            var begun = await phone.Page.Locator(".writing .prose").InnerTextAsync();
            var (gone, next) = first == "Story toy on The PC" ? (pc, "The laptop") : (laptop, "The PC");
            await gone.Page.CloseAsync();
            Assert.Matches("^Story toy on The (PC|laptop)$", first);
            await Assertions.Expect(phone.Page.Locator("#writer")).ToHaveTextAsync($"Story toy on {next}", new() { Timeout = 60_000 });
            await phone.ShotAsync("hive-fastest-next-phone");
            await Assertions.Expect(phone.Page.Locator("#again")).ToBeVisibleAsync(Slow);
            await Assertions.Expect(phone.Page.Locator(".message.assistant")).ToContainTextAsync($"Story toy on {next}");
            Assert.StartsWith(begun, await phone.Page.Locator(".message.assistant .prose").InnerTextAsync());
            await phone.ShotAsync("hive-fastest-phone");

            await GoAsync(phone.Page, "#/models");
            await Assertions.Expect(phone.Page.Locator($"[data-model='{Toy}@*']")).ToContainTextAsync("and The"); // both are still known
            await phone.Page.Locator("#hive-models").ScrollIntoViewIfNeededAsync();
            await phone.ShotAsync("hive-fastest-models-phone");
            phone.AssertClean();
        });
    }

    static readonly LocatorAssertionsToContainTextOptions Texts = new() { Timeout = 30_000 };

    /// <summary>A phone in a pocket, a laptop that was closed for a moment: the whole browser stands still, and nobody is told. Afterwards everybody sees everybody again.</summary>
    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    public async Task A_browser_that_stood_still_is_found_again(int seconds)
    {
        if (BrowserStack.Wanted) return; // its browser cannot be stopped from here
        await using var hub = await LocalHub.StartAsync();
        await using var pc = await OpenAsync(site, hub);
        var before = Browsers();
        await using var other = await AppRig.OpenOnDiskAsync(site); // a browser of its own
        await other.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        await other.Page.EvaluateAsync("address => localStorage.setItem('brainspawn.hive.hub', address)", hub.Address);
        await other.ReloadAsync();
        await TellingAsync(pc, other, async () =>
        {
            await BeginAsync(pc.Page, "The PC");
            await LetInAsync(pc, other, "The other");
            await HereAsync(other.Page, "The PC");
            await other.Page.EvaluateAsync("() => { let last = Date.now(); window.longest = 0; setInterval(() => { window.longest = Math.max(window.longest, Date.now() - last); last = Date.now(); }, 100); }");
            await Task.Delay(1000);
            var its = Browsers().Except(before).ToList();
            Assert.NotEmpty(its);
            try
            {
                foreach (var id in its) Hold(id, true);
                await Task.Delay(seconds * 1000);
            }
            finally { foreach (var id in its) Hold(id, false); }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(500);
            var stood = await other.Page.EvaluateAsync<int>("window.longest");
            Assert.InRange(stood, seconds * 1000 - 500, int.MaxValue); // it really stood still
            // Not only the sign: both have to see each other for a while
            for (var (good, since) = (0, clock.Elapsed.TotalSeconds); good < 10;)
            {
                var both = await Device(pc.Page, "The other").GetAttributeAsync("data-here") == "yes" && await Device(other.Page, "The PC").GetAttributeAsync("data-here") == "yes";
                if (!both) since = clock.Elapsed.TotalSeconds;
                good = both ? good + 1 : 0;
                if (good == 10) output.WriteLine($"stood still for {stood} ms, both see each other again after {since:0.0} s");
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), "They do not find each other again");
                await Task.Delay(500);
            }
            pc.AssertClean();
            other.AssertClean();
        });

        static HashSet<int> Browsers() => [.. System.Diagnostics.Process.GetProcesses().Where(p => { try { return p.MainModule?.FileName.Contains("ms-playwright") == true && p.ProcessName.StartsWith("chrom"); } catch (Exception) { return false; } }).Select(p => p.Id)];
    }

    /// <summary>Stops a process where it is, or lets it go on.</summary>
    static void Hold(int id, bool still)
    {
        if (!OperatingSystem.IsWindows())
        {
            using var kill = System.Diagnostics.Process.Start("kill", [still ? "-STOP" : "-CONT", id.ToString()]);
            kill.WaitForExit();
            return;
        }
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(id);
            _ = still ? NtSuspendProcess(process.Handle) : NtResumeProcess(process.Handle);
        }
        catch (ArgumentException) { } // it has ended by itself
    }

    [System.Runtime.InteropServices.DllImport("ntdll.dll")] static extern int NtSuspendProcess(nint process);
    [System.Runtime.InteropServices.DllImport("ntdll.dll")] static extern int NtResumeProcess(nint process);

    [Fact]
    public async Task Of_two_tabs_one_is_in_the_hive_and_the_other_can_take_over()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = await OpenAsync(site, hub);
        await using var other = await OpenAsync(site, hub);
        await TellingAsync(pc, other, async () =>
        {
            await BeginAsync(pc.Page, "The PC");
            await LetInAsync(pc, other, "The other");
            var first = pc.Page;
            await pc.OpenPageAsync("hive");
            await Assertions.Expect(pc.Page.Locator("#elsewhere")).ToBeVisibleAsync();
            await Assertions.Expect(Device(pc.Page, "The other")).ToBeVisibleAsync();
            await pc.ShotAsync("hive-elsewhere");
            await pc.Page.Locator("#take-over").ClickAsync();
            await HereAsync(pc.Page, "The other");
            await Assertions.Expect(pc.Page.Locator("#elsewhere")).ToHaveCountAsync(0);
            await Assertions.Expect(first.Locator("#elsewhere")).ToBeVisibleAsync();
            await HereAsync(other.Page, "The PC");
            await first.Locator("#invite").ClickAsync(); // whatever is done there brings it back
            await Assertions.Expect(first.Locator("#invitation")).ToBeVisibleAsync();
            await Assertions.Expect(pc.Page.Locator("#elsewhere")).ToBeVisibleAsync();
            await first.CloseAsync(); // and the one that is left goes in by itself
            await HereAsync(pc.Page, "The other");
            pc.AssertClean();
            other.AssertClean();
        });
    }

    [Fact]
    public async Task A_device_is_refused_removed_and_leaves()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = await OpenAsync(site, hub);
        await using var other = await OpenAsync(site, hub, phone: true);
        await TellingAsync(pc, other, async () =>
        {
            await BeginAsync(pc.Page, "The PC");
            await AskToJoinAsync(pc, other, await InviteAsync(pc.Page), "The phone");
            await pc.Page.Locator("#different").ClickAsync();
            await Assertions.Expect(pc.Page.Locator("#hive-said")).ToHaveTextAsync("The phone wasn't added.");
            await Assertions.Expect(other.Page.Locator("#hive-said")).ToHaveTextAsync("The other device declined. Nothing was changed.");
            await other.ShotAsync("hive-refused-phone");
            await Assertions.Expect(Device(pc.Page, "The phone")).ToHaveCountAsync(0);

            await LetInAsync(pc, other, "The phone");
            await HereAsync(other.Page, "The PC");
            await other.Page.Locator("#lend").UncheckAsync();
            await Assertions.Expect(Device(pc.Page, "The phone")).ToContainTextAsync("It isn't sharing any models right now");
            await pc.Page.GetByRole(AriaRole.Button, new() { Name = "Remove The phone from the hive" }).ClickAsync();
            await pc.ShotAsync("hive-remove-desktop");
            await pc.Page.Locator("#remove-agree").ClickAsync();
            await Assertions.Expect(Device(pc.Page, "The phone")).ToHaveCountAsync(0);
            await Assertions.Expect(other.Page.Locator("#hive-said")).ToHaveTextAsync("This device was removed from the hive.", new() { Timeout = 60_000 });
            await Assertions.Expect(other.Page.Locator("#begin")).ToBeVisibleAsync();

            await LetInAsync(pc, other, "The phone");
            await other.Page.Locator("#leave").ClickAsync();
            await other.ShotAsync("hive-leave-phone");
            await other.Page.Locator("#leave-agree").ClickAsync();
            await Assertions.Expect(other.Page.Locator("#begin")).ToBeVisibleAsync();
            await HereAsync(pc.Page, "The phone", "no");
            await other.ReloadAsync();
            await Assertions.Expect(other.Page.Locator("#begin")).ToBeVisibleAsync(); // for good
            pc.AssertClean();
            other.AssertClean();
        });
    }
}
