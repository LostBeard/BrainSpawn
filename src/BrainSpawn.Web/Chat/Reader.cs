using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using BrainSpawn.Web.Services;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <param name="Id">What the browser calls it. The same voice has the same id after a restart, and on another device it may not exist.</param>
/// <param name="Language">"en-US" for example.</param>
/// <param name="Natural">Not one of the device: a model says it.</param>
public sealed record DeviceVoice(string Id, string Name, string Language, bool Default, NaturalVoice? Natural = null);

/// <summary>
/// Reads answers aloud with the voices of this device, or with the natural ones of <see cref="ModelCatalogue.ForSpeaking"/> once the user has downloaded it. Browsers also offer voices that send the text to a server of their maker. Those are left out: what is said here stays here.
/// </summary>
public sealed class Reader : IDisposable
{
    const string VoiceKey = "brainspawn.voice", PaceKey = "brainspawn.voice.pace";
    static readonly IReadOnlyList<DeviceVoice> Natural = [.. NaturalVoice.All.Select(v => new DeviceVoice(v.Id, v.Name, v.Language, false, v))];
    readonly LocalStore _store;
    readonly BrainClient _brain;
    readonly SpeechSynthesis? _speech; // some browsers have none
    IReadOnlyList<DeviceVoice> _ofDevice = [];
    bool _natural;
    AudioContext? _context;
    AudioBufferSourceNode? _playing;
    readonly string _language;
    TaskCompletionSource? _said;
    int _run;
    readonly Queue<(object Of, string Markdown, string? Voice)> _next = [];

    public Reader(SpawnJSRuntime js, LocalStore store, BrainClient brain)
    {
        (_store, _brain) = (store, brain);
        brain.Changed += LookAtModel;
        LookAtModel();
        _language = js.Get<string?>("navigator.language") ?? "en";
        _speech = js.Get<SpeechSynthesis?>("speechSynthesis");
        if (_speech is null) return;
        _speech.OnVoicesChanged += Look; // browsers find their voices only after a while
        Look();
    }

    public event Action? Changed;

    /// <summary>The natural ones if their model is here, then those of this device, the ones in the user's language first.</summary>
    public IReadOnlyList<DeviceVoice> Voices { get; private set; } = [];

    void LookAtModel()
    {
        var natural = _brain.StateOf(ModelCatalogue.ForSpeaking) is { Complete: true };
        if (natural == _natural) return;
        _natural = natural;
        Gather();
    }

    void Gather()
    {
        Voices = _natural ? [.. Natural, .. _ofDevice] : _ofDevice;
        Changed?.Invoke();
    }

    /// <summary>What is being read now. Compare it as an object: two answers may have the same words.</summary>
    public object? Reading { get; private set; }

    /// <summary>What could not be read to its end, and why.</summary>
    public (object Of, string Why)? Failed { get; private set; }

    /// <summary>The voice chosen in the settings, or null: the device's own choice.</summary>
    public string? Voice
    {
        get => _store.Get(VoiceKey);
        set { _store.Set(VoiceKey, value); Changed?.Invoke(); }
    }

    /// <summary>How many seconds of work a natural voice needs for a second of speech on this device, as last measured. Null: not known yet.</summary>
    public double? Pace => double.TryParse(_store.Get(PaceKey), System.Globalization.CultureInfo.InvariantCulture, out var pace) ? pace : null;

    /// <summary>It cannot keep up: there are pauses between the sentences.</summary>
    public bool Slow => Pace > 1;

    /// <summary>
    /// The first of these that is on this device, else the one chosen in the settings, else what suits the user's language: a natural voice, if there is one for it and the device
    /// can keep up with it.
    /// </summary>
    public DeviceVoice? Find(string? id) => Known(id) ?? Known(Voice) ?? (Slow ? null : Voices.FirstOrDefault(v => v.Natural is not null && IsMine(v))) ?? Voices.FirstOrDefault(v => v.Default && IsMine(v)) ?? Voices.FirstOrDefault(IsMine) ?? Voices.FirstOrDefault(v => v.Default) ?? Voices.FirstOrDefault();

    DeviceVoice? Known(string? id) => id is null ? null : Voices.FirstOrDefault(v => v.Id == id);

    bool IsMine(DeviceVoice voice) => Primary(voice.Language) == Primary(_language);

    static string Primary(string language) => language.Split('-', '_')[0].ToLowerInvariant();

    void Look()
    {
        var found = new List<DeviceVoice>();
        foreach (var voice in _speech!.GetVoices())
            using (voice)
                if (voice.LocalService) found.Add(new(voice.VoiceURI, voice.Name, voice.Lang, voice.Default));
        _ofDevice = [.. found.OrderByDescending(IsMine).ThenBy(v => v.Language).ThenBy(v => v.Name)];
        Gather();
    }

    /// <summary>Reads a text to its end, or until something else is read or <see cref="Stop"/> is called.</summary>
    /// <param name="of">What <see cref="Reading"/> is meanwhile.</param>
    /// <param name="markdown">As the model wrote it.</param>
    public Task ReadAsync(object of, string markdown, string? voice = null)
    {
        Stop();
        return TellAsync((of, markdown, voice));
    }

    async Task TellAsync((object Of, string Markdown, string? Voice) now)
    {
        var run = ++_run;
        Failed = null;
        do
        {
            if (NaturalVoice.Find(now.Voice ?? Voice) is not null && !_brain.Looked)
            {
                try { await _brain.OnDeviceAsync(); } catch (Exception) { } // then one of the device's reads it
                if (run != _run) return;
            }
            if (Find(now.Voice) is not { } chosen) break;
            Reading = now.Of;
            Changed?.Invoke();
            var parts = Markdown.Spoken(now.Markdown);
            if (chosen.Natural is { } natural)
            {
                try { await SayAsync(parts, natural, run); }
                catch (Exception ex) when (run == _run) { Failed = (now.Of, ex.Message); }
                catch (Exception) { } // nobody listens any more
                if (run != _run) return;
            }
            else foreach (var part in parts) // one after the other: browsers stop in the middle of a long text
            {
                var why = await SayAsync(part, chosen);
                if (run != _run) return;
                if (why is null) continue;
                Failed = (now.Of, why);
                break; // the rest would fail as well
            }
        } while (_next.TryDequeue(out now));
        Reading = null;
        Changed?.Invoke();
    }

    /// <summary>As <see cref="ReadAsync"/>, but whoever is speaking may finish: in a group one speaks after the other.</summary>
    public Task ReadAfterAsync(object of, string markdown, string? voice)
    {
        if (Reading is null) return ReadAsync(of, markdown, voice);
        _next.Enqueue((of, markdown, voice));
        return Task.CompletedTask;
    }

    /// <summary>While one part is heard, the next one is being made.</summary>
    async Task SayAsync(List<string> texts, NaturalVoice voice, int run)
    {
        var parts = texts.SelectMany(text => NaturalVoice.Parts(text, _brain.SaidAtOnce)).ToList();
        _context ??= new();
        if (_context.State != "running") _ = _context.Resume(); // now, while the click still counts: Safari forgets it soon
        var next = parts.Count > 0 ? MakeAsync(0) : null;
        for (var i = 1; next is not null; i++)
        {
            using var sound = await next;
            if (run != _run) return;
            next = i < parts.Count ? MakeAsync(i) : null;
            try { await PlayAsync(sound); }
            catch { Forget(next); throw; }
            if (run != _run) { Forget(next); return; }
        }

        async Task<Float32Array> MakeAsync(int part)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var sound = await _brain.SpeakAsync(parts[part], voice);
            if (part > 0 && sound.Length > 0) _store.Set(PaceKey, (clock.Elapsed.TotalSeconds * NaturalVoice.Rate / sound.Length).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)); // the first one waits for the model, too
            return sound;
        }

        static async void Forget(Task<Float32Array>? sound)
        {
            try { if (sound is not null) (await sound).Dispose(); }
            catch (Exception) { } // nobody listens any more
        }
    }

    async Task PlayAsync(Float32Array sound)
    {
        var said = _said = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (_context!.State != "running") await Task.WhenAny(_context.Resume(), said.Task); // a browser that has not been touched yet lets it wait
        if (said.Task.IsCompleted) return;
        using var buffer = _context.CreateBuffer(1, sound.Length, NaturalVoice.Rate);
        buffer.CopyToChannel(sound, 0);
        using var source = _context.CreateBufferSource();
        source.Buffer = buffer;
        using (var speaker = _context.Destination) source.Connect(speaker).Dispose();
        void Done(Event _) => said.TrySetResult();
        source.OnEnded += Done;
        try
        {
            _playing = source;
            source.Start();
            await said.Task;
        }
        finally
        {
            _playing = null;
            source.OnEnded -= Done;
        }
    }

    /// <returns>Why it could not be said, or null.</returns>
    async Task<string?> SayAsync(string text, DeviceVoice with)
    {
        string? error = null;
        var said = _said = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var utterance = new SpeechSynthesisUtterance(text) { Lang = with.Language };
        foreach (var voice in _speech!.GetVoices())
            using (voice)
                if (voice.VoiceURI == with.Id) utterance.Voice = voice;
        void Done(SpeechSynthesisEvent _) => said.TrySetResult();
        void Wrong(SpeechSynthesisEvent e)
        {
            error = e.JSRef!.Get<string?>("error") ?? "unknown";
            said.TrySetResult();
        }
        utterance.OnEnd += Done;
        utterance.OnError += Wrong;
        try
        {
            _speech.Speak(utterance);
            await said.Task;
            return error switch
            {
                null or "canceled" or "interrupted" => null, // it was stopped
                "not-allowed" => "Your browser hasn't allowed sound on this page yet. Click the button to try again.",
                _ => $"The voice {with.Name} didn't work. Check your sound device, or choose another voice in Settings.",
            };
        }
        finally
        {
            utterance.OnEnd -= Done;
            utterance.OnError -= Wrong;
        }
    }

    public void Stop()
    {
        _run++;
        _next.Clear();
        _playing?.Stop();
        _said?.TrySetResult();
        _speech?.Cancel();
        if (Reading is null) return;
        Reading = null;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _brain.Changed -= LookAtModel;
        _context?.Dispose();
        if (_speech is null) return;
        _speech.OnVoicesChanged -= Look;
        _speech.Dispose();
    }
}
