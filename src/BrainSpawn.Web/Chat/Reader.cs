using BrainSpawn.Web.Services;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <param name="Id">What the browser calls it. The same voice has the same id after a restart, and on another device it may not exist.</param>
/// <param name="Language">"en-US" for example.</param>
public sealed record DeviceVoice(string Id, string Name, string Language, bool Default);

/// <summary>
/// Reads answers aloud with the voices of this device. Browsers also offer voices that send the text to a server of their maker. Those are left out: what is said here stays here.
/// </summary>
public sealed class Reader : IDisposable
{
    const string VoiceKey = "brainspawn.voice";
    readonly LocalStore _store;
    readonly SpeechSynthesis? _speech; // some browsers have none
    readonly string _language;
    TaskCompletionSource? _said;
    int _run;
    readonly Queue<(object Of, string Markdown, string? Voice)> _next = [];

    public Reader(SpawnJSRuntime js, LocalStore store)
    {
        _store = store;
        _language = js.Get<string?>("navigator.language") ?? "en";
        _speech = js.Get<SpeechSynthesis?>("speechSynthesis");
        if (_speech is null) return;
        _speech.OnVoicesChanged += Look; // browsers find their voices only after a while
        Look();
    }

    public event Action? Changed;

    /// <summary>Those of this device, the ones in the user's language first.</summary>
    public IReadOnlyList<DeviceVoice> Voices { get; private set; } = [];

    /// <summary>What is being read now. Compare it as an object: two answers may have the same words.</summary>
    public object? Reading { get; private set; }

    /// <summary>The voice chosen in the settings, or null: the device's own choice.</summary>
    public string? Voice
    {
        get => _store.Get(VoiceKey);
        set { _store.Set(VoiceKey, value); Changed?.Invoke(); }
    }

    /// <summary>The first of these that is on this device, else the one chosen in the settings, else what suits the user's language.</summary>
    public DeviceVoice? Find(string? id) => Known(id) ?? Known(Voice) ?? Voices.FirstOrDefault(v => v.Default && IsMine(v)) ?? Voices.FirstOrDefault(IsMine) ?? Voices.FirstOrDefault(v => v.Default) ?? Voices.FirstOrDefault();

    DeviceVoice? Known(string? id) => id is null ? null : Voices.FirstOrDefault(v => v.Id == id);

    bool IsMine(DeviceVoice voice) => Primary(voice.Language) == Primary(_language);

    static string Primary(string language) => language.Split('-', '_')[0].ToLowerInvariant();

    void Look()
    {
        var found = new List<DeviceVoice>();
        foreach (var voice in _speech!.GetVoices())
            using (voice)
                if (voice.LocalService) found.Add(new(voice.VoiceURI, voice.Name, voice.Lang, voice.Default));
        Voices = [.. found.OrderByDescending(IsMine).ThenBy(v => v.Language).ThenBy(v => v.Name)];
        Changed?.Invoke();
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
        do
        {
            if (_speech is null || Find(now.Voice) is not { } chosen) return;
            Reading = now.Of;
            Changed?.Invoke();
            foreach (var part in Markdown.Spoken(now.Markdown)) // one after the other: browsers stop in the middle of a long text
            {
                await SayAsync(part, chosen);
                if (run != _run) return;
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

    async Task SayAsync(string text, DeviceVoice with)
    {
        var said = _said = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var utterance = new SpeechSynthesisUtterance(text) { Lang = with.Language };
        foreach (var voice in _speech!.GetVoices())
            using (voice)
                if (voice.VoiceURI == with.Id) utterance.Voice = voice;
        void Done(SpeechSynthesisEvent _) => said.TrySetResult();
        utterance.OnEnd += Done;
        utterance.OnError += Done;
        try
        {
            _speech.Speak(utterance);
            await said.Task;
        }
        finally
        {
            utterance.OnEnd -= Done;
            utterance.OnError -= Done;
        }
    }

    public void Stop()
    {
        _run++;
        _next.Clear();
        _said?.TrySetResult();
        _speech?.Cancel();
        if (Reading is null) return;
        Reading = null;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_speech is null) return;
        _speech.OnVoicesChanged -= Look;
        _speech.Dispose();
    }
}
