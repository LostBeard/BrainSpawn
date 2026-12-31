using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using BrainSpawn.Web.Services;
using SpawnDev.AI;

namespace BrainSpawn.Web.Chat;

/// <summary>What restoring a backup would do, worked out before anything is changed.</summary>
/// <param name="Made">When the backup was made.</param>
/// <param name="Kinds">For each kind that is in it: how many are new here, take the place of an older one, are here already, or stay as they are here because those are newer.</param>
/// <param name="Letters">About what it will take on the disk.</param>
public sealed record RestorePlan(DateTime Made, IReadOnlyDictionary<string, Dictionary<Restoring, int>> Kinds, IReadOnlyDictionary<string, string> Settings, long Letters, IReadOnlyList<Func<Task>> Steps)
{
    /// <summary>Tool servers that are programs, which nothing can start in a browser.</summary>
    public int Programs { get; init; }

    public int Of(string kind, params Restoring[] what) => Kinds.TryGetValue(kind, out var all) ? all.Where(k => what.Contains(k.Key)).Sum(k => k.Value) : 0;
}

/// <summary>
/// Everything the user has here, in one file, and back. The same in a browser and in the desktop app: chats, files, pictures and recipes are in the storage of the page in both, and assistants,
/// their notes and skills come from wherever this one keeps them.
/// </summary>
public sealed class BackupDesk(IAssistantStore assistants, IMemoryStore memories, ISkillStore skills, IToolServers servers, IEngine engine, LocalStore store)
{
    /// <summary>In the storage of the page. Files before the chats they belong to: a restore that breaks off leaves no chat without its files, and can be repeated.</summary>
    static readonly string[] Here = ["documents", "pictures", "projects", "chats", "recipe-files", "recipes", "recipe-results"];

    /// <summary>The settings that go along. All others stay here, above all who this device is in the hive.</summary>
    static readonly string[] Settings =
    [
        "brainspawn.theme", SidebarPins.Key, "brainspawn.chat.settings", "brainspawn.chat.presets", "brainspawn.me", "brainspawn.voice", "brainspawn.voice.pace", "brainspawn.dictation.language",
        "brainspawn.translate.from", "brainspawn.translate.to", "brainspawn.translate.model", "brainspawn.models.favorites",
    ];

    /// <summary>The added models are one list: their names cannot be names of files.</summary>
    const string AddedModels = "added";

    const string Damaged = "This backup is damaged, so nothing was changed.";

    /// <summary>How many there are of each kind. Nothing is read for it but the names.</summary>
    public async Task<Dictionary<string, int>> CountAsync()
    {
        var texts = await Texts.PlaceAsync();
        var count = new Dictionary<string, int> { ["assistants"] = (await assistants.ListAsync()).Count, ["skills"] = (await skills.ListAsync()).Count };
        foreach (var kind in Here) count[kind] = (await texts.NamesAsync(kind)).Count;
        (count["tool-servers"], count["models"]) = ((await ServersAsync()).Count, (await AddedAsync()).Count);
        return count;
    }

    /// <summary>Not one whose id could not be the name of a file in the backup.</summary>
    async Task<List<ToolServer>> ServersAsync() => [.. (await servers.ServersAsync()).Where(s => ToolServer.IsId(s.Id) && s.Id[0] != '-')];

    /// <summary>The models that the user has added, from places where everybody finds them again.</summary>
    async Task<List<ModelInfo>> AddedAsync() => [.. (await engine.OnDeviceAsync()).Values.Where(s => s is { Owner: null, Other: not null }).Select(s => s.Other!).Where(IsPublic)];

    static bool IsPublic(ModelInfo? one) => one is { Private: false, Name.Length: > 0 and < 300, Title.Length: > 0 and < 300, About.Length: < 2000, Repo: not null, File: not null, Bytes: >= 0 } && (one.IsFromHub || one.IsFromOllama) && ModelCatalogue.Known(one.Name) is null;

    /// <param name="progress">How many things are in it so far.</param>
    public async Task<byte[]> SaveAsync(Action<int> progress)
    {
        var settings = Settings.Select(s => (s, store.Get(s))).Where(s => s.Item2 is not null).ToDictionary(s => s.s, s => s.Item2!);
        using var file = new MemoryStream();
        await Backup.WriteAsync(file, DateTime.UtcNow, settings, ItemsAsync(progress));
        return file.ToArray();
    }

    async IAsyncEnumerable<BackupItem> ItemsAsync(Action<int> progress)
    {
        var (texts, done) = (await Texts.PlaceAsync(), 0);
        foreach (var kind in Here)
            foreach (var name in await texts.NamesAsync(kind))
            {
                // One that is damaged here would make the whole backup useless.
                if (await texts.ReadAsync(kind, name) is not { } text || !IsGood(new(kind, name[..^Texts.Ending.Length], text))) continue;
                yield return new(kind, name[..^Texts.Ending.Length], text);
                progress(++done);
            }
        foreach (var one in await skills.ListAsync())
        {
            yield return new("skills", one.Id, JsonSerializer.Serialize(one, BrainJson.Default.SavedSkill));
            progress(++done);
        }
        foreach (var one in await ServersAsync())
        {
            yield return new("tool-servers", one.Id, JsonSerializer.Serialize(one.WithoutKeys(), BrainJson.Default.ToolServer));
            progress(++done);
        }
        if (await AddedAsync() is { Count: > 0 } added) yield return new("models", AddedModels, JsonSerializer.Serialize(added, BrainJson.Default.ListModelInfo));
        var all = await assistants.ListAsync();
        foreach (var one in all)
        {
            yield return new("assistants", one.Id, JsonSerializer.Serialize(one, BrainJson.Default.Assistant));
            progress(++done);
        }
        foreach (var id in all.Select(a => a.Id).Append(Memories.Shared).Concat((await texts.NamesAsync("projects")).Select(n => n[..^Texts.Ending.Length]).Where(Assistant.IsId)))
            if (await memories.ReadAsync(id) is { Count: > 0 } notes) yield return new("memories", id, JsonSerializer.Serialize(notes, BrainJson.Default.ListAiMemoryEntry));
    }

    /// <summary>It is what its kind says, under its own name: the pages of the app would trip over anything else.</summary>
    static bool IsGood(BackupItem item)
    {
        try
        {
            return item.Kind switch
            {
                "chats" => JsonSerializer.Deserialize(item.Text, ChatJson.Default.SavedChat) is { Title: not null, Messages: not null } chat && chat.Id == item.Id && Assistant.IsId(chat.Id) && chat.Messages.All(m => m is { Role: "user" or "assistant", Text: not null }),
                "projects" => Project.Checked(JsonSerializer.Deserialize(item.Text, ChatJson.Default.Project))?.Id == item.Id,
                "documents" => JsonSerializer.Deserialize(item.Text, ChatJson.Default.TextFile) is { Name: not null, Pages: not null } file && file.Id == item.Id && Assistant.IsId(file.Id),
                "pictures" => JsonSerializer.Deserialize(item.Text, ChatJson.Default.SavedPicture) is { Type: not null, Data: not null } picture && picture.Type.StartsWith("image/", StringComparison.Ordinal),
                "recipes" => Recipe.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.Recipe))?.Id == item.Id,
                "recipe-files" => JsonSerializer.Deserialize(item.Text, BrainJson.Default.RecipeSeed) is { File: not null, Columns: not null, Rows: not null } && Assistant.IsId(item.Id),
                "recipe-results" => JsonSerializer.Deserialize(item.Text, BrainJson.Default.RecipeResult) is { Name: not null, Lines: not null } result && result.Id == item.Id && Assistant.IsId(result.Id),
                "assistants" => Assistant.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.Assistant))?.Id == item.Id,
                "skills" => SavedSkill.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.SavedSkill))?.Id == item.Id,
                "tool-servers" => ToolServer.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.ToolServer))?.Id == item.Id,
                "models" => item.Id == AddedModels && JsonSerializer.Deserialize(item.Text, BrainJson.Default.ListModelInfo) is { Count: <= 10_000 },
                "memories" => JsonSerializer.Deserialize(item.Text, BrainJson.Default.ListAiMemoryEntry) is not null && Assistant.IsId(item.Id),
                _ => false,
            };
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Reads and checks all of it, and compares it with what is here. Changes nothing.</summary>
    /// <exception cref="IOException">It cannot be used. The message is for the user.</exception>
    public async Task<RestorePlan> LookAsync(byte[] file)
    {
        using var stream = new MemoryStream(file);
        var backup = await Backup.ReadAsync(stream);
        if (!backup.Items.All(IsGood)) throw new IOException(Damaged);
        var texts = await Texts.PlaceAsync();
        var (kinds, steps, letters) = (new Dictionary<string, Dictionary<Restoring, int>>(), new List<Func<Task>>(), 0L);
        void Count(string kind, Restoring what)
        {
            var all = kinds.TryGetValue(kind, out var known) ? known : kinds[kind] = [];
            all[what] = all.GetValueOrDefault(what) + 1;
        }

        // A chat that stays as it is here does not need the files it had in the backup.
        var (chats, wanted) = (new Dictionary<string, Restoring>(), new HashSet<string>());
        foreach (var item in backup.Items.Where(i => i.Kind == "chats"))
        {
            chats[item.Id] = Backup.Compare(item, await texts.ReadAsync("chats", item.Id + Texts.Ending));
            if (chats[item.Id] != Restoring.Kept) foreach (var added in JsonSerializer.Deserialize(item.Text, ChatJson.Default.SavedChat)!.Files ?? []) wanted.Add(added.Id);
        }

        foreach (var item in backup.Items.Where(i => i.Kind == "projects"))
            if (Backup.Compare(item, await texts.ReadAsync("projects", item.Id + Texts.Ending)) != Restoring.Kept)
                foreach (var added in Project.Checked(JsonSerializer.Deserialize(item.Text, ChatJson.Default.Project))!.Files ?? []) wanted.Add(added.Id);

        foreach (var kind in Here)
            foreach (var item in backup.Items.Where(i => i.Kind == kind))
            {
                if (kind == "documents" && !wanted.Contains(item.Id)) continue;
                if (kind == "pictures" && chats.GetValueOrDefault(item.Id.Split('-')[0], Restoring.Kept) == Restoring.Kept) continue;
                var what = kind == "chats" ? chats[item.Id] : Backup.Compare(item, await texts.ReadAsync(kind, item.Id + Texts.Ending));
                Count(kind, what);
                if (what is not (Restoring.Added or Restoring.Renewed)) continue;
                letters += item.Text.Length;
                steps.Add(() => texts.WriteAsync(kind, item.Id + Texts.Ending, item.Text));
            }

        var here = (await assistants.ListAsync()).ToDictionary(a => a.Id);
        foreach (var item in backup.Items.Where(i => i.Kind == "assistants"))
        {
            var one = Assistant.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.Assistant))!;
            var what = Backup.Compare(item, here.TryGetValue(one.Id, out var ours) ? JsonSerializer.Serialize(ours, BrainJson.Default.Assistant) : null);
            Count("assistants", what);
            if (what is not (Restoring.Added or Restoring.Renewed)) continue;
            letters += item.Text.Length;
            // The file may be somebody else's. Without asking, a model would use whatever tools there are here.
            steps.Add(() => assistants.SaveAsync(one.Permission == ToolPermission.NeverAsk ? one with { Permission = ToolPermission.AskWhenRisky } : one));
        }

        var known = (await skills.ListAsync()).ToDictionary(s => s.Id);
        foreach (var item in backup.Items.Where(i => i.Kind == "skills"))
        {
            var one = SavedSkill.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.SavedSkill))!;
            var what = Backup.Compare(item, known.TryGetValue(one.Id, out var ours) ? JsonSerializer.Serialize(ours, BrainJson.Default.SavedSkill) : null);
            // Another one here has its name: two of the same name could not be told apart in a chat.
            if (what is Restoring.Added or Restoring.Renewed && known.Values.Any(s => s.Id != one.Id && s.Skill.Name == one.Skill.Name)) what = Restoring.Kept;
            Count("skills", what);
            if (what is not (Restoring.Added or Restoring.Renewed)) continue;
            letters += item.Text.Length;
            steps.Add(() => skills.SaveAsync(one));
        }

        var (connected, programs) = ((await servers.ServersAsync()).ToDictionary(s => s.Id), 0);
        foreach (var item in backup.Items.Where(i => i.Kind == "tool-servers"))
        {
            var one = ToolServer.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.ToolServer))!.WithoutKeys();
            if (one.Program is not null && !servers.CanStartPrograms) { programs++; continue; }
            // One that is here stays: it has its keys, and only the user knows whether they belong to the other address.
            var what = !connected.TryGetValue(one.Id, out var ours) ? Restoring.Added : ours.WithoutKeys() is var plain && plain.Address == one.Address && plain.CommandLine == one.CommandLine ? Restoring.Same : Restoring.Kept;
            Count("tool-servers", what);
            // The file may be somebody else's, and a server may be any program: nothing is started or asked before the user has switched it on.
            if (what == Restoring.Added) steps.Add(() => servers.SaveAsync(one with { On = false, Secrets = null })); // a key without a value is none, and the page says that they are missing
        }

        var listed = (await AddedAsync()).Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var one in backup.Items.Where(i => i.Kind == "models").SelectMany(i => JsonSerializer.Deserialize(i.Text, BrainJson.Default.ListModelInfo)!).Where(IsPublic))
        {
            var what = listed.Add(one.Name) ? Restoring.Added : Restoring.Same;
            Count("models", what);
            if (what == Restoring.Added) steps.Add(() => engine.AddAsync(one));
        }

        foreach (var item in backup.Items.Where(i => i.Kind == "memories"))
        {
            var noted = (await memories.ReadAsync(item.Id)).Select(n => n.Text).ToHashSet();
            var missing = Memories.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.ListAiMemoryEntry)).Where(n => !noted.Contains(n.Text)).ToList();
            foreach (var _ in missing) Count("memories", Restoring.Added);
            if (missing.Count > 0) steps.Add(() => memories.ChangeAsync(item.Id, new(Put: missing)));
        }
        return new(backup.Made, kinds, backup.Settings.Where(s => Settings.Contains(s.Key)).ToDictionary(), letters, steps) { Programs = programs };
    }

    /// <summary>Does it. The page has to be loaded anew afterwards, because parts of the app hold what was here before.</summary>
    /// <param name="settings">Those of the backup take the place of the ones here.</param>
    /// <exception cref="IOException">It broke off. What was restored until then stays, and the same backup can be restored again.</exception>
    public async Task RestoreAsync(RestorePlan plan, bool settings, Action<int> progress)
    {
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            try { await plan.Steps[i](); }
            catch (Exception ex) { throw new IOException($"It stopped after {i} of {plan.Steps.Count}. What was restored until then stays, and you can restore the same backup again. ({ex.Message})", ex); }
            progress(i + 1);
        }
        if (settings) foreach (var (name, value) in plan.Settings) store.Set(name, value);
    }
}
