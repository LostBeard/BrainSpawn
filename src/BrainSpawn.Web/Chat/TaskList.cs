using System.Globalization;
using BrainSpawn.Brain;
using BrainSpawn.Web.Services;

namespace BrainSpawn.Web.Chat;

/// <summary>The scheduled tasks of this computer, as the page shows them. The app runs them itself, this only looks. See Plans/scheduled-tasks.md.</summary>
public sealed class TaskList(DesktopClient desktop)
{
    Task? _watching;
    string _seen = "";

    /// <summary>Something else is to be seen now.</summary>
    public event Action? Changed;

    /// <summary>A website cannot start itself, so only the desktop app has them.</summary>
    public bool Possible => desktop.Available;

    public IReadOnlyList<TaskState> All { get; private set; } = [];
    public bool Loaded { get; private set; }

    /// <summary>Why they could not be listed.</summary>
    public string? Problem { get; private set; }

    /// <summary>How many results the user has not seen.</summary>
    public int Unread => All.Sum(t => t.Unread);

    public TaskState? Find(string id) => All.FirstOrDefault(t => t.Task.Id == id);

    /// <summary>Looks now, and from then on again and again: they run while the user does something else.</summary>
    public void Watch() => _watching ??= !Possible ? Task.CompletedTask : WatchAsync();

    async Task WatchAsync()
    {
        while (true)
        {
            await LookAsync();
            await Task.Delay(TimeSpan.FromSeconds(All.Any(t => t.Running) ? 2 : 15));
        }
    }

    public async Task LookAsync()
    {
        if (!Possible) return;
        try { (All, Problem) = (await desktop.TasksAsync(), null); }
        catch (Exception ex) { Problem = ex.Message; }
        var now = string.Join('\n', All.Select(t => $"{t.Task} {t.Next} {t.Running} {t.Unread} {t.Newest?.Id}")) + Problem;
        if (Loaded && now == _seen) return;
        (Loaded, _seen) = (true, now);
        Changed?.Invoke();
    }

    public Task SaveAsync(ScheduledTask task) => ThenLookAsync(desktop.SaveTaskAsync(task));
    public Task DeleteAsync(string id) => ThenLookAsync(desktop.DeleteTaskAsync(id));
    public Task RunAsync(string id) => ThenLookAsync(desktop.TellTaskAsync("run", id));
    public Task StopAsync(string id) => ThenLookAsync(desktop.TellTaskAsync("stop", id));
    public Task ReadAsync(string id) => ThenLookAsync(desktop.TellTaskAsync("read", id));
    public Task<List<TaskResult>> ResultsAsync(string id) => desktop.TaskResultsAsync(id);

    async Task ThenLookAsync(Task work)
    {
        await work;
        await LookAsync();
    }

    /// <summary>"Every day at 07:00".</summary>
    public static string InWords(Schedule when)
    {
        var time = when.From.ToString("HH:mm", CultureInfo.InvariantCulture);
        return when.How switch
        {
            Schedule.Kind.Once => $"Once, on {Day(when.From)} at {time}",
            Schedule.Kind.Hours => when.Every == 1 ? $"Every hour from {Day(when.From)}, {time}" : $"Every {when.Every} hours from {Day(when.From)}, {time}",
            _ => when.On is not { } days || days.Distinct().Count() == 7 ? $"Every day at {time}"
                : Week.Take(5).All(days.Contains) && days.Distinct().Count() == 5 ? $"Monday to Friday at {time}"
                : $"{string.Join(", ", Week.Where(days.Contains).Select(d => days.Count == 1 ? $"Every {d}" : d.ToString()[..3]))} at {time}",
        };
    }

    public static readonly IReadOnlyList<DayOfWeek> Week = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday];

    static string Day(DateTime day) => day.ToString("MMMM d", CultureInfo.InvariantCulture);

    /// <summary>The app tells times as the clock of this computer shows them.</summary>
    public static string At(DateTimeOffset time) => time.ToString("ddd, MMM d, HH:mm", CultureInfo.InvariantCulture);
}
