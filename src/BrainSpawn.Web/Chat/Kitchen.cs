using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using SpawnDev.AI;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <summary>
/// The recipes of this device, and the run that is under way. It is no part of the page, because a run takes long, and the user may look at something else meanwhile.
/// All of it is in the browser's private storage of this site, in the desktop app too.
/// </summary>
public sealed class Kitchen(BrainClient brain, SpawnJSRuntime js, HttpClient http)
{
    public const int Tested = 3;
    /// <summary>For each row that is wanted, so many are tried at most. A check that nothing passes would run forever otherwise.</summary>
    const int MostTries = 4;

    readonly JsonFolder<Recipe> _recipes = new("recipes", BrainJson.Default.Recipe);
    readonly JsonFolder<RecipeSeed> _seeds = new("recipe-files", BrainJson.Default.RecipeSeed);
    readonly JsonFolder<RecipeResult> _results = new("recipe-results", BrainJson.Default.RecipeResult);
    Task? _loading;
    CancellationTokenSource? _stop;

    public event Action? Changed;

    public bool Loaded { get; private set; }
    public string? Problem { get; private set; }
    /// <summary>The last changed first.</summary>
    public IReadOnlyList<Recipe> All { get; private set; } = [];
    public IReadOnlyList<RecipeResult> Results { get; private set; } = [];

    public Recipe? Find(string id) => All.FirstOrDefault(r => r.Id == id);
    public ModelInfo ModelOf(Recipe recipe) => (recipe.Model is { } name ? brain.Find(name) : null) ?? brain.Model;
    ModelInfo ModelOf(Recipe recipe, RecipeStep step) => (step.Model is { } name ? brain.Find(name) : null) ?? ModelOf(recipe);
    /// <summary>All that it asks, each of them once.</summary>
    public List<ModelInfo> ModelsOf(Recipe recipe) => [.. recipe.Steps.Where(s => s.Asks).Select(s => ModelOf(recipe, s)).DistinctBy(m => m.Name)];

    // What is under way, or was last.
    public bool Busy => _stop is not null;
    /// <summary>The id of its recipe.</summary>
    public string? Running { get; private set; }
    public bool Testing { get; private set; }
    public int Good { get; private set; }
    public int LeftOut { get; private set; }
    public int Wanted { get; private set; }
    /// <summary>Which step it is at.</summary>
    public int Step { get; private set; }
    /// <summary>What the engine does before a model writes.</summary>
    public (string Text, int Percent)? Activity { get; private set; }
    public string? Error { get; private set; }
    /// <summary>What the user should know about how it ended.</summary>
    public string? Note { get; private set; }
    /// <summary>The rows of the test, with the example that each has become.</summary>
    public List<(RecipeRow Row, string? Example)> Tried { get; } = [];

    public Task LoadAsync() => _loading ??= LoadOnceAsync();

    async Task LoadOnceAsync()
    {
        try
        {
            All = [.. (await _recipes.ListAsync()).Select(Recipe.Checked).OfType<Recipe>().OrderByDescending(r => r.Updated)];
            Results = [.. (await _results.ListAsync()).Where(r => Assistant.IsId(r.Id) && r.Lines is not null).OrderByDescending(r => r.At)];
        }
        catch (Exception ex) { Problem = ex.Message; } // a private window may have no storage
        Loaded = true;
        Changed?.Invoke();
    }

    public async Task SaveAsync(Recipe recipe)
    {
        var good = Recipe.Checked(recipe with { Updated = DateTime.UtcNow })!;
        All = [good, .. All.Where(r => r.Id != good.Id)];
        Changed?.Invoke();
        await _recipes.SaveAsync(good.Id, good);
    }

    /// <summary>What it has made stays.</summary>
    public async Task DeleteAsync(Recipe recipe)
    {
        if (Running == recipe.Id) Stop();
        All = [.. All.Where(r => r.Id != recipe.Id)];
        Changed?.Invoke();
        await _recipes.DeleteAsync(recipe.Id);
        await _seeds.DeleteAsync(recipe.Id);
    }

    /// <summary>The recipe goes through this file from now on.</summary>
    public async Task<Recipe> BringAsync(Recipe recipe, TextFile file, Func<ValueTask> pause) => await BringAsync(recipe, await RecipeSeed.OfAsync(file, pause), null);

    /// <summary>The recipe goes through this data set from now on.</summary>
    public async Task<Recipe> BringAsync(Recipe recipe, HubPart data, Action<int> progress) => await BringAsync(recipe, await HubData.ReadAsync(http, data, progress), data);

    public Task<List<HubPart>> PartsAsync(string name, int rows) => HubData.PartsAsync(http, name, rows);

    async Task<Recipe> BringAsync(Recipe recipe, RecipeSeed seed, HubPart? data)
    {
        await _seeds.SaveAsync(recipe.Id, seed);
        var now = recipe with { File = seed.File, Data = data, Columns = seed.Columns, Rows = Math.Min(seed.Rows.Count, Recipe.MostRows) };
        await SaveAsync(now);
        return Find(now.Id)!;
    }

    public async Task<Recipe> WithoutFileAsync(Recipe recipe)
    {
        await SaveAsync(recipe with { File = null, Data = null, Columns = null });
        await _seeds.DeleteAsync(recipe.Id);
        return Find(recipe.Id)!;
    }

    public async Task DeleteAsync(RecipeResult result)
    {
        Results = [.. Results.Where(r => r.Id != result.Id)];
        Changed?.Invoke();
        await _results.DeleteAsync(result.Id);
    }

    public void Stop() => _stop?.Cancel();

    /// <param name="test">Only a few rows, which are shown and not kept.</param>
    public async Task RunAsync(Recipe recipe, bool test)
    {
        if (Busy || recipe.Problems().Count > 0) return;
        using var stop = _stop = new CancellationTokenSource();
        (Running, Testing, Good, LeftOut, Wanted, Step, Error, Note, Activity) = (recipe.Id, test, 0, 0, test ? Tested : recipe.Rows, 0, null, null, null);
        if (test) Tried.Clear();
        Changed?.Invoke();
        var made = new RecipeResult(Guid.NewGuid().ToString("N"), recipe.Id, recipe.Name, DateTime.UtcNow, Wanted, [], []);
        var model = ModelOf(recipe);
        var kept = 0;
        try
        {
            var seed = recipe.File is null ? null : await _seeds.ReadAsync(recipe.Id) ?? await FetchAsync(recipe, stop.Token) ?? throw new IOException($"{recipe.File} is no longer on this device. Choose the file again.");
            var run = new RecipeRun(recipe, Random.Shared.NextDouble, async (step, messages, options, off) =>
            {
                var (text, one) = (new System.Text.StringBuilder(), model = ModelOf(recipe, step));
                Activity = ("Getting ready", -1);
                Changed?.Invoke();
                using var watched = CancellationTokenSource.CreateLinkedTokenSource(off);
                var watching = WatchAsync(one, watched.Token);
                try
                {
                    await brain.AskAsync(one, messages, options, null, piece =>
                    {
                        text.Append(piece);
                        if (Activity is null) return;
                        Activity = null;
                        Changed?.Invoke();
                    }, _ => { }, off);
                }
                finally
                {
                    watched.Cancel();
                    await watching;
                    Activity = null;
                }
                return text.ToString();
            });
            for (var at = 0; test ? at < Tested : Good < Wanted && at < Wanted * (long)MostTries; at++)
            {
                var row = await run.NextAsync(seed?.Row(at), i => { Step = i; Changed?.Invoke(); }, stop.Token);
                if (row.Left is null) Good++; else LeftOut++;
                if (test) Tried.Add((row, row.Left is null ? run.Example(row) : null));
                else if (row.Left is null) made.Lines.Add(run.Example(row));
                else made.Left[row.Left] = made.Left.GetValueOrDefault(row.Left) + 1;
                if (made.Lines.Count >= kept + Math.Max(5, kept / 10)) { kept = made.Lines.Count; await _results.SaveAsync(made.Id, made); } // nothing of a long night is lost when the computer goes off
                Changed?.Invoke();
                await Task.Yield();
            }
            if (!test && Good < Wanted) Note = $"It stopped at {Good:N0} of {Wanted:N0} examples, because most rows were left out.";
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { Note = test ? "You stopped the test." : made.Lines.Count > 0 ? "You stopped it. What was made until then is kept." : "You stopped it."; }
        catch (Exception ex)
        {
            Console.WriteLine($"[recipes] {ex}");
            Error = await brain.ShortOfRoomAsync(model) ?? ex.Message;
        }
        try
        {
            if (made.Lines.Count > 0)
            {
                await _results.SaveAsync(made.Id, made);
                Results = [made, .. Results];
            }
        }
        catch (Exception ex) { Error = "The examples couldn't be saved: " + ex.Message; }
        (_stop, Activity) = (null, null);
        Changed?.Invoke();
    }

    /// <summary>A recipe that came from somewhere else brings the name of its data set, not the rows.</summary>
    async Task<RecipeSeed?> FetchAsync(Recipe recipe, CancellationToken stop)
    {
        if (recipe.Data is not { } data) return null;
        Activity = ($"Getting {data.Name}", -1);
        Changed?.Invoke();
        try
        {
            var seed = await HubData.ReadAsync(http, data, _ => { }, stop);
            await _seeds.SaveAsync(recipe.Id, seed);
            return seed;
        }
        catch (IOException ex) { throw new IOException($"{data.Name} couldn't be used. {ex.Message}", ex); }
        finally { Activity = null; }
    }

    async Task WatchAsync(ModelInfo model, CancellationToken stop)
    {
        try
        {
            while (Activity is not null)
            {
                await Task.Delay(500, stop);
                var now = await brain.ProgressAsync(model);
                if (Activity is null || stop.IsCancellationRequested) return;
                Activity = now ?? ("Reading", -1);
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Console.WriteLine($"[recipes] what the engine does is unknown: {ex.Message}"); }
    }

    static string FileOf(RecipeResult result) => ChatFile.Safe(result.Name, "Examples") + ".jsonl";

    public void Save(RecipeResult result) => ChatFile.Save(js, FileOf(result), string.Join('\n', result.Lines) + "\n", "application/jsonl");

    /// <summary>The Train page has them then.</summary>
    public async Task LearnAsync(RecipeResult result, Classroom room)
    {
        using var lines = new Blob([string.Join('\n', result.Lines)]);
        await room.BringAsync(lines, FileOf(result));
    }

    /// <summary>To pass it on. The user's file is not in it.</summary>
    public void Export(Recipe recipe) =>
        ChatFile.Save(js, ChatFile.Safe(recipe.Name, "Recipe") + ".recipe.json", System.Text.Json.JsonSerializer.Serialize(recipe, BrainJson.Default.Recipe), "application/json");

    /// <exception cref="IOException">It is no recipe. With a sentence.</exception>
    public async Task<Recipe> ImportAsync(Blob file)
    {
        if (file.Size > 2_000_000) throw new IOException("This file is too large to be a recipe.");
        Recipe? read;
        try { read = System.Text.Json.JsonSerializer.Deserialize(await file.Text(), BrainJson.Default.Recipe); }
        catch (System.Text.Json.JsonException) { read = null; }
        var good = Recipe.Checked(read is null ? null : read with { Id = Guid.NewGuid().ToString("N") }) ?? throw new IOException("There's no recipe in this file.");
        await SaveAsync(good);
        return Find(good.Id)!;
    }
}
