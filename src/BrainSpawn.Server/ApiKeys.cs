using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace BrainSpawn.Server;

/// <summary>A key as it is kept: not the key itself, only what it takes to recognise it.</summary>
/// <param name="Start">Its first characters, by which the user tells keys apart.</param>
/// <param name="Name">What the user calls it, usually the device it is for.</param>
/// <param name="Hash">SHA-256 of the whole key. That is enough for 32 random bytes, which nobody can guess.</param>
public sealed record ApiKey(string Start, string Name, string Hash, DateTime Added);

/// <summary>The keys with which other devices in the network may use the models.</summary>
public sealed class ApiKeys(DataFolder data)
{
    const string Prefix = "bs-";
    const int StartLength = 9, LongestName = 40;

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
        return All.Count < before;
    }

    /// <summary>The name of the device that has this key. Null when nobody has it.</summary>
    public string? NameOf(string? key)
    {
        if (key is not { Length: > StartLength and < 200 }) return null;
        var hash = Encoding.ASCII.GetBytes(HashOf(key));
        return All.FirstOrDefault(k => CryptographicOperations.FixedTimeEquals(hash, Encoding.ASCII.GetBytes(k.Hash)))?.Name;
    }

    static string HashOf(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
