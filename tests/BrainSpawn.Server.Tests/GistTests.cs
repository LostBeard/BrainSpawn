using System.Text;
using BrainSpawn.Brain;
using BrainSpawn.Server;
using Microsoft.Playwright;
using SpawnDev.AI;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Chats that are longer than what their model can read at once.</summary>
public class GistTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(100, 500, 3, 0)] // 1,900 fit
    [InlineData(100, 500, 5, 0)] // 3,100 with the last question do not, but see below: 3,000 is what there is room for
    [InlineData(100, 500, 6, 10)] // the last two questions stay with what followed
    [InlineData(2000, 100, 3, 6)] // the question alone is more than is to stay: it stays, and nothing else
    [InlineData(5000, 100, 0, 0)] // there is nothing but the question
    public void What_is_left_out_ends_before_a_question(int question, int answer, int answered, int cut)
    {
        int[] sizes = [.. Enumerable.Range(0, answered).SelectMany(_ => new[] { question, answer }), question];
        if (answered == 5) sizes[0] = 0; // exactly as much as there is room for
        Assert.Equal(cut, Gist.Cut(sizes, 72, 4096, 1024, i => i % 2 == 0));
    }

    static List<GistLine> Chat(string opening, string answer, int rounds)
    {
        List<GistLine> said = [new("User", true, opening), new("Assistant", false, answer)];
        for (var i = 0; i < rounds; i++)
            said.AddRange([new("User", true, "What is this text about? Say it in one sentence.\n\n" + Texts[i % Texts.Length]), new("Assistant", false, $"It is about subject {i} of them. That is all there is to say.")]);
        return said;
    }

    /// <summary>What the user has stated about themselves is there word for word, after one long text and after fifty, in any language.</summary>
    [Theory]
    [InlineData("Hello! My name is Thorben. I am planning a birthday party for my daughter Mila, who turns seven on the 14th of March. She is allergic to walnuts. What do I need?", "My name is Thorben. I am planning a birthday party for my daughter Mila, who turns seven on the 14th of March. She is allergic to walnuts.")]
    [InlineData("Ich heisse Jonas und habe einen Hund namens Balu. Wir fahren am 12. August nach Schweden, und er darf kein Huhn fressen.", "Ich heisse Jonas und habe einen Hund namens Balu. Wir fahren am 12. August nach Schweden, und er darf kein Huhn fressen.")]
    [InlineData("我叫李明，我的女儿三月十四日满七岁。她对核桃过敏。我需要准备什么？", "我叫李明，我的女儿三月十四日满七岁。 她对核桃过敏。")]
    [InlineData("My server is called hermes, it runs Debian 12 at 192.168.4.20\nThe backups go to a disk called vault", "My server is called hermes, it runs Debian 12 at 192.168.4.20 The backups go to a disk called vault")]
    public void What_the_user_has_stated_stays_word_for_word(string opening, string kept)
    {
        foreach (var (rounds, context) in new[] { (1, 4096), (3, 2048), (50, 2048), (50, 32768) })
        {
            var gist = Gist.Of(Chat(opening, "Hello! I am glad to help you.", rounds), context);
            Assert.StartsWith("User: ", gist);
            Assert.Contains(kept, gist.Split('\n')[0]);
            Assert.InRange(Gist.Tokens(gist), 20, context / 8 + 6);
        }
    }

    [Fact]
    public void What_says_most_comes_before_the_rest_and_all_of_it_in_its_order()
    {
        List<GistLine> said = Chat("I write a crime novel.", "Who is the victim? Tell me more.", 6);
        said.InsertRange(6, [new("User", true, "Thanks!"), new("Ada", false, "You are welcome."), new("User", true, "The victim is the baker Otto Brandt."), new("Ada", false, "Noted: Otto Brandt.")]);
        var lines = Gist.Of(said, 960).Split('\n'); // room for 120 tokens
        Assert.Equal("User: I write a crime novel.", lines[0]);
        Assert.Contains("User: The victim is the baker Otto Brandt.", lines);
        output.WriteLine(string.Join('\n', lines));
        var last = Assert.Single(lines, l => l.StartsWith("Assistant: It is about subject 5 of them.")); // of the answers, the later ones first
        Assert.Contains("Ada: Noted: Otto Brandt.", lines);
        Assert.DoesNotContain(lines, l => l.Contains("Thanks!") || l.Contains("subject 0") || l.Contains("What is this text about") || l.Contains("diary")); // for these there was no room
        Assert.True(lines.ToList().IndexOf("User: The victim is the baker Otto Brandt.") < lines.ToList().IndexOf(last));

        var whole = Gist.Of(said[..2], 32768);
        Assert.Equal("User: I write a crime novel.\nAssistant: Who is the victim? Tell me more.", whole);
        Assert.Equal("", Gist.Of([new("User", true, " ")], 4096));
        Assert.Equal(240 + "User: ".Length, Gist.Of([new("User", true, new string('x', 100_000))], 4096).Length); // no end anywhere
    }

    /// <summary>What the user has said about themselves at the beginning is known at the end of a chat that no small model can read as a whole.</summary>
    [ModelsFact]
    public async Task What_was_said_at_the_beginning_of_a_long_chat_is_known_at_its_end()
    {
        Assert.True(WindowFactAttribute.Web is { } site && File.Exists(Path.Combine(site, "index.html")), "No web app in artifacts/web. Run tools/build-desktop.sh");
        var (folder, log) = (Directory.CreateTempSubdirectory("brainspawn-gist-").FullName, new System.Collections.Concurrent.ConcurrentQueue<string>());
        try
        {
            void Log(string line) { log.Enqueue(line); try { output.WriteLine(line); } catch (InvalidOperationException) { } } // the test is over
            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, Log, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE")) { LongestChat = 4096 };
            await using var server = await AppServer.StartAsync(WindowFactAttribute.Web!, new DataFolder(folder), new ServerRig.Desktop(), brain: brain);
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
            var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Light, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await page.Locator("#model").SelectOptionAsync("qwen3:0.6b-q8_0");
            // Always the likeliest word: with the default of 0.7 it was luck whether enough answers were right.
            await page.Locator("#chat-settings-button").ClickAsync();
            await page.Locator("#temperature").FillAsync("0");
            await page.Locator("#chat-settings-button").ClickAsync();

            await AskAsync("Hello! My name is Thorben. I am planning a birthday party for my daughter Mila, who turns seven on the 14th of March. She is allergic to walnuts.");
            for (var i = 0; i < Texts.Length; i++) await AskAsync($"What is this text about? Say it in one sentence.\n\n{Texts[i]}");
            await Assertions.Expect(page.Locator("#gist")).ToHaveCountAsync(1);
            output.WriteLine("GIST: " + await page.Locator("#gist .prose").TextContentAsync());
            Assert.Contains("allergic to walnuts", await page.Locator("#gist .prose").TextContentAsync());
            var answer = await AskAsync("Back to the party. What is my daughter's name, how old will she be, and what must not be in the cake?");
            await page.Locator("#gist summary").ClickAsync();
            await page.Locator("#gist").ScrollIntoViewIfNeededAsync();
            if (Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(Directory.CreateDirectory(shots).FullName, "gist.png") });
            Assert.Contains("Mila", answer);
            Assert.Matches("(?i)seven|7", answer);
            Assert.Contains("walnut", answer, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(log, l => l.Contains("conversation too long")); // the engine had nothing to leave out

            async Task<string> AskAsync(string question)
            {
                var (answers, slow) = (page.Locator(".message.assistant:not(.writing)"), 600_000f);
                var before = await answers.CountAsync();
                await page.Locator("#composer").FillAsync(question);
                await page.Keyboard.PressAsync("Enter");
                await Assertions.Expect(answers).ToHaveCountAsync(before + 1, new() { Timeout = slow });
                await Assertions.Expect(page.Locator("#send")).ToHaveCountAsync(1, new() { Timeout = slow });
                var answer = (await answers.Last.Locator(".prose").InnerTextAsync()).Trim();
                output.WriteLine($"{question[..Math.Min(90, question.Length)]} => {answer}");
                return answer;
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>About 700 tokens each.</summary>
    static readonly string[] Texts = [.. new[]
    {
        ("lighthouse", "The lighthouse stands on a rock two miles from the coast.", "Its lamp was first lit by a keeper who carried the oil up two hundred steps every evening.", "In winter the supply boat could not land for weeks, and the keepers lived on dried fish and hard bread.", "A storm once broke the glass, and they held blankets against the wind until morning.", "Since the lamp was made automatic, only sea birds live there, and once a year a painter comes."),
        ("bread", "Good bread needs flour, water, salt and time.", "The dough is folded and not beaten, so that the air stays in it.", "Overnight it rests in a cool room, and the taste grows while the baker sleeps.", "The oven has to be very hot at first, and a bowl of water in it keeps the crust soft until the loaf has risen.", "Whoever cuts the loaf while it is warm gets a sticky knife and the best slice."),
        ("trams", "The old tram line climbs from the harbour to the upper town.", "Its cars have wooden benches, brass handles and a bell that is rung by foot.", "At the steepest corner the driver throws sand on the rails, or the wheels would slip.", "Tourists hang out of the windows with their cameras, while those who live there read the paper.", "A new line was planned under the hill, but the town voted for the old one."),
        ("bees", "A bee colony in summer has about fifty thousand bees.", "The scouts dance on the comb to tell the others where the flowers are.", "When it gets too hot, some of them stand at the entrance and fan with their wings.", "In autumn the drones are thrown out, and the rest sit close together around the queen until spring.", "A beekeeper takes only a part of the honey, and gives sugar water for it."),
        ("glaciers", "A glacier is snow that has become ice under its own weight.", "It flows downhill, a hand's breadth a day, and grinds the rock beneath it to flour.", "Climbers rope themselves together, because snow hides the cracks.", "In summer the melt water runs through blue tunnels and comes out milky at the end.", "Old photographs show ice where there are meadows with cows today."),
    }.Select(t =>
    {
        string[] lines = [t.Item2, t.Item3, t.Item4, t.Item5, t.Item6];
        return string.Join(" ", Enumerable.Range(0, 7).SelectMany(round => lines.Select(l => round == 0 ? l : $"In the {(new[] { "second", "third", "fourth", "fifth", "sixth", "seventh" })[round - 1]} year of the {t.Item1} diary it says: {char.ToLower(l[0])}{l[1..]}")));
    })];
}
