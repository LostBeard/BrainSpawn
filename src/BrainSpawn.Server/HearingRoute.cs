using BrainSpawn.Brain;
using Microsoft.AspNetCore.Http;

namespace BrainSpawn.Server;

/// <summary>OpenAI's /v1/audio/transcriptions for other programs: a sound file comes in, what is said in it goes out.</summary>
static class HearingRoute
{
    public const string Path = "/v1/audio/transcriptions";

    /// <summary>OpenAI's names for theirs stand for ours: many programs know no other.</summary>
    static readonly string[] Models = [ModelCatalogue.ForListening.Name, "whisper-1", "gpt-4o-transcribe", "gpt-4o-mini-transcribe"];

    public static async Task AnswerAsync(HttpContext context, NativeBrain brain)
    {
        if (!HttpMethods.IsPost(context.Request.Method)) { context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed; return; }
        try
        {
            if (!context.Request.HasFormContentType) throw new ArgumentException("The request is no form: 'file' and 'model' are sent as multipart/form-data.");
            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            string? Text(string name) => form.TryGetValue(name, out var value) && value.ToString().Trim() is { Length: > 0 } text ? text : null;
            if (Text("model") is { } model && !Models.Contains(model, StringComparer.OrdinalIgnoreCase)) { await RefuseAsync($"The model '{model}' can't transcribe speech. Use {ModelCatalogue.ForListening.Name}.", StatusCodes.Status404NotFound); return; }
            if (form.Files.GetFile("file") is not { Length: > 0 } file) throw new ArgumentException("'file' is missing: the sound.");
            var format = Text("response_format") ?? "json";
            if (format is not ("json" or "text" or "srt" or "vtt" or "verbose_json")) throw new ArgumentException($"There is no answer as '{format}'. Ask for \"response_format\": \"json\", \"text\", \"srt\", \"vtt\" or \"verbose_json\".");
            if (form["timestamp_granularities[]"].Contains("word")) throw new ArgumentException("There are times for sentences (\"segment\"), but not for single words.");
            var language = (Text("language") ?? "en").ToLowerInvariant();
            if (language.Length is < 2 or > 3 || !language.All(char.IsAsciiLetterLower)) throw new ArgumentException("'language' is a short code, \"en\" or \"de\" for example.");

            var sound = new byte[file.Length];
            await using (var stream = file.OpenReadStream()) await stream.ReadExactlyAsync(sound, context.RequestAborted);
            if (format is "srt" or "vtt" or "verbose_json")
            {
                var (parts, seconds) = await brain.HearSentencesAsync(sound, language, context.RequestAborted);
                if (format == "verbose_json")
                    await context.Response.WriteAsJsonAsync(new { task = "transcribe", language, duration = seconds, text = string.Join(" ", parts.Select(p => p.Text)), segments = parts.Select((p, i) => new { id = i, start = p.From, end = p.To, text = p.Text }) }, context.RequestAborted);
                else
                {
                    context.Response.ContentType = (format == "vtt" ? "text/vtt" : "text/plain") + "; charset=utf-8";
                    await context.Response.WriteAsync(SoundPieces.Subtitles(parts, web: format == "vtt"), context.RequestAborted);
                }
                return;
            }
            var words = await brain.HearAsync(sound, language, context.RequestAborted);
            if (format == "text")
            {
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync(words + "\n", context.RequestAborted);
            }
            else await context.Response.WriteAsJsonAsync(new { text = words }, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        catch (Exception ex) when (!context.Response.HasStarted)
        {
            await (ex switch
            {
                ArgumentException or InvalidDataException or BadHttpRequestException => RefuseAsync(ex.Message),
                IOException => RefuseAsync(ex.Message + " Download it in BrainSpawn: the microphone in a chat asks for it.", StatusCodes.Status404NotFound),
                _ => RefuseAsync(ex.Message, StatusCodes.Status500InternalServerError),
            });
        }

        Task RefuseAsync(string why, int status = StatusCodes.Status400BadRequest)
        {
            context.Response.StatusCode = status;
            context.Response.ContentType = null;
            return context.Response.WriteAsJsonAsync(new { error = new { message = why, type = status < 500 ? "invalid_request_error" : "server_error" } }, context.RequestAborted);
        }
    }
}
