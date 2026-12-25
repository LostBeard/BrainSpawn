using System.Collections.Concurrent;
using System.IO.Compression;
using System.Runtime.Versioning;
using SpawnDev.AI;
using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>
/// Has models learn, one after the other, and keeps what they have learned: a folder for each lesson, with the examples and the adapter as other programs read it (PEFT), and beside the folders, in
/// "about", how each was made.
/// </summary>
[UnsupportedOSPlatform("browser")]
public sealed class School : IAsyncDisposable
{
    const string ExamplesFile = "examples.jsonl", AsideFile = "aside.jsonl", Weights = "adapter_model.safetensors", Config = "adapter_config.json";
    readonly NativeBrain _brain;
    readonly string _folder;
    readonly Action<string> _log;
    readonly JsonFiles<Lesson> _lessons;
    readonly JobQueue<Lesson> _queue;
    readonly ConcurrentDictionary<string, List<LossPoint>> _curves = [];
    readonly ConcurrentDictionary<string, CancellationTokenSource> _enough = [];

    public School(NativeBrain brain, string folder, Action<string> log)
    {
        (_brain, _folder, _log) = (brain, Path.GetFullPath(folder), log);
        _lessons = new(Path.Combine(_folder, "about"), BrainJson.Default.Lesson, l => l.Id, Lesson.Checked, log);
        _queue = new(l => l.Id, l => l.Work, LearnAsync, log, patience: 60);
        brain.LearnedGone = ForgetAsync;
    }

    /// <summary>Told of what was learned for an assistant, also in vain.</summary>
    internal Func<Lesson, Task>? LearnedFor { get; set; }

    /// <summary>Told of what is deleted.</summary>
    internal Func<Lesson, Task>? Gone { get; set; }

    internal bool Knows(string model) => _brain.Known(model) is not null;

    string FolderOf(string id) => Assistant.IsId(id) ? Path.Combine(_folder, id) : throw new ArgumentException("There is no such lesson.");

    /// <summary>Offers the models that have learned before. Examples that no lesson was made of are thrown away.</summary>
    public async Task OpenAsync()
    {
        var learned = await _lessons.ListAsync();
        foreach (var lesson in learned) if (lesson.Name is not null || lesson.For is null) await OfferAsync(lesson); // what an assistant has learned in vain is only a note
        if (!Directory.Exists(_folder)) return;
        foreach (var folder in Directory.EnumerateDirectories(_folder))
            if (Path.GetFileName(folder) is var id && Assistant.IsId(id) && !learned.Exists(l => l.Id == id) && File.Exists(Path.Combine(folder, ExamplesFile)) && !File.Exists(Path.Combine(folder, Weights)))
                try { Directory.Delete(folder, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"could not remove {folder}: {ex.Message}"); }
    }

    async Task OfferAsync(Lesson lesson)
    {
        if ((ModelCatalogue.Find(lesson.Model) ?? lesson.Of) is { } from && lesson.Name is not null && File.Exists(Path.Combine(FolderOf(lesson.Id), Weights))) await _brain.OfferLearnedAsync(lesson.Made(from), from.Name, FolderOf(lesson.Id));
        else _log($"what \"{lesson.Title}\" has learned cannot be used: its files are gone");
    }

    public async Task<SchoolState> LookAsync()
    {
        var under = _queue.All.ConvertAll(j => new LessonUnderWay(j.What with { Curve = Curve(j.What.Id) }, j.State)); // first of all, or what is done meanwhile would be in neither
        return new(under, [.. (await _lessons.ListAsync()).Where(l => !under.Exists(u => u.What.Id == l.Id)).OrderByDescending(l => l.At)], await _brain.LearnersAsync());
    }

    List<LossPoint>? Curve(string id)
    {
        if (!_curves.TryGetValue(id, out var curve)) return null;
        lock (curve) return [.. curve];
    }

    /// <summary>Reads the user's examples, and keeps them for a lesson.</summary>
    /// <param name="name">What the file is called.</param>
    /// <exception cref="ArgumentException">Nothing in it can be learned. The message says why.</exception>
    public async Task<LessonExamples> BringAsync(Stream file, string? name, CancellationToken stop)
    {
        AiTrainingSet read;
        try { read = await AiTrainingData.ReadAsync(file, ct: stop); }
        catch (FormatException ex) { throw new ArgumentException(ex.Message, ex); }
        if (read.Examples.Count == 0) throw new ArgumentException($"There is no example in it that can be used. {read.Problems.FirstOrDefault()}".Trim());
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(FolderOf(id));
        await using (var kept = File.Create(Path.Combine(FolderOf(id), ExamplesFile))) await AiTrainingData.WriteAsync(kept, read.Examples, stop);
        return new(id, name?.Trim() is { Length: > 0 } called ? Path.GetFileName(called) : "examples", read.Format, read.Examples.Count, [.. read.Problems], read.LeftOut);
    }

    async Task<IReadOnlyList<AiTrainingExample>> ExamplesOfAsync(string id, CancellationToken stop, string name = ExamplesFile)
    {
        if (!File.Exists(Path.Combine(FolderOf(id), name))) throw new IOException("These examples are not here any more. Choose their file again.");
        await using var file = File.OpenRead(Path.Combine(FolderOf(id), name));
        return (await AiTrainingData.ReadAsync(file, ct: stop)).Examples;
    }

    /// <summary>Some of the examples as the model will see them. It needs no chip.</summary>
    public async Task<List<AiTrainingPreview>> PreviewAsync(string id, string model, int from, int count, int longest, CancellationToken stop)
        => [.. await _brain.PreviewAsync(model, [.. (await ExamplesOfAsync(id, stop)).Skip(Math.Max(0, from)).Take(Math.Clamp(count, 1, 20))], longest, stop)];

    /// <summary>Starts it, or puts it behind the others.</summary>
    /// <exception cref="ArgumentException">No model can learn that.</exception>
    public async Task StartAsync(Lesson wish, CancellationToken stop) =>
        _queue.Start(await ReadyAsync(wish with { For = null, Marks = null, Aside = null, Rival = null, Instead = null }) with { Examples = (await ExamplesOfAsync(wish.Id, stop)).Count });

    /// <summary>The same with examples that are here already.</summary>
    internal async Task StartAsync(Lesson wish, IReadOnlyList<AiTrainingExample> learn, IReadOnlyList<AiTrainingExample> aside, CancellationToken stop)
    {
        var good = await ReadyAsync(wish);
        Directory.CreateDirectory(FolderOf(good.Id));
        foreach (var (name, examples) in new[] { (ExamplesFile, learn), (AsideFile, aside) })
        {
            await using var file = File.Create(Path.Combine(FolderOf(good.Id), name));
            await AiTrainingData.WriteAsync(file, examples, stop);
        }
        _queue.Start(good with { Examples = learn.Count + aside.Count });
    }

    async Task<Lesson> ReadyAsync(Lesson wish)
    {
        if (Lesson.Checked(wish) is not { } good) throw new ArgumentException("That is nothing a model can learn here.");
        if (!(await _brain.LearnersAsync()).Contains(good.Model) || _brain.Known(good.Model) is not { } model) throw new ArgumentException($"{_brain.Known(good.Model)?.Title ?? good.Model} cannot learn on this device.");
        if ((await _lessons.ListAsync()).Exists(l => l.Id == good.Id)) throw new ArgumentException("This lesson has been learned already.");
        if (good.From is { } before && !File.Exists(Path.Combine(FolderOf(before), Weights))) throw new IOException("What it was to go on from is not here any more.");
        return good with { Title = good.Title.Trim(), Of = model, At = DateTimeOffset.Now, Name = null, Before = null, After = null, Others = null, Curve = null };
    }

    async Task LearnAsync(Lesson lesson, JobReport report, CancellationToken stop)
    {
        using var enough = new CancellationTokenSource();
        var curve = new List<LossPoint>();
        (_curves[lesson.Id], _enough[lesson.Id]) = (curve, enough);
        try
        {
            var folder = FolderOf(lesson.Id);
            var (done, total, best) = (0L, lesson.Work, new List<double>()); // the best loss until each round
            async Task<AiAdapterFiles?> ReadAsync(string? of) => of is null ? null : new(await File.ReadAllBytesAsync(Path.Combine(FolderOf(of), Weights), stop), await File.ReadAllTextAsync(Path.Combine(FolderOf(of), Config), stop));
            var made = await _brain.TeachAsync(new AiTrainingRequest(lesson.Model, await ExamplesOfAsync(lesson.Id, stop))
            {
                Rounds = lesson.Rounds, Rank = lesson.Room, LearningRate = lesson.Speed, MaxTokens = lesson.LongestExample, StepSize = lesson.StepSize, BaseModel = lesson.Of?.Repo, From = await ReadAsync(lesson.From), Enough = enough.Token,
                KeptAside = lesson.For is null ? null : await ExamplesOfAsync(lesson.Id, stop, AsideFile), Rival = await ReadAsync(lesson.Rival),
                Progress = p =>
                {
                    if (p is { Stage: AiTrainingStage.Learning or AiTrainingStage.Checking, Done: > 0 }) done++;
                    if (lesson.For is not null && p is { Stage: AiTrainingStage.Checking, Loss: { } now })
                    {
                        best.Add(best.Count == 0 ? now : Math.Min(now, best[^1]));
                        if (best.Count > Patience && best[^1] > best[^(Patience + 1)] - Noticeable) enough.Cancel(); // from here on it only learns the examples by heart, and forgets other things for them
                    }
                    if (p.Loss is { } loss) lock (curve) curve.Add(new(p.Stage == AiTrainingStage.Checking ? p.Round : p.Round - 1 + (double)p.Done / p.Total, loss, p.Stage == AiTrainingStage.Checking));
                    report(Math.Min(done, total), total, enough.IsCancellationRequested ? "Finishing" : p.Stage switch
                    {
                        AiTrainingStage.Reading => "Reading the examples",
                        AiTrainingStage.Loading => "Loading the model",
                        AiTrainingStage.Checking => p.Round == 0 ? "Checking how good it is before" : $"Checking how good it is after round {p.Round}",
                        _ => $"Learning, round {p.Round} of {p.Rounds}",
                    });
                },
            }, stop);
            lesson = lesson with
            {
                Before = made.Before, After = made.After, Others = made.Rival, Best = made.Round, Steps = made.Steps, LeftOut = made.LeftOut, Seconds = made.Milliseconds / 1000, Curve = Curve(lesson.Id), At = DateTimeOffset.Now,
            };
            if (lesson.For is not null) foreach (var name in new[] { ExamplesFile, AsideFile }) File.Delete(Path.Combine(folder, name)); // they are copies of what is marked
            if (lesson is { For: not null, IsBetter: false })
            {
                await _lessons.SaveAsync(lesson);
                if (LearnedFor is { } vain) await vain(lesson);
                return;
            }
            await File.WriteAllTextAsync(Path.Combine(folder, Config), made.Adapter.Config, CancellationToken.None);
            await File.WriteAllBytesAsync(Path.Combine(folder, Weights + ".new"), made.Adapter.Weights, CancellationToken.None);
            File.Move(Path.Combine(folder, Weights + ".new"), Path.Combine(folder, Weights), overwrite: true); // whole or not at all
            lesson = lesson with { Name = lesson.NameApart(_brain.Names), Bytes = made.Adapter.Weights.Length };
            await OfferAsync(lesson);
            await _lessons.SaveAsync(lesson);
            if (lesson.For is not null && LearnedFor is { } learned) await learned(lesson);
        }
        finally
        {
            RemoveCopies(lesson);
            _enough.TryRemove(lesson.Id, out _);
            _curves.TryRemove(lesson.Id, out _);
        }
    }

    /// <summary>So many rounds without getting noticeably better are enough for an assistant.</summary>
    const int Patience = 3;

    /// <summary>Of the loss. Nobody could tell two models apart that differ by less.</summary>
    const double Noticeable = .02;

    /// <summary>Ends a lesson.</summary>
    /// <param name="keep">What it has learned until now is kept. That takes until the end of the example it is at.</param>
    public async Task StopAsync(string id, bool keep)
    {
        if (keep && _enough.TryGetValue(id, out var enough)) { enough.Cancel(); return; }
        var waits = _queue.All.Find(j => j.What.Id == id).What;
        await _queue.StopAsync(id);
        if (waits is not null) RemoveCopies(waits); // it may never have begun
    }

    /// <summary>What an assistant was to learn from is kept as marks. When nothing came of it, the copies for the lesson have no use.</summary>
    void RemoveCopies(Lesson lesson)
    {
        var folder = FolderOf(lesson.Id);
        if (lesson.For is not null && Directory.Exists(folder) && !File.Exists(Path.Combine(folder, Weights))) Directory.Delete(folder, recursive: true);
    }

    /// <summary>Removes what was learned, and its examples. The model that learned it stays.</summary>
    public async Task<bool> DeleteAsync(string id)
    {
        var folder = FolderOf(id);
        if ((await _lessons.ListAsync()).Find(l => l.Id == id) is not { } lesson) return false;
        if (lesson.Name is not null) await _brain.WithdrawLearnedAsync(lesson.Name);
        await _lessons.DeleteAsync(id); // first of all: a folder without this is cleared away
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        if (Gone is { } gone) await gone(lesson);
        return true;
    }

    /// <summary>Another program has deleted the model.</summary>
    async Task ForgetAsync(string name)
    {
        try { if ((await _lessons.ListAsync()).Find(l => l.Name == name) is { } lesson) await DeleteAsync(lesson.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log($"{name} could not be removed: {ex.Message}"); }
    }

    /// <summary>What was learned as other programs read it: a ZIP file with an adapter in PEFT's format. The examples are not in it.</summary>
    /// <returns>What to call the file. Null: there is no such lesson.</returns>
    public async Task<string?> PackAsync(string id, Stream zip, CancellationToken stop)
    {
        if ((await _lessons.ListAsync()).Find(l => l.Id == id) is not { Name: not null } lesson) return null;
        await using var pack = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var name in new[] { Config, Weights })
        {
            await using var entry = await pack.CreateEntry(name, CompressionLevel.NoCompression).OpenAsync(stop);
            await using var file = File.OpenRead(Path.Combine(FolderOf(id), name));
            await file.CopyToAsync(entry, stop);
        }
        return lesson.Name[..lesson.Name.IndexOf(':')] + "-adapter.zip";
    }

    public async ValueTask DisposeAsync()
    {
        await _queue.StopAllAsync();
        _brain.LearnedGone = null;
    }
}
