using SpawnDev.AI;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <summary>A picture that the user shows a model. Its file is in the <see cref="PictureShelf"/>.</summary>
/// <param name="Id">Worked out from the file (<see cref="AiChatPicture.IdOf"/>), so the same picture always has the same one.</param>
public sealed record ChatPicture(string Id, string Name, int Width, int Height)
{
    /// <summary>What it takes of the room for a chat, in tokens. Measured with Qwen3.5, which makes one of 32 x 32 pixels. Others make fewer.</summary>
    /// <param name="pixels">What the model is shown of it at most: <see cref="Brain.BrainClient.PixelsFor"/>.</param>
    public int Tokens(int pixels) => Math.Max(64, Math.Min(Width * Height, pixels) / 1024);
}

/// <param name="Data">The file, as base64.</param>
public sealed record SavedPicture(string Type, string Data);

/// <summary>The files of the pictures in chats, in the browser's private storage of this site. They never leave the device, except to a model that runs on another one of the user's.</summary>
public sealed class PictureShelf
{
    readonly JsonFolder<SavedPicture> _files = new("pictures", ChatJson.Default.SavedPicture);
    readonly Dictionary<string, (byte[] File, string Type)> _open = [];
    readonly Dictionary<string, string> _addresses = [];
    readonly HashSet<string> _unsaved = [];

    /// <summary>Each chat has its own copy, so a picture can go with the chat it was in.</summary>
    static string Key(string chat, ChatPicture picture) => $"{chat}-{picture.Id[(picture.Id.IndexOf(':') + 1)..][..32]}";

    /// <summary>Takes it in without saving it: a chat that nothing is written in leaves nothing behind.</summary>
    public ChatPicture Add(string chat, string name, byte[] file, string type, int width, int height)
    {
        var picture = new ChatPicture(AiChatPicture.IdOf(file), name, width, height);
        var key = Key(chat, picture);
        if (_open.TryAdd(key, (file, type))) _unsaved.Add(key);
        return picture;
    }

    public async Task SaveAsync(string chat, IEnumerable<ChatPicture> pictures)
    {
        foreach (var key in pictures.Select(p => Key(chat, p)).Distinct().ToList())
            if (_open.TryGetValue(key, out var open) && _unsaved.Remove(key))
                try { await _files.SaveAsync(key, new(open.Type, Convert.ToBase64String(open.File))); }
                catch { _unsaved.Add(key); throw; }
    }

    readonly Dictionary<string, AiChatPicture> _shown = [];

    /// <summary>What a model is shown of it: the file, or a smaller one of it.</summary>
    /// <param name="pixels">At most.</param>
    /// <exception cref="IOException">It is damaged, or not there any more.</exception>
    public async Task<AiChatPicture> ForModelAsync(string chat, ChatPicture picture, int pixels)
    {
        var key = $"{Key(chat, picture)}/{(picture.Width * picture.Height <= pixels ? 0 : pixels)}";
        if (_shown.TryGetValue(key, out var known)) return known;
        var (file, type) = await OpenAsync(chat, picture);
        if (picture.Width * picture.Height > pixels)
        {
            using var whole = new Blob([file], new BlobOptions { Type = type });
            file = (await Brain.PictureFile.ToSeeAsync(whole, pixels)).File;
        }
        return _shown[key] = AiChatPicture.FromFile(file);
    }

    /// <summary>Where the page finds it.</summary>
    public async Task<string> AddressAsync(string chat, ChatPicture picture)
    {
        var key = Key(chat, picture);
        if (_addresses.TryGetValue(key, out var known)) return known;
        var (file, type) = await OpenAsync(chat, picture);
        if (_addresses.TryGetValue(key, out known)) return known; // meanwhile
        using var blob = new Blob([file], new BlobOptions { Type = type });
        return _addresses[key] = URL.CreateObjectURL(blob);
    }

    async Task<(byte[] File, string Type)> OpenAsync(string chat, ChatPicture picture)
    {
        var key = Key(chat, picture);
        if (_open.TryGetValue(key, out var open)) return open;
        SavedPicture? saved;
        try { saved = await _files.ReadAsync(key); }
        catch (System.Text.Json.JsonException) { saved = null; }
        return saved is null ? throw new IOException($"The picture {picture.Name} is no longer on this device.") : _open[key] = (Convert.FromBase64String(saved.Data), saved.Type);
    }

    /// <summary>Other chats are open now: the pictures of the rest need no memory any more.</summary>
    public void Keep(IEnumerable<string> chats)
    {
        var kept = chats.Select(c => c + "-").ToList();
        foreach (var key in _open.Keys.Concat(_addresses.Keys).Distinct().Where(k => !kept.Exists(c => k.StartsWith(c, StringComparison.Ordinal))).ToList()) Forget(key);
    }

    public async Task DeleteAsync(string chat, IEnumerable<ChatPicture> pictures)
    {
        foreach (var key in pictures.Select(p => Key(chat, p)).Distinct().ToList())
        {
            var saved = !_unsaved.Contains(key);
            Forget(key);
            if (saved) await _files.DeleteAsync(key);
        }
    }

    void Forget(string key)
    {
        _open.Remove(key);
        foreach (var shown in _shown.Keys.Where(k => k.StartsWith(key + "/", StringComparison.Ordinal)).ToList()) _shown.Remove(shown);
        _unsaved.Remove(key);
        if (_addresses.Remove(key, out var address)) URL.RevokeObjectURL(address);
    }
}
