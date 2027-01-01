using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace BrainSpawn.Web.Tests;

/// <summary>Finding models on the real Hugging Face, and a real one of less than 1 MB that comes from there.</summary>
public class ModelsTests(Site site) : IClassFixture<Site>
{
    const string Many = "mradermacher/TinyStories-656K-GGUF"; // the same model in 13 formats

    // SwiftShader never gets done with compiling FloorGroupImpl, a shader of the fast engine (measured 12-23: not in 45 s, alone in an empty page; a real chip needs
    // no time for it). So the emulated chip chats with a file that the other engine reads, and BRAINSPAWN_GPU=real with one for the fast engine.
    static readonly (string Repo, string Format, string Title, string Words) Small = Environment.GetEnvironmentVariable("BRAINSPAWN_GPU") is "real" or "strong"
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
        await Assertions.Expect(file).ToContainTextAsync("Selected");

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
        await Assertions.Expect(found.Locator("[data-model$=':Q2_K']")).ToContainTextAsync("gives worse answers than the usual 4-bit version"); // all of its files can be read
        await Assertions.Expect(found.GetByText("that BrainSpawn can't read yet")).ToHaveCountAsync(0);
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
        await Assertions.Expect(second).ToContainTextAsync("Waiting for the previous one");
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
        await Assertions.Expect(app.Page.Locator("#models .switch", new() { HasText = "Qwen2.5 Coder 1.5B" })).ToContainTextAsync("1.1 GB, needs at least 1.3 GB of memory");
        await app.Page.Locator("#browse").ClickAsync();
        var results = app.Page.Locator("#results");
        await Assertions.Expect(results).ToBeVisibleAsync(new() { Timeout = 20_000 });
        await Assertions.Expect(app.Page.Locator("#results-title")).ToHaveTextAsync("Popular on Hugging Face");
        var (all, not) = (results.Locator("[data-repo]"), results.Locator("[data-works=No]"));
        ILocator Wish(string name) => app.Page.Locator("#wishes").GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
        await Assertions.Expect(Wish("Works here")).ToHaveAttributeAsync("aria-pressed", "true");
        await Assertions.Expect(Wish("Fits")).ToHaveCountAsync(0); // nobody knows
        await Assertions.Expect(not).ToHaveCountAsync(0);
        await Assertions.Expect(app.Page.Locator("#not-yet")).ToContainTextAsync("can't run in BrainSpawn yet");
        await app.ShotAsync($"models-browse-{kind}");
        async Task<int> CountAsync() => int.Parse((await app.Page.Locator("#result-count").InnerTextAsync()).Split(' ')[0]);
        var here = await CountAsync();
        Assert.True(here > 100, $"only {here}"); // it searches for each kind that works, not only for what is popular at the moment
        await Assertions.Expect(all).ToHaveCountAsync(40);
        await app.Page.Locator("#more-results").ClickAsync();
        await Assertions.Expect(all).ToHaveCountAsync(80);

        await Wish("Works here").ClickAsync(); // now the rest, too, which can be looked at and not downloaded
        await Assertions.Expect(not.First).ToHaveTextAsync("Doesn't work yet");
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
        await app.Page.Locator("#only-memory").SelectOptionAsync(new SelectOptionValue { Label = "Under 2 GB" }); // instead of "Fits", because a browser does not tell what fits
        Assert.InRange(await CountAsync(), 20, here - 1);
        Assert.DoesNotContain(await all.AllInnerTextsAsync(), text => !Regex.IsMatch(text, @"needs (about (1\.\d GB|\d+ [MK]B) of memory|at least (1\.\d GB|\d+ MB) of graphics memory and a lot of regular memory)")); // of a mixture of experts, the part on the graphics card counts
        await app.ShotAsync($"models-browse-small-{kind}");
        Assert.Equal(0, await app.Page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))"));
        await app.Page.Locator("#search-close").ClickAsync();
        await Assertions.Expect(app.Page.Locator("#models")).ToBeVisibleAsync();
        app.AssertClean();
    }

    /// <summary>Who is new here can watch what the hive does. Nothing of the film is loaded before that is wanted.</summary>
    [Fact]
    public async Task A_new_visitor_can_watch_the_film()
    {
        await using var app = await AppRig.OpenAsync(site, "");
        var asked = 0;
        app.Page.Request += (_, request) => { if (request.Url.EndsWith(".webm")) Interlocked.Increment(ref asked); };
        var button = app.Page.Locator("#show-film");
        await Assertions.Expect(button).ToBeVisibleAsync(new() { Timeout = 60_000 });
        Assert.Equal(0, asked);
        await button.ClickAsync();
        await app.Page.WaitForFunctionAsync("document.getElementById('film')?.currentTime > 0.5", null, new() { Timeout = 30_000 });
        Assert.True(asked > 0);
        Assert.InRange(await app.Page.EvaluateAsync<double>("document.getElementById('film').getBoundingClientRect().bottom - innerHeight"), -5000, 0); // it is seen whole
        await app.ShotAsync("home-film");
    }

    /// <summary>What one model did here tells how fast the others will be, before they are downloaded.</summary>
    [Fact]
    public async Task Models_say_how_fast_they_will_write()
    {
        await using var app = await AppRig.OpenAsync(site, "models");
        var (known, next) = (app.Page.Locator("[data-model='qwen3:0.6b-q8_0']"), app.Page.Locator("[data-model='qwen3:1.7b-q8_0']"));
        await Assertions.Expect(app.Page.Locator("#memory-unknown")).ToContainTextAsync("after your first answer");
        await Assertions.Expect(next).Not.ToContainTextAsync("words a second");
        await app.Page.EvaluateAsync("""localStorage.setItem('brainspawn.models.speeds', '[{"chip":"","model":"qwen3:0.6b-q8_0","bytes":639446688,"last":[18.3,9]}]')""");
        await app.Page.ReloadAsync();
        await Assertions.Expect(known).ToContainTextAsync("Wrote about 14 words a second on this device", new() { Timeout = 60_000 });
        await Assertions.Expect(next).ToContainTextAsync("Should write about 5 words a second, about as fast as you read");
        await Assertions.Expect(app.Page.Locator("#memory-unknown")).Not.ToContainTextAsync("after your first answer");
        await app.ShotAsync("models-pace");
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
        var (large, small) = (app.Page.Locator("[data-repo='someone/Qwen3-32B-MTP-GGUF']"), app.Page.Locator("[data-repo='someone/Qwen3-1.7B-GGUF']"));
        await Assertions.Expect(small).ToContainTextAsync("1.7 billion parameters");
        await Assertions.Expect(large).ToContainTextAsync("32 billion parameters");
        await Assertions.Expect(large).ToContainTextAsync("needs about 20.2 GB of memory");
        await Assertions.Expect(large.Locator("[data-fit]")).ToHaveCountAsync(0); // nobody knows how much there is
        await app.Page.Locator("#only-memory").SelectOptionAsync(new SelectOptionValue { Label = "Under 2 GB" });
        await Assertions.Expect(app.Page.Locator("[data-repo]")).ToHaveCountAsync(1);
        await Assertions.Expect(small).ToBeVisibleAsync();
        app.AssertClean();
    }

    /// <summary>Lore, 2026-12-28: whoever had added Qwen 4 with 0.3.7 saw it twice with 0.3.8, and could not delete it by the old name. Nothing of it is downloaded here.</summary>
    [Fact]
    public async Task A_model_that_was_added_before_it_came_onto_our_list_is_there_once()
    {
        const string Repo = "unsloth/Qwen4-35B-A3B-GGUF";
        await using var app = await AppRig.OpenAsync(site, "models");
        object Old(string name, string repo, string file) => new { Name = name, Title = "Added " + name[^7..], About = "", Bytes = 27_681_796_384, Repo = repo, File = file, CachePerToken = 22_784 };
        var saved = System.Text.Json.JsonSerializer.Serialize(new[]
        {
            Old($"hf.co/{Repo}:Q2_K_XL", Repo, "UD-Q2_K_XL/Qwen4-35B-A3B-UD-Q2_K_XL-00001-of-00002.gguf"), Old($"hf.co/{Repo}:another", Repo, "UD-Q4_K_XL/Qwen4-35B-A3B-UD-Q4_K_XL-00001-of-00002.gguf"), Old("hf.co/someone/other-GGUF:Q4_K_M", "someone/other-GGUF", "other-Q4_K_M.gguf"),
        });
        await app.Page.EvaluateAsync("([added, name]) => { localStorage.setItem('brainspawn.models.added', added); localStorage.setItem('brainspawn.model', name); }", new[] { saved, $"hf.co/{Repo}:Q2_K_XL" });
        await app.ReloadAsync();
        await Assertions.Expect(app.Page.Locator("#added-models [data-model]")).ToHaveCountAsync(1);
        await Assertions.Expect(app.Page.Locator("#added-models [data-model]")).ToHaveAttributeAsync("data-model", "hf.co/someone/other-GGUF:Q4_K_M");
        await Assertions.Expect(app.Page.Locator($"[data-model^='hf.co/{Repo}']")).ToHaveCountAsync(2);
        await app.Page.EvaluateAsync("location.hash = '#/'");
        await Assertions.Expect(app.Page.Locator("#model option:checked")).ToContainTextAsync("Qwen 4 35B, smaller version"); // chosen by its old name
        app.AssertClean();
    }

    /// <summary>TJ, 2026-12-28: larger screens are to be used, and phones are to work as well as before.</summary>
    [Theory]
    [InlineData(1920, 1000)]
    [InlineData(1280, 800)]
    [InlineData(1010, 651)]
    [InlineData(390, 780)]
    public async Task The_versions_of_a_model_are_beside_the_list_where_there_is_room(int width, int height)
    {
        await using var app = await AppRig.OpenAsync(site, "models", ColorScheme.Dark, width, height, width < 500);
        await app.Page.Locator("#models").WaitForAsync();
        await app.ShotAsync($"wide-models-{width}");
        var rows = await app.Page.Locator("#models > .switch").EvaluateAllAsync<double[]>("all => all.map(e => e.getBoundingClientRect().left)");
        Assert.Equal(width >= 1200 ? 2 : 1, rows.Distinct().Count());

        var repos = System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(1, 12).Select(i => new { id = $"someone/Model-{i}B-Instruct-GGUF", downloads = 1000 - i, likes = i, gated = false, pipeline_tag = "text-generation", gguf = new { architecture = "qwen3", context_length = 40960, total = i * 1_000_000_000L, chat_template = "<|im_start|>" } }));
        var files = System.Text.Json.JsonSerializer.Serialize(new[] { "Q2_K", "Q3_K_M", "Q4_K_M", "Q5_K_M", "Q6_K", "Q8_0" }.Select((q, i) => new { type = "file", path = $"model-{q}.gguf", size = 1_000_000_000L + i * 300_000_000L }));
        var free = new Dictionary<string, string> { ["Access-Control-Allow-Origin"] = "*" };
        await app.Page.RouteAsync("https://huggingface.co/**", route => route.AbortAsync());
        await app.Page.RouteAsync("https://huggingface.co/api/models?*", route => route.FulfillAsync(new() { ContentType = "application/json", Headers = free, Body = repos }));
        await app.Page.RouteAsync("https://huggingface.co/api/models/*/*/tree/**", route => route.FulfillAsync(new() { ContentType = "application/json", Headers = free, Body = files }));
        var results = await SearchAsync(app, "anything");
        await app.ShotAsync($"wide-found-{width}");
        var third = results.Locator("[data-repo='someone/Model-3B-Instruct-GGUF']");
        await third.GetByRole(AriaRole.Button, new() { Name = "Choose a version" }).ClickAsync();
        await Assertions.Expect(third.Locator(".files [data-model]")).ToHaveCountAsync(6, new() { Timeout = 20_000 });
        await app.ShotAsync($"wide-versions-{width}");
        var (row, pane) = ((await third.Locator("> .switch").BoundingBoxAsync())!, (await third.Locator(".files").BoundingBoxAsync())!);
        if (width >= 1200)
        {
            Assert.True(pane.X >= row.X + row.Width - 1, "beside it");
            Assert.True(pane.Y < row.Y, "it begins at the top, not at the row");
            await app.Page.Locator("main").EvaluateAsync("e => e.scrollTo(0, e.scrollHeight)");
            await Assertions.Expect(third.Locator(".files h3")).ToBeInViewportAsync(); // it stays while the list rolls
        }
        else Assert.True(pane.Y >= row.Y + row.Height - 1, "under it");
        Assert.Equal(0, await app.Page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))"));
    }

    /// <summary>TJ, 2026-12-28: there are too many models to do without filters and sorting.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_was_found_can_be_sorted_and_filtered(bool phone)
    {
        await using var app = await AppRig.OpenAsync(site, "models", phone ? ColorScheme.Light : ColorScheme.Dark, phone ? 390 : 1280, phone ? 780 : 860, phone);
        object Repo(string id, string kind, long parameters, int context, int downloads, int likes, string day) => new { id, downloads, likes, gated = false, pipeline_tag = "text-generation", lastModified = day + "T10:00:00.000Z",
            siblings = new[] { new { rfilename = "a-Q4_K_M.gguf" } }, gguf = new { architecture = kind, context_length = context, total = parameters, chat_template = "<|im_start|>" } };
        var body = System.Text.Json.JsonSerializer.Serialize(new[]
        {
            Repo("ada/Beta-1B-GGUF", "llama", 1_000_000_000, 8192, 500, 3, "2026-05-01"), Repo("ada/Delta-9B-GGUF", "qwen3", 9_000_000_000, 262_144, 400, 90, "2026-12-01"),
            Repo("bob/alpha-3B-GGUF", "llama", 3_000_000_000, 131_072, 300, 40, "2026-12-20"), Repo("bob/Gamma-30B-GGUF", "qwen3", 30_000_000_000, 40_960, 200, 7, "2025-01-31"),
        });
        await app.Page.RouteAsync("https://huggingface.co/api/models?*", route => route.FulfillAsync(new() { ContentType = "application/json", Headers = new Dictionary<string, string> { ["Access-Control-Allow-Origin"] = "*" }, Body = body }));
        var results = await SearchAsync(app, "anything");
        async Task AreAsync(params string[] names) => await Assertions.Expect(results.Locator("[data-repo] > .switch strong")).ToHaveTextAsync(names.Select(n => new Regex("^" + n)).ToArray());
        async Task ChooseAsync(string what, string label) => await app.Page.Locator("#" + what).SelectOptionAsync(new SelectOptionValue { Label = label });

        await AreAsync("Beta", "Delta", "alpha", "Gamma"); // the most downloaded first
        await ChooseAsync("sort", "Most liked");
        await AreAsync("Delta", "alpha", "Gamma", "Beta");
        await Assertions.Expect(results).ToContainTextAsync("90 likes");
        await ChooseAsync("sort", "Recently updated");
        await AreAsync("alpha", "Delta", "Beta", "Gamma");
        await Assertions.Expect(results).ToContainTextAsync("updated Dec 20, 2026");
        await app.ShotAsync($"models-sorted-{(phone ? "phone" : "desktop")}");
        await ChooseAsync("sort", "Smallest first");
        await AreAsync("Beta", "alpha", "Delta", "Gamma");
        await ChooseAsync("sort", "Largest first");
        await AreAsync("Gamma", "Delta", "alpha", "Beta");
        await ChooseAsync("sort", "Name");
        await AreAsync("alpha", "Beta", "Delta", "Gamma");

        await Assertions.Expect(app.Page.Locator("#show-all")).ToHaveCountAsync(0);
        await ChooseAsync("only-maker", "ada (2)");
        await AreAsync("Beta", "Delta");
        Assert.Equal(["Any", "Llama and similar (1)", "Qwen3 (1)"], await app.Page.Locator("#only-family option").AllInnerTextsAsync()); // only what this maker has
        await ChooseAsync("only-family", "Qwen3 (1)");
        await AreAsync("Delta");
        await app.Page.Locator("#show-all").ClickAsync();
        await AreAsync("alpha", "Beta", "Delta", "Gamma"); // sorted as before
        await Assertions.Expect(app.Page.Locator("#only-maker")).ToHaveValueAsync("");
        await ChooseAsync("only-maker", "bob (2)");
        await AreAsync("alpha", "Gamma");
        await ChooseAsync("only-maker", "Anyone");
        await AreAsync("alpha", "Beta", "Delta", "Gamma");
        await ChooseAsync("only-family", "Llama and similar (2)");
        await AreAsync("alpha", "Beta");
        await ChooseAsync("only-family", "Any");
        await AreAsync("alpha", "Beta", "Delta", "Gamma");
        await Assertions.Expect(app.Page.Locator("#show-all")).ToHaveCountAsync(0);
        await ChooseAsync("only-chat", "98,000 words or more");
        await AreAsync("alpha", "Delta");
        await ChooseAsync("only-memory", "2 to 4 GB");
        await AreAsync("alpha");
        await ChooseAsync("only-memory", "16 GB or more");
        await Assertions.Expect(app.Page.Locator("#none-wanted")).ToContainTextAsync("None of the 4 models found match your filters.");
        await ChooseAsync("only-chat", "Any");
        await AreAsync("Gamma");
        await ChooseAsync("only-memory", "Any");
        await AreAsync("alpha", "Beta", "Delta", "Gamma");
        await ChooseAsync("only-memory", "16 GB or more");
        await app.ShotAsync($"models-filtered-{(phone ? "phone" : "desktop")}");
        Assert.Equal(0, await app.Page.EvaluateAsync<int>("Math.max(...[document.documentElement, document.querySelector('main')].map(e => e.scrollWidth - e.clientWidth))"));
        app.AssertClean();
    }

    /// <summary>One repository, the same quantization in one piece and in two, and the same file name in two folders: as on Hugging Face (Qwen2.5-Coder 32B, Huihui-Qwen3.8 Flash).</summary>
    [Fact]
    public async Task Files_that_share_a_quantization_can_be_told_apart()
    {
        const string Repo = "someone/twice-GGUF";
        await using var app = await AppRig.OpenAsync(site, "models", ColorScheme.Light, 390, 780, true);
        await ImitateAsync(app, Repo, 800_000_000, ("twice-q8_0.gguf", 400_000_000), ("twice-q8_0-00001-of-00002.gguf", 210_000_000), ("twice-q8_0-00002-of-00002.gguf", 210_000_000), ("UD-Q4_K_M/twice-UD-Q4_K_M.gguf", 430_000_000), ("UD-Q4_K_M-V2/twice-UD-Q4_K_M.gguf", 440_000_000));
        var found = (await SearchAsync(app, "twice")).Locator($"[data-repo='{Repo}']");
        await found.GetByRole(AriaRole.Button, new() { Name = "Choose" }).ClickAsync();
        await Assertions.Expect(found.Locator("[data-model]")).ToHaveCountAsync(4, new() { Timeout = 20_000 });
        foreach (var (name, told) in new[] { ("Q8_0", "Q8_0"), ("twice-q8_0-00001-of-00002", "twice-q8_0 in 2 files"), ("UD-Q4_K_M/twice-UD-Q4_K_M", "UD-Q4_K_M/twice-UD-Q4_K_M"), ("UD-Q4_K_M-V2/twice-UD-Q4_K_M", "UD-Q4_K_M-V2/twice-UD-Q4_K_M") })
            await Assertions.Expect(found.Locator($"[data-model='hf.co/{Repo}:{name}'] strong")).ToContainTextAsync(told);
        await app.ShotAsync("models-twice-phone");
    }

    /// <summary>As at unsloth/gemma-4-E4B-it-GGUF on 2026-12-28: the smallest file was recommended, and it is no chat model.</summary>
    [Fact]
    public async Task What_only_helps_a_model_is_not_offered()
    {
        const string Repo = "someone/helped-GGUF";
        await using var app = await AppRig.OpenAsync(site, "models", ColorScheme.Light);
        await ImitateAsync(app, Repo, 800_000_000, ("MTP/mtp-helped-Q8_0.gguf", 99_000_000), ("MTP/mtp-helped-F16.gguf", 172_000_000), ("mmproj-F16.gguf", 190_000_000), ("helped-Q4_K_M.gguf", 480_000_000), ("helped-Q8_0.gguf", 850_000_000));
        var found = (await SearchAsync(app, "helped")).Locator($"[data-repo='{Repo}']");
        await found.GetByRole(AriaRole.Button, new() { Name = "Choose" }).ClickAsync();
        await Assertions.Expect(found.Locator("[data-model]")).ToHaveCountAsync(2, new() { Timeout = 20_000 });
        await Assertions.Expect(found).Not.ToContainTextAsync("mtp");
        await Assertions.Expect(found.Locator("[data-model]", new() { HasText = "Good choice" })).ToHaveCountAsync(1);
        await app.ShotAsync("models-without-helpers");
    }

    /// <summary>On the real Hugging Face. The first kilobytes of its files do not tell what has to be on the graphics card, and its size says 37 GB.</summary>
    [Fact]
    public async Task What_a_mixture_of_experts_needs_is_read_from_its_header()
    {
        const string Repo = "unsloth/Qwen4-35B-A3B-GGUF";
        await using var app = await AppRig.OpenAsync(site, "models", ColorScheme.Light);
        var found = (await SearchAsync(app, Repo)).Locator($"[data-repo='{Repo}']");
        await Assertions.Expect(found).ToContainTextAsync("needs at least 4.4 GB of graphics memory and a lot of regular memory", new() { Timeout = 20_000 });
        await Assertions.Expect(found.Locator("[data-works]").First).ToHaveAttributeAsync("data-works", "Checked");
        await Assertions.Expect(found.Locator("[data-fit]")).ToHaveCountAsync(0);
        await Assertions.Expect(found).Not.ToContainTextAsync("been tested");
        await found.GetByRole(AriaRole.Button, new() { Name = "Choose" }).ClickAsync();
        await Assertions.Expect(found.Locator("[data-model]").First).ToContainTextAsync("Working out how much memory it needs", new() { Timeout = 20_000 }); // and no wrong figure until then
        await Assertions.Expect(found.Locator("[data-model]", new() { HasText = "Good choice" })).ToHaveAttributeAsync("data-model", new Regex("Q4_K_XL$")); // the one we have tried
        await Assertions.Expect(found.Locator("[data-model]", new() { HasText = "Q4_K_XL" })).ToContainTextAsync(new Regex(@"needs at least 4\.\d GB of graphics memory plus \d\d\.\d GB of regular memory"), new() { Timeout = 60_000 });
        await found.Locator("[data-model]", new() { HasText = "Q4_K_XL" }).ScrollIntoViewIfNeededAsync();
        await app.ShotAsync("models-mixture");
    }

    /// <summary>A browser does not say how much memory there is. So the page says what a model needs, and nothing about whether it fits: Qwen 4 "may not fit" was wrong on a card with 12 GB (2026-12-28).</summary>
    [Fact]
    public async Task What_a_large_model_needs_is_told_in_a_browser_without_a_guess()
    {
        const string Repo = "someone/big-7B-GGUF";
        await using var app = await AppRig.OpenAsync(site, "models");
        await ImitateAsync(app, Repo, 7_000_000_000, ("big-7B-Q4_K_M.gguf", 4_300_000_000), ("big-7B-IQ3_XS.gguf", 3_150_000_000));
        await Assertions.Expect(app.Page.Locator("#memory-unknown")).ToContainTextAsync("compare it with what each model needs");
        var found = (await SearchAsync(app, "big")).Locator($"[data-repo='{Repo}']");
        await Assertions.Expect(found).ToContainTextAsync("needs about 5.0 GB of memory");
        await Assertions.Expect(found.Locator("[data-fit]")).ToHaveCountAsync(0);
        await found.GetByRole(AriaRole.Button, new() { Name = "Choose" }).ClickAsync();
        var (large, small) = (found.Locator($"[data-model='hf.co/{Repo}:Q4_K_M']"), found.Locator($"[data-model='hf.co/{Repo}:IQ3_XS']"));
        await Assertions.Expect(large.GetByRole(AriaRole.Button, new() { Name = "Download" })).ToBeEnabledAsync(new() { Timeout = 20_000 });
        await Assertions.Expect(found).Not.ToContainTextAsync("May not fit");
        await Assertions.Expect(found).Not.ToContainTextAsync("You can still try it");
        await Assertions.Expect(small.GetByRole(AriaRole.Button, new() { Name = "Download" })).ToBeVisibleAsync();
        await Assertions.Expect(small).ToContainTextAsync("worse answers than the usual 4-bit version");
        await Assertions.Expect(large).Not.ToContainTextAsync("worse answers");
        await app.ShotAsync("models-too-large");

        // None of its files is small enough: it is found all the same.
        await ImitateAsync(app, "someone/huge-70B-GGUF", 70_000_000_000, ("huge-70B-Q4_K_M.gguf", 42_000_000_000));
        await app.Page.Locator("#search").FillAsync("huge");
        await app.Page.Locator("#search").PressAsync("Enter");
        await Assertions.Expect(app.Page.Locator("[data-repo='someone/huge-70B-GGUF']")).ToContainTextAsync("needs about 43.4 GB of memory", new() { Timeout = 20_000 });
        await app.ShotAsync("models-too-much");
    }

    /// <summary>Only of an iPhone and an iPad it is known how much a page gets. There, a model that is too large freezes the page or is refused, after a download of almost 2 GB (real iPhones, 2027-01-01). The small one works.</summary>
    [Theory]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_7 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Mobile/15E148 Safari/604.1", 5, true)]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15", 5, true)] // an iPad says so
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15", 0, false)]
    public async Task An_iPhone_is_told_what_is_too_large_for_it(string browser, int fingers, bool told)
    {
        await using var app = await AppRig.OpenAsync(site, "models", ColorScheme.Light, told && browser.Contains("iPhone") ? 390 : 1280, 860);
        await app.Context.AddInitScriptAsync($"Object.defineProperty(Navigator.prototype, 'userAgent', {{ get: () => '{browser}' }}); Object.defineProperty(Navigator.prototype, 'maxTouchPoints', {{ get: () => {fingers} }});");
        await app.ReloadAsync();
        var (small, large) = (app.Page.Locator("[data-model='qwen3:0.6b-q8_0']").First, app.Page.Locator("[data-model='qwen3:1.7b-q8_0']").First);
        await Assertions.Expect(large).ToBeVisibleAsync();
        if (told) await Assertions.Expect(large).ToContainTextAsync("more memory than an iPhone or iPad gives a page");
        else await Assertions.Expect(large).Not.ToContainTextAsync("iPhone");
        await Assertions.Expect(small).Not.ToContainTextAsync("iPhone");
        await Assertions.Expect(large.GetByRole(AriaRole.Button, new() { Name = "Download" })).ToBeEnabledAsync(); // a warning forbids nothing
        await large.ScrollIntoViewIfNeededAsync();
        await app.ShotAsync($"models-apple-{fingers}-{(browser.Contains("iPhone") ? "phone" : "wide")}");
        app.AssertClean();
    }

    /// <summary>Hugging Face with one repository. Its files are only names and sizes.</summary>
    static async Task ImitateAsync(AppRig app, string repo, long parameters, params (string Name, long Size)[] files)
    {
        await app.GiveRoomAsync(20_000_000_000);
        Task Answer(IRoute route, object body) => route.FulfillAsync(new() { ContentType = "application/json", Headers = new Dictionary<string, string> { ["Access-Control-Allow-Origin"] = "*" }, Body = System.Text.Json.JsonSerializer.Serialize(body) });
        await app.Page.RouteAsync("https://huggingface.co/api/models?*", route => Answer(route, new[] { new { id = repo, downloads = 9, likes = 1, gated = false, pipeline_tag = "text-generation", siblings = files.Select(f => new { rfilename = f.Name }),
            gguf = new { architecture = "llama", context_length = 2048, total = parameters, chat_template = "<|im_start|>" } } }));
        await app.Page.RouteAsync($"https://huggingface.co/api/models/{repo}/tree/main*", route => Answer(route, files.Select(f => new { type = "file", path = f.Name, size = f.Size })));
        await app.Context.RouteAsync(new Regex($"/{repo}/resolve/"), route => route.FulfillAsync(new() { Status = 404, Headers = new Dictionary<string, string> { ["Access-Control-Allow-Origin"] = "*" } }));
    }

    /// <summary>Its kind is known, but its file asks for something that the engine does not do. Nothing but its start is read.</summary>
    [Fact]
    public async Task A_model_that_cannot_run_is_refused_before_its_download()
    {
        const string Repo = "someone/clamped-GGUF", File = "clamped-Q8_0.gguf";
        await using var app = await AppRig.OpenAsync(site, "models");
        await app.GiveRoomAsync(5_000_000_000);
        var file = Clamped();
        var asked = new List<string>();
        await app.Page.RouteAsync("https://huggingface.co/api/models?*", route => route.FulfillAsync(new()
        {
            ContentType = "application/json", Headers = new Dictionary<string, string> { ["Access-Control-Allow-Origin"] = "*" },
            Body = $$$"""[{"id":"{{{Repo}}}","downloads":9,"likes":1,"gated":false,"pipeline_tag":"text-generation","siblings":[{"rfilename":"{{{File}}}"}],"gguf":{"architecture":"llama","context_length":2048,"total":800000000,"chat_template":"<|im_start|>"}}]""",
        }));
        await app.Page.RouteAsync($"https://huggingface.co/api/models/{Repo}/tree/main*", route => route.FulfillAsync(new()
        {
            ContentType = "application/json", Headers = new Dictionary<string, string> { ["Access-Control-Allow-Origin"] = "*" },
            Body = $$"""[{"type":"file","path":"{{File}}","size":800000000}]""",
        }));
        await app.Context.RouteAsync(new Regex($"/{Repo}/resolve/"), route =>
        {
            lock (asked) asked.Add(route.Request.Headers.GetValueOrDefault("range") ?? route.Request.Method);
            var range = Regex.Match(route.Request.Headers.GetValueOrDefault("range") ?? "", @"(\d+)-(\d+)");
            var (from, to) = range.Success ? (int.Parse(range.Groups[1].Value), int.Parse(range.Groups[2].Value)) : (0, 1000);
            var part = new byte[to - from + 1]; // behind the start there are zeros
            if (from < file.Length) file.AsSpan(from, Math.Min(part.Length, file.Length - from)).CopyTo(part);
            return route.FulfillAsync(new()
            {
                Status = 206, BodyBytes = part,
                Headers = new Dictionary<string, string> { ["Access-Control-Allow-Origin"] = "*", ["Access-Control-Expose-Headers"] = "*", ["Content-Range"] = $"bytes {from}-{to}/800000000", ["Content-Type"] = "application/octet-stream" },
            });
        });
        var found = (await SearchAsync(app, "clamped")).Locator($"[data-repo='{Repo}']");
        await found.GetByRole(AriaRole.Button, new() { Name = "Choose" }).ClickAsync();
        var row = found.Locator("[data-model]");
        await Assertions.Expect(row).ToContainTextAsync("Good choice", new() { Timeout = 20_000 });
        await Assertions.Expect(found.Locator("[data-works]")).ToHaveAttributeAsync("data-works", "Checked");
        await row.GetByRole(AriaRole.Button, new() { Name = "Download" }).ClickAsync();
        await Assertions.Expect(row.GetByRole(AriaRole.Alert)).ToContainTextAsync("BrainSpawn can't run this model yet. Reason: the file sets llama.attention.clamp_kqv = 8", new() { Timeout = 20_000 });
        await Assertions.Expect(row).ToContainTextAsync("Doesn't work yet");
        await Assertions.Expect(row).Not.ToContainTextAsync("Good choice");
        await Assertions.Expect(found.Locator("[data-works]")).ToHaveAttributeAsync("data-works", "No");
        await Assertions.Expect(row.GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
        await Assertions.Expect(row).ToHaveAttributeAsync("data-here", "no");
        await app.ShotAsync("models-refused");
        Assert.InRange(asked.Count, 1, 6);
        app.AssertClean();

        // The start of a small llama whose attention is cut off at 8, which no part of the engine does.
        static byte[] Clamped()
        {
            var to = new MemoryStream();
            var w = new BinaryWriter(to);
            void Text(string s) { w.Write((ulong)s.Length); w.Write(System.Text.Encoding.UTF8.GetBytes(s)); }
            void Number(string key, uint n) { Text(key); w.Write(4u); w.Write(n); }
            void Real(string key, float n) { Text(key); w.Write(6u); w.Write(n); }
            void Word(string key, string s) { Text(key); w.Write(8u); Text(s); }
            w.Write("GGUF"u8); w.Write(3u); w.Write(1UL); w.Write(9UL);
            Word("general.architecture", "llama"); Number("llama.block_count", 1); Number("llama.context_length", 2048); Number("llama.embedding_length", 64); Number("llama.feed_forward_length", 128);
            Number("llama.attention.head_count", 4); Real("llama.attention.layer_norm_rms_epsilon", 1e-5f); Real("llama.attention.clamp_kqv", 8); Word("tokenizer.chat_template", "<|im_start|>");
            Text("token_embd.weight"); w.Write(2u); w.Write(64UL); w.Write(32UL); w.Write(0u); w.Write(0UL);
            return to.ToArray();
        }
    }

    [Fact]
    public async Task Searches_say_what_they_leave_out_and_what_needs_an_account()
    {
        await using var app = await AppRig.OpenAsync(site, "models");
        var results = await SearchAsync(app, "google gemma 3 qat q4_0 gguf");
        await Assertions.Expect(results.GetByRole(AriaRole.Link, new() { Name = "Needs an account" }).First).ToBeVisibleAsync();
        await Assertions.Expect(results).ToContainTextAsync("This type of model (gemma3) hasn't been tested in this size yet.");
        await app.ShotAsync("models-search-gated");
        await SearchAsync(app, "ollama run llama3.2:1b"); // on Hugging Face these are two words
        await Assertions.Expect(results.Locator("[data-repo*='lama-3.2-1B' i]").First).ToBeVisibleAsync();
        await Assertions.Expect(app.Page.Locator("#at-ollama")).ToHaveCountAsync(0); // its registry does not answer web pages
        await SearchAsync(app, "qwen3 0.6b gguf"); // chat models and those for searches have the same kind, and most makers of such files do not say what they are for
        await Assertions.Expect(app.Page.Locator(".page-body")).ToContainTextAsync("something else than chat");
        await Assertions.Expect(results.Locator("[data-repo*='rerank' i], [data-repo*='embedding' i]")).ToHaveCountAsync(0);
        foreach (var words in new[] { "qwen3 embedding gguf", "qwen3 reranker 0.6b gguf" })
        {
            await app.Page.Locator("#search").FillAsync(words);
            await app.Page.Locator("#search-go").ClickAsync();
            await Assertions.Expect(app.Page.Locator("#results-title")).ToContainTextAsync(words);
            await Assertions.Expect(app.Page.Locator(".page-body")).ToContainTextAsync("No chat models found.", new() { Timeout = 20_000 });
        }
        await app.Page.Locator("#search").FillAsync("no-such-model-has-ever-been-called-this-7f3a");
        await app.Page.Locator("#search-go").ClickAsync();
        await Assertions.Expect(app.Page.Locator(".page-body")).ToContainTextAsync("No models found.");
        app.AssertClean();
    }
}
