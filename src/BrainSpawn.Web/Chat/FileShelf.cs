using BrainSpawn.Brain;
using SpawnDev.SpawnJS;

namespace BrainSpawn.Web.Chat;

/// <summary>The text of the files in chats, in the browser's private storage of this site. It never leaves the device, except to a model that runs on another one of the user's.</summary>
public sealed class FileShelf(SpawnJSRuntime js)
{
    readonly JsonFolder<TextFile> _files = new("documents", ChatJson.Default.TextFile);
    readonly Dictionary<string, (TextFile File, Passages Text)> _open = []; // those of the open chat
    readonly Dictionary<string, List<Table>> _tables = [];
    readonly JsonFolder<KeptMeanings> _meanings = new("meanings", ChatJson.Default.KeptMeanings); // no backup has them: they can be found out again
    readonly Dictionary<string, int> _kept = []; // of so many passages of a file that is open
    readonly HashSet<string> _unsaved = [], _deleted = [];

    /// <summary>Takes it in without saving it: a chat that nothing is written in leaves nothing behind.</summary>
    public async Task<AddedFile> AddAsync(TextFile file)
    {
        _open[file.Id] = (file, await Passages.OfAsync(file.Pages, new Pauses(js).TakeAsync, file.HasTables));
        _unsaved.Add(file.Id);
        return new(file.Id, file.Name, file.Pages.Count, file.Cut, file.Sheets is not null);
    }

    /// <summary>With what is known by now of the meaning of their passages.</summary>
    public async Task SaveAsync(IEnumerable<AddedFile> files)
    {
        foreach (var file in files)
        {
            if (!_open.TryGetValue(file.Id, out var open)) continue;
            if (_unsaved.Remove(file.Id))
                try { await _files.SaveAsync(file.Id, open.File); }
                catch { _unsaved.Add(file.Id); throw; }
            var (known, kept) = (open.Text.Compared, _kept.GetValueOrDefault(file.Id));
            if (known <= kept || open.Text.Meanings() is not { } meanings) continue;
            _kept[file.Id] = known;
            try { await _meanings.SaveAsync(file.Id, meanings); }
            catch (Exception ex) { _kept[file.Id] = kept; Console.WriteLine($"[brainspawn] what was compared was not kept: {ex.Message}"); } // only time is lost
            if (_deleted.Contains(file.Id)) await _meanings.DeleteAsync(file.Id); // the file was deleted meanwhile
        }
    }

    /// <exception cref="IOException">One is damaged, or not there any more.</exception>
    public async Task<List<(TextFile File, Passages Text)>> OpenAsync(IEnumerable<AddedFile> files)
    {
        var all = new List<(TextFile, Passages)>();
        foreach (var file in files)
        {
            if (!_open.TryGetValue(file.Id, out var open))
            {
                TextFile? saved;
                try { saved = await _files.ReadAsync(file.Id); }
                catch (System.Text.Json.JsonException) { saved = null; }
                if (saved is null) throw new IOException($"{file.Name} is no longer on this device. Remove it from this chat and add it again.");
                open = (saved, await Passages.OfAsync(saved.Pages, new Pauses(js).TakeAsync, saved.HasTables));
                try { if (await _meanings.ReadAsync(file.Id) is { } kept && open.Text.Learn(kept)) _kept[file.Id] = open.Text.Compared; }
                catch (Exception ex) { Console.WriteLine($"[brainspawn] what was compared could not be read: {ex.Message}"); }
                _open[file.Id] = open;
            }
            all.Add(open);
        }
        return all;
    }

    /// <summary>The tables in them, all rows. They are taken apart with the first question.</summary>
    public async Task<List<Table>> TablesAsync(IEnumerable<AddedFile> files)
    {
        var all = new List<Table>();
        foreach (var (file, _) in await OpenAsync(files.Where(f => f.Tables)))
        {
            if (!_tables.TryGetValue(file.Id, out var tables)) _tables[file.Id] = tables = await Table.OfAsync(file, Pause);
            all.AddRange(tables);
        }
        return all;
    }

    /// <summary>Lets the page draw while something takes long.</summary>
    public Func<ValueTask> Pause => new Pauses(js).TakeAsync;

    /// <summary>Another chat is open now: the others' files need no memory any more.</summary>
    public void Keep(IEnumerable<AddedFile> files)
    {
        var kept = files.Select(f => f.Id).ToHashSet();
        foreach (var id in _open.Keys.Where(id => !kept.Contains(id)).ToList()) _open.Remove(id);
        foreach (var id in _kept.Keys.Where(id => !kept.Contains(id)).ToList()) _kept.Remove(id);
        foreach (var id in _tables.Keys.Where(id => !kept.Contains(id)).ToList()) _tables.Remove(id);
        _unsaved.IntersectWith(kept);
    }

    public async Task DeleteAsync(AddedFile file)
    {
        _deleted.Add(file.Id);
        _open.Remove(file.Id);
        _tables.Remove(file.Id);
        _kept.Remove(file.Id);
        if (_unsaved.Remove(file.Id)) return;
        await _files.DeleteAsync(file.Id);
        await _meanings.DeleteAsync(file.Id);
    }
}
