using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BrainSpawn.Brain;

/// <summary>One thing of the user, as it is stored: a JSON text.</summary>
/// <param name="Kind">The folder it is in, one of <see cref="Backup.Kinds"/>.</param>
/// <param name="Id">Its name there, without an ending.</param>
public sealed record BackupItem(string Kind, string Id, string Text);

/// <summary>What restoring one thing would do.</summary>
public enum Restoring
{
    /// <summary>It is only in the file.</summary>
    Added,
    /// <summary>It is here already, as it is in the file.</summary>
    Same,
    /// <summary>The one in the file is newer and takes the place of the one here.</summary>
    Renewed,
    /// <summary>The one here is newer, or nobody can tell, and stays.</summary>
    Kept,
}

/// <summary>What is in a backup.</summary>
/// <param name="Made">When.</param>
/// <param name="Settings">By name. Whoever restores them takes only those it knows.</param>
public sealed record BackupContent(DateTime Made, List<BackupItem> Items, Dictionary<string, string> Settings);

/// <summary>
/// A zip file with what the user has in BrainSpawn: a list, and a JSON text for each thing in a folder of its kind. It never has keys, passwords or model files: whoever writes one leaves them out.
/// Such a file can come from anybody, so all of it is checked before anything of it is used.
/// </summary>
public static partial class Backup
{
    /// <summary>What there can be. Other folders in a file are refused.</summary>
    public static readonly IReadOnlyList<string> Kinds = ["chats", "projects", "documents", "pictures", "assistants", "memories", "skills", "recipes", "recipe-files", "recipe-results", "tool-servers", "models", "made", "scheduled", Providers];

    /// <summary>Not known to BrainSpawn 0.5.0, which takes a file with a folder it does not know for a damaged one. A backup with them has the next format, so that it asks for an update instead.</summary>
    public const string Providers = "providers";

    /// <summary>Counted up when an older version could not read the file any more.</summary>
    public const int Format = 2;
    public const int MostItems = 100_000;
    public const long LargestItem = 200_000_000, LargestInAll = 2_000_000_000;
    const string List = "backup.json", NotOurs = "This isn't a backup of BrainSpawn.", Damaged = "This backup is damaged, so nothing was changed.";

    // Everything is stored under such names today, and none of them can leave its folder.
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,150}$")] private static partial Regex Ids();

    /// <summary>Writes it as it goes: a picture or a long document is in memory only while it is its turn.</summary>
    public static async Task WriteAsync(Stream to, DateTime made, IReadOnlyDictionary<string, string> settings, IAsyncEnumerable<BackupItem> items)
    {
        using var zip = new ZipArchive(to, ZipArchiveMode.Create, leaveOpen: true);
        var (count, format) = (0, 1); // the oldest that can read it
        await foreach (var item in items)
        {
            if (item.Kind == Providers) format = 2;
            if (!Kinds.Contains(item.Kind) || !Ids().IsMatch(item.Id)) throw new ArgumentException($"{item.Kind}/{item.Id} can't be in a backup.");
            await PutAsync(zip, $"{item.Kind}/{item.Id}.json", item.Text);
            count++;
        }
        // Last, with the number of things: without it, or with another number, the file is not whole.
        var list = new Dictionary<string, string> { ["app"] = "BrainSpawn", ["format"] = format.ToString(), ["made"] = made.ToUniversalTime().ToString("O"), ["items"] = count.ToString() };
        foreach (var (name, value) in settings) list["setting:" + name] = value;
        await PutAsync(zip, List, JsonSerializer.Serialize(list, BrainJson.Default.DictionaryStringString));
    }

    static async Task PutAsync(ZipArchive zip, string name, string text)
    {
        await using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        await entry.WriteAsync(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>Reads and checks all of it.</summary>
    /// <exception cref="IOException">It cannot be used. The message is for the user.</exception>
    public static async Task<BackupContent> ReadAsync(Stream from)
    {
        try
        {
            using var zip = new ZipArchive(from, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.GetEntry(List) is not { } first) throw new IOException(NotOurs);
            var left = LargestInAll;
            var list = JsonSerializer.Deserialize(await TextAsync(first), BrainJson.Default.DictionaryStringString) ?? [];
            if (list.GetValueOrDefault("app") != "BrainSpawn" || !int.TryParse(list.GetValueOrDefault("format"), out var format)) throw new IOException(NotOurs);
            if (format > Format) throw new IOException("This backup is from a newer version of BrainSpawn. Update this one first.");
            if (!DateTime.TryParse(list.GetValueOrDefault("made"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var made)) throw new IOException(Damaged);
            var files = zip.Entries.Where(e => e != first).ToList();
            if (files.Count > MostItems || files.Count.ToString() != list.GetValueOrDefault("items")) throw new IOException(Damaged);
            var (items, seen) = (new List<BackupItem>(), new HashSet<string>());
            foreach (var file in files)
            {
                if (file.FullName.Split('/') is not [var kind, var name] || !name.EndsWith(".json", StringComparison.Ordinal) || !Kinds.Contains(kind) || !Ids().IsMatch(name[..^5]) || !seen.Add(file.FullName)) throw new IOException(Damaged);
                var text = await TextAsync(file);
                using (JsonDocument.Parse(text)) { }
                items.Add(new(kind, name[..^5], text));
            }
            return new(made, items, list.Where(s => s.Key.StartsWith("setting:", StringComparison.Ordinal)).ToDictionary(s => s.Key["setting:".Length..], s => s.Value));

            // What the zip says about a size can be wrong, so what comes out is counted.
            async Task<string> TextAsync(ZipArchiveEntry entry)
            {
                await using var packed = entry.Open();
                using var text = new MemoryStream();
                var piece = new byte[81920];
                for (int read; (read = await packed.ReadAsync(piece)) > 0; text.Write(piece, 0, read))
                    if ((left -= read) < 0 || text.Length + read > LargestItem) throw new IOException("This backup is too large to be restored.");
                return new UTF8Encoding(false, true).GetString(text.GetBuffer(), 0, (int)text.Length);
            }
        }
        catch (InvalidDataException ex) { throw new IOException(from.Length < 100 ? NotOurs : Damaged, ex); }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException) { throw new IOException(Damaged, ex); }
    }

    /// <summary>What to do with one thing of the file. Nothing newer is ever lost for something older.</summary>
    /// <param name="here">What is here under its name. Null: nothing.</param>
    public static Restoring Compare(BackupItem item, string? here)
    {
        if (here is null) return Restoring.Added;
        if (here == item.Text) return Restoring.Same;
        try
        {
            using var one = JsonDocument.Parse(item.Text);
            using var other = JsonDocument.Parse(here);
            if (JsonElement.DeepEquals(one.RootElement, other.RootElement)) return Restoring.Same;
            return ChangedAt(one) is { } theirs && (ChangedAt(other) is not { } ours || theirs > ours) ? Restoring.Renewed : Restoring.Kept;
        }
        catch (JsonException) { return Restoring.Renewed; } // what is here cannot be read; the file was checked
    }

    static DateTimeOffset? ChangedAt(JsonDocument one)
    {
        if (one.RootElement.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in new[] { "updated", "at" })
            if (one.RootElement.TryGetProperty(name, out var when) && when.ValueKind == JsonValueKind.String && when.TryGetDateTimeOffset(out var at)) return at;
        return null;
    }
}
