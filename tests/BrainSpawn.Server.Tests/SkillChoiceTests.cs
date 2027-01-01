using System.Diagnostics;
using System.Net;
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
    public void The_closest_one_is_taken_if_it_is_close_enough()
    {
        float[] question = [1, 0];
        static float[] At(double close) => [(float)close, (float)Math.Sqrt(1 - close * close)];
        Assert.Equal(1, SkillChoice.Closest(question, [At(.3), At(.6), At(.5)]));
        Assert.Equal(0, SkillChoice.Closest(question, [At(.26)]));
        Assert.Null(SkillChoice.Closest(question, [At(.24), At(.1), At(-.9)]));
        Assert.Null(SkillChoice.Closest(question, []));
        Assert.Throws<ArgumentException>(() => SkillChoice.Closest(question, [[1, 0, 0]]));
        Assert.Equal("release notes: Writes release notes.", SkillChoice.Words(new("release-notes", "Writes release notes.", "Do it.")));
    }

    [Fact]
    public void An_assistant_keeps_the_ids_of_its_skills_and_nothing_else()
    {
        string one = new('a', 32), two = new('b', 32);
        Assistant? Read(IReadOnlyList<string>? skills) => Assistant.Checked(JsonSerializer.Deserialize(JsonSerializer.Serialize(new Assistant(new('c', 32), "Cook", "", new(), Skills: skills), BrainJson.Default.Assistant), BrainJson.Default.Assistant));
        Assert.Equal([one, two], Read([one, "../settings", two, one])!.Skills!);
        Assert.Null(Read(null)!.Skills);
        Assert.Null(Read([])!.Skills);
    }

    [Fact]
    public async Task Without_the_model_the_app_says_so_and_downloads_nothing()
    {
        await using var rig = await ServerRig.StartAsync("cpu");
        using var http = await rig.WindowAsync();
        http.DefaultRequestHeaders.Add("Origin", http.BaseAddress!.GetLeftPart(UriPartial.Authority));
        const string address = "/brain/meanings";
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(address, Array.Empty<string>())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(address, new[] { "a", " " })).StatusCode);
        var refused = await http.PostAsJsonAsync(address, new[] { "Hello" });
        Assert.Equal((HttpStatusCode.Conflict, "MiniLM isn't on this device yet."), (refused.StatusCode, await refused.Content.ReadAsStringAsync()));
        Assert.Empty(Directory.Exists(rig.Brain.Folder) ? Directory.GetFiles(rig.Brain.Folder) : []);
    }

    /// <summary>The demands are a little lower than what was measured on 2027-01-01: 15 right and 2 wrong, then 17 and 0, and nothing for the questions that no skill is meant for.</summary>
    [ModelsFact]
    public async Task The_right_one_is_found_by_meaning()
    {
        await using var rig = await ServerRig.StartAsync("cpu");
        Directory.CreateDirectory(rig.Brain.Folder);
        foreach (var file in Directory.GetFiles(ModelsFactAttribute.Folder!, "*MiniLM*")) File.Copy(file, Path.Combine(rig.Brain.Folder, Path.GetFileName(file)));
        foreach (var (skills, questions) in new[] { (Skills, Questions), (Others, MoreQuestions) })
        {
            var known = await rig.Brain.MeaningsAsync(skills.ConvertAll(s => SkillChoice.Words(s.Skill)), default);
            var clock = Stopwatch.StartNew();
            var asked = await rig.Brain.MeaningsAsync([.. questions.Select(q => q.Question)], default);
            int right = 0, wrong = 0, missed = 0, forNone = 0;
            foreach (var ((question, meant), numbers) in questions.Zip(asked))
            {
                var found = SkillChoice.Closest(numbers, known) is { } place ? skills[place].Skill.Name : null;
                if (meant is null) forNone += found is null ? 0 : 1; else if (found == meant) right++; else if (found is null) missed++; else wrong++;
                if (found != meant) output.WriteLine($"{meant ?? "none"}, found {found ?? "none"}: {question}");
            }
            output.WriteLine($"Right {right}, wrong {wrong}, missed {missed}, found for a question without one {forNone}; {clock.ElapsedMilliseconds / questions.Length} ms for a question");
            Assert.True(right >= 14 && wrong <= 2 && forNone <= 1, $"{right} right, {wrong} wrong, {forNone} for questions without one");
        }
    }
}
