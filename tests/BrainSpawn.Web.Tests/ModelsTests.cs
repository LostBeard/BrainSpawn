using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Finding models on the real Hugging Face, and a real one of less than 1 MB that comes from there.</summary>
public class ModelsTests(Site site) : IClassFixture<Site>
{
    const string Many = "mradermacher/TinyStories-656K-GGUF"; // the same model in 13 formats

    // SwiftShader never gets done with compiling FloorGroupImpl, a shader of the fast engine (measured 12-23: not in 45 s, alone in an empty page; a real chip needs
    // no time for it). So the emulated chip chats with a file that the other engine reads, and BRAINSPAWN_GPU=real with one for the fast engine.
    static readonly (string Repo, string Format, string Title, string Words) Small = Environment.GetEnvironmentVariable("BRAINSPAWN_GPU") == "real"
        ? (Many, "Q8_0", "TinyStories-656K Q8_0", "TinyStories-656K") : ("ggml-org/test-model-stories260K", "F32", "test-model-stories260K F32", "test-model-stories260K");
    static readonly string Name = $"hf.co/{Small.Repo}:{Small.Format}";

    static async Task<ILocator> SearchAsync(AppRig app, string words)
    {
        await app.Page.Locator("#search").FillAsync(words);
        await app.Page.Locator("#search").PressAsync("Enter");
        var results = app.Page.Locator("#results");
        await Assertions.Expect(results).ToBeVisibleAsync(new() { Timeout = 20_000 });
        return results;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_model_is_found_downloaded_and_chats_and_is_still_known_after_a_reload(bool phone)
    {
        var kind = phone ? "phone" : "desktop";
        await using var app = await AppRig.OpenAsync(site, "models", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        await app.ShotAsync($"models-{kind}");
        var results = await SearchAsync(app, Small.Words);
        await app.ShotAsync($"models-search-{kind}");
        var found = results.Locator($"[data-repo='{Small.Repo}']");
        await found.GetByRole(AriaRole.Button, new() { Name = "Choose" }).ClickAsync();
        var file = found.Locator($"[data-model='{Name}']");
        await file.GetByRole(AriaRole.Button, new() { Name = "Download" }).ClickAsync();
        await Assertions.Expect(file).ToHaveAttributeAsync("data-here", "yes", new() { Timeout = 60_000 });
        await file.GetByRole(AriaRole.Button, new() { Name = "Use" }).ClickAsync();
        await Assertions.Expect(file).ToContainTextAsync("In use");

        await app.Page.Locator("#search-close").ClickAsync();
        var added = app.Page.Locator($"#added-models [data-model='{Name}']");
        await Assertions.Expect(added).ToContainTextAsync(Small.Title);
        await app.ShotAsync($"models-added-{kind}");

        // Another tab knows it at once, and what that one adds does not push it out.
        var other = await app.Context.NewPageAsync();
        await other.GotoAsync(app.Url + "#/models");
        await Assertions.Expect(other.Locator($"#added-models [data-model='{Name}'][data-here='yes']")).ToBeVisibleAsync(new() { Timeout = 60_000 });
        await other.Locator("#search").FillAsync("TinyStories-656K");
        await other.Locator("#search").PressAsync("Enter");
        var theirs = other.Locator($"[data-repo='{Many}']");
        await theirs.GetByRole(AriaRole.Button, new() { Name = "Choose" }).ClickAsync(new() { Timeout = 20_000 });
        await theirs.Locator("[data-model$=':Q4_K_M']").GetByRole(AriaRole.Button, new() { Name = "Download" }).ClickAsync(new() { Timeout = 20_000 });
        await Assertions.Expect(app.Page.Locator("#added-models [data-model][data-here='yes']")).ToHaveCountAsync(2, new() { Timeout = 30_000 });
        await app.Page.Locator("#added-models [data-model$=':Q4_K_M']").GetByRole(AriaRole.Button, new() { NameRegex = new("^Delete") }).ClickAsync();
        await other.CloseAsync();

        await app.Page.EvaluateAsync("location.hash = '#/'");
        await app.Page.AddInitScriptAsync("""
            const ask = GPU.prototype.requestAdapter; // as slow as on a slow device
            GPU.prototype.requestAdapter = async function (...how) { await new Promise(done => setTimeout(done, 1500)); return ask.apply(this, how); };
            const seen = window.modelsSeen = [];
            const look = () => { const model = document.querySelector('#model'); if (model && model.value !== seen.at(-1)) seen.push(model.value); requestAnimationFrame(look); };
            look();
            """);
        await app.ReloadAsync(); // the worker starts anew too, and has to be told of the model again
        await Assertions.Expect(app.Page.Locator("#model")).ToHaveValueAsync(Name);
        await app.Page.WaitForFunctionAsync("modelsSeen.at(-1) === document.querySelector('#model').value"); // it is written down with the next frame
        Assert.Equal([Name], (await app.Page.EvaluateAsync<string[]>("modelsSeen")).Where(m => m != "")); // never another one, not even for a moment
        await app.Page.Locator("#composer").FillAsync("Once upon a time");
        await app.Page.Locator("#composer").PressAsync("Enter");
        // It would babble for 2,048 tokens, most of a minute on the emulated chip. A beginning is enough.
        await app.Page.StopAsync(20);
        await Assertions.Expect(app.Page.Locator("#again")).ToBeVisibleAsync(new() { Timeout = 20_000 });
        await Assertions.Expect(app.Page.Locator("#consent")).ToHaveCountAsync(0); // the click on Download was the agreement
        await Assertions.Expect(app.Page.Locator(".message.assistant").Last).ToContainTextAsync(Small.Title);
        await app.ShotAsync($"models-chat-{kind}");

        await app.Page.EvaluateAsync("location.hash = '#/models'");
        await added.GetByRole(AriaRole.Button, new() { NameRegex = new("^Delete") }).ClickAsync();
        await Assertions.Expect(added).ToHaveCountAsync(0);
        await app.ReloadAsync();
        await app.Page.Locator("#models").WaitForAsync(); // a start may take a while on a busy machine
        await Assertions.Expect(app.Page.Locator("#added-models")).ToHaveCountAsync(0);
        app.AssertClean();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_files_of_a_model_are_offered_with_one_to_choose(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "models", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        var found = (await SearchAsync(app, "TinyStories-656K")).Locator($"[data-repo='{Many}']");
        await Assertions.Expect(found).ToContainTextAsync(new Regex(@"by mradermacher · \d{3} thousand parameters · needs about 1 MB of memory · chats of up to 380 words"));
        await found.GetByRole(AriaRole.Button, new() { Name = "Choose" }).ClickAsync();
        var files = found.Locator("[data-model]");
        await Assertions.Expect(files.First).ToHaveAttributeAsync("data-model", $"hf.co/{Many}:Q8_0", new() { Timeout = 20_000 });
        await Assertions.Expect(files.First).ToContainTextAsync("Good choice");
        await Assertions.Expect(found.GetByText("Good choice")).ToHaveCountAsync(1);
        await Assertions.Expect(found.Locator("[data-model$=':Q4_K_M']")).ToHaveCountAsync(1);
        await Assertions.Expect(found).ToContainTextAsync("that BrainSpawn cannot read yet");
        await Assertions.Expect(found.Locator("[data-model$=':Q2_K']")).ToHaveCountAsync(0);
        await found.EvaluateAsync("e => e.scrollIntoView()");
        await app.ShotAsync($"models-files-{(phone ? "phone" : "desktop")}");
        Assert.Equal(0, await app.Page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))"));
        app.AssertClean();
    }

    [Fact]
    public async Task A_download_shows_its_progress_and_can_be_stopped_and_continued()
    {
        await using var app = await AppRig.OpenAsync(site, "models");
        await app.GiveRoomAsync(2_000_000_000);
        var first = app.Page.Locator("#models .switch", new() { HasText = "SmolLM2 360M" });
        var second = app.Page.Locator("#models .switch", new() { HasText = "Story toy" });
        ILocator Button(ILocator row, string name) => row.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        await Button(first, "Download").ClickAsync();
        await Button(second, "Download").ClickAsync();
        await Assertions.Expect(second).ToContainTextAsync("Waits for the one before it");
        await Assertions.Expect(first.GetByRole(AriaRole.Status)).ToHaveTextAsync(new Regex(@"^[1-9]\d* of 386 MB"), new() { Timeout = 60_000 });
        await app.ShotAsync("models-downloading");
        await Button(first, "Stop").ClickAsync();
        await Assertions.Expect(first).ToHaveAttributeAsync("data-here", "part", new() { Timeout = 20_000 });
        await Assertions.Expect(second).ToHaveAttributeAsync("data-here", "yes", new() { Timeout = 60_000 }); // its turn
        await Button(first, "Continue").ClickAsync();
        await Assertions.Expect(first.GetByRole(AriaRole.Status)).ToHaveTextAsync(new Regex(@"^[1-9]\d* of 386 MB"), new() { Timeout = 60_000 });
        await Button(first, "Stop").ClickAsync();
        await first.GetByRole(AriaRole.Button, new() { NameRegex = new("^Delete") }).ClickAsync();
        await Assertions.Expect(first).ToHaveAttributeAsync("data-here", "no");
        app.AssertClean();
    }

    /// <summary>For a user who has no name to search for: what others download, with signs that say what works here.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_most_downloaded_are_shown_with_signs_and_can_be_filtered(bool phone)
    {
        var kind = phone ? "phone" : "desktop";
        await using var app = await AppRig.OpenAsync(site, "models", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        await Assertions.Expect(app.Page.Locator("#memory-unknown")).ToBeVisibleAsync(); // a browser does not tell
        await Assertions.Expect(app.Page.Locator("#models [data-fit]")).ToHaveCountAsync(0);
        await Assertions.Expect(app.Page.Locator("#models .switch", new() { HasText = "Qwen2.5 Coder 1.5B" })).ToContainTextAsync("1.1 GB, needs 1.3 GB of memory");
        await app.Page.Locator("#browse").ClickAsync();
        var results = app.Page.Locator("#results");
        await Assertions.Expect(results).ToBeVisibleAsync(new() { Timeout = 20_000 });
        await Assertions.Expect(app.Page.Locator("#results-title")).ToHaveTextAsync("Popular on Hugging Face, the most downloaded first");
        var (all, not) = (results.Locator("[data-repo]"), results.Locator("[data-works=No]"));
        ILocator Wish(string name) => app.Page.Locator("#wishes").GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        await Assertions.Expect(Wish("Works here")).ToHaveAttributeAsync("aria-pressed", "true");
        await Assertions.Expect(Wish("Fits")).ToHaveCountAsync(0); // nobody knows
        await Assertions.Expect(not).ToHaveCountAsync(0);
        await Assertions.Expect(app.Page.Locator("#not-yet")).ToContainTextAsync("that BrainSpawn cannot run yet");
        await app.ShotAsync($"models-browse-{kind}");
        async Task<int> CountAsync() => int.Parse((await app.Page.Locator("#result-count").InnerTextAsync()).Split(' ')[0]);
        var here = await CountAsync();
        Assert.True(here > 100, $"only {here}"); // it searches for each kind that works, not only for what is popular at the moment
        await Assertions.Expect(all).ToHaveCountAsync(40);
        await app.Page.Locator("#more-results").ClickAsync();
        await Assertions.Expect(all).ToHaveCountAsync(80);

        await Wish("Works here").ClickAsync(); // now the rest, too, which can be looked at and not downloaded
        await Assertions.Expect(not.First).ToHaveTextAsync("Does not work yet");
        Assert.True(await CountAsync() > here);
        await Assertions.Expect(results.Locator("[data-repo]:has([data-works=No]) button")).ToHaveCountAsync(0);
        await Assertions.Expect(app.Page.Locator("#not-yet")).ToHaveCountAsync(0);
        await not.First.EvaluateAsync("e => e.scrollIntoView({ block: 'center' })");
        await app.ShotAsync($"models-browse-all-{kind}");

        await Wish("Works here").ClickAsync();
        await Wish("Can think first").ClickAsync();
        await Assertions.Expect(results.Locator("[data-repo]:not(:has-text('can think first'))")).ToHaveCountAsync(0);
        Assert.InRange(await CountAsync(), 1, here - 1);
        await Wish("Can think first").ClickAsync();
        await Wish("Under 2 GB").ClickAsync(); // instead of "Fits", because a browser does not tell what fits
        Assert.InRange(await CountAsync(), 20, here - 1);
        Assert.DoesNotContain(await all.AllInnerTextsAsync(), text => !Regex.IsMatch(text, @"needs about (1\.\d GB|\d+ [MK]B) of memory"));
        await app.ShotAsync($"models-browse-small-{kind}");
        Assert.Equal(0, await app.Page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))"));
        await app.Page.Locator("#search-close").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#models")).ToBeVisibleAsync();
        app.AssertClean();
    }

    /// <summary>The hub looks into one file of a repository, and that can be a small helper of a large model.</summary>
    [Fact]
    public async Task A_helper_file_does_not_make_a_large_model_small()
    {
        await using var app = await AppRig.OpenAsync(site, "models");
        await app.Page.RouteAsync("https://huggingface.co/api/models?*", route => route.FulfillAsync(new()
        {
            ContentType = "application/json", Headers = new Dictionary<string, string> { ["Access-Control-Allow-Origin"] = "*" },
            Body = """[{"id":"someone/Qwen3-32B-MTP-GGUF","downloads":9,"likes":1,"gated":false,"pipeline_tag":"text-generation","gguf":{"architecture":"qwen3","context_length":40960,"total":1860000000}},{"id":"someone/Qwen3-1.7B-GGUF","downloads":8,"likes":1,"gated":false,"pipeline_tag":"text-generation","gguf":{"architecture":"qwen3","context_length":40960,"total":1720000000}}]""",
        }));
        await app.Page.Locator("#browse").ClickAsync();
        await Assertions.Expect(app.Page.Locator("[data-repo='someone/Qwen3-32B-MTP-GGUF']")).ToContainTextAsync("32 billion parameters");
        await Assertions.Expect(app.Page.Locator("[data-repo='someone/Qwen3-1.7B-GGUF']")).ToContainTextAsync("1.7 billion parameters");
        await app.Page.Locator("#wishes").GetByRole(AriaRole.Button, new() { Name = "Under 2 GB", Exact = true }).ClickAsync();
        await Assertions.Expect(app.Page.Locator("[data-repo]")).ToHaveCountAsync(1);
        await Assertions.Expect(app.Page.Locator("[data-repo='someone/Qwen3-1.7B-GGUF']")).ToBeVisibleAsync();
        app.AssertClean();
    }

    [Fact]
    public async Task Searches_say_what_they_leave_out_and_what_needs_an_account()
    {
        await using var app = await AppRig.OpenAsync(site, "models");
        var results = await SearchAsync(app, "google gemma 3 qat q4_0 gguf");
        await Assertions.Expect(results.GetByRole(AriaRole.Link, new() { Name = "Needs an account" }).First).ToBeVisibleAsync();
        await Assertions.Expect(results).ToContainTextAsync("Nobody has tried one of this kind (gemma3) and size with BrainSpawn yet.");
        await Assertions.Expect(results).ToContainTextAsync("For short chats so far.");
        await app.ShotAsync("models-search-gated");
        await SearchAsync(app, "qwen3 embedding gguf");
        await Assertions.Expect(app.Page.Locator(".page-body")).ToContainTextAsync("something else than chat");
        await app.Page.Locator("#search").FillAsync("no-such-model-has-ever-been-called-this-7f3a");
        await app.Page.Locator("#search-go").ClickAsync();
        await Assertions.Expect(app.Page.Locator(".page-body")).ToContainTextAsync("Nothing was found.");
        app.AssertClean();
    }
}
