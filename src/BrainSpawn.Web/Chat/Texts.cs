using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <summary>Short texts by name, in folders, in the browser's private storage of this site. They never leave the device.</summary>
public abstract class Texts
{
    /// <summary>What there is. The text is null when it cannot be read.</summary>
    public abstract Task<List<(string Name, string? Text)>> AllAsync(string folder);
    /// <summary>What there is, without reading it.</summary>
    public abstract Task<List<string>> NamesAsync(string folder);
    /// <summary>Null when it is not there.</summary>
    public abstract Task<string?> ReadAsync(string folder, string name);
    /// <summary>The old one is there until the new one is complete.</summary>
    public abstract Task WriteAsync(string folder, string name, string text);
    public abstract Task DeleteAsync(string folder, string name);

    /// <summary>All names end so.</summary>
    public const string Ending = ".json";

    const string Key = "brainspawn.texts", Files = "files", Table = "table";
    static Task<Texts>? _place;

    /// <summary>
    /// Where this browser keeps them: in files, or in a table of its database. Safari can write files from version 26 on, and private windows of Safari and Firefox have none at all. What
    /// was chosen once stays: after an update of the browser, or when it stumbles once, everything would seem to be gone.
    /// </summary>
    public static Task<Texts> PlaceAsync() => _place is { IsFaulted: false } known ? known : _place = FindAsync();

    static async Task<Texts> FindAsync()
    {
        var chosen = Remembered();
        if (chosen == Table) return new TableTexts();
        if (!SiteFiles.CanWrite)
        {
            Remember(Table);
            return new TableTexts();
        }
        try
        {
            using var root = await SiteFiles.RootAsync();
        }
        catch (NoFilesException ex)
        {
            if (chosen == Files) throw new IOException("The browser can't access its storage for this site right now. Restart the browser and try again.", ex);
            Console.WriteLine($"[storage] no files here, so chats are kept in the database: {ex.InnerException?.Message}");
            return new TableTexts(); // not remembered: a private window is asked again, and forgets all by itself
        }
        Remember(Files);
        return new FileTexts();
    }

    static string? Remembered()
    {
        try { using var storage = SpawnJSRuntime.Instance.Get<Storage>("localStorage"); return storage.GetItem(Key); }
        catch (Exception) { return null; }
    }

    static void Remember(string what)
    {
        try { using var storage = SpawnJSRuntime.Instance.Get<Storage>("localStorage"); storage.SetItem(Key, what); }
        catch (Exception) { } // it is found out again the next time
    }

    sealed class FileTexts : Texts
    {
        static async Task<FileSystemDirectoryHandle> FolderAsync(string folder)
        {
            using var root = await SiteFiles.RootAsync();
            return await root.GetDirectoryHandle(folder, true);
        }

        public override async Task<List<(string Name, string? Text)>> AllAsync(string folder)
        {
            var found = new List<(string, string?)>();
            using var place = await FolderAsync(folder);
            foreach (var (name, handle) in await place.EntriesList())
            {
                using (handle)
                {
                    if (!name.EndsWith(Ending, StringComparison.Ordinal)) continue; // Chrome lists its own temporary files, too, while another tab saves
                    try { found.Add((name, await TextAsync(place, name))); }
                    catch (JSException ex) { Console.WriteLine($"[{folder}] {name} could not be read: {ex.Message}"); found.Add((name, null)); }
                }
            }
            return found;
        }

        public override async Task<List<string>> NamesAsync(string folder)
        {
            var found = new List<string>();
            using var place = await FolderAsync(folder);
            foreach (var (name, handle) in await place.EntriesList()) { using (handle) if (name.EndsWith(Ending, StringComparison.Ordinal)) found.Add(name); }
            return found;
        }

        /// <summary>While another tab replaces a file, browsers refuse to read it for a moment. Its old content is there until the new one is complete.</summary>
        static async Task<string> TextAsync(FileSystemDirectoryHandle folder, string name)
        {
            for (var left = 20; ; left--)
            {
                try
                {
                    using var file = await folder.GetFileHandle(name);
                    using var content = await file.GetFile();
                    return await content.Text();
                }
                catch (JSException) when (left > 0) { await Task.Delay(50); }
            }
        }

        static async Task<bool> HasAsync(FileSystemDirectoryHandle folder, string name)
        {
            var found = false;
            foreach (var (entry, handle) in await folder.EntriesList()) { using (handle) found |= entry == name; }
            return found;
        }

        public override async Task<string?> ReadAsync(string folder, string name)
        {
            using var place = await FolderAsync(folder);
            return await HasAsync(place, name) ? await TextAsync(place, name) : null;
        }

        public override async Task WriteAsync(string folder, string name, string text)
        {
            using var place = await FolderAsync(folder);
            using var file = await place.GetFileHandle(name, true);
            using var stream = await file.CreateWritable();
            await stream.Write(text);
            await stream.Close(); // only now is the old file replaced
        }

        public override async Task DeleteAsync(string folder, string name)
        {
            using var place = await FolderAsync(folder);
            if (await HasAsync(place, name)) await place.RemoveEntry(name);
        }
    }

    sealed class TableTexts : Texts
    {
        const string Database = "brainspawn";
        /// <summary>A database is made with all its tables. Whoever adds a folder adds it here, and counts the version up.</summary>
        static readonly string[] Folders = ["chats", "documents", "assistants", "memories", "tools", "made", "pictures", "projects", "recipes", "recipe-files", "recipe-results", "meanings"];
        const int Version = 4;

        static async Task<T> InTableAsync<T>(string folder, bool writes, Func<IDBObjectStore<string, string>, Task<T>> work)
        {
            if (!Folders.Contains(folder)) throw new ArgumentException($"There is no table for {folder}.");
            using var database = await IDBDatabase.OpenAsync(Database, Version, change =>
            {
                using var request = change.TargetAs<IDBOpenDBRequest>();
                using var made = request.Result;
                var names = made.ObjectStoreNames;
                foreach (var one in Folders.Where(f => !names.Contains(f))) made.CreateObjectStore<string, string>(one, new IDBObjectStoreCreateOptions()).Dispose();
            });
            try
            {
                using var change = database.Transaction(folder, writes);
                using var table = change.ObjectStore<string, string>(folder);
                var done = new TaskCompletionSource();
                void OnComplete() => done.TrySetResult();
                void OnAbort() => done.TrySetException(new IOException(change.Error?.Message ?? "The browser didn't save it."));
                change.OnComplete += OnComplete;
                change.OnAbort += OnAbort;
                try
                {
                    var result = await work(table);
                    if (writes) await done.Task; // on the disk, or a full disk has said no
                    return result;
                }
                finally
                {
                    change.OnComplete -= OnComplete;
                    change.OnAbort -= OnAbort;
                }
            }
            finally { database.Close(); }
        }

        public override Task<List<(string Name, string? Text)>> AllAsync(string folder) => InTableAsync(folder, false, async table =>
        {
            // asked for together: a transaction ends as soon as nothing is asked in it
            var (names, texts) = (table.GetAllKeysAsync(), table.GetAllAsync());
            return (await names).Zip(await texts, (name, text) => (name, (string?)text)).ToList();
        });

        public override Task<List<string>> NamesAsync(string folder) => InTableAsync(folder, false, async table => (await table.GetAllKeysAsync()).ToList());
        public override Task<string?> ReadAsync(string folder, string name) => InTableAsync(folder, false, async table => (string?)await table.GetAsync<string?>(name));
        public override Task WriteAsync(string folder, string name, string text) => InTableAsync(folder, true, async table => { await table.PutAsync(text, name); return true; });
        public override Task DeleteAsync(string folder, string name) => InTableAsync(folder, true, async table => { await table.DeleteAsync(name); return true; });
    }
}

/// <summary>The browser gives this site no files. The message is for the user.</summary>
public sealed class NoFilesException(Exception? why = null)
    : IOException("This browser doesn't let websites save large files. Private windows in Safari and Firefox never allow it. Safari supports it from version 26 on.", why);

/// <summary>The files that a browser keeps for this site alone. Models, pictures and sounds need them.</summary>
public static class SiteFiles
{

    /// <summary>Safari before version 26 lets a page read them only.</summary>
    public static bool CanWrite { get; } = Has("FileSystemFileHandle.prototype.createWritable");

    static bool Has(string what)
    {
        try { using var found = SpawnJSRuntime.Instance.Get<SpawnJSObjectReference?>(what); return found is not null; }
        catch (Exception) { return false; }
    }

    /// <exception cref="NoFilesException">There are none.</exception>
    public static async Task<FileSystemDirectoryHandle> RootAsync()
    {
        if (!CanWrite) throw new NoFilesException();
        try
        {
            using var navigator = new Navigator();
            using var storage = navigator.Storage;
            return await storage.GetDirectory();
        }
        catch (Exception ex) when (ex is JSException or NullReferenceException) { throw new NoFilesException(ex); }
    }
}
