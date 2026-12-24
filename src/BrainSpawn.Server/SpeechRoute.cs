using System.Buffers.Binary;
using System.Text.Json;
using BrainSpawn.Brain;
using Microsoft.AspNetCore.Http;

namespace BrainSpawn.Server;

/// <summary>OpenAI's /v1/audio/speech for other programs: a text comes in, sound goes out. As WAV, or as "pcm", which begins to arrive while the rest is still being made.</summary>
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
        catch (JsonException) { await RefuseAsync("The request is no JSON."); return; }
        if (body.ValueKind != JsonValueKind.Object) { await RefuseAsync("The request is no JSON object."); return; }

        string? Text(string name) => body.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.ValueKind == JsonValueKind.Null ? null : "" : null;
        var (model, text, wanted, format) = (Text("model"), Text("input"), Text("voice"), Text("response_format") ?? "wav");
        if (model is not null && !Models.Contains(model, StringComparer.OrdinalIgnoreCase)) { await RefuseAsync($"The model '{model}' does not speak. Use {ModelCatalogue.ForSpeaking.Name}.", StatusCodes.Status404NotFound); return; }
        if (string.IsNullOrWhiteSpace(text)) { await RefuseAsync("'input' is missing: the text to say."); return; }
        if ((wanted is null ? NaturalVoice.Default : NaturalVoice.Find(wanted)) is not { } voice) { await RefuseAsync($"There is no voice '{wanted}'. There are {string.Join(", ", NaturalVoice.All.Select(v => v.Id.Split(':')[1]))}."); return; }
        if (format is not ("wav" or "pcm")) { await RefuseAsync($"The sound cannot be made as '{format}'. Ask for \"response_format\": \"wav\" or \"pcm\"."); return; }
        if (body.TryGetProperty("speed", out var speed) && !(speed.ValueKind == JsonValueKind.Number && speed.GetDouble() == 1)) { await RefuseAsync("Another speed than 1 is not possible yet."); return; }

        try
        {
            if (format == "pcm")
            {
                context.Response.ContentType = "audio/pcm";
                await brain.SpeakAsync(text, voice, async sound =>
                {
                    await context.Response.Body.WriteAsync(Pcm(sound), context.RequestAborted);
                    await context.Response.Body.FlushAsync(context.RequestAborted);
                }, context.RequestAborted);
                return;
            }
            var parts = new List<byte[]>();
            await brain.SpeakAsync(text, voice, sound => { parts.Add(Pcm(sound)); return Task.CompletedTask; }, context.RequestAborted);
            var header = Header(parts.Sum(p => p.Length));
            (context.Response.ContentType, context.Response.ContentLength) = ("audio/wav", header.Length + parts.Sum(p => (long)p.Length));
            await context.Response.Body.WriteAsync(header, context.RequestAborted);
            foreach (var part in parts) await context.Response.Body.WriteAsync(part, context.RequestAborted);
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

    /// <summary>16 bits for each sample, as OpenAI's "pcm" is.</summary>
    static byte[] Pcm(float[] sound)
    {
        var bytes = new byte[sound.Length * 2];
        for (var i = 0; i < sound.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), (short)Math.Clamp(MathF.Round(sound[i] * 32767), -32768, 32767));
        return bytes;
    }

    static byte[] Header(int length)
    {
        var header = new byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), 36 + length);
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(20), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(22), 1); // one channel
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24), NaturalVoice.Rate);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), NaturalVoice.Rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(34), 16);
        "data"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(40), length);
        return header;
    }
}
