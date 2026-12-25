using BrainSpawn.Brain;
using BrainSpawn.TestTools;

namespace BrainSpawn.Server.Tests;

public sealed partial class HiveTests
{
    /// <summary>It may repeat what was said in private chats. So another device meets it only in the assistant that has learned it, and only while that is lent.</summary>
    [Fact]
    public async Task What_an_assistant_has_learned_is_lent_with_that_assistant_only()
    {
        await using var hub = await LocalHub.StartAsync();
        await using var pc = new Device("The PC", hub, toy: true);
        await using var laptop = new Device("The laptop", hub);
        var (ada, rex) = (new Assistant(Guid.NewGuid().ToString("N"), "Ada", "", new("Answer briefly.", Temperature: 0), Model: Toy, Coached: true), new Assistant(Guid.NewGuid().ToString("N"), "Rex", "", new("Answer briefly.", Temperature: 0), Model: Toy));
        foreach (var who in new[] { ada, rex }) await pc.People.Assistants.SaveAsync(who);
        await using (var school = new School(pc.Models.Brain, Path.Combine(pc.Data.Path, "lessons"), _ => { }))
        {
            await school.OpenAsync();
            using var coach = new Coach(pc.People.Assistants, school, Path.Combine(pc.Data.Path, "marks"), _ => { });
            var chats = new[] { Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N") };
            for (var i = 0; i < Mark.LeastLearned + Mark.LeastAside; i++)
                await coach.MarkAsync(new(Guid.NewGuid().ToString("N"), ada.Id, chats[i < Mark.LeastLearned ? 0 : 1], i, default, [new("system", ada.Told()), new("user", $"Who is number {i}?"), new("assistant", "It is Tom, and Tom sings all day.")]) { Model = Toy });
            for (var since = DateTime.Now; !(await pc.Models.Brain.LearnersAsync()).Contains(Toy); await Task.Delay(100)) Assert.True(DateTime.Now - since < Long, "The model did not arrive.");
            await coach.StartAsync(ada.Id, null, default);
            while ((await school.LookAsync()).UnderWay is [var lesson, ..]) { Assert.Null(lesson.State.Error); await Task.Delay(100); }
            Assert.Equal("ada:trained", (await pc.People.Assistants.ListAsync()).Single(a => a.Id == ada.Id).Model);

            await LetInAsync(pc, laptop);
            string[] Offered() => [.. laptop.Sees(pc)?.Offer?.Models.Select(m => m.Name) ?? []];
            await laptop.UntilAsync(_ => Offered().Length > 0, "a model on the PC");
            Assert.Equal([Toy], Offered());
            const string Gone = "ERROR That model is no longer on the other device.";
            Assert.Equal(Gone, await laptop.AskAsync(pc, "ada:trained"));

            await pc.Hive.LendAssistantsAsync(true);
            await laptop.UntilAsync(_ => laptop.Sees(pc)!.Offer!.Assistants is { Count: 2 }, "assistants on the PC");
            Assert.Equal([("Ada", "ada:trained"), ("Rex", Toy)], laptop.Sees(pc)!.Offer!.Assistants!.Select(a => (a.Name, a.Model)));
            Assert.Equal([Toy, "ada:trained"], Offered().OrderDescending()); // so that the page there can say what Ada answers with
            Assert.Equal(Gone, await laptop.AskAsync(pc, "ada:trained"));
            Assert.StartsWith("It is Tom", (await laptop.AskAssistantAsync(pc, ada.Id, "Who is number 9?")).Text);
            Assert.DoesNotContain("Tom", (await laptop.AskAssistantAsync(pc, rex.Id, "Who is number 9?", model: "ada:trained")).Text);
            Assert.Equal(["ada:trained", Toy], (await pc.Models.Brain.ActivityAsync()).Requests.Where(r => r.From == "The laptop").OrderBy(r => r.At).Select(r => r.Model));

            await pc.Hive.LendAssistantsAsync(false);
            await laptop.UntilAsync(_ => Offered() is [Toy], "that Ada's own is gone with Ada");
        }
    }
}
