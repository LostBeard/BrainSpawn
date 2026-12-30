using System.Diagnostics;
using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using BrainSpawn.Hive;
using BrainSpawn.TestTools;
using BrainSpawn.Web.Tests;
using Microsoft.Playwright;
using SpawnDev.SpawnJS.Cryptography;
using SpawnDev.Swarm.Identity;

namespace BrainSpawn.Server.Tests;

/// <summary>
/// The desktop app's server and the page in its window (artifacts/web, see tools/build-desktop.sh), and a browser beside them as the phone. Both in Chromium, with real models: Qwen3
/// here and the story toy there. Only the program around them is missing: Windows' firewall would ask whoever sits at the PC about that one.
/// </summary>
public sealed class HiveWindowTests
{
    static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 180_000 };

    static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder!.FullName, "BrainSpawn.slnx"))) folder = folder.Parent;
        return folder.FullName;
    }

    static async Task ShotAsync(IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } folder) await page.ScreenshotAsync(new() { Path = Path.Combine(folder, name + ".png") });
    }

    static async Task AskAsync(IPage page, string model, string text)
    {
        await page.EvaluateAsync("location.hash = '#/'");
        await page.Locator("#model").SelectOptionAsync(new SelectOptionValue { Label = model });
        await page.Locator("#composer").FillAsync(text);
        await page.Locator("#composer").PressAsync("Enter");
    }

    [ModelsFact]
    public async Task A_phone_and_the_desktop_app_use_each_others_models()
    {
        var web = Path.Combine(Root(), "artifacts", "web", "wwwroot");
        Assert.True(File.Exists(Path.Combine(web, "index.html")), "No web app in artifacts/web. Run tools/build-desktop.sh");
        var folder = Path.Combine(Path.GetTempPath(), "brainspawn-test-" + Guid.NewGuid().ToString("N"));
        var data = new DataFolder(Path.Combine(folder, "data"));
        File.WriteAllText(Path.Combine(data.Path, "settings.json"), $$"""{ "modelsFolder": "{{ModelsFactAttribute.Folder!.Replace('\\', '/')}}" }""");
        data = new DataFolder(data.Path);
        var log = new List<string>();
        void Write(string line) { lock (log) log.Add(line); }
        await using var hub = await LocalHub.StartAsync(web);
        var models = new ModelsHost(data, Write, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } chip ? chip : null, () => []);
        var pages = new FerryPages();
        var assistants = new AssistantsHost(data.Path, Write) { Pages = pages };
        var list = Path.Combine(folder, "list.txt");
        await assistants.Tools.SaveAsync(new("shop", "Shop", Program: ToolsRig.Program, Arguments: [], Secrets: new Dictionary<string, string> { ["NOTES"] = list }));
        await assistants.Assistants.SaveAsync(new(Guid.NewGuid().ToString("N"), "Rex", "Knows what is missing", new("Answer in one short sentence.", Temperature: 0), "qwen3:0.6b-q8_0", Color: 3, Tools: ["shop__add_note"]));
        await assistants.Assistants.SaveAsync(new(Guid.NewGuid().ToString("N"), "Iris", "Looks at pictures", new("Answer in one word.", Temperature: 0), "hf.co/unsloth/Qwen3.5-0.8B-GGUF:Q4_K_M", Color: 4));
        var hive = HiveHost.Create(data, models.Brain, Write, hub.Address, assistants);
        var server = await AppServer.StartAsync(web, data, new ServerRig.Desktop(), brain: models.Brain, hive: hive, assistants: assistants);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium", Args = ["--enable-unsafe-webgpu", "--use-webgpu-adapter=swiftshader"] });
        Assertions.SetDefaultExpectTimeout(20_000);
        var said = new List<string>();
        try
        {
            async Task<IPage> OpenAsync(string name, string address, BrowserNewContextOptions options)
            {
                var context = await browser.NewContextAsync(options);
                await context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
                var page = await context.NewPageAsync();
                page.Console += (_, m) => { lock (said) said.Add($"{name}: {m.Type}: {m.Text}"); };
                page.PageError += (_, e) => { lock (said) said.Add($"{name}: error: {e}"); };
                await page.GotoAsync(address);
                await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
                return page;
            }
            var window = await OpenAsync("window", server.WindowAddress, new() { ColorScheme = ColorScheme.Dark, ViewportSize = new() { Width = 1280, Height = 860 } });
            var phone = await OpenAsync("phone", hub.Site, new() { ColorScheme = ColorScheme.Light, ViewportSize = new() { Width = 360, Height = 740 }, IsMobile = true, HasTouch = true, DeviceScaleFactor = 2 });

            // In: the window begins a hive under the computer's name and lets the phone in.
            await window.EvaluateAsync("location.hash = '#/hive'");
            await Assertions.Expect(window.Locator("#begin #my-name")).ToHaveValueAsync(Environment.MachineName);
            await window.Locator("#begin-go").ClickAsync();
            await window.Locator("#invite").ClickAsync();
            await window.Locator("#copy-link").ClickAsync();
            await Assertions.Expect(window.Locator("#copy-link")).ToHaveTextAsync("Copied");
            var link = await window.EvaluateAsync<string>("navigator.clipboard.readText()");
            await phone.EvaluateAsync("hash => location.hash = hash", link[link.IndexOf('#')..]);
            await phone.Locator("#join #my-name").FillAsync("The phone");
            await phone.Locator("#join-go").ClickAsync();
            await Assertions.Expect(phone.Locator("#join-code")).ToHaveTextAsync(new Regex("^[0-9]{3} [0-9]{3}$"), new() { Timeout = 60_000 });
            await Assertions.Expect(window.Locator("#invite-code")).ToHaveTextAsync(await phone.Locator("#join-code").InnerTextAsync());
            await window.Locator("#same").ClickAsync();
            await Assertions.Expect(phone.Locator($"#devices [data-device='{Environment.MachineName}']")).ToContainTextAsync("models", new() { Timeout = 60_000 });
            await ShotAsync(phone, "hive-real-phone");

            // The phone asks a model of this computer.
            var asked = $"Qwen3 0.6B on {Environment.MachineName}";
            await AskAsync(phone, asked, "What is the capital of France? Answer with one word.");
            await Assertions.Expect(phone.Locator("#again")).ToBeVisibleAsync(Slow);
            await Assertions.Expect(phone.Locator(".message.assistant .prose")).ToContainTextAsync("Paris");
            await Assertions.Expect(phone.Locator(".message.assistant")).ToContainTextAsync(asked);
            await ShotAsync(phone, "hive-real-answer-phone");
            var request = Assert.Single((await models.Brain.ActivityAsync()).Requests);
            Assert.Equal(("The phone", "/api/chat", "qwen3:0.6b-q8_0", "done"), (request.From, request.Route, request.Model, request.State));

            // And the other way round, as soon as the phone has a model.
            await AskAsync(phone, "Story toy", "Tell me about a dog");
            await phone.Locator("#agree").ClickAsync();
            await Assertions.Expect(phone.Locator(".message.assistant .prose")).ToHaveCountAsync(2, new() { Timeout = 90_000 });
            await Assertions.Expect(phone.Locator("#again")).ToBeVisibleAsync(Slow);
            await AskAsync(window, "Story toy on The phone", "Tell me about a bird");
            await Assertions.Expect(window.Locator("#again")).ToBeVisibleAsync(Slow);
            await Assertions.Expect(window.Locator(".message.assistant")).ToContainTextAsync("Story toy on The phone");
            await ShotAsync(window, "hive-real-answer-window");
            Assert.Single((await models.Brain.ActivityAsync()).Requests); // it was not answered here
            await window.EvaluateAsync("location.hash = '#/activity'");
            await Assertions.Expect(window.Locator("main")).ToContainTextAsync("The phone");
            await ShotAsync(window, "hive-real-activity-window");

            // An assistant of this computer, with a tool of this computer. The phone's user is asked.
            await window.EvaluateAsync("location.hash = '#/hive'");
            await window.Locator("#lend-assistants").CheckAsync();
            await phone.EvaluateAsync("location.hash = '#/assistants'");
            await phone.Locator("#lent [data-assistant=Rex] button").ClickAsync(new() { Timeout = 30_000 });
            await phone.Locator("#composer").FillAsync("Put milk on my shopping list.");
            await phone.Locator("#composer").PressAsync("Enter");
            await Assertions.Expect(phone.Locator("#may-it-title")).ToHaveTextAsync($"May Rex use Add a note (Shop) on {Environment.MachineName}?", new() { Timeout = 90_000 });
            Assert.False(File.Exists(list));
            await ShotAsync(phone, "hive-real-may-it-phone");
            await phone.Locator("#allow").ClickAsync();
            await Assertions.Expect(phone.Locator("#again")).ToBeVisibleAsync(Slow);
            Assert.Contains("milk", File.ReadAllText(list), StringComparison.OrdinalIgnoreCase);
            await Assertions.Expect(phone.Locator(".message.assistant")).ToContainTextAsync("Add a note (Shop)");
            await ShotAsync(phone, "hive-real-assistant-phone");

            // One that cannot see says so before anything is sent. One that can is shown the phone's pictures, and the second time the first one goes as its id only.
            await phone.Locator("#add-files").SetInputFilesAsync(await DrawnPicture.OfAsync(phone, "red"));
            await phone.Locator("#composer").FillAsync("What is this?");
            await Assertions.Expect(phone.Locator("#cannot-see strong")).ToHaveTextAsync("Rex can't see pictures");
            await Assertions.Expect(phone.Locator("#send")).ToBeDisabledAsync();
            await ShotAsync(phone, "hive-real-blind-phone");
            await phone.EvaluateAsync("location.hash = '#/assistants'");
            await phone.Locator("#lent [data-assistant=Iris] button").ClickAsync();
            foreach (var (color, count) in new[] { ("red", 1), ("blue", 2) })
            {
                await phone.Locator("#add-files").SetInputFilesAsync(await DrawnPicture.OfAsync(phone, color));
                await Assertions.Expect(phone.Locator("#attached img")).ToHaveCountAsync(1);
                await phone.Locator("#composer").FillAsync("What color is the circle in this picture? Answer with one word.");
                var looking = Stopwatch.StartNew();
                await phone.Locator("#composer").PressAsync("Enter");
                await Assertions.Expect(phone.Locator(".message.assistant:not(.writing) .prose")).ToHaveCountAsync(count, new() { Timeout = 180_000 });
                await Assertions.Expect(phone.Locator("#again")).ToBeVisibleAsync(Slow);
                await Assertions.Expect(phone.Locator(".message.assistant .prose").Last).ToContainTextAsync(new Regex(color, RegexOptions.IgnoreCase));
                lock (said) said.Add($"Iris: {color} after {looking.Elapsed.TotalSeconds:0.0} s");
            }
            await Assertions.Expect(phone.Locator("#unseen, #chat-error")).ToHaveCountAsync(0);
            await ShotAsync(phone, "hive-real-seen-phone");

            // An assistant of the phone reads a web page. A browser cannot, so this computer does it, and the phone's user is asked.
            await phone.EvaluateAsync("location.hash = '#/assistants/new'");
            await phone.Locator("#assistant-name").FillAsync("Ada");
            await phone.Locator("#assistant textarea").First.FillAsync("Use your tools. Answer in one sentence.");
            await phone.Locator("#temperature").FillAsync("0");
            await phone.Locator($"#assistant-tools input[value={WebPage.Name}]").CheckAsync();
            await phone.Locator("#assistant-save").ClickAsync();
            await phone.GetByRole(AriaRole.Button, new() { Name = "Chat with Ada" }).ClickAsync();
            await phone.Locator("#model").SelectOptionAsync(new SelectOptionValue { Label = asked });
            await phone.Locator("#composer").FillAsync("When does the ferry leave? Look at https://ferries.example.com/times");
            await phone.Locator("#composer").PressAsync("Enter");
            await Assertions.Expect(phone.Locator("#may-it")).ToContainTextAsync($"{Environment.MachineName} does it for this device.", new() { Timeout = 180_000 });
            lock (pages.Asked) Assert.Empty(pages.Asked);
            await ShotAsync(phone, "hive-real-page-asks-phone");
            await phone.Locator("#allow").ClickAsync();
            await Assertions.Expect(phone.Locator("#again")).ToBeVisibleAsync(Slow);
            await Assertions.Expect(phone.Locator(".message.assistant > .prose").Last).ToContainTextAsync("7:45");
            await Assertions.Expect(phone.Locator(".sources a").First).ToHaveTextAsync("Ferries");
            lock (pages.Asked) Assert.NotEmpty(pages.Asked);
            await ShotAsync(phone, "hive-real-page-phone");
            await window.Locator("#lend-assistants").UncheckAsync(); // then nobody reads for the phone
            await phone.EvaluateAsync("location.hash = '#/assistants'");
            await phone.GetByRole(AriaRole.Link, new() { Name = "Edit Ada" }).ClickAsync();
            await Assertions.Expect(phone.Locator("#assistant-tools .tick", new() { HasText = "Web reader" })).ToContainTextAsync("Unavailable", new() { Timeout = 30_000 });
            Assert.DoesNotContain(said, line => line.Contains(": error: "));

            // The page always waits for news of the hive. The app does not wait for that when it ends.
            var clock = Stopwatch.StartNew();
            await server.DisposeAsync();
            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 5);
        }
        catch (Exception ex)
        {
            string story;
            lock (said) lock (log) story = $"{string.Join('\n', said.TakeLast(40))}\n--- app\n{string.Join('\n', log.TakeLast(30))}";
            throw new Exception($"{ex.Message}\n---\n{story}", ex);
        }
        finally
        {
            await server.DisposeAsync();
            await hive.DisposeAsync();
            await assistants.DisposeAsync();
            await models.DisposeAsync();
            await SwarmKey.DeleteAsync(new DotNetCrypto(), HiveHost.KeyFor(data.Path));
            Directory.Delete(folder, recursive: true);
        }
    }
}
