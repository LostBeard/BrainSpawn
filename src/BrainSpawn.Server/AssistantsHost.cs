using BrainSpawn.Brain;

namespace BrainSpawn.Server;

/// <summary>The assistants of this computer with their notes and tools: the same for the window and for the other devices of the hive.</summary>
/// <param name="data">The data folder.</param>
public sealed class AssistantsHost(string data, Action<string> log) : IAsyncDisposable
{
    public IAssistantStore Assistants { get; } = new AssistantFiles(Path.Combine(data, "assistants"), log);
    public IMemoryStore Memories { get; } = new MemoryFiles(Path.Combine(data, "memories"));
    public McpTools Tools { get; } = new(new ToolServerFiles(Path.Combine(data, "tools"), log), new HttpClient { Timeout = Timeout.InfiniteTimeSpan }, programs: true, log);

    /// <summary>Ends the programs that were started for their tools.</summary>
    public ValueTask DisposeAsync() => Tools.DisposeAsync();
}
