using System.Net.Http.Json;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Scheduled tasks with a real model, and no window.</summary>
public sealed class TaskDeskTests
{
    const string Toy = "tinystories:260k";

    /// <summary>Runs on from any moment.</summary>
    sealed class Clock : TimeProvider
    {
        public TimeSpan Ahead;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Ahead;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    static ScheduledTask Task(Schedule.Kind how, DateTimeOffset from, int every = 0, string? model = Toy) => new(Guid.NewGuid().ToString("N"), "Story", "Once upon a time", new(how, from.DateTime, Every: every), Model: model);

    static async Task<(ServerRig Rig, TaskDesk Desk, Clock Clock, AssistantsHost Assistants)> OpenAsync(TimeSpan quiet, TimeSpan? patience = null, bool model = true)
    {
        var rig = await ServerRig.StartAsync("cpu");
        if (model) await ModelUpdateTests.DownloadAsync(rig.Brain);
        var (clock, assistants) = (new Clock(), new AssistantsHost(rig.DataPath, _ => { }));
        return (rig, HiveHost.TasksOf(rig.Data, rig.Brain, line => { lock (rig.Log) rig.Log.Add(line); }, assistants, null, clock, quiet, patience), clock, assistants);
    }

    [Fact]
    public async Task What_is_due_is_asked_once_and_what_was_missed_says_so()
    {
        var (rig, desk, clock, assistants) = await OpenAsync(TimeSpan.Zero);
        await using var _ = rig; await using var __ = assistants; await using var ___ = desk;
        var heard = new List<TaskResult>();
        desk.Done += (_, result) => heard.Add(result);
        var task = Task(Schedule.Kind.Days, clock.GetUtcNow().AddHours(1));
        await desk.Files.SaveAsync(task, clock.GetUtcNow());
        await desk.LookAsync();
        Assert.Empty(await desk.Files.ResultsAsync(task.Id)); // not yet

        clock.Ahead = TimeSpan.FromHours(1) + TimeSpan.FromSeconds(5);
        await desk.LookAsync();
        await desk.LookAsync(); // once is enough
        var first = Assert.Single(await desk.Files.ResultsAsync(task.Id));
        Assert.True(first is { Error: null, Text.Length: > 20, IsLate: false, Read: false, Seconds: > 0, By: not null }, $"{first}");
        Assert.Equal(first.Id, Assert.Single(heard).Id);
        var state = Assert.Single(await desk.StateAsync());
        Assert.Equal((false, 1, first.Id), (state.Running, state.Unread, state.Newest?.Id));
        Assert.InRange(state.Next!.Value - clock.GetUtcNow(), TimeSpan.FromHours(23.9), TimeSpan.FromDays(1));
        Assert.Contains(rig.Brain.Activity.Requests, r => r is { From: TaskDesk.Name, State: "done" });

        clock.Ahead = TimeSpan.FromDays(5); // the computer was off
        await desk.LookAsync();
        var all = await desk.Files.ResultsAsync(task.Id);
        Assert.Equal(2, all.Count);
        Assert.True(all[0].IsLate);
        await desk.Files.ReadAsync(task.Id);
        Assert.Equal(0, Assert.Single(await desk.StateAsync()).Unread);

        await desk.Files.SaveAsync(task with { On = false }, clock.GetUtcNow());
        clock.Ahead = TimeSpan.FromDays(9);
        await desk.LookAsync();
        Assert.Equal(2, (await desk.Files.ResultsAsync(task.Id)).Count);
        await desk.Files.DeleteAsync(task.Id);
        Assert.Empty(await desk.StateAsync());
        Assert.Empty(await desk.Files.ResultsAsync(task.Id));
    }

    [Fact]
    public async Task It_gives_way_to_the_user_and_begins_again()
    {
        var (rig, desk, clock, assistants) = await OpenAsync(TimeSpan.FromMinutes(1));
        await using var _ = rig; await using var __ = assistants; await using var ___ = desk;
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        async Task AskAsync() { using var answer = await window.PostAsJsonAsync("/brain/ai/api/chat", new { model = Toy, stream = false, messages = new[] { new { role = "user", content = "Hello" } }, options = new { num_predict = 5 } }); answer.EnsureSuccessStatusCode(); }
        var task = Task(Schedule.Kind.Hours, clock.GetUtcNow().AddMinutes(5), every: 1);
        await desk.Files.SaveAsync(task, clock.GetUtcNow());

        clock.Ahead = TimeSpan.FromMinutes(6);
        var running = desk.LookAsync();
        for (var i = 0; i < 2000 && !rig.Brain.Activity.Requests.Any(r => r is { From: TaskDesk.Name, State: "running" }); i++) await System.Threading.Tasks.Task.Delay(5);
        await AskAsync();
        await running;
        Assert.Empty(await desk.Files.ResultsAsync(task.Id));
        Assert.True(Assert.Single(await desk.StateAsync()).Next < clock.GetUtcNow()); // it is still due
        Assert.Contains(rig.Log, l => l.Contains("gives way"));

        clock.Ahead = TimeSpan.FromMinutes(6);
        await desk.LookAsync(); // six minutes later by its clock: quiet enough
        Assert.Null(Assert.Single(await desk.Files.ResultsAsync(task.Id)).Error);
    }

    [Fact]
    public async Task It_waits_for_a_quiet_moment_but_not_for_ever()
    {
        var (rig, desk, clock, assistants) = await OpenAsync(TimeSpan.FromDays(1), patience: TimeSpan.FromHours(1));
        await using var _ = rig; await using var __ = assistants; await using var ___ = desk;
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority));
        using (var answer = await window.PostAsJsonAsync("/brain/ai/api/chat", new { model = Toy, stream = false, messages = new[] { new { role = "user", content = "Hello" } }, options = new { num_predict = 5 } })) answer.EnsureSuccessStatusCode();
        var task = Task(Schedule.Kind.Once, clock.GetUtcNow().AddMinutes(1));
        await desk.Files.SaveAsync(task, clock.GetUtcNow());
        clock.Ahead = TimeSpan.FromMinutes(2);
        await desk.LookAsync();
        Assert.Empty(await desk.Files.ResultsAsync(task.Id));
        clock.Ahead = TimeSpan.FromMinutes(63);
        await desk.LookAsync();
        Assert.Null(Assert.Single(await desk.Files.ResultsAsync(task.Id)).Error);
        Assert.Null(Assert.Single(await desk.StateAsync()).Next); // once
        await desk.RunNowAsync(task.Id); // but the user can have it again
        for (var i = 0; i < 300 && (await desk.Files.ResultsAsync(task.Id)).Count < 2; i++) await System.Threading.Tasks.Task.Delay(100);
        Assert.Equal(2, (await desk.Files.ResultsAsync(task.Id)).Count);
    }

    [Fact]
    public async Task What_cannot_be_done_is_said_and_not_tried_all_the_time()
    {
        var (rig, desk, clock, assistants) = await OpenAsync(TimeSpan.Zero, model: false);
        await using var _ = rig; await using var __ = assistants; await using var ___ = desk;
        var task = Task(Schedule.Kind.Days, clock.GetUtcNow().AddMinutes(1));
        await desk.Files.SaveAsync(task, clock.GetUtcNow());
        clock.Ahead = TimeSpan.FromMinutes(2);
        await desk.LookAsync();
        await desk.LookAsync();
        var result = Assert.Single(await desk.Files.ResultsAsync(task.Id));
        Assert.Null(result.Text);
        Assert.Contains("no model on this computer", result.Error);
        await Assert.ThrowsAsync<ArgumentException>(() => desk.Files.SaveAsync(task with { Ask = " " }, clock.GetUtcNow()));
    }

    [Theory]
    [InlineData("https://example.org/news", true)]
    [InlineData("https://example.org.evil.com/?q=secret", false)]
    [InlineData("https://evil.com/example.org", false)]
    [InlineData("https://ample.org/", false)]
    [InlineData("nonsense", false)]
    public void Web_pages_are_read_only_from_sites_that_the_task_names(string address, bool yes)
    {
        var task = Task(Schedule.Kind.Once, DateTimeOffset.UtcNow) with { Ask = "What is new on https://example.org/news?", Allowed = [WebPage.Name] };
        var arguments = System.Text.Json.JsonSerializer.Serialize(new { address });
        Assert.Equal(yes, TaskDesk.IsAllowed(task, WebPage.Name, arguments));
        Assert.False(TaskDesk.IsAllowed(task with { Allowed = null }, WebPage.Name, arguments));
        Assert.False(TaskDesk.IsAllowed(task, "another_tool", "{}"));
    }
}
