using SpawnDev.AI;
using SpawnDev.AI.Server;

namespace BrainSpawn.Brain;

/// <summary>
/// An answer that may be tried more than once. The engine opens it before the model is loaded, so that whoever asked hears something, and that alone is no answer yet: it stays open for the next try.
/// </summary>
sealed class OneAnswer(IAiServerTransport inner) : IAiServerTransport
{
    bool _open;

    /// <summary>Something was said. That cannot be taken back.</summary>
    public bool Said { get; private set; }

    public CancellationToken Aborted => inner.Aborted;

    public Task StartEventStreamAsync(AiEventStreamKind kind)
    {
        if (_open) return Task.CompletedTask;
        _open = true;
        return inner.StartEventStreamAsync(kind);
    }

    public Task WriteEventAsync(string? eventName, object payload) { Said = true; return inner.WriteEventAsync(eventName, payload); }
    public Task WriteRawAsync(string text) { Said = true; return inner.WriteRawAsync(text); }
    public Task WriteTextAsync(int statusCode, string text) { Said = true; return inner.WriteTextAsync(statusCode, text); }
    public Task WriteJsonAsync(int statusCode, object payload) { Said = true; return inner.WriteJsonAsync(statusCode, payload); }
    public Task WriteJsonAsync(int statusCode, object payload, IReadOnlyDictionary<string, string> headers) { Said = true; return inner.WriteJsonAsync(statusCode, payload, headers); }
}
