using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.AI;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>Models in the desktop app around this page, on CUDA or OpenCL. It is asked in Ollama's words, the same ones other programs use.</summary>
public sealed class DesktopEngine(SpawnJSRuntime js) : IEngine, IDisposable
{
    readonly HttpClient _http = new() { BaseAddress = new Uri(js.AppBaseUri), Timeout = Timeout.InfiniteTimeSpan }; // the first answer waits for a download

    async Task<BrainState> StateAsync() => await _http.GetFromJsonAsync("brain/models", BrainJson.Default.BrainState) ?? throw new HttpRequestException("The desktop app didn't respond.");

    public async Task<EngineState> LookAsync()
    {
        var state = await StateAsync();
        return new(null, state.Large, state.Device, state.Memory, Ram: state.Ram, Free: state.Free, Drafts: state.Drafts);
    }

    public async Task<Dictionary<string, ModelState>> OnDeviceAsync() => (await StateAsync()).Models.ToDictionary(m => m.Name);

    public async Task<Shortage?> ShortageAsync(ModelInfo model) => (await StateAsync()).Models.FirstOrDefault(m => m.Name == model.Name) switch
    {
        { Fits: false } => Shortage.Disk,
        _ => null,
    };

    public async Task<string> AskAsync(ModelInfo model, IReadOnlyList<AiChatMessage> messages, AiGenerationOptions options, Action<string>? onThought, Action<string> onText, Action<AiChatUsage> onUsage, CancellationToken stop, IReadOnlyList<string>? tools = null, Action<AiToolCall>? onCall = null, bool goOn = false, bool whole = false, string? keepAs = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "brain/ai/api/chat") { Content = new StringContent(OllamaWords.Question(model.Name, messages, options, onThought is not null, tools, goOn, whole, keepAs), Encoding.UTF8, "application/json") };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(stop));
        var answer = new OllamaWords.Answer(onThought, onText, onUsage, onCall);
        while (await reader.ReadLineAsync(stop) is { } line)
            if (answer.Read(line)) return answer.Reason!;
        throw new HttpRequestException(response.IsSuccessStatusCode ? "The answer was cut off." : $"The desktop app returned an error ({(int)response.StatusCode}).");
    }

    public Task ForgetAsync(string chat) => TellAsync(_http.DeleteAsync("brain/read-chats?chat=" + Uri.EscapeDataString(chat)));

    public async Task WarmAsync(ModelInfo model, string? system, IReadOnlyList<string>? tools, bool think)
    {
        using var question = new StringContent(OllamaWords.Warm(model.Name, system, tools, think), Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("brain/ai/api/warm", question);
        var answer = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) throw new IOException($"The desktop app returned an error ({(int)response.StatusCode}).");
        if (OllamaWords.WarmFailed(answer) is { } why) throw new IOException(why);
    }

    public async Task<List<SaidPart>> HearSentencesAsync(Float32Array sound, string language) => JsonSerializer.Deserialize(await HearAsync(sound, language, "&times=true"), BrainJson.Default.ListSaidPart) ?? [];

    public Task<string> HearAsync(Float32Array sound, string language) => HearAsync(sound, language, "");

    async Task<string> HearAsync(Float32Array sound, string language, string more)
    {
        using var response = await js.Fetch(js.AppBaseUri + $"brain/hear?rate={Chat.Dictation.Rate}&language={Uri.EscapeDataString(language)}{more}", new FetchOptions { Method = "POST", Body = sound });
        var text = await response.Text();
        return response.Ok ? text : throw new IOException(text is { Length: > 0 } ? text : $"The app returned an error ({response.Status}).");
    }

    public async Task<List<float[]>> MeaningsAsync(IReadOnlyList<string> texts, CancellationToken stop)
    {
        using var response = await _http.PostAsJsonAsync("brain/meanings", [.. texts], BrainJson.Default.ListString, stop);
        if (!response.IsSuccessStatusCode) throw new IOException(await response.Content.ReadAsStringAsync(stop) is { Length: > 0 } why ? why : $"The app returned an error ({(int)response.StatusCode}).");
        return await response.Content.ReadFromJsonAsync(BrainJson.Default.ListSingleArray, stop) is { } made && made.Count == texts.Count ? made : throw new IOException("The app returned something else.");
    }

    public int SaidAtOnce => NaturalVoice.ShortPart;

    public async Task<Float32Array> SpeakAsync(string text, NaturalVoice voice)
    {
        using var response = await js.Fetch(js.AppBaseUri + "brain/speak?voice=" + Uri.EscapeDataString(voice.Id), new FetchOptions { Method = "POST", Body = text });
        if (!response.Ok) throw new IOException(await response.Text() is { Length: > 0 } why ? why : $"The app returned an error ({response.Status}).");
        using var sound = await response.ArrayBuffer();
        return new(sound);
    }

    public async Task<AiProgress?> ProgressAsync()
    {
        try { return await _http.GetFromJsonAsync("brain/ai/ai/progress", EngineJson.Default.AiProgress); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException) { return null; } // no information is no failure
    }

    public Task AddAsync(ModelInfo model) => TellAsync(_http.PostAsJsonAsync("brain/models", model, BrainJson.Default.ModelInfo));
    public Task DownloadAsync(ModelInfo model) => TellAsync(_http.PostAsync("brain/models/download?name=" + Uri.EscapeDataString(model.Name), null));
    public Task StopDownloadAsync(ModelInfo model) => TellAsync(_http.DeleteAsync("brain/models/download?name=" + Uri.EscapeDataString(model.Name)));
    public Task DeleteAsync(ModelInfo model) => TellAsync(_http.DeleteAsync("brain/models?name=" + Uri.EscapeDataString(model.Name)));

    public async Task<IReadOnlyList<ModelUpdate>> UpdatesAsync(CancellationToken stop) => await _http.GetFromJsonAsync("brain/models/updates", BrainJson.Default.ListModelUpdate, stop) ?? [];

    public async Task<ModelUpdate?> CheckStoredAsync(ModelInfo model, CancellationToken stop)
    {
        using var response = await _http.PostAsync("brain/models/check?name=" + Uri.EscapeDataString(model.Name), null, stop);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode) throw new IOException(await response.Content.ReadAsStringAsync(stop) is { Length: > 0 } why ? why : $"The app returned an error ({(int)response.StatusCode}).");
        return await response.Content.ReadFromJsonAsync(BrainJson.Default.ModelUpdate, stop);
    }

    public bool TakesChoices => true;
    public bool HasLengthForAll => true;
    public Task ChooseAsync(ModelInfo model, ModelChoice choice) => TellAsync(_http.PostAsJsonAsync("brain/models/choice?name=" + Uri.EscapeDataString(model.Name), choice, BrainJson.Default.ModelChoice));

    static async Task TellAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        if (!response.IsSuccessStatusCode) throw new IOException(await response.Content.ReadAsStringAsync() is { Length: > 0 } sentence ? sentence : $"The app returned an error ({(int)response.StatusCode}).");
    }

    public void Dispose() => _http.Dispose();
}

[System.Text.Json.Serialization.JsonSerializable(typeof(AiProgress))]
sealed partial class EngineJson : System.Text.Json.Serialization.JsonSerializerContext;
