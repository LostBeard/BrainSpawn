using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BrainSpawn.Brain;
using BrainSpawn.Server;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>A small model answers what only somebody can who has worked with the whole table: 400 rows, of which it reads a few.</summary>
public class TableModelTests(ITestOutputHelper output)
{
    static string Model => Environment.GetEnvironmentVariable("BRAINSPAWN_MODEL") is { Length: > 0 } name ? name : "qwen3:0.6b-q8_0";

    [ModelsFact]
    public async Task A_small_model_works_with_a_whole_table()
    {
        var random = new Random(25);
        string Of(params string[] some) => some[random.Next(some.Length)];
        var orders = Enumerable.Range(0, 400).Select(i => (Day: new DateOnly(2026, 1, 1).AddDays(random.Next(240)), Customer: Of("Miller", "Rossi", "Dupont", "Hansen", "Novak", "Costa", "Smith and Sons", "Weber"), City: Of("Rome", "Oslo", "Paris", "Berlin", "Rome"),
            Product: Of("Chair", "Table", "Lamp", "Shelf"), Pieces: random.Next(1, 12), Cents: random.Next(500, 98_000))).OrderBy(o => o.Day).ToList();
        orders[211] = orders[211] with { Cents = 123_450, Customer = "Novak" }; // the largest one
        var text = new StringBuilder("Date,Customer,City,Product,Pieces,Amount\n");
        foreach (var o in orders) text.Append(CultureInfo.InvariantCulture, $"{o.Day:yyyy-MM-dd},{o.Customer},{o.City},{o.Product},{o.Pieces},{o.Cents / 100m:0.00}\n");
        string Money(IEnumerable<int> cents) => (cents.Sum() / 100m).ToString("0.##", CultureInfo.InvariantCulture);
        string Best<T>(Func<(DateOnly Day, string Customer, string City, string Product, int Pieces, int Cents), T> by) where T : notnull => orders.GroupBy(by).MaxBy(g => g.Sum(o => o.Cents))!.Key.ToString()!;

        (string Asked, string[] Right)[] questions =
        [
            ("What is the total of all amounts?", [Money(orders.Select(o => o.Cents))]),
            ("How much money did we make in Rome?", [Money(orders.Where(o => o.City == "Rome").Select(o => o.Cents))]),
            ("How many orders came from Oslo?", [$"{orders.Count(o => o.City == "Oslo")}"]),
            ("What was the largest order, and who was the customer?", ["1234.5", "Novak"]),
            ("Which city spent the most money?", [Best(o => o.City)]),
            ("What was the average amount of an order?", [(orders.Sum(o => o.Cents) / 100m / orders.Count).ToString("0.0", CultureInfo.InvariantCulture)]),
            ("How many chairs were sold? One order can have several pieces.", [$"{orders.Where(o => o.Product == "Chair").Sum(o => o.Pieces)}"]),
            ("How much was sold in March 2026?", [Money(orders.Where(o => o.Day.Month == 3).Select(o => o.Cents))]),
            ("How many different customers are there?", ["8"]),
            ("How many orders were above 900?", [$"{orders.Count(o => o.Cents > 90_000)}"]),
            ("Which product brought in the least money?", [orders.GroupBy(o => o.Product).MinBy(g => g.Sum(o => o.Cents))!.Key]),
            ("How much did Smith and Sons pay for lamps?", [Money(orders.Where(o => o is { Customer: "Smith and Sons", Product: "Lamp" }).Select(o => o.Cents))]),
        ];

        await AskAllAsync("orders", text.ToString(), questions);
    }

    /// <summary>
    /// The words of the tool were chosen with the questions above. These were written before that, about a table that is written as in Germany. Since 2026-12-28 they are no measure of unknown questions any more: that "count" is
    /// called as a tool of its own was found with them, and the tool understands it now. <see cref="A_small_model_works_with_a_table_that_nothing_was_tuned_for"/> has new ones.
    /// </summary>
    [ModelsFact]
    public async Task A_small_model_works_with_a_table_written_as_in_Germany()
    {
        var random = new Random(26);
        string Of(params string[] some) => some[random.Next(some.Length)];
        var german = CultureInfo.GetCultureInfo("de-DE");
        var entries = Enumerable.Range(0, 350).Select(i => (Day: new DateOnly(2026, 2, 1).AddDays(random.Next(200)), Who: Of("Anna", "Bob", "Clara", "David", "Emma", "Anna"), Project: Of("Bridge", "Tunnel", "Station", "Bridge"), Kind: Of("Planning", "Building", "Travel"),
            Quarters: random.Next(1, 36), Cents: random.Next(2_000, 250_000))).OrderBy(e => e.Day).ToList();
        entries[97] = entries[97] with { Cents = 310_075, Who = "Clara" };
        var text = new StringBuilder("Day;Employee;Project;Work;Hours;Cost\n");
        foreach (var e in entries) text.Append($"{e.Day:dd.MM.yyyy};{e.Who};{e.Project};{e.Kind};{(e.Quarters / 4m).ToString("0.##", german)};{(e.Cents / 100m).ToString("#,##0.00", german)} €\n");
        string Money(IEnumerable<int> cents) => (cents.Sum() / 100m).ToString("0.##", CultureInfo.InvariantCulture);
        string Hours(IEnumerable<int> quarters) => (quarters.Sum() / 4m).ToString("0.##", CultureInfo.InvariantCulture);
        await AskAllAsync("work", text.ToString(),
        [
            ("How much did everything cost together?", [Money(entries.Select(e => e.Cents))]),
            ("How many hours did Anna work?", [Hours(entries.Where(e => e.Who == "Anna").Select(e => e.Quarters))]),
            ("How much money went into the bridge?", [Money(entries.Where(e => e.Project == "Bridge").Select(e => e.Cents))]),
            ("Who worked the most hours?", [entries.GroupBy(e => e.Who).MaxBy(g => g.Sum(e => e.Quarters))!.Key]),
            ("Which project was the cheapest?", [entries.GroupBy(e => e.Project).MinBy(g => g.Sum(e => e.Cents))!.Key]),
            ("What was the most expensive single entry, and whose was it?", ["3100.75", "Clara"]),
            ("How many entries are there for the tunnel?", [$"{entries.Count(e => e.Project == "Tunnel")}"]),
            ("How many people worked on this?", ["5"]),
            ("How many hours were worked in May 2026?", [Hours(entries.Where(e => e.Day.Month == 5).Select(e => e.Quarters))]),
            ("What does an entry cost on average?", [(entries.Sum(e => e.Cents) / 100m / entries.Count).ToString("0.0", CultureInfo.InvariantCulture)]),
            ("How many entries cost less than 100 €?", [$"{entries.Count(e => e.Cents < 10_000)}"]),
            ("How many hours did Bob spend on planning?", [Hours(entries.Where(e => e is { Who: "Bob", Kind: "Planning" }).Select(e => e.Quarters))]),
        ]);
    }

    /// <summary>Written on 2026-12-28, after the last change of the tool and before any model had seen them. When something is changed because of an answer here, this needs new questions, too.</summary>
    [ModelsFact]
    public async Task A_small_model_works_with_a_table_that_nothing_was_tuned_for()
    {
        var random = new Random(27);
        string Of(params string[] some) => some[random.Next(some.Length)];
        var trips = Enumerable.Range(0, 300).Select(i => (Day: new DateOnly(2026, 3, 1).AddDays(random.Next(180)), Driver: Of("Lucy", "Omar", "Peter", "Lucy", "Nina"), Town: Of("Leeds", "York", "Hull", "Derby", "York"), Load: Of("Food", "Paper", "Glass"),
            Miles: random.Next(8, 240), Pence: random.Next(300, 9_000))).OrderBy(t => t.Day).ToList();
        trips[140] = trips[140] with { Miles = 412, Driver = "Omar" };
        var text = new StringBuilder("Date,Driver,Town,Load,Miles,Fuel cost\n");
        foreach (var t in trips) text.Append(CultureInfo.InvariantCulture, $"{t.Day:yyyy-MM-dd},{t.Driver},{t.Town},{t.Load},{t.Miles},£{t.Pence / 100m:0.00}\n");
        string Money(IEnumerable<int> pence) => (pence.Sum() / 100m).ToString("0.##", CultureInfo.InvariantCulture);
        await AskAllAsync("trips", text.ToString(),
        [
            ("How many miles were driven in total?", [$"{trips.Sum(t => t.Miles)}"]),
            ("How many trips went to Hull?", [$"{trips.Count(t => t.Town == "Hull")}"]),
            ("What did the fuel cost altogether?", [Money(trips.Select(t => t.Pence))]),
            ("How many miles did Nina drive?", [$"{trips.Where(t => t.Driver == "Nina").Sum(t => t.Miles)}"]),
            ("What was the longest trip, and who drove it?", ["412", "Omar"]),
            ("Which driver drove the most miles?", [trips.GroupBy(t => t.Driver).MaxBy(g => g.Sum(t => t.Miles))!.Key]),
            ("How long is a trip on average, in miles?", [(trips.Sum(t => t.Miles) / (decimal)trips.Count).ToString("0.0", CultureInfo.InvariantCulture)]),
            ("How many towns are there in the list?", ["4"]),
            ("What did we spend on fuel in June 2026?", [Money(trips.Where(t => t.Day.Month == 6).Select(t => t.Pence))]),
            ("How many trips were longer than 200 miles?", [$"{trips.Count(t => t.Miles > 200)}"]),
            ("Which load was carried the fewest times?", [trips.GroupBy(t => t.Load).MinBy(g => g.Count())!.Key]),
            ("How much fuel money did Peter need for trips to York?", [Money(trips.Where(t => t is { Driver: "Peter", Town: "York" }).Select(t => t.Pence))]),
        ]);
    }

    /// <summary>Whether an answer has a name, or a number as a whole one, written as in English or in German. A number without decimals has to be exactly that; with some, it may have more of them.</summary>
    static bool Says(string answer, string right)
    {
        if (!decimal.TryParse(right, CultureInfo.InvariantCulture, out var wanted)) return Regex.IsMatch(answer, $@"\b{Regex.Escape(right)}\b", RegexOptions.IgnoreCase);
        var off = right.IndexOf('.') is >= 0 and var point ? 0.5m / (decimal)Math.Pow(10, right.Length - point - 1) : 0;
        return Regex.Matches(answer, @"\d[\d.,]*\d|\d").Any(m => new[] { m.Value.Replace(",", ""), m.Value.Replace(".", "").Replace(',', '.') }
            .Any(written => decimal.TryParse(written, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var said) && Math.Abs(said - wanted) <= off));
    }

    /// <summary>From answers of 2026-12-28 that were marked wrong when they were right, and the other way round.</summary>
    [Theory]
    [InlineData("The most expensive single entry was 3.100,75 €, and it belongs to Clara.", "3100.75", true)]
    [InlineData("The total amount of money made in Rome is $82,925.64.", "82925.64", true)]
    [InlineData("Anna worked a total of 574.50 hours.", "574.5", true)]
    [InlineData("The average cost of an entry is approximately 1252.8045 €.", "1252.8", true)]
    [InlineData("There are 8 different customers.", "8", true)]
    [InlineData("The smallest is 20,44 €. After it: Day: 18.03.2026 | Hours: 1,75", "18", false)]
    [InlineData("She worked 8.75 hours in 2026.", "8", false)]
    [InlineData("There are 189 entries.", "18", false)]
    [InlineData("It was Joanna.", "Anna", false)]
    public void An_answer_is_marked_by_its_whole_numbers_and_names(string answer, string right, bool good) => Assert.Equal(good, Says(answer, right));

    async Task AskAllAsync(string name, string text, (string Asked, string[] Right)[] questions)
    {
        var folder = Directory.CreateTempSubdirectory("brainspawn-table-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, name + ".csv"), text);
            File.WriteAllText(Path.Combine(folder, name + ".txt"), text); // the same without the tool
            void Log(string line) { try { output.WriteLine(line); } catch (InvalidOperationException) { } } // the test is over
            await using var brain = new NativeBrain(ModelsFactAttribute.Folder!, Log, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE")) { LongestChat = 4096 };
            await using var server = await AppServer.StartAsync(WindowFactAttribute.Web!, new DataFolder(Path.Combine(folder, "data")), new ServerRig.Desktop(), brain: brain);
            using var playwright = await Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new() { Channel = "chromium" });
            var page = await (await browser.NewContextAsync(new() { ColorScheme = ColorScheme.Light, ViewportSize = new() { Width = 1280, Height = 860 } })).NewPageAsync();
            await page.GotoAsync(server.WindowAddress);
            await page.Locator(".shell").WaitForAsync(new() { Timeout = 60_000 });
            await page.Locator("#model").SelectOptionAsync(Model);
            // Always the likeliest word: with the default of 0.7 it was luck whether enough answers were right.
            await page.Locator("#chat-settings-button").ClickAsync();
            await page.Locator("#temperature").FillAsync("0");
            await page.Locator("#chat-settings-button").ClickAsync();

            var (with, without) = (0, 0);
            foreach (var (asked, right) in questions)
            {
                if (await AskAsync(asked, right, name + ".csv")) with++;
                if (asked == questions[1].Asked && Environment.GetEnvironmentVariable("BRAINSPAWN_SHOTS") is { Length: > 0 } shots) await page.ScreenshotAsync(new() { Path = Path.Combine(Directory.CreateDirectory(shots).FullName, $"table-{name}.png") });
                if (Environment.GetEnvironmentVariable("BRAINSPAWN_COMPARE") is { Length: > 0 } && await AskAsync(asked, right, name + ".txt")) without++;
            }
            output.WriteLine($"RIGHT: {name}, {Model} {with} of {questions.Length} with the tool, {without} without it");
            Assert.True(with >= 9, $"{with} of {questions.Length} right");

            async Task<bool> AskAsync(string question, string[] right, string file)
            {
                await page.GetByRole(AriaRole.Link, new() { Name = "New chat" }).Or(page.GetByRole(AriaRole.Button, new() { Name = "New chat" })).First.ClickAsync();
                await Assertions.Expect(page.Locator(".message")).ToHaveCountAsync(0);
                await page.Locator("#add-files").SetInputFilesAsync(Path.Combine(folder, file));
                await Assertions.Expect(page.Locator("#files .file:not(#reading-file)")).ToHaveCountAsync(1);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                await page.Locator("#composer").FillAsync(question);
                await page.Keyboard.PressAsync("Enter");
                await Assertions.Expect(page.Locator(".message.assistant:not(.writing) .under")).ToHaveCountAsync(1, new() { Timeout = 300_000 });
                await Assertions.Expect(page.Locator("#send")).ToHaveCountAsync(1, new() { Timeout = 300_000 });
                var answer = (await page.Locator(".message.assistant .prose").Last.InnerTextAsync()).Trim();
                var good = right.All(r => Says(answer, r));
                output.WriteLine($"{(good ? "right" : "WRONG")} {file}, {clock.Elapsed.TotalSeconds:0} s: {question} => {answer.ReplaceLineEndings(" ")}   [{string.Join(", ", right)}]");
                foreach (var step in await page.Locator(".message.assistant .step").AllTextContentsAsync()) output.WriteLine("      " + string.Join(' ', step.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
                return good;
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
