using System.Text.Json;
using BrainSpawn.Brain;
using Microsoft.AspNetCore.Http;
using SpawnDev.AI.Server;

namespace BrainSpawn.Server;

/// <summary>OpenAI's /v1/images/generations for other programs: words come in, PNG pictures go out.</summary>
static class PictureRoute
{
    public const string Path = "/v1/images/generations";
    const int Most = 4;

    /// <summary>OpenAI's names for theirs stand for the best one here: many programs know no other.</summary>
    static readonly string[] Theirs = ["dall-e-2", "dall-e-3", "gpt-image-1", "gpt-image-1-mini", "gpt-image-1.5"];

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
        int? Number(string name) => body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? (int)Math.Clamp(number, int.MinValue, int.MaxValue) : null;
        var (model, words, size, count, seed) = (Text("model"), Text("prompt"), Text("size"), Number("n") ?? 1, Number("seed"));
        if (string.IsNullOrWhiteSpace(words)) { await RefuseAsync("'prompt' is missing: what the picture should show."); return; }
        if (words.Length > Creation.LongestDescription) { await RefuseAsync($"'prompt' is longer than {Creation.LongestDescription} letters."); return; }
        if (count is < 1 or > Most) { await RefuseAsync($"'n' has to be from 1 to {Most}."); return; }
        if (Text("response_format") is not (null or "b64_json")) { await RefuseAsync("Pictures come as \"b64_json\" only: nothing here keeps them at an address."); return; }
        if (body.TryGetProperty("stream", out var stream) && stream.ValueKind == JsonValueKind.True) { await RefuseAsync("A picture comes in one piece. Leave out 'stream'."); return; }
        int? width = null, height = null;
        if (size is not (null or "auto"))
        {
            if (size.Split('x') is not [var w, var h] || !int.TryParse(w, out var wide) || !int.TryParse(h, out var high)) { await RefuseAsync($"'size' has to look like 512x512, and is '{size}'."); return; }
            (width, height) = (wide, high);
        }

        try
        {
            var data = new List<object>();
            for (var i = 0; i < count; i++)
            {
                var made = await brain.DrawAsync(new(words) { Model = Theirs.Contains(model, StringComparer.OrdinalIgnoreCase) ? null : model, Width = width, Height = height, Seed = (seed + i) & int.MaxValue }, context.RequestAborted);
                data.Add(new { b64_json = Convert.ToBase64String(PngEncoder.EncodeRgba(made.Rgba, made.Width, made.Height)), seed = made.Seed });
            }
            await context.Response.WriteAsJsonAsync(new { created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), data }, context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
        catch (FileNotFoundException ex) { await RefuseAsync(ex.Message, StatusCodes.Status404NotFound); }
        catch (IOException ex) { await RefuseAsync(ex.Message + " Download it in BrainSpawn: Create.", StatusCodes.Status404NotFound); }
        catch (ArgumentException ex) { await RefuseAsync(ex.Message); }
        catch (Exception ex) { await RefuseAsync(ex.Message, StatusCodes.Status500InternalServerError); }

        Task RefuseAsync(string why, int status = StatusCodes.Status400BadRequest)
        {
            context.Response.StatusCode = status;
            return context.Response.WriteAsJsonAsync(new { error = new { message = why, type = status < 500 ? "invalid_request_error" : "server_error" } }, context.RequestAborted);
        }
    }
}
