using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SpawnDev.AI;
using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>How well a model did, for the curve.</summary>
/// <param name="Round">When: 1.5 is the middle of the second round.</param>
/// <param name="Loss">How surprised it was by the right answers. Lower is better.</param>
/// <param name="Aside">By the examples that were kept aside, which it does not learn from. Otherwise by those it was just learning.</param>
public sealed record LossPoint(double Round, double Loss, bool Aside);

/// <summary>A model learns from the user's examples. What it learns is kept beside it, and the two together are a model with a name of its own.</summary>
/// <param name="Id">Also of the examples (<see cref="LessonExamples"/>).</param>
/// <param name="Title">What the user calls the result.</param>
/// <param name="Model">The one that learns, by its name.</param>
/// <param name="At">When it was learned, or asked for.</param>
public sealed partial record Lesson(string Id, string Title, string Model, DateTimeOffset At)
{
    /// <summary>All about <see cref="Model"/>, for the day when it is in no list any more.</summary>
    public ModelInfo? Of { get; init; }

    /// <summary>What the user's file was called.</summary>
    public string? File { get; init; }

    /// <summary>All of them, those kept aside included.</summary>
    public int Examples { get; init; }

    public int Rounds { get; init; } = 3;

    /// <summary>How much it can learn: the rank of the adapter.</summary>
    public int Room { get; init; } = 16;

    /// <summary>How far each step goes.</summary>
    public float Speed { get; init; } = 2e-4f;

    /// <summary>In tokens. Longer examples are left out.</summary>
    public int LongestExample { get; init; } = 1024;

    /// <summary>The lesson that this one goes on from, by its id. Null: it begins with the model as it is.</summary>
    public string? From { get; init; }

    /// <summary>The assistant that learns, by its id, from answers its user has marked. Null: a lesson of its own, from the Train page.</summary>
    public string? For { get; init; }

    /// <summary>The marked answers, those kept aside included.</summary>
    public List<string>? Marks { get; init; }

    /// <summary>How many of the examples are kept aside. Null: every tenth.</summary>
    public int? Aside { get; init; }

    /// <summary>The lesson whose result the assistant has now. It is tried with the same examples kept aside.</summary>
    public string? Rival { get; init; }

    /// <summary>The model that the assistant had when it began to learn, by its name. Null: the one chosen for chats.</summary>
    public string? Instead { get; init; }

    // From here on it is known when it is done.

    /// <summary>The name to ask for in a chat. Null as long as it is not learned, and for good when an assistant would have got worse by it.</summary>
    public string? Name { get; init; }

    /// <summary>Of the examples kept aside. Null: there were too few to keep any.</summary>
    public double? Before { get; init; }
    public double? After { get; init; }

    /// <summary>The same with what the assistant has now, see <see cref="Rival"/>.</summary>
    public double? Others { get; init; }

    /// <summary>The round after which it was best. That is what was kept. 0: it never got better.</summary>
    public int Best { get; init; }
    public int Steps { get; init; }

    /// <summary>Examples that could not be used.</summary>
    public int LeftOut { get; init; }
    public double Seconds { get; init; }

    /// <summary>Of what was learned.</summary>
    public long Bytes { get; init; }
    public IReadOnlyList<LossPoint>? Curve { get; init; }

    public const int LongestTitle = 60, MostRounds = 100;
    public static readonly IReadOnlyList<int> Rooms = [4, 8, 16, 32, 64];
    public static readonly IReadOnlyList<int> ExampleLengths = [256, 512, 1024, 2048, 4096];
    public static readonly IReadOnlyList<float> Speeds = [5e-5f, 1e-4f, 2e-4f, 5e-4f, 1e-3f, 5e-3f];

    /// <summary>After so many examples it takes a step: with few examples more often, or it would hardly move.</summary>
    [JsonIgnore] public int StepSize => Examples < 50 ? 2 : Examples < 400 ? 4 : 8;

    /// <summary>With fewer examples than ten none is kept aside, as in <see cref="AiTrainingRequest.KeptAside"/>.</summary>
    [JsonIgnore] public int KeptAside => Aside ?? (Examples < 10 ? 0 : Examples / 10);

    /// <summary>How many times it looks at an example until the end, those kept aside included: before the first round, and after each.</summary>
    [JsonIgnore] public long Work => (long)Rounds * (Examples - KeptAside) + (Rounds + (Rival is null ? 1L : 2L)) * KeptAside;

    /// <summary>What an assistant has learned is only taken when the answers kept aside surprise it clearly less than before, and less than with what it has now.</summary>
    [JsonIgnore] public bool IsBetter => Best > 0 && After < Clearly * Before && (Others is null || After < Clearly * Others);

    /// <summary>One in a hundred. Less is no reason to have it speak otherwise.</summary>
    const double Clearly = 0.99;

    /// <summary>Whether all that it has learned from is still there. What the user has deleted it would still know.</summary>
    public bool KnowsOnly(IEnumerable<Mark> marks) => Marks is null || Marks.All(marks.Select(m => m.Id).ToHashSet().Contains);

    /// <summary>What was read from a file or sent by a page. Null when no model can learn that.</summary>
    public static Lesson? Checked(Lesson? read) => read is { Id: not null, Title: not null, Model: { Length: > 0 and < 200 } } && Assistant.IsId(read.Id) && read.Title.Trim() is { Length: > 0 and <= LongestTitle }
        && read.Rounds is >= 1 and <= MostRounds && Rooms.Contains(read.Room) && Speeds.Contains(read.Speed) && ExampleLengths.Contains(read.LongestExample) && new[] { read.From, read.For, read.Rival }.All(id => id is null || Assistant.IsId(id)) && read.Aside is null or >= 0 ? read : null;

    /// <summary>A name that programs can write, which none of these has.</summary>
    public string NameApart(IEnumerable<string> others)
    {
        var plain = Odd().Replace(Title.Trim().ToLowerInvariant(), "-").Trim('-', '.', '_');
        if (plain.Length == 0) plain = "model";
        var taken = others.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Enumerable.Range(1, int.MaxValue).Select(i => (i == 1 ? plain : $"{plain}-{i}") + Ending).First(name => !taken.Contains(name));
    }

    const string Ending = ":trained";

    [GeneratedRegex("[^a-z0-9._-]+")]
    private static partial Regex Odd();

    /// <summary>The model that this has made of another one.</summary>
    public ModelInfo Made(ModelInfo learner) => learner with
    {
        Name = Name!, Title = Title, About = $"{learner.Title}, after it has learned from {(For is not null ? $"{Examples:N0} answers that you have marked" : Examples == 1 ? "one example of yours" : $"{Examples:N0} examples of yours")}.", Taught = Id, Private = For is not null,
    };
}

/// <summary>Examples that the user has brought.</summary>
/// <param name="Id">Of the lesson they are for.</param>
/// <param name="File">What their file was called.</param>
/// <param name="Format">What it was taken for.</param>
/// <param name="Problems">What was left out and why, the first ones.</param>
public sealed record LessonExamples(string Id, string File, string Format, int Count, List<string> Problems, int LeftOut);

public sealed record LessonUnderWay(Lesson What, JobState State);

/// <param name="Learned">The newest first.</param>
/// <param name="Learners">The models that can learn: those on this device, by name.</param>
public sealed record SchoolState(List<LessonUnderWay> UnderWay, List<Lesson> Learned, List<string> Learners)
{
    /// <summary>What learns when an assistant does: a model as it was downloaded, or one with what it has learned on the Train page. What the assistant itself has learned before is left out, because it learns all of it again.</summary>
    /// <param name="answers">The model that it answers with now.</param>
    public (string Model, string? From) LearnerOf(Assistant who, string answers) => Learned.Find(l => l.Name == answers) is not { } lesson ? (answers, null) : lesson.For == who.Id ? (lesson.Model, lesson.From) : (lesson.Model, lesson.Id);
}
