using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using BrainSpawn.Web.Services;
using SpawnDev.SpawnJS;

namespace BrainSpawn.Web.Chat;

public enum DictationState { Off, Starting, Listening, Writing }

/// <summary>
/// Writes down what the user says. Whisper does it on this device: browsers have a recognition of their own, but most send the voice to their maker for it. The sound stays in the
/// browser's memory until the model gets it, and is kept nowhere.
/// </summary>
public sealed class Dictation(SpawnJSRuntime js, BrainClient brain, ChatSession chat, Reader reader, LocalStore store)
{
    /// <summary>In samples per second: what Whisper was trained on.</summary>
    public const int Rate = 16_000;

    public static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    const string LanguageKey = "brainspawn.dictation.language";
    bool? _canRecord;
    Microphone? _microphone;
    int _run;

    static ModelInfo Model => ModelCatalogue.ForListening;

    public event Action? Changed;

    /// <summary>Gets what was said.</summary>
    public event Action<string>? Said;

    public DictationState State { get; private set; }

    /// <summary>The model is not here: the user has to agree to its download first. True until it is here, or the user does not want it.</summary>
    public bool Asking { get; private set; }

    /// <summary>The download the user agreed to is finished.</summary>
    public bool Ready { get; private set; }

    public string? Error { get; private set; }

    /// <summary>How long it has been listening.</summary>
    public TimeSpan Listened => _microphone?.Listened ?? TimeSpan.Zero;

    /// <summary>How loud it is, 0 to 100.</summary>
    public int Level => _microphone?.Level ?? 0;

    /// <summary>Whether this device can do it at all.</summary>
    public bool Possible => brain.StateOf(Model) is { TooLarge: false } && brain.Missing is null && (_canRecord ??= Microphone.Exists(js));

    /// <summary>What the user speaks, as Whisper's short code. Unless it was chosen, the language of the browser.</summary>
    public string Language => Chosen ?? (Languages.Of(js.Get<string?>("navigator.language")) ?? "en");

    public string? Chosen
    {
        get => Languages.Of(store.Get(LanguageKey));
        set { store.Set(LanguageKey, value); Changed?.Invoke(); }
    }

    /// <summary>Begins to listen, or asks about the model first.</summary>
    public async Task BeginAsync()
    {
        if (State != DictationState.Off) return;
        reader.Stop(); // it would be written down too
        var run = ++_run;
        (Error, Asking, Ready, State) = (null, false, false, DictationState.Starting);
        Changed?.Invoke();
        try
        {
            await brain.OnDeviceAsync();
            if (brain.StateOf(Model) is not { Complete: true })
            {
                (Asking, State) = (true, DictationState.Off);
                if (Loading) _ = FollowAsync();
                return;
            }
            if (run != _run) return;
            _microphone = new(js);
            await _microphone.StartAsync(faithful: false, () => OnLevel(run));
            State = DictationState.Listening;
        }
        catch (Exception ex) when (run == _run)
        {
            Release();
            (Error, State) = (Microphone.InWords(ex.Message), DictationState.Off);
        }
        catch (Exception) { } // nobody waits for it any more
        finally { Changed?.Invoke(); }
    }

    void OnLevel(int run)
    {
        if (run != _run || State != DictationState.Listening) return;
        if (Listened > Longest) _ = FinishAsync();
        else Changed?.Invoke();
    }

    /// <summary>Stops listening and has it written down.</summary>
    public async Task FinishAsync()
    {
        if (State != DictationState.Listening) return;
        var run = _run;
        State = DictationState.Writing;
        Changed?.Invoke();
        try
        {
            var microphone = _microphone!;
            using var recording = await microphone.StopAsync();
            if (microphone.HeardNothing) throw new InvalidOperationException("Nothing was heard. Is the right microphone chosen, and is it turned on?");
            using var samples = await SoundFile.ReadAsync(recording, Rate); // of our own: they are handed over to the worker
            while (chat.Busy && run == _run) await Task.Delay(200); // an answer that is being written comes first
            if (run != _run) return;
            var text = await brain.HearAsync(samples, Language);
            if (run != _run) return;
            if (text.Any(char.IsLetterOrDigit)) Said?.Invoke(text);
            else Error = "No words were understood.";
        }
        catch (Exception ex) when (run == _run) { Error = Microphone.InWords(ex.Message); }
        catch (Exception) { } // nobody waits for it any more
        finally
        {
            if (run == _run) { Release(); State = DictationState.Off; }
            Changed?.Invoke();
        }
    }

    /// <summary>What was said is thrown away.</summary>
    public void Cancel()
    {
        _run++;
        Release();
        State = DictationState.Off;
        Changed?.Invoke();
    }

    void Release()
    {
        _microphone?.Dispose();
        _microphone = null;
    }

    public ModelInfo Needed => Model;
    public JobState? Download => brain.StateOf(Model)?.Download;
    bool Loading => Download is { Error: null };

    /// <summary>The user has agreed to the download.</summary>
    public async Task AgreeAsync()
    {
        Error = null;
        try { await brain.DownloadAsync(Model); }
        catch (Exception ex) { Error = ex.Message; Changed?.Invoke(); return; }
        await FollowAsync();
    }

    async Task FollowAsync()
    {
        while (Asking && Loading)
        {
            Changed?.Invoke();
            await Task.Delay(500);
            try { await brain.OnDeviceAsync(); } catch (Exception) { } // the next look may tell
        }
        if (Asking && brain.StateOf(Model) is { Complete: true }) (Asking, Ready) = (false, true);
        Changed?.Invoke();
    }

    /// <summary>Puts away the question, the message or the error. A download goes on: the Models page shows it, and can stop it.</summary>
    public void Close()
    {
        (Asking, Ready, Error) = (false, false, null);
        Changed?.Invoke();
    }
}

/// <summary>The languages Whisper has learned well enough, by the code it knows them by.</summary>
public static class Languages
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>
    {
        ["af"] = "Afrikaans", ["ar"] = "Arabic", ["hy"] = "Armenian", ["az"] = "Azerbaijani", ["be"] = "Belarusian", ["bs"] = "Bosnian", ["bg"] = "Bulgarian", ["ca"] = "Catalan",
        ["zh"] = "Chinese", ["hr"] = "Croatian", ["cs"] = "Czech", ["da"] = "Danish", ["nl"] = "Dutch", ["en"] = "English", ["et"] = "Estonian", ["fi"] = "Finnish", ["fr"] = "French",
        ["gl"] = "Galician", ["de"] = "German", ["el"] = "Greek", ["he"] = "Hebrew", ["hi"] = "Hindi", ["hu"] = "Hungarian", ["is"] = "Icelandic", ["id"] = "Indonesian", ["it"] = "Italian",
        ["ja"] = "Japanese", ["kn"] = "Kannada", ["kk"] = "Kazakh", ["ko"] = "Korean", ["lv"] = "Latvian", ["lt"] = "Lithuanian", ["mk"] = "Macedonian", ["ms"] = "Malay", ["mr"] = "Marathi",
        ["mi"] = "Maori", ["ne"] = "Nepali", ["no"] = "Norwegian", ["fa"] = "Persian", ["pl"] = "Polish", ["pt"] = "Portuguese", ["ro"] = "Romanian", ["ru"] = "Russian", ["sr"] = "Serbian",
        ["sk"] = "Slovak", ["sl"] = "Slovenian", ["es"] = "Spanish", ["sw"] = "Swahili", ["sv"] = "Swedish", ["tl"] = "Tagalog", ["ta"] = "Tamil", ["th"] = "Thai", ["tr"] = "Turkish",
        ["uk"] = "Ukrainian", ["ur"] = "Urdu", ["vi"] = "Vietnamese", ["cy"] = "Welsh",
    };

    /// <summary>"de" for "de-AT". Null for one that is not among them.</summary>
    public static string? Of(string? tag) => tag?.Split('-', '_')[0].ToLowerInvariant() switch
    {
        "nb" or "nn" => "no", // both ways to write Norwegian
        "fil" => "tl",
        { } code when All.ContainsKey(code) => code,
        _ => null,
    };
}
