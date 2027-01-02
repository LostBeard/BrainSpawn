using System.Text.Json;
using BrainSpawn.Brain;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>What a model gets of a file that is too long for it.</summary>
public class TextFileTests(ITestOutputHelper output)
{
    /// <summary>A long text that somebody wrote for people, and not for this test.</summary>
    internal static string Plan
    {
        get
        {
            var folder = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(folder, "tests", "texts", "plan.md"))) folder = Path.GetDirectoryName(folder) ?? throw new InvalidOperationException("tests/texts/plan.md is missing.");
            return Path.Combine(folder, "tests", "texts", "plan.md");
        }
    }

    static string Lines(int from, int count, string about) => string.Join('\n', Enumerable.Range(from, count).Select(i => $"Line {i} says something about {about}, and nothing else that anybody would look for."));

    [Fact]
    public async Task A_file_is_taken_apart_without_losing_a_word()
    {
        List<string> pages = ["The first page.\n\n  It has   two lines.", Lines(1, 40, "bread"), "", new string('x', 2000) + " " + string.Join(' ', Enumerable.Range(0, 400).Select(i => $"Sentence number {i} is here.")), "\U0001F40E" + string.Concat(Enumerable.Repeat("\U0001F40E", 900))];
        var all = new Passages(pages).All;
        Assert.Equal(Enumerable.Range(0, all.Count), all.Select(p => p.Place));
        Assert.All(all, p => Assert.InRange(p.Text.Length, 1, 750));
        Assert.Equal([1, 2, 4, 5], all.Select(p => p.Page).Distinct()); // the third page is empty
        static string Letters(IEnumerable<string> texts) => string.Concat(texts.SelectMany(t => t.Where(c => !char.IsWhiteSpace(c))));
        Assert.Equal(Letters(pages), Letters(all.Select(p => p.Text)));
        Assert.DoesNotContain(all, p => char.IsLowSurrogate(p.Text[0]) || char.IsHighSurrogate(p.Text[^1]));
        var pauses = 0;
        Assert.Equal(all, (await Passages.OfAsync(pages, () => ValueTask.CompletedTask)).All);
        Assert.Equal(["The first page.\nIt has two lines."], all.Where(p => p.Page == 1).Select(p => p.Text));
        Assert.All(all.Where(p => p.Page == 4).Skip(3).SkipLast(1), p => Assert.EndsWith("is here.", p.Text)); // where a sentence ends
        Assert.All(new Passages(["No pages here."]).All, p => Assert.Equal(0, p.Page));
        Assert.Empty(new Passages(["", " \n "]).All);
    }

    [Fact]
    public void A_question_finds_the_passage_that_answers_it()
    {
        var pages = Enumerable.Range(0, 60).Select(i => Lines(i * 10, 10, i % 2 == 0 ? "bread and butter" : "the harbour at night")).ToList();
        pages[17] += "\nThe tenant pays the invoices within fourteen days.";
        pages[41] += "\n\u5730\u9707\u4FDD\u967A\u306F\u5225\u306B\u5951\u7D04\u3057\u307E\u3059\u3002"; // "Earthquake insurance is a contract of its own."
        var file = new Passages(pages);
        int[] PagesOf(params string[] asked) => [.. file.Find(asked, 900).Select(p => p.Page)];
        Assert.Contains(18, PagesOf("When does the tenant have to pay?"));
        Assert.Contains(18, PagesOf("Until when is an invoice paid?")); // "invoice" is not a word there, "invoices" is
        Assert.Equal([42], PagesOf("\u5730\u9707\u4FDD\u967A\u306B\u3064\u3044\u3066")); // "About earthquake insurance"
        Assert.Equal([31], new Passages([.. Enumerable.Range(1, 60).Select(p => p == 31 ? "\u0915\u093F\u0930\u093E\u092F\u093E 900" : Lines(p, 3, "bread"))]).Find(["\u0915\u093F\u0930\u093E\u092F\u093E?"], 900).Select(p => p.Page)); // "rent" in Hindi, whose vowels are marks
        Assert.Contains(18, PagesOf("And if they do not?", "When does the tenant have to pay?")); // what was asked before helps
        var nothing = PagesOf("Summarize xyzzy");
        Assert.Equal(1, nothing[0]); // the beginning, and some from everywhere
        Assert.Contains(nothing, p => p > 20);

        // It gets nothing twice, and never more than there is room for.
        var first = file.Find(["When does the tenant have to pay?"], 900);
        Assert.Empty(file.Find(["When does the tenant have to pay?"], 900, first.Select(p => p.Place).ToHashSet()).Select(p => p.Place).Intersect(first.Select(p => p.Place)));
        foreach (var room in new[] { 0, 50, 300, 1000, 5000 })
            foreach (var asked in new[] { "tenant", "bread", "xyzzy" }) Assert.InRange(file.Find([asked], room).Sum(p => Gist.Tokens(p.Text)), 0, room);
        Assert.Empty(new Passages([]).Find(["anything"], 1000));
        Assert.Equal(Enumerable.Range(0, 7), new Passages([Lines(0, 60, "bread")]).Find(["xyzzy"], 100_000).Select(p => p.Place).Take(7)); // all of it, once each
    }

    [Fact]
    public void The_model_is_told_what_it_has_before_it()
    {
        var file = new TextFile("1", "The \"lease\".pdf", ["Rent: 900.", "Pets are allowed.\nDogs, too."]);
        var all = new Passages(file.Pages).All;
        Assert.Equal("The user has added the file \"The 'lease'.pdf\" with 2 pages. This is all of it:\n\n[Page 1]\nRent: 900.\n\n[Page 2]\nPets are allowed.\nDogs, too.\n\n[End of the file]", Passages.Told(file, all, true));
        Assert.Equal("The user has added the file \"b.txt\". This is all of it:\n\nOne.\n\n[End of the file]", Passages.Told(new("3", "b.txt", ["One."]), new Passages(["One."]).All, true));
        Assert.Equal("The user has added the file \"a.txt\". It is long. These parts of it fit best to what the user writes:\n\nPets are allowed.\n\n[End of these parts]", Passages.Told(new("2", "a.txt", ["x"]), [new(0, 3, "Pets are allowed.")], false));
    }

    [Fact]
    public void Short_files_are_read_once_and_long_ones_with_each_question()
    {
        (TextFile, Passages) File(string id, params string[] pages) => (new(id, id + ".txt", [.. pages]), new(pages));
        var (small, long1, long2) = (File("small", "The code of the door is 4711."), File("long1", [.. Enumerable.Range(0, 80).Select(i => Lines(i * 10, 10, i == 40 ? "zebras" : "bread"))]), File("long2", string.Join('\n', Enumerable.Range(0, 80).Select(i => Lines(i * 10, 10, i == 40 ? "zebras" : "butter")))));
        var files = new[] { long1, small, long2 };
        var first = FileRead.For(files, ["Where are the zebras?"], 1300, []);
        Assert.Equal(["long1", "small", "long2"], first.Select(r => r.File)); // in the order in which the user has added them
        Assert.InRange(first.Sum(r => Gist.Tokens(r.Text)), 600, 1300);
        Assert.Null(first[1].Places);
        Assert.Contains("4711", first[1].Text);
        Assert.Contains("zebras", first[0].Text);
        Assert.Equal([41], first[0].Pages);
        Assert.Equal("Read all of small.txt", first[1].InShort());
        Assert.StartsWith("Read a part of long1.txt, page 41", (first[0] with { Places = [3] }).InShort());
        Assert.Equal("Read 3 parts of a.pdf, pages 2, 7 and 8", new FileRead("1", "a.pdf", "", [1, 2, 3], [2, 7, 8]).InShort());
        Assert.Equal("Read 9 parts of a.pdf, from page 1 to 9", new FileRead("1", "a.pdf", "", [.. Enumerable.Range(0, 9)], [.. Enumerable.Range(1, 9)]).InShort());
        Assert.Equal("Read 2 parts of a.txt", new FileRead("1", "a.txt", "", [1, 2]).InShort());
        Assert.Equal("Read a part of a.xlsx, sheet Costs", new FileRead("1", "a.xlsx", "", [1], [2], ["Costs"]).InShort());
        Assert.Equal("Read 3 parts of a.xlsx, sheets Costs and Rent", new FileRead("1", "a.xlsx", "", [1, 2, 3], [2, 3], ["Costs", "Rent"]).InShort());
        Assert.Equal("Read 5 parts of a.xlsx, from 5 sheets", new FileRead("1", "a.xlsx", "", [1, 2, 3, 4, 5], [1, 2, 3, 4, 5], ["A", "B", "C", "D", "E"]).InShort());
        Assert.Contains("zebras", first[2].Text);
        Assert.Null(first[2].Pages); // it has none

        // The same question once more: what it has already does not come again, and for the short one there is nothing new.
        var second = FileRead.For(files, ["Where are the zebras?"], 1300, first);
        Assert.DoesNotContain(second, r => r.File == "small");
        Assert.All(second, r => Assert.Empty(r.Places!.Intersect(first.Single(f => f.File == r.File).Places!)));
        // With the chat shortened, nothing is known any more.
        Assert.Equal(first.Select(r => r.Text), FileRead.For(files, ["Where are the zebras?"], 1300, []).Select(r => r.Text));
        // A model that reads more gets a file as a whole.
        Assert.All(FileRead.For(files, ["Where are the zebras?"], 100_000, []), r => Assert.Null(r.Places));
        foreach (var room in new[] { -500, 0, 40, 200, 700 }) Assert.InRange(FileRead.For(files, ["Where are the zebras?"], room, []).Sum(r => Gist.Tokens(r.Text)), 0, Math.Max(0, room));
        Assert.Empty(FileRead.For([File("empty", "")], ["What is this?"], 1300, []));
    }

    /// <summary>What stands in the middle of a long table says little without the titles of its columns.</summary>
    [Fact]
    public void Parts_of_a_table_come_with_the_titles_of_its_columns()
    {
        string Table(string titles, string between) => titles + "\n" + string.Join('\n', Enumerable.Range(1, 300).Select(i => string.Join(between, $"Customer{i}", $"Town{i}", $"{i * 7}")));
        var file = new TextFile("1", "sales.xlsx", ["Notes\nNothing here", "Sales of the year\n" + Table("Name | Town | Boxes", " | ")], Sheets: ["Notes", "Sales"]);
        var passages = new Passages(file.Pages, file.HasTables);
        var read = Assert.Single(FileRead.For([(file, passages)], ["How many boxes did Customer200 take?"], 400, []));
        Assert.StartsWith("The user has added the file \"sales.xlsx\" with 2 sheets. It is long. These parts of it fit best to what the user writes:\n\n[Sheet \"Sales\"]\n", read.Text);
        Assert.Contains("Customer200 | Town200 | 1400\n", read.Text);
        Assert.Equal(2, read.Text.Split("Name | Town | Boxes\n").Length); // once, however many parts there are
        Assert.True(read.Text.IndexOf("Boxes", StringComparison.Ordinal) < read.Text.IndexOf("Customer200", StringComparison.Ordinal));
        Assert.InRange(Gist.Tokens(read.Text), 100, 400);
        Assert.Equal(["Sales"], read.Sheets);
        // The part with the titles has them already.
        Assert.Null(passages.All[1].Titles);
        Assert.All(passages.All.Skip(2), p => Assert.Equal("Name | Town | Boxes", p.Titles));

        // CSV files have no other sign of it than their name.
        foreach (var (name, between, shown) in new[] { ("a.csv", ",", ","), ("a.CSV", ";", ";"), ("a.tsv", "\t", " | ") })
        {
            file = new("2", name, [Table(string.Join(between, "Name", "Town", "Boxes"), between)]);
            read = Assert.Single(FileRead.For([(file, new(file.Pages, file.HasTables))], ["Customer200"], 400, []));
            Assert.Contains($"writes:\n\nName{shown}Town{shown}Boxes\n...\n", read.Text);
            Assert.Contains($"Customer200{shown}Town200{shown}1400", read.Text);
        }
        Assert.All(new Passages(["Dear Zo\u00EB,\n" + Table("Hello", ", ")]).All, p => Assert.Null(p.Titles)); // a letter
        Assert.All(new Passages([Table("1 | 2 | 3", " | ")], tables: true).All, p => Assert.Null(p.Titles)); // no titles there
        Assert.Equal("Item | 2025 | 2026", new Passages(["Item | 2025 | 2026\n" + Table("a | 1 | 2", " | ")], tables: true).All[^1].Titles);
    }

    [Fact]
    public void Lines_of_a_pdf_become_text()
    {
        static string Page(params string[] lines) => PdfText.Page(lines.Select(l => new PdfPiece(l, true)), Plain);
        static string Plain(string letters) => letters.Normalize(System.Text.NormalizationForm.FormKC);
        Assert.Equal("The tenant pays the\nrent. Well-\nKnown, and 3-\n4 days.", Page("The ten-", "ant pays the", "rent. Well-", "Known, and 3-", "4 days."));
        Assert.Equal("A line of two pieces", PdfText.Page([new("A line ", false), new("of two", false), new(null, false), new(" pie\u00ADces", true), new("", true)], Plain));
        Assert.Equal("find \u0627\u0644\u0639\u0631\u0628\u064A\u0629, 5 m\u00B2", Page("\uFB01nd \uFE8D\uFEDF\uFECC\uFEAE\uFE91\uFEF4\uFE94, 5 m\u00B2"));
        Assert.Equal("", Page());
    }

    /// <summary>The numbers stand for what the real model gives (<see cref="FileWindowTests"/>): here it is about the order.</summary>
    [Fact]
    public void A_passage_that_means_the_same_is_found_without_a_common_word()
    {
        string Filler(int i) => string.Join(' ', Enumerable.Repeat($"The rent of flat {i} is paid by the tenant, and it is due on the first day.", 9));
        const string Answer = "Animals are not allowed.";
        string[] asked = ["Could she keep her dog?"];
        var file = new Passages([.. Enumerable.Range(1, 60).Select(i => i == 41 ? Answer : Filler(i))]);
        Assert.True(file.InEnglish);
        int At() => file.All.Single(p => p.Text == Answer).Place;
        Assert.DoesNotContain(file.Find(asked, 600), p => p.Text == Answer);
        Assert.DoesNotContain(file.Find(asked, 600, meant: [1, 0]), p => p.Text == Answer); // nothing was compared yet

        var all = file.Promising(asked, 60);
        Assert.Equal(Enumerable.Range(0, 60), all.Order());
        file.Learn(all, all.ConvertAll(i => i == At() ? new float[] { .9f, .1f } : [.1f, .9f]));
        Assert.Contains(file.Find(asked, 600, meant: [1, 0]), p => p.Text == Answer);
        Assert.DoesNotContain(file.Find(asked, 600, new HashSet<int> { At() }, [1, 0]), p => p.Text == Answer); // the model has it already
        Assert.Empty(file.Promising(asked, 60)); // each passage once
        Assert.Contains(file.Find(["Is the rent of flat 17 paid?"], 600, meant: [0, 1]), p => p.Text.Contains("flat 17 ")); // and what is said in the same words comes first still

        // Only files in English: the model that compares knows no other language.
        TextFile named = new("1", "lease.pdf", ["x", "y"]);
        Assert.Contains(FileRead.For([(named, file)], asked, 700, [], [1, 0])[0].Places!, p => p == At());
        var german = new Passages([.. Enumerable.Range(1, 60).Select(i => i == 41 ? "Tiere sind nicht erlaubt." : string.Join(' ', Enumerable.Repeat($"Die Miete der Wohnung {i} wird vom Mieter am ersten Tag bezahlt.", 9)))]);
        Assert.False(german.InEnglish);
        german.Learn([40], [[1, 0]]);
        Assert.DoesNotContain(FileRead.For([(named, german)], ["Darf sie ihren Hund behalten?"], 700, [], [1, 0])[0].Places!, p => p == 40);
    }

    /// <summary>As they are kept on the device: close to the real ones, and only for the same text and the same model.</summary>
    [Fact]
    public void What_was_compared_is_kept_and_taken_in_again()
    {
        static Passages Of(int pages) => new([.. Enumerable.Range(1, pages).Select(i => $"This is page {i} of the book.")]);
        var (chance, file) = (new Random(7), Of(50));
        Assert.Null(file.Meanings());
        float[] Meaning() { var one = Enumerable.Range(0, 384).Select(_ => (float)(chance.NextDouble() - .5)).ToArray(); var length = MathF.Sqrt(one.Sum(n => n * n)); return [.. one.Select(n => n / length)]; }
        List<int> places = [3, 40, 7];
        var (meanings, asked) = (places.ConvertAll(_ => Meaning()), Meaning());
        file.Learn(places, meanings);
        var kept = JsonSerializer.Deserialize<KeptMeanings>(JsonSerializer.Serialize(file.Meanings()))!;
        Assert.Equal([3, 7, 40], kept.Places);
        var again = Of(50);
        Assert.True(again.Learn(kept));
        Assert.Equal(3, again.Compared);
        Assert.DoesNotContain(again.Promising([], 50), places.Contains);
        Assert.Equal(file.Find(["Which page?"], 200, meant: asked), again.Find(["Which page?"], 200, meant: asked));
        var (read, one) = (Convert.FromBase64String(kept.Numbers).Skip(384).Take(384).Select(b => (float)(sbyte)b).ToArray(), meanings[2]); // of place 7
        var size = MathF.Sqrt(read.Sum(n => n * n));
        Assert.InRange(SkillChoice.Closeness([.. read.Select(n => n / size)], one), .9999, 1.0001);

        Assert.False(Of(51).Learn(kept));
        foreach (var bad in new[] { kept with { Model = "another" }, kept with { Places = [3, 7, 50] }, kept with { Places = [3, 7, -1] }, kept with { Places = [] }, kept with { Places = null! }, kept with { Numbers = "?" }, kept with { Numbers = null! }, kept with { Numbers = kept.Numbers[4..] } })
            Assert.False(Of(50).Learn(bad));
    }

    [Theory]
    [InlineData("How much is the rent?", true)]
    [InlineData("When was Warsaw's first stock exchange established?", true)]
    [InlineData("Was ist die Miete in Wien?", false)]
    [InlineData("¿Cuánto cuesta el alquiler?", false)]
    [InlineData("家賃はいくらですか", false)]
    [InlineData("4711", false)]
    [InlineData("", false)]
    public void English_is_told_from_other_languages(string text, bool english) => Assert.Equal(english, English.Is(text));

    /// <summary>Questions in other words than the text's, as people ask them, about this project's plan as it was on 2026-12-25. Measured, so that a change of the search shows whether it finds more or less.</summary>
    [Fact]
    public void Most_questions_about_a_real_text_find_their_answer()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var file = new Passages([File.ReadAllText(Plan)]);
        output.WriteLine($"{file.All.Count} passages, {file.Tokens} tokens, taken apart in {clock.ElapsedMilliseconds} ms");
        (string Asked, string Answer)[] questions =
        [
            ("Who is allowed to remove a device from the hive?", "Any owner can invite and remove devices"), ("What happens if the first device gets stolen or lost?", "the owner that removes it takes"),
            ("Which video model do you use and how big is it?", "LTX-Video 2B 0.9.8 distilled"), ("Which licence does the video model have?", "LTXV Open Weights License"),
            ("Where are chats and models saved when the app is uninstalled?", "User data lives outside the install folder"), ("How many characters of notes is an assistant told?", "all notes up to 2,400 characters"),
            ("Can the notes come from what the model answered?", "never from an answer"), ("Do phones keep running in the background?", "A phone also stops a page it moves to the background"),
            ("How does the app update itself?", "Velopack"), ("How is an update tested before a release?", "updates itself from one real GitHub Release"),
            ("Is it allowed to read the source code of Unsloth?", "public documentation only"), ("What does training need to be stopped and resumed?", "stop and save, resume"),
            ("How does somebody agree to the use of their voice?", "This is my own voice, and I agree"), ("How many tokens can a model read in a browser?", "4,096 tokens in a browser"),
            ("How are two owners who both took the first place told apart?", "no rule can tell the thief from the user"), ("What does the hive do when a device disappears while it answers?", "goes on where it stopped"),
        ];
        var found = 0;
        foreach (var (asked, answer) in questions)
        {
            var passages = file.Find([asked], Passages.Room(4096));
            var there = passages.Exists(p => p.Text.Contains(answer, StringComparison.OrdinalIgnoreCase));
            if (there) found++;
            output.WriteLine($"{(there ? "found " : "MISSED")} {passages.Count} passages for: {asked}");
        }
        output.WriteLine($"{found} of {questions.Length}");
        Assert.True(found >= 12, $"Only {found} of {questions.Length}.");
    }
}
