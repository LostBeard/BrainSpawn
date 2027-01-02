using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using SpawnDev.AI;
using SpawnDev.AI.Server;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Services;

// The same shapes as BrainSpawn.Server's IDesktopHost.cs.
public sealed record DesktopState(string Version, bool Installed, bool StartWithWindows, bool CloseToTray, bool AutoUpdate, UpdateState Update, ApiState Api, int LongestChat, ModelsState Models, bool OtherModels, ChipState Chip, string? Data = null, bool ClaudeCode = false, bool KeepReadChats = false);
public sealed record ChipState(string? Chosen, string Now, List<string> All, bool Lost = false);
public sealed record ApiState(bool On, int Port, string? Address, string? Problem, bool Network, List<string> Addresses, List<ApiKeyState> Keys, bool Hive = false);
public sealed record ApiKeyState(string Start, string Name, DateTime Added, long Limit = 0, string? Per = null, long Used = 0);
public sealed record KeyLimit(string Start, long Tokens, string? Per = null);
public sealed record NewKey(string? Name, string? Key = null);
public sealed record ModelsState(string Folder, long Bytes, long Free, int? Moving, string? Problem, OwnFolderState? Own = null);
public sealed record OwnFolderState(string? Folder, int Files, string? Problem);
public sealed record UpdateState(string Status, string? Version = null, int Percent = 0, string? Error = null);
public sealed record DesktopLink(string Url);
public sealed record DesktopChange(bool? StartWithWindows = null, bool? CloseToTray = null, bool? AutoUpdate = null, bool? Api = null, int? ApiPort = null, int? LongestChat = null, string? ModelsFolder = null, bool? OtherModels = null, bool? ApiNetwork = null, string? Chip = null, bool? ApiHive = null, string? OwnFolder = null, bool? KeepReadChats = null);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(DesktopState))]
[JsonSerializable(typeof(DesktopChange))]
[JsonSerializable(typeof(DesktopLink))]
[JsonSerializable(typeof(NewKey))]
[JsonSerializable(typeof(KeyLimit))]
sealed partial class DesktopJson : JsonSerializerContext;

/// <summary>The desktop app around this page, when there is one. Its server says so in the page's own HTML (a meta line), so a website visitor's browser asks nothing.</summary>
public sealed class DesktopClient : IAssistantStore, IMemoryStore, ISkillStore, IToolServers, IProviders, IWebPages, IWebRules, IWebSearch, IWorkshop, IDisposable
{
    readonly SpawnJSRuntime _js;
    readonly HttpClient _http;
    readonly Document? _document;

    public DesktopClient(SpawnJSRuntime js)
    {
        _js = js;
        _http = new HttpClient { BaseAddress = new Uri(js.AppBaseUri) };
        if (!js.IsWindow) return;
        using var document = js.Get<Document>("document");
        using var meta = document.QuerySelector("meta[name=brainspawn-host]");
        Available = meta?.GetAttribute("content") == "desktop";
        if (!Available) return;
        _document = js.Get<Document>("document");
        _document.OnClick += OpenOutside;
        _document.OnAuxClick += OpenOutside; // the middle button
    }

    public bool Available { get; }

    public Task<ActivityState?> ActivityAsync() => _http.GetFromJsonAsync("brain/activity", BrainJson.Default.ActivityState);

    /// <summary>Takes the models out of memory.</summary>
    public async Task FreeAsync()
    {
        using var response = await _http.DeleteAsync("brain/activity/loaded");
        if (!response.IsSuccessStatusCode) throw new HttpRequestException(await response.Content.ReadAsStringAsync());
    }

    // What is asked by itself.
    public async Task<List<TaskState>> TasksAsync() => await _http.GetFromJsonAsync("brain/tasks", BrainJson.Default.ListTaskState) ?? [];
    public async Task<List<TaskResult>> TaskResultsAsync(string id) => (await _http.GetFromJsonAsync("brain/tasks/results?id=" + Uri.EscapeDataString(id), BrainJson.Default.TaskResults))?.All ?? [];
    public Task SaveTaskAsync(ScheduledTask task) => DoneAsync(_http.PutAsJsonAsync("brain/tasks", task, BrainJson.Default.ScheduledTask));
    /// <summary>One from a backup. The app switches it off.</summary>
    public Task RestoreTaskAsync(TaskCopy copy) => DoneAsync(_http.PutAsJsonAsync("brain/tasks/copy", copy, BrainJson.Default.TaskCopy));
    public Task DeleteTaskAsync(string id) => DoneAsync(_http.DeleteAsync("brain/tasks?id=" + Uri.EscapeDataString(id)));
    /// <param name="what">"run", "stop" or "read".</param>
    public Task TellTaskAsync(string what, string id) => DoneAsync(_http.PostAsync($"brain/tasks/{what}?id={Uri.EscapeDataString(id)}", null));

    // Assistants are files in the app's data folder.
    async Task<List<Assistant>> IAssistantStore.ListAsync() => await _http.GetFromJsonAsync("brain/assistants", BrainJson.Default.ListAssistant) ?? [];
    async Task IAssistantStore.SaveAsync(Assistant assistant) => await DoneAsync(_http.PutAsJsonAsync("brain/assistants", assistant, BrainJson.Default.Assistant));
    async Task IAssistantStore.DeleteAsync(string id) => await DoneAsync(_http.DeleteAsync("brain/assistants?id=" + Uri.EscapeDataString(id)));

    event Action? IAssistantStore.Changed { add { } remove { } } // the app sees for itself what this page saves

    // Skills as well.
    async Task<List<SavedSkill>> ISkillStore.ListAsync() => await _http.GetFromJsonAsync("brain/skills", BrainJson.Default.ListSavedSkill) ?? [];
    bool ISkillStore.SeesOthers => true;
    async Task<List<SavedSkill>> ISkillStore.OthersAsync() => await _http.GetFromJsonAsync("brain/skills/others", BrainJson.Default.ListSavedSkill) ?? [];
    async Task ISkillStore.SaveAsync(SavedSkill skill) => await DoneAsync(_http.PutAsJsonAsync("brain/skills", skill, BrainJson.Default.SavedSkill));
    async Task ISkillStore.DeleteAsync(string id) => await DoneAsync(_http.DeleteAsync("brain/skills?id=" + Uri.EscapeDataString(id)));

    // What they remember, too.
    async Task<List<AiMemoryEntry>> IMemoryStore.ReadAsync(string assistant)
    {
        using var response = await _http.GetAsync("brain/memories?assistant=" + Uri.EscapeDataString(assistant));
        if (!response.IsSuccessStatusCode) throw new HttpRequestException(await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync(BrainJson.Default.ListAiMemoryEntry) ?? [];
    }

    async Task<List<AiMemoryEntry>> IMemoryStore.ChangeAsync(string assistant, MemoryChange change)
    {
        using var response = await _http.PostAsJsonAsync("brain/memories?assistant=" + Uri.EscapeDataString(assistant), change, BrainJson.Default.MemoryChange);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException(await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync(BrainJson.Default.ListAiMemoryEntry) ?? [];
    }

    async Task IMemoryStore.WriteAsync(string assistant, List<AiMemoryEntry> entries) =>
        await DoneAsync(_http.PutAsJsonAsync("brain/memories?assistant=" + Uri.EscapeDataString(assistant), entries, BrainJson.Default.ListAiMemoryEntry));

    // What is made is made by the app, also when its window is closed, and kept in a folder.
    async Task<WorkshopState> IWorkshop.LookAsync() => await ReadAsync(_http.GetAsync("brain/made"), BrainJson.Default.WorkshopState);
    Task IWorkshop.StartAsync(Creation wish) => DoneAsync(_http.PostAsJsonAsync("brain/made", wish, BrainJson.Default.Creation));
    Task IWorkshop.StopAsync(string id) => DoneAsync(_http.DeleteAsync("brain/made/work?id=" + Uri.EscapeDataString(id)));
    Task IWorkshop.DeleteAsync(string id) => DoneAsync(_http.DeleteAsync("brain/made?id=" + Uri.EscapeDataString(id)));
    Task<Creation> IWorkshop.KeepAsync(Blob picture, string name, int width, int height) => KeepAsync("given", picture, name);
    Task<Creation> IWorkshop.KeepVoiceAsync(Blob wave, string name) => KeepAsync("voice", wave, name);
    Task<Creation> KeepAsync(string what, Blob file, string name) => SendAsync("brain/made/" + what, file, name, BrainJson.Default.Creation);
    async Task<T> SendAsync<T>(string path, Blob file, string name, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        using var response = await _js.Fetch($"{_js.AppBaseUri}{path}?name={Uri.EscapeDataString(name)}", new FetchOptions { Method = "POST", Body = file });
        var text = await response.Text();
        return response.Ok ? JsonSerializer.Deserialize(text, type)! : throw new IOException(text is { Length: > 0 } ? text : $"The app returned an error ({response.Status}).");
    }
    async Task<Blob?> IWorkshop.OpenAsync(Creation made)
    {
        using var response = await _js.Fetch($"{_js.AppBaseUri}brain/made/file?id={Uri.EscapeDataString(made.Id)}");
        return response.Ok ? await response.Blob() : null;
    }

    async Task IWorkshop.RestoreAsync(Creation made, Blob file)
    {
        var about = JsonSerializer.SerializeToUtf8Bytes(made, BrainJson.Default.Creation);
        using var first = new Blob([[.. BitConverter.GetBytes(about.Length), .. about]]);
        using var both = new Blob([first, file]);
        using var response = await _js.Fetch(_js.AppBaseUri + "brain/made/restored", new FetchOptions { Method = "POST", Body = both });
        if (!response.Ok) throw new IOException(await response.Text() is { Length: > 0 } why ? why : $"The app returned an error ({response.Status}).");
    }

    Task<string> IWorkshop.AddressAsync(Creation made) => Task.FromResult("brain/made/file?id=" + Uri.EscapeDataString(made.Id));

    // Training works in the desktop app, from files of the user's.
    public Task<SchoolState> LessonsAsync() => ReadAsync(_http.GetAsync("brain/lessons"), BrainJson.Default.SchoolState);

    /// <summary>Reads examples, and keeps them for a lesson. The error says what is wrong with the file.</summary>
    public Task<LessonExamples> BringExamplesAsync(Blob file, string name) => SendAsync("brain/lessons/examples", file, name, BrainJson.Default.LessonExamples);

    /// <summary>Some of them as a model will see them.</summary>
    public Task<List<AiTrainingPreview>> PreviewExamplesAsync(string id, string model, int from, int count, int longest) =>
        ReadAsync(_http.GetAsync($"brain/lessons/examples?id={Uri.EscapeDataString(id)}&model={Uri.EscapeDataString(model)}&from={from}&count={count}&longest={longest}"), BrainJson.Default.ListAiTrainingPreview);
    public Task StartLessonAsync(Lesson wish) => DoneAsync(_http.PostAsJsonAsync("brain/lessons", wish, BrainJson.Default.Lesson));

    /// <param name="keep">What it has learned until now.</param>
    public Task StopLessonAsync(string id, bool keep) => DoneAsync(_http.DeleteAsync($"brain/lessons/work?id={Uri.EscapeDataString(id)}&keep={(keep ? "true" : "false")}"));
    public Task DeleteLessonAsync(string id) => DoneAsync(_http.DeleteAsync("brain/lessons?id=" + Uri.EscapeDataString(id)));

    // What assistants learn from: marked answers, kept by the app beside the assistants.
    public Task<List<Mark>> MarksAsync(string assistant) => ReadAsync(_http.GetAsync("brain/marks?assistant=" + assistant), BrainJson.Default.ListMark);
    public Task MarkAsync(Mark mark) => DoneAsync(_http.PostAsJsonAsync("brain/marks", mark, BrainJson.Default.Mark));
    public Task UnmarkAsync(string assistant, string id) => DoneAsync(_http.DeleteAsync($"brain/marks?assistant={assistant}&id={id}"));
    public Task ForgetMarksAsync(string chat) => DoneAsync(_http.DeleteAsync("brain/marks/chat?chat=" + chat));

    /// <param name="chosen">The model that answers for an assistant without one of its own.</param>
    public Task LearnMarksAsync(string assistant, string chosen) => DoneAsync(_http.PostAsync($"brain/marks/learn?assistant={assistant}&model={Uri.EscapeDataString(chosen)}", null));
    public Task ForgetDeletedMarksAsync(string assistant) => DoneAsync(_http.PostAsync("brain/marks/forget?assistant=" + assistant, null));

    // The desktop app asks the providers of models: it keeps their keys, and no website's rules are in its way.
    async Task<List<Provider>> IProviders.ProvidersAsync() => await _http.GetFromJsonAsync("brain/providers", BrainJson.Default.ListProvider) ?? [];
    async Task<List<ProviderModel>> IProviders.ModelsAsync(Provider provider, CancellationToken stop)
    {
        using var response = await _http.PostAsJsonAsync("brain/providers/models", provider, BrainJson.Default.Provider, stop);
        if (!response.IsSuccessStatusCode) throw new IOException(await response.Content.ReadAsStringAsync(stop));
        return await response.Content.ReadFromJsonAsync(BrainJson.Default.ListProviderModel, stop) ?? [];
    }
    async Task IProviders.SaveAsync(Provider provider) => await DoneAsync(_http.PutAsJsonAsync("brain/providers", provider, BrainJson.Default.Provider));
    async Task IProviders.RemoveAsync(string id) => await DoneAsync(_http.DeleteAsync("brain/providers?id=" + Uri.EscapeDataString(id)));
    async Task<HttpResponseMessage> IProviders.SendAsync(string id, string question, CancellationToken stop)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "brain/providers/ask?id=" + Uri.EscapeDataString(id)) { Content = new StringContent(question, System.Text.Encoding.UTF8, "application/json") };
        return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
    }

    // The desktop app connects to servers with tools: it can start programs, and no website's rules are in its way.
    bool IToolServers.CanStartPrograms => true;
    async Task<List<ToolServer>> IToolServers.ServersAsync() => await _http.GetFromJsonAsync("brain/tools/servers", BrainJson.Default.ListToolServer) ?? [];
    async Task<ToolServerState> IToolServers.LookAsync(string id, bool again) =>
        await ReadAsync(_http.PostAsync($"brain/tools/servers/look?id={Uri.EscapeDataString(id)}&again={(again ? "true" : "false")}", null), BrainJson.Default.ToolServerState);
    async Task IToolServers.SaveAsync(ToolServer server) => await DoneAsync(_http.PutAsJsonAsync("brain/tools/servers", server, BrainJson.Default.ToolServer));
    async Task IToolServers.RemoveAsync(string id) => await DoneAsync(_http.DeleteAsync("brain/tools/servers?id=" + Uri.EscapeDataString(id)));
    async Task<SignInPage> IToolServers.SignInAsync(string id) => await ReadAsync(_http.PostAsync("brain/tools/servers/signin?id=" + Uri.EscapeDataString(id), null), BrainJson.Default.SignInPage);
    async Task<ToolServerState> IToolServers.SignedInAsync(string id, CancellationToken stop) =>
        await ReadAsync(_http.PostAsync("brain/tools/servers/signedin?id=" + Uri.EscapeDataString(id), null, stop), BrainJson.Default.ToolServerState);
    async Task IToolServers.SignOutAsync(string id) => await DoneAsync(_http.PostAsync("brain/tools/servers/signout?id=" + Uri.EscapeDataString(id), null));
    async Task<IReadOnlyList<ToolInfo>> IToolBox.ListAsync(IReadOnlyCollection<string>? only) => await ReadAsync(_http.PostAsJsonAsync("brain/tools", only?.ToList()!, BrainJson.Default.ListString), BrainJson.Default.ListToolInfo);
    async Task<ToolResult> IToolBox.UseAsync(string name, string arguments, CancellationToken stop) =>
        await ReadAsync(_http.PostAsJsonAsync("brain/tools/use", new ToolCall(name, arguments), BrainJson.Default.ToolCall, stop), BrainJson.Default.ToolResult);

    // It reads pages of the web, too: a page in a browser may only read those that allow it.
    async Task<ToolResult> IWebPages.ReadAsync(string address, string lookingFor, CancellationToken stop) =>
        await ReadAsync(_http.PostAsJsonAsync("brain/pages/read", new PageWish(address, lookingFor), BrainJson.Default.PageWish, stop), BrainJson.Default.ToolResult);

    async Task<WebRules> IWebRules.RulesAsync()
    {
        using var response = await _http.GetAsync("brain/pages/rules");
        if (!response.IsSuccessStatusCode) throw new HttpRequestException(await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync(BrainJson.Default.WebRules) ?? new();
    }
    async Task IWebRules.SaveAsync(WebRules rules) => await DoneAsync(_http.PutAsJsonAsync("brain/pages/rules", rules, BrainJson.Default.WebRules));

    async Task<SearchSettings> IWebSearch.SettingsAsync() => await ReadAsync(_http.GetAsync("brain/search/settings"), BrainJson.Default.SearchSettings);
    async Task IWebSearch.SaveAsync(SearchSettings settings) => await DoneAsync(_http.PutAsJsonAsync("brain/search/settings", settings, BrainJson.Default.SearchSettings));
    async Task<ToolResult> IWebSearch.SearchAsync(string query, CancellationToken stop) =>
        await ReadAsync(_http.PostAsJsonAsync("brain/search", new ToolCall(WebSearch.Name, query), BrainJson.Default.ToolCall, stop), BrainJson.Default.ToolResult);

    static async Task<T> ReadAsync<T>(Task<HttpResponseMessage> asked, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        using var response = await asked;
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"The desktop app returned an error ({(int)response.StatusCode}).");
        return await response.Content.ReadFromJsonAsync(type) ?? throw new HttpRequestException("The desktop app didn't respond.");
    }

    static async Task DoneAsync(Task<HttpResponseMessage> asked)
    {
        using var response = await asked;
        if (!response.IsSuccessStatusCode) throw new HttpRequestException(await response.Content.ReadAsStringAsync());
    }

    public Task<DesktopState?> GetAsync() => _http.GetFromJsonAsync("brain/desktop", DesktopJson.Default.DesktopState);

    public async Task<DesktopState?> ChangeAsync(DesktopChange change)
    {
        using var response = await _http.PostAsJsonAsync("brain/desktop", change, DesktopJson.Default.DesktopChange);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(DesktopJson.Default.DesktopState);
    }

    /// <summary>Makes a key for another device. It is not told again.</summary>
    public async Task<string?> AddKeyAsync(string name)
    {
        using var response = await _http.PostAsJsonAsync("brain/desktop/keys", new NewKey(name), DesktopJson.Default.NewKey);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync(DesktopJson.Default.NewKey))?.Key;
    }

    public async Task LimitKeyAsync(KeyLimit limit)
    {
        using var response = await _http.PutAsJsonAsync("brain/desktop/keys", limit, DesktopJson.Default.KeyLimit);
        response.EnsureSuccessStatusCode();
    }

    public async Task RemoveKeyAsync(string start)
    {
        using var response = await _http.DeleteAsync("brain/desktop/keys?start=" + Uri.EscapeDataString(start));
        response.EnsureSuccessStatusCode();
    }

    public async Task<DesktopState?> CheckForUpdatesAsync()
    {
        using var response = await _http.PostAsync("brain/desktop/check", null);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync(DesktopJson.Default.DesktopState);
    }

    /// <summary>A model by its name in Ollama's registry, "llama3.2:1b". An <see cref="IOException"/> says why there is none.</summary>
    public async Task<OllamaFind> AtOllamaAsync(string name)
    {
        using var response = await _http.GetAsync("brain/models/ollama?name=" + Uri.EscapeDataString(name));
        return response.IsSuccessStatusCode ? (await response.Content.ReadFromJsonAsync(BrainJson.Default.OllamaFind))! : throw new IOException(await response.Content.ReadAsStringAsync());
    }

    public Task BrowseForModelsAsync() => BrowseAsync("brain/desktop/models/browse");
    public Task BrowseForOwnAsync() => BrowseAsync("brain/desktop/models/browse-own");

    /// <summary>The system's window asks for the folder first.</summary>
    public Task StartClaudeCodeAsync(string model, int chat) => BrowseAsync($"brain/desktop/claude-code?model={Uri.EscapeDataString(model)}&chat={chat}");

    async Task BrowseAsync(string what)
    {
        using var response = await _http.PostAsync(what, null);
        response.EnsureSuccessStatusCode();
    }

    public async Task ShowLibraryAsync()
    {
        using var response = await _http.PostAsync("brain/desktop/library", null);
        response.EnsureSuccessStatusCode();
    }

    public async Task RestartAsync()
    {
        using var response = await _http.PostAsync("brain/desktop/restart", null);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// The window has no address bar and no tabs, so a link to a website, wherever it stands, opens in the user's own browser. Otherwise WebView2 would
    /// open a bare window that even outlives BrainSpawn.
    /// </summary>
    void OpenOutside(PointerEvent e)
    {
        if ((int)e.Button == 2) return; // the menu button
        using var target = e.TargetAs<Element>();
        using var link = target.Closest<Element>("a[href^='http']");
        if (link?.GetAttribute("href") is not { } url) return;
        e.PreventDefault();
        _ = OpenLinkAsync(url);
    }

    async Task OpenLinkAsync(string url)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync("brain/desktop/link", new DesktopLink(url), DesktopJson.Default.DesktopLink);
            response.EnsureSuccessStatusCode();
        }
        catch (HttpRequestException ex) { Console.WriteLine($"[desktop] {url} was not opened: {ex.Message}"); }
    }

    public void Dispose()
    {
        _http.Dispose();
        if (_document is null) return;
        _document.OnClick -= OpenOutside;
        _document.OnAuxClick -= OpenOutside;
        _document.Dispose();
    }
}
