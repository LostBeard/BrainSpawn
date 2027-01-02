using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;

namespace BrainSpawn.Server;

/// <summary>A key as it is kept: not the key itself, only what it takes to recognise it.</summary>
/// <param name="Start">Its first characters, by which the user tells keys apart.</param>
/// <param name="Name">What the user calls it, usually the device it is for.</param>
/// <param name="Hash">SHA-256 of the whole key. That is enough for 32 random bytes, which nobody can guess.</param>
/// <param name="Limit">The most tokens it may use in the time of <paramref name="Per"/>. 0: as many as it likes.</param>
/// <param name="Per">One of <see cref="ApiKeys.Times"/>.</param>
public sealed record ApiKey(string Start, string Name, string Hash, DateTime Added, long Limit = 0, string? Per = null);

/// <summary>The keys with which other devices in the network may use the models.</summary>
public sealed class ApiKeys(DataFolder data)
{
    const string Prefix = "bs-";
    const int StartLength = 9, LongestName = 40, LongestTime = 31;

    /// <summary>For how long a limit counts: a day of the calendar, a week from Monday on, or a month.</summary>
    public static readonly string[] Times = ["day", "week", "month"];

    public const long HighestLimit = 1_000_000_000_000;

    readonly Lock _lock = new();
    readonly string _file = Path.Combine(data.Path, "key-usage.json");
    Dictionary<string, Dictionary<DateOnly, long>>? _used; // for each day, so that another time can be chosen at any moment

    /// <summary>The user's own calendar.</summary>
    public Func<DateOnly> Today { get; init; } = () => DateOnly.FromDateTime(DateTime.Now);

    public IReadOnlyList<ApiKey> All => data.Settings.ApiKeys;

    /// <summary>Makes a key. This is the only time it is known.</summary>
    public string Add(string? name)
    {
        var key = Prefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        name = name?.Trim() is { Length: > 0 } given ? given[..Math.Min(given.Length, LongestName)] : "Unnamed";
        // A new list each time: requests read the old one meanwhile.
        data.Change(s => s.ApiKeys = [.. s.ApiKeys, new(key[..StartLength], name, HashOf(key), DateTime.UtcNow)]);
        return key;
    }

    /// <summary>From now on this key opens nothing. False when there is none that starts so.</summary>
    public bool Remove(string start)
    {
        var before = All.Count;
        data.Change(s => s.ApiKeys = [.. s.ApiKeys.Where(k => k.Start != start)]);
        lock (_lock) if (Used.Remove(start)) Save();
        return All.Count < before;
    }

    /// <summary>Sets how much a key may use. False when there is none that starts so.</summary>
    /// <param name="tokens">0: as much as it likes.</param>
    public bool SetLimit(string start, long tokens, string? per)
    {
        if (tokens is < 0 or > HighestLimit || tokens > 0 && !Times.Contains(per)) throw new ArgumentException("No such limit.");
        if (All.All(k => k.Start != start)) return false;
        data.Change(s => s.ApiKeys = [.. s.ApiKeys.Select(k => k.Start == start ? k with { Limit = tokens, Per = tokens > 0 ? per : null } : k)]);
        return true;
    }

    /// <summary>A model has read and written this much for the device with this key.</summary>
    public void Count(string start, int tokens)
    {
        if (tokens <= 0 || All.All(k => k.Start != start)) return;
        lock (_lock)
        {
            var (today, days) = (Today(), Used.TryGetValue(start, out var known) ? known : Used[start] = []);
            foreach (var old in days.Keys.Where(d => d <= today.AddDays(-LongestTime)).ToList()) days.Remove(old);
            days[today] = days.GetValueOrDefault(today) + tokens;
            Save();
        }
    }

    /// <summary>What a key has used in the time its limit counts for. Without a limit: today.</summary>
    public long UsedBy(ApiKey key)
    {
        var since = Since(key.Per);
        lock (_lock) return Used.TryGetValue(key.Start, out var days) ? days.Where(d => d.Key >= since).Sum(d => d.Value) : 0;
    }

    /// <summary>Why this key may not ask a model now, for whoever uses the device. Null when it may.</summary>
    public string? WhyNot(ApiKey key) => key.Limit == 0 || UsedBy(key) < key.Limit ? null
        : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"This device has used its {key.Limit:N0} tokens for this {key.Per}. It can continue {Next(key.Per)}, or when the limit is changed in BrainSpawn on the computer that has the models.");

    DateOnly Since(string? per)
    {
        var today = Today();
        return per switch { "week" => today.AddDays(-(((int)today.DayOfWeek + 6) % 7)), "month" => new(today.Year, today.Month, 1), _ => today };
    }

    static string Next(string? per) => per switch { "week" => "on Monday", "month" => "on the first of next month", _ => "tomorrow" };

    Dictionary<string, Dictionary<DateOnly, long>> Used => _used ??= Load();

    Dictionary<string, Dictionary<DateOnly, long>> Load()
    {
        if (!File.Exists(_file)) return [];
        try { return JsonSerializer.Deserialize(File.ReadAllText(_file), SettingsJson.Default.DictionaryStringDictionaryDateOnlyInt64) ?? []; }
        catch (JsonException) { File.Move(_file, _file + ".damaged", overwrite: true); return []; }
    }

    void Save() => WholeFile.Write(_file, JsonSerializer.SerializeToUtf8Bytes(Used, SettingsJson.Default.DictionaryStringDictionaryDateOnlyInt64));

    /// <summary>The name of the device that has this key. Null when nobody has it.</summary>
    public string? NameOf(string? key) => Find(key)?.Name;

    /// <summary>What is kept of this key. Null when nobody has it.</summary>
    public ApiKey? Find(string? key)
    {
        if (key is not { Length: > StartLength and < 200 }) return null;
        var hash = Encoding.ASCII.GetBytes(HashOf(key));
        return All.FirstOrDefault(k => CryptographicOperations.FixedTimeEquals(hash, Encoding.ASCII.GetBytes(k.Hash)));
    }

    static string HashOf(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
