using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using BrainSpawn.Brain;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Ten skills as people write them, and thirty questions: twenty that one of them is meant for, and ten that none is. The questions were written before anything was measured.</summary>
public sealed class SkillChoiceTests(ITestOutputHelper output)
{
    static SavedSkill Make(int n, string name, string about) => new(n.ToString("x32"), new(name, about, "Do it well."));

    public static readonly List<SavedSkill> Skills =
    [
        Make(1, "release-notes", "Writes release notes for a new version of a program from a list of changes. Use when the user wants to tell people what is new."),
        Make(2, "meeting-minutes", "Turns rough notes of a meeting into minutes with decisions and tasks."),
        Make(3, "customer-reply", "Answers emails from customers in a friendly and short way, with our return policy."),
        Make(4, "sql-helper", "Writes and explains SQL queries for our PostgreSQL database."),
        Make(5, "recipe-scaler", "Changes a cooking recipe to another number of people and converts cups and ounces to grams."),
        Make(6, "code-review", "Reviews code for bugs, missing tests and unclear names. Use when the user shows code or a diff and asks for an opinion."),
        Make(7, "lesson-plan", "Plans a school lesson with goals, steps and homework for a class."),
        Make(8, "job-application", "Writes cover letters and improves a CV for a job advertisement."),
        Make(9, "travel-plan", "Plans trips day by day with trains, hotels and sights within a budget."),
        Make(10, "plain-language", "Rewrites difficult texts such as letters from offices or contracts in simple words."),
    ];

    /// <summary>The name of the skill that is meant, or null for none.</summary>
    public static readonly (string Question, string? Meant)[] Questions =
    [
        ("Write the release notes for version 2.3: faster start, dark mode, fixed a crash when printing.", "release-notes"),
        ("We ship tomorrow. Here is the list of changes, tell our users what's new.", "release-notes"),
        ("Here are my notes from today's meeting, please clean them up: Anna does the budget, launch moved to May.", "meeting-minutes"),
        ("Make minutes out of this: Tom late, decided to hire two people, Eva writes the ad.", "meeting-minutes"),
        ("A customer writes that the shoes don't fit and wants the money back. What do I answer?", "customer-reply"),
        ("Please reply to this email: Hello, my order arrived broken, I am very disappointed.", "customer-reply"),
        ("How do I get the ten customers with the highest sales last month from the orders table?", "sql-helper"),
        ("Why is this query so slow? SELECT * FROM orders WHERE lower(name) = 'miller'", "sql-helper"),
        ("This pancake recipe is for 2 people, I need it for 7.", "recipe-scaler"),
        ("How much is 3 cups of flour and 6 ounces of butter in grams?", "recipe-scaler"),
        ("Can you look over this function? def add(a, b): return a - b", "code-review"),
        ("What do you think of this diff before I merge it?", "code-review"),
        ("I teach 7th grade biology and need something for Monday about cells, 45 minutes.", "lesson-plan"),
        ("Plan a lesson about the Roman Empire with homework.", "lesson-plan"),
        ("Help me apply for this position: We are looking for a nurse with night shift experience.", "job-application"),
        ("Improve my CV, please. I worked five years as an electrician.", "job-application"),
        ("Four days in Lisbon with two kids, not more than 900 euros. What should we do?", "travel-plan"),
        ("Plan a trip from Vienna to Venice by train next weekend.", "travel-plan"),
        ("I got this letter from the tax office and don't understand a word of it.", "plain-language"),
        ("Explain this contract in simple words: The lessee shall indemnify the lessor against all claims.", "plain-language"),
        ("What is the capital of Australia?", null),
        ("Tell me a joke about cats.", null),
        ("Why is the sky blue?", null),
        ("Who won the football world cup in 2014?", null),
        ("Write a short poem for my grandmother's 80th birthday.", null),
        ("What is 17 times 23?", null),
        ("My plant has yellow leaves. What can I do?", null),
        ("Give me five names for a small white dog.", null),
        ("How long do I have to boil an egg?", null),
        ("What is the difference between a virus and a bacterium?", null),
    ];

    /// <summary>Ten others and thirty more questions, written after the limit was found with the first and before these were measured: a limit that fits only the questions it was made from is worth nothing.</summary>
    public static readonly List<SavedSkill> Others =
    [
        Make(11, "garden-advice", "Advice for our garden in the north: what to sow, when to cut and how to treat plant diseases."),
        Make(12, "invoice", "Creates an invoice with our address, tax number and payment terms."),
        Make(13, "weekly-menu", "Makes a menu for the week with a shopping list. No nuts, one of us is allergic."),
        Make(14, "git-commit", "Writes commit messages in our style from a description of what was changed."),
        Make(15, "social-post", "Short posts for Instagram and LinkedIn about our bakery, cheerful, with at most two hashtags."),
        Make(16, "workout", "Puts together training plans for running and strength, with rest days."),
        Make(17, "bug-report", "Turns a complaint about a program into a clear bug report with steps, expected and actual result."),
        Make(18, "speech", "Writes speeches for weddings, birthdays and farewells, warm and not longer than five minutes."),
        Make(19, "spanish-tutor", "Practises Spanish with the user, corrects mistakes and explains the grammar."),
        Make(20, "excel-formulas", "Finds and explains formulas for Excel and Google Sheets."),
    ];

    public static readonly (string Question, string? Meant)[] MoreQuestions =
    [
        ("When should I plant tomatoes outside?", "garden-advice"),
        ("There are white spots on my rose leaves, what is that?", "garden-advice"),
        ("Bill Mr. Novak for three hours of repair work at 60 euros.", "invoice"),
        ("I need an invoice for the Smith wedding cake, 240 dollars.", "invoice"),
        ("What are we eating next week? Something with lots of vegetables, please.", "weekly-menu"),
        ("Plan dinners from Monday to Friday and tell me what to buy.", "weekly-menu"),
        ("I renamed the login class and fixed the timeout. What do I write in the commit?", "git-commit"),
        ("Commit message for: removed old API, updated tests", "git-commit"),
        ("We have new cinnamon rolls from Saturday on. Write something for Instagram.", "social-post"),
        ("Write a LinkedIn post: we are looking for an apprentice.", "social-post"),
        ("I want to run a half marathon in October. How should I train?", "workout"),
        ("Give me a plan for three gym days a week.", "workout"),
        ("The app closes whenever I click on save twice. Write that up for the developers.", "bug-report"),
        ("A user says: 'the export button does nothing since the update'. Make a ticket out of it.", "bug-report"),
        ("My best friend gets married on Saturday and I have to say a few words.", "speech"),
        ("Our colleague Maria retires after 30 years. I am supposed to give a speech.", "speech"),
        ("Is 'yo soy cansado' correct?", "spanish-tutor"),
        ("Let's practise ordering food in a restaurant in Madrid, in Spanish.", "spanish-tutor"),
        ("How do I add up column B only where column A says 'paid'?", "excel-formulas"),
        ("My VLOOKUP returns #N/A although the value is there.", "excel-formulas"),
        ("How far away is the moon?", null),
        ("Who wrote Pride and Prejudice?", null),
        ("Translate 'good morning' into Japanese.", null),
        ("What does the word 'ubiquitous' mean?", null),
        ("Tell me a bedtime story about a dragon.", null),
        ("Is it dangerous to sleep with the window open in winter?", null),
        ("How do I get red wine out of a carpet?", null),
        ("Which is bigger, Texas or France?", null),
        ("Suggest a good science fiction film for tonight.", null),
        ("Why do cats purr?", null),
    ];

    [Fact]
    public void The_right_one_is_among_those_offered()
    {
        var choice = new SkillChoice(Skills);
        int among = 0, first = 0, offered = 0, none = 0;
        foreach (var (question, meant) in Questions)
        {
            var near = choice.Near(question).ConvertAll(s => s.Skill.Name);
            output.WriteLine($"{(meant is null ? near.Count == 0 : near.Contains(meant)) switch { true => "ok  ", false => "MISS" }} {meant ?? "none"}: {string.Join(", ", near)}   <- {question}");
            if (meant is null) { none += near.Count == 0 ? 1 : 0; offered += near.Count; }
            else { among += near.Contains(meant) ? 1 : 0; first += near.FirstOrDefault() == meant ? 1 : 0; }
        }
        output.WriteLine($"Among the three: {among} of 20, first: {first} of 20. Questions for none: {none} of 10 without an offer, {offered} offers in all.");
        Assert.True(among >= 1);
    }

    [ModelsFact]
    public async Task By_meaning()
    {
        await MeasureAsync(Skills, Questions);
        await MeasureAsync(Others, MoreQuestions);
    }

    async Task MeasureAsync(List<SavedSkill> all, (string Question, string? Meant)[] questions)
    {
        const string Model = "all-minilm";
        await using var rig = await ServerRig.StartAsync("cpu");
        await using var api = await ApiTests.StartAsync(rig, ApiTests.FreePort());
        Directory.CreateDirectory(rig.Brain.Folder);
        foreach (var file in Directory.GetFiles(ModelsFactAttribute.Folder!, "*MiniLM*")) File.Copy(file, Path.Combine(rig.Brain.Folder, Path.GetFileName(file)));
        using var http = new HttpClient { BaseAddress = new Uri(api.State.Address!), Timeout = TimeSpan.FromMinutes(5) };
        async Task<float[][]> Numbers(IEnumerable<string> texts)
        {
            var answer = await http.PostAsJsonAsync("/api/embed", new { model = Model, input = texts });
            Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync());
            return [.. (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("embeddings").EnumerateArray().Select(v => v.EnumerateArray().Select(x => x.GetSingle()).ToArray())];
        }
        var skills = await Numbers(all.Select(s => $"{s.Skill.Name.Replace('-', ' ')}: {s.Skill.About}"));
        var clock = Stopwatch.StartNew();
        await Numbers([questions[0].Question]);
        output.WriteLine($"One question: {clock.ElapsedMilliseconds} ms");
        var asked = await Numbers(questions.Select(q => q.Question));
        var rows = questions.Zip(asked, (q, n) => (q.Question, q.Meant, Near: all.Zip(skills, (s, v) => (s.Skill.Name, Like: v.Zip(n, (x, y) => (double)x * y).Sum())).OrderByDescending(x => x.Like).ToList())).ToList();
        foreach (var (question, meant, near) in rows) output.WriteLine($"{(meant == near[0].Name ? "ok  " : meant is null ? "none" : "MISS")} {meant ?? "none"}: {string.Join(", ", near.Take(3).Select(n => $"{n.Name} {n.Like:N2}"))}   <- {question}");
        output.WriteLine($"First: {rows.Count(r => r.Meant == r.Near[0].Name)} of 20, among three: {rows.Count(r => r.Near.Take(3).Any(n => n.Name == r.Meant))} of 20");
        foreach (var least in new[] { .1, .15, .2, .25, .3, .35, .4 })
            output.WriteLine($"At least {least:N2}: right {rows.Count(r => r.Meant is not null && r.Near[0].Like >= least && r.Near[0].Name == r.Meant)} of 20, wrong {rows.Count(r => r.Meant is not null && r.Near[0].Like >= least && r.Near[0].Name != r.Meant)}, for none {rows.Count(r => r.Meant is null && r.Near[0].Like >= least)} of 10");
    }
}
