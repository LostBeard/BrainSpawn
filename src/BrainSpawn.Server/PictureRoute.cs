using System.Text.Json;
using BrainSpawn.Brain;
using Microsoft.AspNetCore.Http;
using SpawnDev.AI.Server;

namespace BrainSpawn.Server;

/// <summary>OpenAI's /v1/images/generations and /v1/images/edits for other programs: words come in, and for the second one pictures too. PNG pictures go out.</summary>
static class PictureRoute
{
    public const string Path = "/v1/images/generations", Edits = "/v1/images/edits";
    const int Most = 4;

    /// <summary>OpenAI's names for theirs stand for the best one here: many programs know no other.</summary>
    static readonly string[] Theirs = ["dall-e-2", "dall-e-3", "gpt-image-1", "gpt-image-1-mini", "gpt-image-1.5"];

    public static async Task AnswerAsync(HttpContext context, NativeBrain brain)
    {
        if (!HttpMethods.IsPost(context.Request.Method)) { context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed; return; }
        var changes = context.Request.Path.Value!.TrimEnd('/') == Edits;
        JsonElement body;
        List<AiImageInput> pictures = [];
        try
        {
            IReadOnlyList<Func<AiImageInput>> given = [];
            if (changes && context.Request.HasFormContentType) (body, given) = await FormAsync(context);
            else
            {
                using var json = await JsonDocument.ParseAsync(context.Request.Body, default, context.RequestAborted);
                body = json.RootElement.Clone();
                if (body.ValueKind != JsonValueKind.Object) { await RefuseAsync("The request isn't a JSON object."); return; }
                if (changes) given = PicturesIn(body);
            }
            // Counted before any is decoded: a small file can hold a very large picture.
            var asked = body.TryGetProperty("model", out var named) && named.ValueKind == JsonValueKind.String ? ModelCatalogue.Painting(named.GetString()!) : null;
            if ((asked ?? ModelCatalogue.Painters.Select(m => ModelCatalogue.Painting(m.Name)!).MaxBy(m => m.MaxReferences)!).TooMany(given.Count) is { } many) { await RefuseAsync(many); return; }
            pictures = [.. given.Select(read => read())];
        }
        catch (JsonException) { await RefuseAsync("The request isn't valid JSON."); return; }
        catch (InvalidDataException) { await RefuseAsync("The form can't be read."); return; }
        catch (ArgumentException ex) { await RefuseAsync(ex.Message); return; }
        if (changes && pictures.Count == 0) { await RefuseAsync("'images' is missing: the pictures to change."); return; }
        if (changes && body.TryGetProperty("mask", out _)) { await RefuseAsync("'mask' is not supported. Say in the prompt what should change."); return; }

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
                var made = await brain.DrawAsync(new(words) { Model = Theirs.Contains(model, StringComparer.OrdinalIgnoreCase) ? null : model, Width = width, Height = height, Seed = (seed + i) & int.MaxValue, References = pictures }, context.RequestAborted);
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

    /// <summary>The form with files that OpenAI's own clients send.</summary>
    static async Task<(JsonElement Body, List<Func<AiImageInput>> Pictures)> FormAsync(HttpContext context)
    {
        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        var body = new Dictionary<string, object?>();
        foreach (var (name, value) in form)
            body[name] = name is "n" or "seed" && int.TryParse(value, out var number) ? number : name == "stream" ? value == "true" : value.ToString();
        if (form.Files.Any(f => f.Name == "mask")) body["mask"] = true;
        return (JsonSerializer.SerializeToElement(body), [.. form.Files.Where(f => f.Name != "mask").Select(file => (Func<AiImageInput>)(() =>
        {
            using var bytes = new MemoryStream();
            using var content = file.OpenReadStream();
            content.CopyTo(bytes);
            return AiImageInput.FromPng(bytes.ToArray());
        }))]);
    }

    /// <summary>As JSON: "images": [{ "image_url": "data:image/png;base64,..." }], or "image" with one or several.</summary>
    static List<Func<AiImageInput>> PicturesIn(JsonElement body)
    {
        var given = body.TryGetProperty("images", out var many) ? many : body.TryGetProperty("image", out var one) ? one : default;
        IEnumerable<JsonElement> all = given.ValueKind switch { JsonValueKind.Array => given.EnumerateArray(), JsonValueKind.Undefined or JsonValueKind.Null => [], _ => [given] };
        return [.. all.Select(p => (Func<AiImageInput>)(() => Read(p.ValueKind == JsonValueKind.Object && p.TryGetProperty("image_url", out var url) ? url : p)))];

        static AiImageInput Read(JsonElement picture)
        {
            if (picture.ValueKind != JsonValueKind.String) throw new ArgumentException("A picture has to be a data URL.");
            var text = picture.GetString()!;
            if (text.StartsWith("http", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Pictures are not fetched from an address. Send them as data URLs.");
            try { return AiImageInput.FromPng(Convert.FromBase64String(text.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? text[(text.IndexOf(',') + 1)..] : text)); }
            catch (FormatException) { throw new ArgumentException("A picture isn't valid base64."); }
        }
    }
}
