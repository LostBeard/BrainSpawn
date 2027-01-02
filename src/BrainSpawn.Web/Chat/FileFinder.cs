using System.Diagnostics;
using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using BrainSpawn.Web.Services;

namespace BrainSpawn.Web.Chat;

/// <summary>Finds passages of long files by what they mean, and not only by the words they share with the question: "Can I keep a dog?" and "Animals are not allowed." Only for English (<see cref="English"/>).
/// What was measured is in Plans/files.md.</summary>
public sealed class FileFinder(BrainClient brain, LocalStore store)
{
    const string Key = "brainspawn.files.find";

    /// <summary>Passages for one question. More of them find a little more, and every question would wait longer.</summary>
    const int Most = 32;

    /// <summary>So many at once, with a look at the clock after each time.</summary>
    const int Some = 8;

    /// <summary>A slow device compares fewer passages instead of letting the user wait longer.</summary>
    static readonly TimeSpan Enough = TimeSpan.FromSeconds(4);

    /// <summary>With loading the model. After that the files are searched with what has been compared until then.</summary>
    static readonly TimeSpan Longest = TimeSpan.FromSeconds(15);

    /// <summary>For comparing the passages of a file that was just added, while the user is still writing the question.</summary>
    static readonly TimeSpan Ahead = TimeSpan.FromSeconds(20);

    bool _asked; // since the last file was added: a question goes before the preparing
    (string Text, float[] Meant)? _last; // a question is looked up twice when its chat has to be shortened

    public static ModelInfo Model => ModelCatalogue.ForSearch;

    /// <summary>Whether this device can do it at all.</summary>
    public bool Possible => brain.Missing is null && brain.StateOf(Model) is not null;

    /// <summary>What it needs is here.</summary>
    public bool Ready => brain.StateOf(Model) is { Complete: true };

    /// <summary>Off until the user wants it: it needs a download, and on a small device the chat's model may have to make room for it.</summary>
    public bool On { get => store.Get(Key) == "on"; set => store.Set(Key, value ? "on" : null); }

    /// <summary>Why the last files were searched by words alone. Null: they were not, or nobody has asked yet.</summary>
    public string? Problem { get; private set; }

    /// <summary>What it did last. For tests.</summary>
    public string? Last { get; private set; }

    /// <summary>So many passages of the file that was added last are compared already. For tests.</summary>
    public int Prepared { get; private set; }

    /// <summary>Loads the model and compares as many passages of a new file as there is time for until the question comes. What goes wrong is told with the question.</summary>
    public async Task PrepareAsync(Passages text)
    {
        (Prepared, _asked) = (0, false);
        if (!On || !Possible || !Ready || text.Tokens <= Passages.Room(ModelCatalogue.ShortestChat) || !text.InEnglish) return;
        try
        {
            for (var clock = Stopwatch.StartNew(); !_asked && clock.Elapsed < Ahead && text.Promising([], text.Compared + Some) is { Count: > 0 } some; Prepared = text.Compared)
                text.Learn(some, await brain.MeaningsAsync([.. some.Select(i => text.All[i].Text)], default));
        }
        catch (Exception ex) { Console.WriteLine($"[brainspawn] a file was not compared ahead: {ex.Message}"); }
    }

    /// <summary>The meaning of the question, after the files have learned that of their most promising passages. Null: words decide alone. That never stops an answer.</summary>
    /// <param name="asked">See <see cref="Passages.Find"/>: the question, and then what was asked before it, the last one at the end.</param>
    /// <param name="room">Files that fit into it are read as a whole.</param>
    public async Task<float[]?> MeantAsync(IReadOnlyList<(TextFile File, Passages Text)> files, IReadOnlyList<string> asked, int room, CancellationToken stop)
    {
        const int Short = 30; // letters: "And after that?" means nothing alone
        _asked = true;
        if (!On || !Possible || !Ready) return null;
        var question = asked.Count > 1 && asked[0].Length < Short ? $"{asked[^1]} {asked[0]}" : asked[0];
        var searched = files.Where(f => f.Text.Tokens > room && f.Text.InEnglish).Select(f => f.Text).ToList();
        if (searched.Count == 0 || !English.Is(question)) return null;
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(stop);
        soon.CancelAfter(Longest);
        try
        {
            if (_last?.Text != question) _last = (question, (await brain.MeaningsAsync([question], soon.Token))[0]);
            var (clock, compared) = (Stopwatch.StartNew(), 0);
            var left = searched.ConvertAll(text => (Text: text, Places: new Queue<int[]>(text.Promising(asked, Math.Max(Some, Most / searched.Count)).Chunk(Some))));
            while (left.RemoveAll(l => l.Places.Count == 0) >= 0 && left.Count > 0 && clock.Elapsed < Enough) // in turn, so that every file has its best ones compared
                foreach (var (text, places) in left)
                {
                    if (clock.Elapsed >= Enough) break;
                    var some = places.Dequeue();
                    text.Learn(some, await brain.MeaningsAsync([.. some.Select(i => text.All[i].Text)], soon.Token));
                    compared += some.Length;
                }
            (Problem, Last) = (null, $"{compared} in {clock.ElapsedMilliseconds} ms");
            return _last.Value.Meant;
        }
        catch (Exception ex)
        {
            if (stop.IsCancellationRequested) return null;
            if (ex is OperationCanceledException && _last is { } last && last.Text == question && searched.Exists(text => text.Compared > 0))
            {
                (Problem, Last) = (null, $"{searched.Sum(text => text.Compared)}, until the time was up");
                return last.Meant;
            }
            (Problem, Last) = (ex is OperationCanceledException ? "It took too long." : ex.Message, null);
            Console.WriteLine($"[brainspawn] the files were searched by words alone: {ex.Message}");
            return null;
        }
    }
}
