using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <summary>Records once what the microphone hears. The sound stays in the browser's memory. Dispose it as soon as it is not needed: the browser shows as long as somebody has the microphone.</summary>
public sealed class Microphone(SpawnJSRuntime js) : IDisposable
{
    const double Silence = 0.002; // of 1. A quiet room is about 0.0005, a low voice about 0.02. Whisper makes words up when it gets nothing.

    readonly System.Diagnostics.Stopwatch _clock = new();
    MediaStream? _stream;
    MediaRecorder? _recorder;
    AudioContext? _context;
    AnalyserNode? _analyser;
    TaskCompletionSource<Blob>? _recorded;
    double _loudest;
    bool _over;

    /// <summary>Whether this browser can record at all.</summary>
    public static bool Exists(SpawnJSRuntime js) => js.Has("navigator.mediaDevices") && js.Has("navigator.mediaDevices.getUserMedia") && js.Has("MediaRecorder");

    /// <summary>How long it has been listening.</summary>
    public TimeSpan Listened => _clock.Elapsed;

    /// <summary>How loud it is, 0 to 100.</summary>
    public int Level { get; private set; }

    /// <summary>All of it was silence. False when nobody knows.</summary>
    public bool HeardNothing => _loudest < Silence;

    /// <summary>Asks the user for the microphone, and begins.</summary>
    /// <param name="faithful">The voice as it is, and with little lost, for a model that is to speak like it. Otherwise what the loudspeaker plays is taken out.</param>
    /// <param name="onLevel">Called ten times a second while it listens.</param>
    /// <exception cref="OperationCanceledException">It was disposed while the browser asked.</exception>
    public async Task StartAsync(bool faithful, Action onLevel)
    {
        using var navigator = js.Get<Navigator>("navigator");
        using var devices = navigator.MediaDevices;
        _stream = await devices!.GetUserMedia(new MediaStreamConstraints { Audio = new MediaTrackConstraints { ChannelCount = 1, NoiseSuppression = true, EchoCancellation = !faithful, AutoGainControl = true } })
            ?? throw new InvalidOperationException("The browser didn't provide a microphone.");
        if (_over) { Release(); throw new OperationCanceledException(); }
        _recorded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _recorder = faithful ? new MediaRecorder(_stream, new MediaRecorderOptions { AudioBitsPerSecond = 128_000 }) : new MediaRecorder(_stream);
        _recorder.OnDataAvailable += OnRecorded;
        _recorder.Start();
        _context = new AudioContext();
        _analyser = _context.CreateAnalyser();
        using (var source = _context.CreateMediaStreamSource(_stream)) source.Connect(_analyser).Dispose();
        _clock.Restart();
        _ = WatchAsync(onLevel);
    }

    void OnRecorded(BlobEvent e) => _recorded?.TrySetResult(e.Data);

    async Task WatchAsync(Action onLevel)
    {
        const int Few = 2048;
        using var wave = new Float32Array(Few);
        while (true)
        {
            await Task.Delay(100);
            if (_over || !_clock.IsRunning) return;
            if (_analyser is null || _context?.State != "running") _loudest = double.NaN; // then nobody knows how loud it was
            else
            {
                _analyser.GetFloatTimeDomainData(wave);
                var loud = Math.Sqrt(wave.ToArray().Sum(s => (double)s * s) / Few);
                if (loud > _loudest) _loudest = loud;
                Level = loud <= 0 ? 0 : (int)Math.Clamp((20 * Math.Log10(loud) + 60) * 2, 0, 100); // -60 dB to -10 dB
            }
            onLevel();
        }
    }

    /// <summary>Stops listening. The recording is in the browser's own format.</summary>
    public async Task<Blob> StopAsync()
    {
        _clock.Stop();
        _recorder!.Stop();
        var recording = await _recorded!.Task;
        Release();
        return recording;
    }

    public void Dispose()
    {
        _over = true;
        _recorded?.TrySetCanceled(); // whoever waits for the recording
        Release();
    }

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

    /// <summary>What went wrong, for the user.</summary>
    public static string InWords(string problem) =>
        problem.Contains("NotAllowed", StringComparison.Ordinal) || problem.Contains("ermission", StringComparison.Ordinal) ? "The microphone is blocked. Allow it for this page in your browser or in your device's privacy settings, then try again."
        : problem.Contains("NotFound", StringComparison.Ordinal) || problem.Contains("device not found", StringComparison.Ordinal) ? "This device has no microphone."
        : problem.Contains("NotReadable", StringComparison.Ordinal) ? "The microphone isn't responding. Another program may be using it."
        : problem;
}
