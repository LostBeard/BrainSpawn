using BrainSpawn.Brain;

namespace BrainSpawn.Web.Chat;

/// <summary>Skills in a browser's private storage of this site.</summary>
public sealed class BrowserSkills : ISkillStore
{
    readonly JsonFolder<SavedSkill> _files = new("skills", BrainJson.Default.SavedSkill);

    public async Task<List<SavedSkill>> ListAsync() => [.. (await _files.ListAsync()).Select(SavedSkill.Checked).OfType<SavedSkill>()];
    public Task SaveAsync(SavedSkill skill) => _files.SaveAsync(skill.Id, skill);
    public Task DeleteAsync(string id) => _files.DeleteAsync(id);
}

/// <summary>The skills of this device, as the app shows them. See Plans/skills.md.</summary>
public sealed class SkillList(ISkillStore store)
{
    Task? _loading;
    (SavedSkill Of, SkillTexts? Texts)? _open; // of the one that was used last: going through a long one takes a while

    public event Action? Changed;

    /// <summary>In the order of their names.</summary>
    public IReadOnlyList<SavedSkill> All { get; private set; } = [];
    public bool Loaded { get; private set; }

    /// <summary>Why they could not be listed. Then none is shown, and none is lost.</summary>
    public string? Problem { get; private set; }

    public SavedSkill? Find(string? id) => id is null ? null : All.FirstOrDefault(s => s.Id == id);
    public SavedSkill? Named(string name) => All.FirstOrDefault(s => s.Skill.Name == name);

    /// <summary>Those that can be used in a chat with this assistant, or with none.</summary>
    public IEnumerable<SavedSkill> With(Assistant? who) => who?.Skills is { } own ? All.Where(s => own.Contains(s.Id)) : All.Where(s => s.On);

    /// <summary>Of those the ones for what stands behind the "/": first those whose names begin with it.</summary>
    public IReadOnlyList<SavedSkill> For(string typed, Assistant? who) => [.. With(who).Where(s => (s.Skill.Name.Contains(typed, StringComparison.OrdinalIgnoreCase) || typed.Length > 2 && s.Skill.About.Contains(typed, StringComparison.OrdinalIgnoreCase)))
        .OrderBy(s => s.Skill.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase) ? 0 : s.Skill.Name.Contains(typed, StringComparison.OrdinalIgnoreCase) ? 1 : 2)];

    /// <summary>The texts that came with a skill, for questions that it was chosen for. Null: there are none, or the skill is another one now.</summary>
    /// <param name="pause">See <see cref="Passages.OfAsync"/>.</param>
    public async Task<SkillTexts?> TextsAsync(SkillUse use, Func<ValueTask> pause)
    {
        await LoadAsync();
        if (Named(use.Name) is not { } saved || saved.Skill.Text != use.Text) return null;
        if (_open is { } open && ReferenceEquals(open.Of, saved)) return open.Texts;
        var texts = await SkillTexts.OfAsync(saved, pause);
        _open = (saved, texts);
        return texts;
    }

    /// <summary>Whether this device can have skills of other programs.</summary>
    public bool SeesOthers => store.SeesOthers;

    /// <summary>The skills of other programs on this device, without those that are here already just as they are.</summary>
    public async Task<List<SavedSkill>> OthersAsync() => [.. (await store.OthersAsync()).Where(o => Named(o.Skill.Name) is not { } here || here.Skill != o.Skill || !(here.Files ?? []).SequenceEqual(o.Files ?? []))];

    public Task LoadAsync() => _loading ??= LoadOnceAsync();

    async Task LoadOnceAsync()
    {
        try { Show(await store.ListAsync()); }
        catch (Exception ex) { Problem = ex.Message; } // a private window may have no storage
        Loaded = true;
        Changed?.Invoke();
    }

    /// <exception cref="FormatException">With a sentence for the user.</exception>
    public async Task<SavedSkill> SaveAsync(SavedSkill skill)
    {
        Skill.Checked(skill.Skill);
        if (Named(skill.Skill.Name) is { } other && other.Id != skill.Id) throw new FormatException($"You already have a skill called \"{skill.Skill.Name}\". Choose another name.");
        var good = skill with { Updated = DateTime.UtcNow };
        await store.SaveAsync(good);
        Show(All.Where(s => s.Id != good.Id).Append(good));
        Changed?.Invoke();
        return good;
    }

    /// <summary>Answers it was used for stay as they are.</summary>
    public async Task DeleteAsync(SavedSkill skill)
    {
        await store.DeleteAsync(skill.Id);
        Show(All.Where(s => s.Id != skill.Id));
        Changed?.Invoke();
    }

    void Show(IEnumerable<SavedSkill> all) => All = [.. all.OrderBy(s => s.Skill.Name, StringComparer.Ordinal)];
}
