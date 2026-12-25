using BrainSpawn.Brain;
using BrainSpawn.Web.Chat;
using BrainSpawn.Web.Services;
using SpawnDev.AI.Server;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>What learns, what was learned, and the lesson the user is preparing. It is there again when the user comes back to the page.</summary>
public sealed class Classroom(DesktopClient desktop, BrainClient brain, AssistantList assistants)
{
    public const int Shown = 3;
    bool _following;

    public event Action? Changed;

    /// <summary>In the desktop app. The engine cannot teach a model in a browser yet.</summary>
    public bool CanTeach => desktop.Available;

    /// <summary>Null: not known yet.</summary>
    public SchoolState? State { get; private set; }
    public string? Problem { get; private set; }

    /// <summary>The examples of the next lesson.</summary>
    public LessonExamples? Examples { get; private set; }
    public int Rounds { get; set; } = 3;
    public int Room { get; set; } = 16;
    public float Speed { get; set; } = 2e-4f;
    public int LongestExample { get; set; } = 1024;
    public string Title { get; set; } = "";

    /// <summary>What is chosen to learn: a model by its name, or a lesson that it goes on from by its id.</summary>
    public string? Learner { get; private set; }

    /// <summary>What can learn: the models that are here, and what others have learned already.</summary>
    public IReadOnlyList<(string Key, string Title)> Learners => State is null ? [] : [.. State.Learners.Select(name => (name, brain.Find(name)?.Title ?? name)),
        .. State.Learned.Where(l => l.For is null && State.Learners.Contains(l.Model)).Select(l => (l.Id, $"{l.Title}, and it goes on from there"))];

    /// <summary>The lesson to go on from. Null: a model as it was downloaded.</summary>
    Lesson? Before => State?.Learned.Find(l => l.Id == Learner);
    public string? Model => Before?.Model ?? (State?.Learners.Contains(Learner ?? "") == true ? Learner : State?.Learners.FirstOrDefault());

    /// <summary>The first example of <see cref="Preview"/>.</summary>
    public int At { get; private set; }

    /// <summary>What the model sees of the examples. Null: not known yet.</summary>
    public List<AiTrainingPreview>? Preview { get; private set; }

    public async Task LookAsync()
    {
        if (!CanTeach) return;
        var before = State?.Learned.Select(l => l.Id).ToList();
        try
        {
            (State, Problem) = (await desktop.LessonsAsync(), null);
            if (before is not null && !before.SequenceEqual(State.Learned.Select(l => l.Id)))
            {
                await brain.OnDeviceAsync(); // there is another model to choose, or one less
                await assistants.RefreshAsync(); // and one of them may have it
            }
        }
        catch (Exception ex) { Problem = ex.Message; }
        Changed?.Invoke();
        if (Preview is null && Examples is not null && Model is not null) // the first model that can learn has arrived
            try { await PreviewAsync(); }
            catch (Exception ex) { Problem = ex.Message; Changed?.Invoke(); }
        if (Busy) _ = FollowAsync();
    }

    bool Busy => State?.UnderWay.Exists(u => u.State.Error is null) == true;

    async Task FollowAsync()
    {
        if (_following) return;
        _following = true;
        while (Busy)
        {
            await Task.Delay(700);
            await LookAsync();
        }
        _following = false;
    }

    public async Task BringAsync(Blob file, string name)
    {
        Examples = await desktop.BringExamplesAsync(file, name);
        (At, Preview) = (0, null);
        if (Title.Length == 0) Title = Path.GetFileNameWithoutExtension(Examples.File) is { Length: > 0 } called ? called[..Math.Min(called.Length, Lesson.LongestTitle)] : "";
        Changed?.Invoke();
        await PreviewAsync();
    }

    public void Forget()
    {
        (Examples, Preview, At, Title) = (null, null, 0, "");
        Changed?.Invoke();
    }

    public async Task ChooseAsync(string learner)
    {
        Learner = learner;
        await PreviewAsync();
    }

    /// <summary>Shows other examples, or the same ones as another model sees them.</summary>
    public async Task PreviewAsync(int? at = null)
    {
        if (Examples is not { } examples) return;
        if (Model is not { } model) { Preview = null; Changed?.Invoke(); return; }
        var from = Math.Clamp(at ?? At, 0, Math.Max(0, (examples.Count - 1) / Shown * Shown));
        var seen = await desktop.PreviewExamplesAsync(examples.Id, model, from, Shown, LongestExample);
        if (Examples?.Id != examples.Id) return;
        (At, Preview) = (from, seen);
        Changed?.Invoke();
    }

    public async Task StartAsync()
    {
        await desktop.StartLessonAsync(new Lesson(Examples!.Id, Title, Model!, DateTimeOffset.Now)
        {
            File = Examples.File, Examples = Examples.Count, Rounds = Rounds, Room = Room, Speed = Speed, LongestExample = LongestExample, From = Before?.Id,
        });
        Forget();
        await LookAsync();
    }

    public async Task StopAsync(string id, bool keep)
    {
        await desktop.StopLessonAsync(id, keep);
        await LookAsync();
    }

    public async Task DeleteAsync(string id)
    {
        await desktop.DeleteLessonAsync(id);
        await LookAsync();
    }

    /// <summary>Where the page finds what was learned as a file for other programs.</summary>
    public static string AddressOf(Lesson lesson) => "brain/lessons/file?id=" + Uri.EscapeDataString(lesson.Id);
}
