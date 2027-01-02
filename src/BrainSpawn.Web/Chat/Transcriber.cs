using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using BrainSpawn.Web.Services;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <summary>
/// What is on the Transcribe page. It is no part of that page, because a long recording takes a while, and the user may look at something else meanwhile. The browser reads the file, so the same kinds
/// work in the desktop app and on the website, videos too. See Plans/transcribe.md.
/// </summary>
public sealed class Transcriber(BrainClient brain, ChatSession chat, LocalStore store, SpawnJSRuntime js)
{
    public const string LanguageKey = "brainspawn.transcribe.language";
    const int Rate = Dictation.Rate, AtOnce = 10 * Rate; // samples looked through before the page may draw

    CancellationTokenSource? _stop;
    Blob? _file;

    public static ModelInfo Model => ModelCatalogue.ForListening;

    public event Action? Changed;

    /// <summary>The name of the chosen file.</summary>
    public string? Name { get; private set; }

    /// <summary>Where the page can play it.</summary>
    public string? Address { get; private set; }

    public IReadOnlyList<SaidPart> Parts => _parts;
    List<SaidPart> _parts = [];

    public bool Busy => _stop is not null;

    /// <summary>Which piece is being written down, and of how many.</summary>
    public (int Now, int All) Part { get; private set; }

    /// <summary>What happens before the first piece.</summary>
    public string? Activity { get; private set; }
    public string? Error { get; private set; }
    public string? Note { get; private set; }

    /// <summary>The model is not here. The user has to agree to its download first.</summary>
    public bool Asking { get; private set; }

    /// <summary>The app offers the model only where it is quick enough: on a processor alone, a sentence takes minutes.</summary>
    public bool Possible => brain.Missing is null && (!brain.Looked || brain.StateOf(Model) is not null);

    public JobState? Download => brain.StateOf(Model)?.Download;

    /// <summary>What is spoken, as Whisper's short code: it does not find out by itself. Until the user chooses, the language of the browser.</summary>
    public string Language
    {
        get => Languages.Of(store.Get(LanguageKey)) ?? Languages.Of(js.Get<string?>("navigator.language")) ?? "en";
        set { store.Set(LanguageKey, value); Changed?.Invoke(); }
    }

    public void Take(SpawnDev.SpawnJS.JSObjects.File file)
    {
        if (Busy) return;
        if (Address is { } old) URL.RevokeObjectURL(old);
        _file?.Dispose();
        (_file, Name, Address) = (file.Slice(), file.Name, URL.CreateObjectURL(file));
        (_parts, Error, Note, Asking) = ([], null, null, false);
        Changed?.Invoke();
    }

    public void Stop() => _stop?.Cancel();

    /// <param name="agreed">To the download of the model.</param>
    public async Task StartAsync(bool agreed = false)
    {
        if (Busy || _file is not { } file) return;
        using var stop = _stop = new CancellationTokenSource();
        var language = Language;
        (_parts, Error, Note, Asking, Activity) = ([], null, null, false, "Reading the file");
        Changed?.Invoke();
        try
        {
            Note = await HearAsync(file, language, () => { Asking = !agreed; return Task.FromResult(agreed); }, (what, now, all) => { (Activity, Part) = (what, (now, all)); Changed?.Invoke(); }, _parts.AddRange, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { Note = "You stopped it here."; }
        catch (Exception ex)
        {
            Console.WriteLine($"[transcribe] {ex}");
            Error = ex.Message;
        }
        finally
        {
            (_stop, Activity, Part) = (null, null, default);
            Changed?.Invoke();
        }
    }

    const string NoWords = "No words were found in it. Is the language right?";
    static readonly string[] Recordings = [".mp3", ".m4a", ".m4b", ".wav", ".flac", ".ogg", ".oga", ".opus", ".aac", ".wma", ".amr", ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi"];
    static readonly string[] Texts = [".ts", ".mts", ".cts", ".m3u", ".m3u8", ".pls"];

    /// <summary>Something to listen to. To some browsers, a file of TypeScript is a video, and a list of songs is a song.</summary>
    public static bool IsRecording(string name, string kind)
    {
        var end = Path.GetExtension(name).ToLowerInvariant();
        return !Texts.Contains(end) && (kind.StartsWith("audio/", StringComparison.Ordinal) || kind.StartsWith("video/", StringComparison.Ordinal) || Recordings.Contains(end));
    }

    /// <summary>What is said in a recording or a video, as a file of a chat. Null when the user does not want the model.</summary>
    /// <param name="agree">Asks the user for the download of the model.</param>
    /// <param name="progress">What happens before the first piece, or which piece is being written down, and of how many.</param>
    /// <exception cref="IOException">There is nothing to read. The message says why, for the user.</exception>
    public async Task<TextFile?> ReadAsync(SpawnDev.SpawnJS.JSObjects.File file, Func<Task<bool>> agree, Action<string?, int, int> progress, CancellationToken stop)
    {
        if (Busy) throw new IOException("The Transcribe page is working on another recording. Try again when it's done.");
        var (parts, agreed) = (new List<SaidPart>(), true);
        var note = await HearAsync(file, Language, async () => agreed = await agree(), progress, parts.AddRange, stop);
        if (!agreed) return null;
        if (note is not null) throw new IOException(note == NoWords ? $"{note} It's set to {Languages.All[Language]}, and you can change that on the Transcribe page." : note);
        var text = $"What is said in {file.Name}, written down by a speech recognition model:\n\n{SoundPieces.Text(parts, times: true)}";
        var cut = text.Length > TextFile.Longest;
        return new(Guid.NewGuid().ToString("N"), file.Name, [cut ? text[..TextFile.Longest] : text], cut);
    }

    /// <returns>Why there are no words, if there are none.</returns>
    async Task<string?> HearAsync(Blob file, string language, Func<Task<bool>> agree, Action<string?, int, int> progress, Action<IEnumerable<SaidPart>> heard, CancellationToken stop)
    {
        using var sound = await DecodeAsync(file);
        using var channel = sound.GetChannelData(0);
        var pieces = SoundPieces.Cut(await LevelsAsync(sound, channel, stop));
        if (pieces.Count == 0) return "Nothing can be heard in this file.";

        // Only now: nobody should download a model for a file that cannot be read.
        await brain.OnDeviceAsync();
        if (!Possible) throw new IOException(brain.Missing ?? "BrainSpawn needs a graphics chip to listen to recordings.");
        if (brain.StateOf(Model) is not { Complete: true })
        {
            if (!await agree()) return null;
            if (await brain.ShortOfRoomAsync(Model) is { } shortage) throw new IOException(shortage);
            brain.Agree(Model);
            progress($"Downloading {Model.Title}", 0, 0);
            await brain.BringAsync(Model, stop);
        }
        var (now, words) = (0, false);
        foreach (var piece in pieces)
        {
            progress(null, ++now, pieces.Count);
            while (chat.Busy) await Task.Delay(200, stop); // an answer that is being written comes first
            stop.ThrowIfCancellationRequested();
            using var samples = channel.Slice((long)(piece.From * Rate), (long)(piece.To * Rate)); // of its own: it is handed over to the worker
            List<SaidPart> said = [.. SoundPieces.Placed(piece, "", await brain.HearSentencesAsync(samples, language))];
            words |= said.Count > 0;
            heard(said);
        }
        stop.ThrowIfCancellationRequested();
        return words ? null : NoWords;
    }

    static async Task<AudioBuffer> DecodeAsync(Blob file)
    {
        using var bytes = await file.ArrayBuffer();
        using var offline = new OfflineAudioContext(1, 1, Rate); // decoding brings the sound to its rate
        try { return await offline.DecodeAudioData(bytes); }
        catch (Exception ex)
        {
            Console.WriteLine($"[transcribe] {ex.Message}");
            throw new IOException("No sound could be read from this file. MP3, M4A, WAV, FLAC and most videos work.");
        }
    }

    /// <summary>How loud it is all along. On the way, all channels are mixed into the first: in an interview, each person may have one.</summary>
    async Task<float[]> LevelsAsync(AudioBuffer sound, Float32Array first, CancellationToken stop)
    {
        var (levels, pauses, length, others) = (new List<float>(), new Pauses(js), first.Length, new List<Float32Array>());
        try
        {
            for (var c = 1; c < sound.NumberOfChannels; c++) others.Add(sound.GetChannelData(c));
            for (long at = 0; at < length; at += AtOnce)
            {
                stop.ThrowIfCancellationRequested();
                var count = Math.Min(AtOnce, length - at);
                var mixed = first.ToArray(at, count);
                if (others.Count > 0)
                {
                    foreach (var other in others)
                    {
                        var more = other.ToArray(at, count);
                        for (var i = 0; i < mixed.Length; i++) mixed[i] += more[i];
                    }
                    for (var i = 0; i < mixed.Length; i++) mixed[i] /= others.Count + 1;
                    first.Set(mixed, at);
                }
                levels.AddRange(SoundPieces.Levels(mixed, Rate));
                await pauses.TakeAsync();
            }
        }
        finally { foreach (var other in others) other.Dispose(); }
        return [.. levels];
    }

    /// <summary>The user knows better what was said. Without words, the line goes.</summary>
    public void Correct(SaidPart part, string text)
    {
        if (Busy || _parts.IndexOf(part) is not (>= 0 and var at)) return;
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0) _parts.RemoveAt(at);
        else _parts[at] = part with { Text = text };
        Changed?.Invoke();
    }

    /// <inheritdoc cref="SoundPieces.Replace"/>
    public int Replace(string find, string with)
    {
        var count = Busy ? 0 : SoundPieces.Replace(_parts, find, with);
        Changed?.Invoke();
        return count;
    }

    /// <summary>The Translate page gets it as subtitles, so that the times stay.</summary>
    public void HandTo(Translator translator)
    {
        translator.From = Translation.Find(Language);
        translator.Take(new(Guid.NewGuid().ToString("N"), Title + ".srt", [SoundPieces.Subtitles(_parts, web: false)]));
    }

    string Title => ChatFile.Safe(Path.GetFileNameWithoutExtension(Name ?? ""), "Recording");

    public void Save(bool times) => ChatFile.Save(js, Title + ".txt", SoundPieces.Text(_parts, times), "text/plain");

    public void SaveSubtitles(bool web) => ChatFile.Save(js, Title + (web ? ".vtt" : ".srt"), SoundPieces.Subtitles(_parts, web), web ? "text/vtt" : "application/x-subrip");

    /// <summary>A new chat has it as a file, so that the user can ask about it or have it summed up.</summary>
    public Task AskAboutAsync()
    {
        chat.New();
        return chat.AddAsync(new(Guid.NewGuid().ToString("N"), Title + ".txt", [SoundPieces.Text(_parts, times: true)]), chat.Id);
    }
}
