using BrainSpawn.Brain;

namespace BrainSpawn.Web.Chat;

/// <summary>What several chats are about. See Plans/projects.md.</summary>
/// <param name="Instructions">Told to whoever answers in one of its chats.</param>
/// <param name="Files">Looked up for every question in its chats. Their text is in the <see cref="FileShelf"/>.</param>
/// <param name="Learns">What the user says in its chats is noted for it, in the place of the notes of an assistant. What is noted already is told either way, in its chats only.</param>
public sealed record Project(string Id, string Name, string Instructions = "", List<AddedFile>? Files = null, DateTime Updated = default, bool Learns = false)
{
    public const int LongestName = 60, LongestInstructions = 8000;

    /// <summary>What a model gets of it before a chat. Empty: nothing.</summary>
    public string Told => Instructions.Trim() is { Length: > 0 } text ? $"This chat is part of the project \"{Name}\". The user says about it:\n{text}" : "";

    /// <summary>What another version or a curious user may have stored, brought back to what the app takes. Null when it is no project.</summary>
    public static Project? Checked(Project? read) => read is null || !Assistant.IsId(read.Id) || string.IsNullOrWhiteSpace(read.Name) ? null : read with
    {
        Name = Cut(read.Name.ReplaceLineEndings(" ").Trim(), LongestName),
        Instructions = Cut(read.Instructions ?? "", LongestInstructions),
        Files = [.. (read.Files ?? []).Where(f => f is not null && Assistant.IsId(f.Id) && f.Name is not null)],
    };

    static string Cut(string text, int longest) => text.Length > longest ? text[..longest] : text;
}

/// <summary>The projects of this device, in the browser's private storage of this site, in the desktop app too.</summary>
public sealed class ProjectList(FileShelf shelf, MemoryBook book, FileFinder passages)
{
    readonly JsonFolder<Project> _files = new("projects", ChatJson.Default.Project);
    Task? _loading;

    public event Action? Changed;

    /// <summary>The last changed first.</summary>
    public IReadOnlyList<Project> All { get; private set; } = [];
    public bool Loaded { get; private set; }
    public string? Problem { get; private set; }

    public Project? Find(string? id) => id is null ? null : All.FirstOrDefault(p => p.Id == id);

    public Task LoadAsync() => _loading ??= LoadOnceAsync();

    async Task LoadOnceAsync()
    {
        try { All = [.. (await _files.ListAsync()).Select(Project.Checked).OfType<Project>().OrderByDescending(p => p.Updated)]; }
        catch (Exception ex) { Problem = ex.Message; } // a private window may have no storage
        Loaded = true;
        Changed?.Invoke();
    }

    public async Task<Project> SaveAsync(Project project)
    {
        var good = Project.Checked(project with { Updated = DateTime.UtcNow }) ?? throw new ArgumentException("A project needs a name.");
        await _files.SaveAsync(good.Id, good);
        All = [good, .. All.Where(p => p.Id != good.Id)];
        Changed?.Invoke();
        return good;
    }

    /// <summary>The text first: a project never names a file that is not there.</summary>
    public async Task AddAsync(string project, TextFile file)
    {
        var added = await shelf.AddAsync(file);
        await shelf.SaveAsync([added]);
        if (Find(project) is not { } now) { await shelf.DeleteAsync(added); return; } // it was deleted while the file was read
        await SaveAsync(now with { Files = [.. now.Files ?? [], added] });
        _ = CompareAheadAsync();

        async Task CompareAheadAsync()
        {
            await passages.PrepareAsync((await shelf.OpenAsync([added]))[0].Text);
            await shelf.SaveAsync([added]);
        }
    }

    public async Task RemoveAsync(string project, AddedFile file)
    {
        if (Find(project) is not { } now) return;
        await SaveAsync(now with { Files = [.. (now.Files ?? []).Where(f => f.Id != file.Id)] });
        await shelf.DeleteAsync(file);
    }

    /// <summary>With its files and notes. Its chats stay, and belong to no project then.</summary>
    public async Task DeleteAsync(Project project)
    {
        await _files.DeleteAsync(project.Id);
        All = [.. All.Where(p => p.Id != project.Id)];
        Changed?.Invoke();
        foreach (var file in project.Files ?? []) await shelf.DeleteAsync(file);
        await book.ForgetAllAsync(project.Id);
    }
}
