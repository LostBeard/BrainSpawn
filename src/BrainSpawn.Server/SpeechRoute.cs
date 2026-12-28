using System.Text.Json;
using BrainSpawn.Brain;
using Microsoft.AspNetCore.Http;

namespace BrainSpawn.Server;

/// <summary>OpenAI's /v1/audio/speech for other programs: a text comes in, sound goes out. As a file, or as "pcm", which begins to arrive while the rest is still being made.</summary>
static class SpeechRoute
{
    public const string Path = "/v1/audio/speech";

    /// <summary>OpenAI's names for theirs stand for ours: many programs know no other.</summary>
    static readonly string[] Models = [ModelCatalogue.ForSpeaking.Name, "kokoro", "tts-1", "tts-1-hd", "gpt-4o-mini-tts"];

    public static async Task AnswerAsync(HttpContext context, NativeBrain brain)
    {
        if (!HttpMethods.IsPost(context.Request.Method)) { context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed; return; }
        JsonElement body;
        try
        {
            using var json = await JsonDocument.ParseAsync(context.Request.Body, default, context.RequestAborted);
            body = json.RootElement.Clone();
        }
        catch (JsonException) { await RefuseAsync("The request isn't valid JSON."); return; }
        if (body.ValueKind != JsonValueKind.Object) { await RefuseAsync("The request isn't a JSON object."); return; }

        string? Text(string name) => body.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.ValueKind == JsonValueKind.Null ? null : "" : null;
        var (model, text, wanted, format) = (Text("model"), Text("input"), Text("voice"), Text("response_format") ?? "mp3");
        if (model is not null && !Models.Contains(model, StringComparer.OrdinalIgnoreCase)) { await RefuseAsync($"The model '{model}' can't create speech. Use {ModelCatalogue.ForSpeaking.Name}.", StatusCodes.Status404NotFound); return; }
        if (string.IsNullOrWhiteSpace(text)) { await RefuseAsync("'input' is missing: the text to say."); return; }
        if ((wanted is null ? NaturalVoice.Default : NaturalVoice.Find(wanted)) is not { } voice) { await RefuseAsync($"There is no voice '{wanted}'. There are {string.Join(", ", NaturalVoice.All.Select(v => v.Id.Split(':')[1]))}."); return; }
        if (format is not ("wav" or "pcm") && !AnySound.Kinds.ContainsKey(format)) { await RefuseAsync($"The sound cannot be made as '{format}'. Ask for \"response_format\": \"mp3\", \"opus\", \"flac\", \"wav\" or \"pcm\"."); return; }
        if (body.TryGetProperty("speed", out var speed) && !(speed.ValueKind == JsonValueKind.Number && speed.GetDouble() == 1)) { await RefuseAsync("Speeds other than 1 aren't supported yet."); return; }

        try
        {
            if (format == "pcm")
            {
                context.Response.ContentType = "audio/pcm";
                await brain.SpeakAsync(text, voice, async sound =>
                {
                    await context.Response.Body.WriteAsync(Wave.Short(sound), context.RequestAborted);
                    await context.Response.Body.FlushAsync(context.RequestAborted);
                }, context.RequestAborted);
                return;
            }
            var parts = new List<float[]>();
            await brain.SpeakAsync(text, voice, sound => { parts.Add(sound); return Task.CompletedTask; }, context.RequestAborted);
            float[] all = [.. parts.SelectMany(p => p)];
            byte[] file = format == "wav" ? [.. Wave.Header(all.Length * 2L), .. Wave.Short(all)] : await brain.PackAsync(format, all, NaturalVoice.Rate);
            (context.Response.ContentType, context.Response.ContentLength) = (AnySound.Kinds.GetValueOrDefault(format, "audio/wav"), file.Length);
            await context.Response.Body.WriteAsync(file, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        catch (Exception ex) when (!context.Response.HasStarted)
        {
            await RefuseAsync(ex is IOException ? ex.Message + " Download it in BrainSpawn: Settings, Voice." : ex.Message, ex is IOException ? StatusCodes.Status404NotFound : StatusCodes.Status500InternalServerError);
        }

        Task RefuseAsync(string why, int status = StatusCodes.Status400BadRequest)
        {
            context.Response.StatusCode = status;
            context.Response.ContentType = null;
            return context.Response.WriteAsJsonAsync(new { error = new { message = why, type = status < 500 ? "invalid_request_error" : "server_error" } }, context.RequestAborted);
        }
    }
}
