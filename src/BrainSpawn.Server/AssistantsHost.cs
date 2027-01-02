using BrainSpawn.Brain;

namespace BrainSpawn.Server;

/// <summary>The assistants of this computer with their notes, skills and tools: the same for the window and for the other devices of the hive.</summary>
public sealed class AssistantsHost : IAsyncDisposable
{
    /// <param name="data">The data folder.</param>
    public AssistantsHost(string data, Action<string> log)
    {
        Assistants = new AssistantFiles(Path.Combine(data, "assistants"), log);
        Memories = new MemoryFiles(Path.Combine(data, "memories"));
        Skills = new SkillFiles(Path.Combine(data, "skills"), log);
        Tools = new(new ToolServerFiles(Path.Combine(data, "tools"), log), new HttpClient { Timeout = Timeout.InfiniteTimeSpan }, programs: true, log, Back);
        Providers = new Providers(new ProviderFiles(Path.Combine(data, "providers"), log), new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan });
        Rules = new WebRulesFile(Path.Combine(data, "websites.json"));
        Pages = new WebPage(WebPage.Client(), Rules);
        Search = new WebSearch(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan, DefaultRequestHeaders = { { "User-Agent", "local-ai-chat/1.0" } } }, new SearchFile(Path.Combine(data, "search.json"), log));
    }

    public IAssistantStore Assistants { get; }
    public IMemoryStore Memories { get; }
    public ISkillStore Skills { get; init; }
    public McpTools Tools { get; }
    public IWebSearch Search { get; init; }
    /// <summary>Models that others run. For the window only: a device of the hive could spend the user's money with them.</summary>
    public IProviders Providers { get; }
    /// <summary>Runs the programs that a model writes. Null: this is not BrainSpawn's own program, so there is nothing that could be started for it.</summary>
    public ICodeRunner? Code { get; init; }
    /// <summary>For the window and for the other devices.</summary>
    public IWebPages Pages { get; init; }
    public IWebRules Rules { get; }

    /// <summary>For users who sign in to a server with tools. The window's server takes them in, once it runs.</summary>
    public WayBack Back { get; } = new();

    /// <summary>Ends the programs that were started for their tools.</summary>
    public ValueTask DisposeAsync() => Tools.DisposeAsync();
}
