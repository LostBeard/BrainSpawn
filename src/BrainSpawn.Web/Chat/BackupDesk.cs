using System.Text.Json;
using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using BrainSpawn.Web.Services;
using SpawnDev.AI;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <summary>What restoring a backup would do, worked out before anything is changed.</summary>
/// <param name="Made">When the backup was made.</param>
/// <param name="Kinds">For each kind that is in it: how many are new here, take the place of an older one, are here already, or stay as they are here because those are newer.</param>
/// <param name="Letters">About what it will take on the disk.</param>
public sealed record RestorePlan(DateTime Made, IReadOnlyDictionary<string, Dictionary<Restoring, int>> Kinds, IReadOnlyDictionary<string, string> Settings, long Letters, IReadOnlyList<Func<Task>> Steps)
{
    /// <summary>Tool servers that are programs, which nothing can start in a browser.</summary>
    public int Programs { get; init; }

    /// <summary>Scheduled tasks, which a browser does not have.</summary>
    public int Tasks { get; init; }

    public int Of(string kind, params Restoring[] what) => Kinds.TryGetValue(kind, out var all) ? all.Where(k => what.Contains(k.Key)).Sum(k => k.Value) : 0;
}

/// <summary>
/// Everything the user has here, in one file, and back. The same in a browser and in the desktop app: chats, files, pictures and recipes are in the storage of the page in both, and assistants,
/// their notes and skills come from wherever this one keeps them.
/// </summary>
public sealed class BackupDesk(IAssistantStore assistants, IMemoryStore memories, ISkillStore skills, IToolServers servers, IProviders providers, IEngine engine, IWorkshop workshop, LocalStore store, DesktopClient desktop)
{
    /// <summary>In the storage of the page. Files before the chats they belong to: a restore that breaks off leaves no chat without its files, and can be repeated.</summary>
    static readonly string[] Here = ["documents", "pictures", "projects", "chats", "recipe-files", "recipes", "recipe-results"];

    /// <summary>The settings that go along. All others stay here, above all who this device is in the hive.</summary>
    static readonly string[] Settings =
    [
        "brainspawn.theme", "brainspawn.accent", SidebarPins.Key, "brainspawn.chat.settings", "brainspawn.chat.presets", "brainspawn.me", "brainspawn.voice", "brainspawn.voice.pace", "brainspawn.dictation.language",
        "brainspawn.translate.from", "brainspawn.translate.to", "brainspawn.translate.model", Transcriber.LanguageKey, "brainspawn.models.favorites",
    ];

    /// <summary>The added models are one list: their names cannot be names of files.</summary>
    const string AddedModels = "added";

    /// <summary>In bytes. All but the files of what was made is read into memory.</summary>
    const long LargestText = 1_000_000_000;

    const string Damaged = "This backup is damaged, so nothing was changed.";

    /// <summary>How many there are of each kind. Nothing is read for it but the names.</summary>
    public async Task<Dictionary<string, int>> CountAsync()
    {
        var texts = await Texts.PlaceAsync();
        var count = new Dictionary<string, int> { ["assistants"] = (await assistants.ListAsync()).Count, ["skills"] = (await skills.ListAsync()).Count };
        foreach (var kind in Here) count[kind] = (await texts.NamesAsync(kind)).Count;
        if (desktop.Available) count["scheduled"] = (await desktop.TasksAsync()).Count;
        (count["tool-servers"], count[Backup.Providers], count["models"]) = ((await ServersAsync()).Count, (await ProvidersAsync()).Count, (await AddedAsync()).Count);
        return count;
    }

    /// <summary>Not one whose id could not be the name of a file in the backup.</summary>
    async Task<List<ToolServer>> ServersAsync() => [.. (await servers.ServersAsync()).Where(s => ToolServer.IsId(s.Id) && s.Id[0] != '-')];

    async Task<List<Provider>> ProvidersAsync() => [.. (await providers.ProvidersAsync()).Where(p => ToolServer.IsId(p.Id) && p.Id[0] != '-')];

    /// <summary>The models that the user has added, from places where everybody finds them again.</summary>
    async Task<List<ModelInfo>> AddedAsync() => [.. (await engine.OnDeviceAsync()).Values.Where(s => s is { Owner: null, Other: not null }).Select(s => s.Other!).Where(IsPublic)];

    static bool IsPublic(ModelInfo? one) => one is { Private: false, Name.Length: > 0 and < 300, Title.Length: > 0 and < 300, About.Length: < 2000, Repo: not null, File: not null, Bytes: >= 0 } && (one.IsFromHub || one.IsFromOllama) && ModelCatalogue.Known(one.Name) is null;

    /// <summary>What was made on the Create page or brought there, without what is not finished.</summary>
    public async Task<List<Creation>> MadeAsync() => [.. (await workshop.LookAsync()).Made.Select(Creation.ForBackup).OfType<Creation>()];

    /// <param name="made">What <see cref="MadeAsync"/> has found goes along, with its files. None of them is read into memory as a whole.</param>
    /// <param name="progress">How many things are in it so far.</param>
    /// <param name="files">How many of those files have been looked through.</param>
    public async Task<Blob> SaveAsync(List<Creation> made, Action<int> progress, Action<int> files)
    {
        var opened = new List<(Creation What, Blob File, uint Sum)>();
        var parts = new List<Blob>();
        try
        {
            foreach (var one in made)
            {
                // One whose file is gone, or is not what it was, stays out: it could not be restored.
                if (await workshop.OpenAsync(one) is not { } file) continue;
                if (file.Size != one.Bytes) { file.Dispose(); continue; }
                opened.Add((one, file, 0));
                opened[^1] = (one, file, await SumAsync(file));
                files(opened.Count);
            }
            var texts = await TextsAsync(opened.ConvertAll(o => o.What), progress);
            if (opened.Count == 0) return new Blob([texts], Zip);
            var all = new BackupFiles(texts);
            parts.Add(new Blob([all.Start.ToArray()]));
            foreach (var (what, file, sum) in opened)
            {
                parts.Add(new Blob([all.Add(what.PackedName, what.Bytes, sum, what.At.UtcDateTime)]));
                parts.Add(file);
            }
            parts.Add(new Blob([all.End()]));
            return new Blob(parts, Zip);
        }
        finally { foreach (var one in parts.Concat(opened.Select(o => o.File)).Distinct()) one.Dispose(); }
    }

    static BlobOptions Zip => new() { Type = "application/zip" };
    const int Piece = 4 << 20;

    static async Task<byte[]> BytesAsync(Blob file, long from, long length)
    {
        using var part = file.Slice(from, from + length);
        using var buffer = await part.ArrayBuffer();
        return buffer.ReadBytes();
    }

    static async Task<uint> SumAsync(Blob file)
    {
        var (sum, size) = (new ZipSum(), file.Size);
        for (var at = 0L; at < size; at += Piece) sum.Add(await BytesAsync(file, at, Math.Min(Piece, size - at)));
        return sum.Value;
    }

    async Task<byte[]> TextsAsync(List<Creation> made, Action<int> progress)
    {
        var settings = Settings.Select(s => (s, store.Get(s))).Where(s => s.Item2 is not null).ToDictionary(s => s.s, s => s.Item2!);
        using var file = new MemoryStream();
        await Backup.WriteAsync(file, DateTime.UtcNow, settings, ItemsAsync(made, progress));
        return file.ToArray();
    }

    async IAsyncEnumerable<BackupItem> ItemsAsync(List<Creation> made, Action<int> progress)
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
        foreach (var one in await ProvidersAsync())
        {
            yield return new(Backup.Providers, one.Id, JsonSerializer.Serialize(one with { Key = null, HasKey = false, Off = false }, BrainJson.Default.Provider));
            progress(++done);
        }
        if (desktop.Available)
            foreach (var one in await desktop.TasksAsync())
            {
                yield return new("scheduled", one.Task.Id, JsonSerializer.Serialize(new TaskCopy(one.Task, await desktop.TaskResultsAsync(one.Task.Id)), BrainJson.Default.TaskCopy));
                progress(++done);
            }
        foreach (var one in made) yield return new("made", one.Id, JsonSerializer.Serialize(one, BrainJson.Default.Creation));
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
                Backup.Providers => Provider.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.Provider))?.Id == item.Id,
                "models" => item.Id == AddedModels && JsonSerializer.Deserialize(item.Text, BrainJson.Default.ListModelInfo) is { Count: <= 10_000 },
                "scheduled" => TaskCopy.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.TaskCopy))?.Task.Id == item.Id,
                "made" => Creation.ForBackup(JsonSerializer.Deserialize(item.Text, BrainJson.Default.Creation))?.Id == item.Id,
                "memories" => JsonSerializer.Deserialize(item.Text, BrainJson.Default.ListAiMemoryEntry) is not null && Assistant.IsId(item.Id),
                _ => false,
            };
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Reads and checks all of it, and compares it with what is here. Changes nothing.</summary>
    /// <param name="file">It has to stay open until all is restored: large files are taken from it then.</param>
    /// <param name="files">How many of the files in it have been looked through.</param>
    /// <exception cref="IOException">It cannot be used. The message is for the user.</exception>
    public async Task<RestorePlan> LookAsync(Blob file, Action<int> files)
    {
        var size = file.Size;
        var (at, length) = BackupFiles.ListOf(await BytesAsync(file, Math.Max(0, size - BackupFiles.Tail), Math.Min(size, BackupFiles.Tail)), size);
        var layout = BackupFiles.Read(await BytesAsync(file, at, length), at);
        if (layout.TextEnd > LargestText) throw new IOException("This backup is too large to be restored.");
        using var stream = new MemoryStream();
        stream.Write(await BytesAsync(file, 0, layout.TextEnd));
        stream.Write(layout.End);
        stream.Position = 0;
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

        var asked = (await providers.ProvidersAsync()).ToDictionary(p => p.Id);
        foreach (var item in backup.Items.Where(i => i.Kind == Backup.Providers))
        {
            var one = Provider.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.Provider))!;
            var what = !asked.TryGetValue(one.Id, out var ours) ? Restoring.Added : ours.Address == one.Address ? Restoring.Same : Restoring.Kept; // as with tool servers
            Count(Backup.Providers, what);
            if (what == Restoring.Added) steps.Add(() => providers.SaveAsync(one with { Key = null, HasKey = false, Off = true }));
        }

        var (planned, left) = (desktop.Available ? (await desktop.TasksAsync()).ToDictionary(t => t.Task.Id, t => t.Task) : [], 0);
        foreach (var item in backup.Items.Where(i => i.Kind == "scheduled"))
        {
            if (!desktop.Available) { left++; continue; }
            var one = TaskCopy.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.TaskCopy))!;
            var what = !planned.TryGetValue(one.Task.Id, out var ours) ? Restoring.Added : TaskCopy.IsSame(one.Task, ours) ? Restoring.Same : one.Task.Since > ours.Since ? Restoring.Renewed : Restoring.Kept;
            Count("scheduled", what);
            if (what is not (Restoring.Added or Restoring.Renewed)) continue;
            letters += item.Text.Length;
            steps.Add(() => desktop.RestoreTaskAsync(one));
        }

        var listed = (await AddedAsync()).Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var one in backup.Items.Where(i => i.Kind == "models").SelectMany(i => JsonSerializer.Deserialize(i.Text, BrainJson.Default.ListModelInfo)!).Where(IsPublic))
        {
            var what = listed.Add(one.Name) ? Restoring.Added : Restoring.Same;
            Count("models", what);
            if (what == Restoring.Added) steps.Add(() => engine.AddAsync(one));
        }

        var (looked, large) = (0, 0L);
        var mine = backup.Items.Exists(i => i.Kind == "made") ? await workshop.LookAsync() : null;
        foreach (var item in backup.Items.Where(i => i.Kind == "made"))
        {
            var one = Creation.ForBackup(JsonSerializer.Deserialize(item.Text, BrainJson.Default.Creation))!;
            if (layout.Files.Find(f => f.Name == one.PackedName) is not { } packed || packed.Bytes != one.Bytes) throw new IOException(Damaged);
            var what = mine!.Made.Exists(m => m.Id == one.Id) || mine.Making.Exists(m => m.What.Id == one.Id) ? Restoring.Same : Restoring.Added; // nothing that was made changes afterwards
            Count("made", what);
            if (what == Restoring.Same) continue;
            var from = packed.At + BackupFiles.Skip(await BytesAsync(file, packed.At, BackupFiles.HeaderSize));
            if (from + packed.Bytes > at) throw new IOException(Damaged);
            using (var content = file.Slice(from, from + packed.Bytes))
                if (await SumAsync(content) != packed.Crc) throw new IOException(Damaged);
            files(++looked);
            large += packed.Bytes;
            steps.Add(async () =>
            {
                using var content = file.Slice(from, from + packed.Bytes, one.MediaType);
                await workshop.RestoreAsync(one, content);
            });
        }
        if (large > 0 && workshop.NeedsPage && !await Room.FitsAsync(large + letters)) throw new IOException("There isn't enough space left for what's in this backup. Free up some disk space first. Nothing was changed.");

        foreach (var item in backup.Items.Where(i => i.Kind == "memories"))
        {
            var noted = (await memories.ReadAsync(item.Id)).Select(n => n.Text).ToHashSet();
            var missing = Memories.Checked(JsonSerializer.Deserialize(item.Text, BrainJson.Default.ListAiMemoryEntry)).Where(n => !noted.Contains(n.Text)).ToList();
            foreach (var _ in missing) Count("memories", Restoring.Added);
            if (missing.Count > 0) steps.Add(() => memories.ChangeAsync(item.Id, new(Put: missing)));
        }
        return new(backup.Made, kinds, backup.Settings.Where(s => Settings.Contains(s.Key)).ToDictionary(), letters, steps) { Programs = programs, Tasks = left };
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
