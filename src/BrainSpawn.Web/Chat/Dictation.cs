using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using BrainSpawn.Web.Services;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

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
    const double Silence = 0.002; // of 1. A quiet room is about 0.0005, a low voice about 0.02. Whisper makes words up when it gets nothing.

    readonly System.Diagnostics.Stopwatch _clock = new();
    bool? _canRecord;
    MediaStream? _stream;
    MediaRecorder? _recorder;
    AudioContext? _context;
    AnalyserNode? _analyser;
    TaskCompletionSource<Blob>? _recorded;
    double _loudest;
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
    public TimeSpan Listened => _clock.Elapsed;

    /// <summary>How loud it is, 0 to 100.</summary>
    public int Level { get; private set; }

    /// <summary>Whether this device can do it at all.</summary>
    public bool Possible => brain.StateOf(Model) is { TooLarge: false } && brain.Missing is null && (_canRecord ??= js.Has("navigator.mediaDevices") && js.Has("navigator.mediaDevices.getUserMedia") && js.Has("MediaRecorder"));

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
            using var navigator = js.Get<Navigator>("navigator");
            using var devices = navigator.MediaDevices;
            var stream = await devices!.GetUserMedia(new MediaStreamConstraints { Audio = new MediaTrackConstraints { ChannelCount = 1, NoiseSuppression = true, EchoCancellation = true, AutoGainControl = true } })
                ?? throw new InvalidOperationException("The browser gave no microphone.");
            _stream = stream;
            if (run != _run) { Release(); return; } // not wanted any more while the browser asked
            _recorded = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _recorder = new MediaRecorder(stream);
            _recorder.OnDataAvailable += OnRecorded;
            _recorder.Start();
            _context = new AudioContext();
            _analyser = _context.CreateAnalyser();
            using (var source = _context.CreateMediaStreamSource(stream)) source.Connect(_analyser).Dispose();
            _loudest = 0;
            _clock.Restart();
            State = DictationState.Listening;
            _ = WatchAsync(run);
        }
        catch (Exception ex) when (run == _run)
        {
            Release();
            (Error, State) = (InWords(ex.Message), DictationState.Off);
        }
        finally { Changed?.Invoke(); }
    }

    void OnRecorded(BlobEvent e) => _recorded?.TrySetResult(e.Data);

    static string InWords(string problem) =>
        problem.Contains("NotAllowed", StringComparison.Ordinal) || problem.Contains("ermission", StringComparison.Ordinal) ? "The microphone is blocked. Allow it for this page in the browser, or in the privacy settings of the device, and try again."
        : problem.Contains("NotFound", StringComparison.Ordinal) || problem.Contains("device not found", StringComparison.Ordinal) ? "This device has no microphone."
        : problem.Contains("NotReadable", StringComparison.Ordinal) ? "The microphone does not answer. Another program may be using it."
        : problem;

    async Task WatchAsync(int run)
    {
        const int Few = 2048;
        using var wave = new Float32Array(Few);
        while (true)
        {
            await Task.Delay(100);
            if (run != _run || State != DictationState.Listening) return;
            if (_analyser is null || _context?.State != "running") _loudest = double.NaN; // then nobody knows how loud it was
            else
            {
                _analyser.GetFloatTimeDomainData(wave);
                var loud = Math.Sqrt(wave.ToArray().Sum(s => (double)s * s) / Few);
                if (loud > _loudest) _loudest = loud;
                Level = loud <= 0 ? 0 : (int)Math.Clamp((20 * Math.Log10(loud) + 60) * 2, 0, 100); // -60 dB to -10 dB
            }
            if (_clock.Elapsed > Longest) { _ = FinishAsync(); return; }
            Changed?.Invoke();
        }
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
            _recorder!.Stop();
            using var recording = await _recorded!.Task;
            Release();
            if (_loudest < Silence) throw new InvalidOperationException("Nothing was heard. Is the right microphone chosen, and is it turned on?");
            using var bytes = await recording.ArrayBuffer();
            using var offline = new OfflineAudioContext(1, 1, Rate); // decoding brings the sound to its rate
            using var sound = await offline.DecodeAudioData(bytes);
            using var channel = sound.GetChannelData(0);
            using var samples = channel.Slice(); // of our own: it is handed over to the worker
            while (chat.Busy && run == _run) await Task.Delay(200); // an answer that is being written comes first
            if (run != _run) return;
            var text = await brain.HearAsync(samples, Language);
            if (run != _run) return;
            if (text.Any(char.IsLetterOrDigit)) Said?.Invoke(text);
            else Error = "No words were understood.";
        }
        catch (Exception ex) when (run == _run) { Error = InWords(ex.Message); }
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

    /// <summary>The microphone is let go: the browser shows as long as somebody has it.</summary>
    void Release()
    {
        _clock.Stop();
        Level = 0;
        if (_recorder is { } recorder) { recorder.OnDataAvailable -= OnRecorded; recorder.Dispose(); }
        if (_stream is { } stream)
        {
            foreach (var track in stream.GetTracks()) { track.Stop(); track.Dispose(); }
            stream.Dispose();
        }
        _analyser?.Dispose();
        if (_context is { } context) _ = CloseAsync(context);
        (_recorder, _stream, _analyser, _context) = (null, null, null, null);

        static async Task CloseAsync(AudioContext context)
        {
            try { await context.Close(); } catch (Exception) { } // closed already
            context.Dispose();
        }
    }

    public ModelInfo Needed => Model;
    public DownloadState? Download => brain.StateOf(Model)?.Download;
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
