using System.Text.Json;
using BrainSpawn.Brain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using SpawnDev.AI;

namespace BrainSpawn.Server;

/// <summary>The way from HTTP to the engine.</summary>
static class BrainRoutes
{
    /// <summary>For BrainSpawn's own window: what the engine has, and everything it can do below /brain/ai.</summary>
    public static void MapBrain(this WebApplication app, NativeBrain brain)
    {
        app.MapGet("/brain/models", async () => Results.Json(await brain.StateAsync(), BrainJson.Default.BrainState));
        // What cannot be done just now is said in a sentence for the page.
        static async Task<IResult> TryAsync(Task<bool> work, IResult done)
        {
            try { return await work ? done : Results.NotFound(); }
            catch (IOException ex) { return Results.Text(ex.Message, statusCode: StatusCodes.Status409Conflict); }
        }
        app.MapDelete("/brain/models", (string name) => TryAsync(brain.DeleteAsync(name), Results.NoContent()));
        app.MapPost("/brain/models", (ModelInfo model) =>
        {
            try { brain.Add(model); return Results.NoContent(); }
            catch (ArgumentException ex) { return Results.Text(ex.Message, statusCode: StatusCodes.Status400BadRequest); }
        });
        // Ollama's registry does not answer web pages, so the app asks for them.
        app.MapGet("/brain/models/ollama", async (string name, CancellationToken stop) =>
        {
            try { return await brain.AtOllamaAsync(name, stop) is { } found ? Results.Json(found, BrainJson.Default.OllamaFind) : Results.Text($"Ollama has no model called \"{name}\", or the model isn't public.", statusCode: StatusCodes.Status404NotFound); }
            catch (IOException ex) { return Results.Text(ex.Message, statusCode: StatusCodes.Status409Conflict); }
        });
        app.MapPost("/brain/models/choice", (string name, ModelChoice choice) => BrainRoutes.TryAsync(() => { brain.Choose(name, choice); return Task.FromResult<IResult>(Results.NoContent()); }));
        app.MapGet("/brain/models/updates", async (CancellationToken stop) => Results.Json(await brain.UpdatesAsync(stop), BrainJson.Default.ListModelUpdate));
        app.MapPost("/brain/models/check", (string name, CancellationToken stop) => BrainRoutes.TryAsync(async () => await brain.CheckStoredAsync(name, stop) is { } told ? Results.Json(told, BrainJson.Default.ModelUpdate) : Results.NotFound()));
        app.MapPost("/brain/models/download", (string name) => TryAsync(brain.DownloadAsync(name), Results.Accepted()));
        app.MapDelete("/brain/read-chats", async (string chat, CancellationToken stop) =>
        {
            try { await brain.ForgetChatAsync(chat, stop); return Results.NoContent(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Results.Text(ex.Message, statusCode: StatusCodes.Status409Conflict); }
        });
        app.MapDelete("/brain/models/download", async (string name) => { await brain.StopDownloadAsync(name); return Results.NoContent(); });
        // The sound as it is, 32-bit floats: as numbers in JSON a minute of it would be ten megabytes.
        app.MapPost("/brain/hear", async (string? language, int? rate, bool? times, HttpContext context) =>
        {
            using var sound = new MemoryStream();
            await context.Request.Body.CopyToAsync(sound, context.RequestAborted);
            var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(sound.GetBuffer().AsSpan(0, (int)sound.Length)).ToArray();
            if (samples.Length == 0 || rate is <= 0) return Results.Text("This request contains no audio.", statusCode: StatusCodes.Status400BadRequest);
            try
            {
                if (times is true) return Results.Json(await brain.HearSentencesAsync(samples, rate ?? 16_000, language ?? "en", context.RequestAborted), BrainJson.Default.ListSaidPart);
                return Results.Text(await brain.HearAsync(samples, rate ?? 16_000, language ?? "en", context.RequestAborted));
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { return Results.Empty; }
            catch (Exception ex) { return Results.Text(ex.Message, statusCode: ex is IOException ? StatusCodes.Status409Conflict : StatusCodes.Status500InternalServerError); }
        });
        app.MapPost("/brain/meanings", async (HttpContext context, CancellationToken stop) =>
        {
            try
            {
                var texts = await context.Request.ReadFromJsonAsync(BrainJson.Default.ListString, stop);
                if (texts is not { Count: > 0 and <= 1000 } || texts.Any(string.IsNullOrWhiteSpace)) return Results.Text("This request contains no texts.", statusCode: StatusCodes.Status400BadRequest);
                return Results.Json(await brain.MeaningsAsync(texts, stop), BrainJson.Default.ListSingleArray);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return Results.Empty; }
            catch (System.Text.Json.JsonException) { return Results.Text("This request contains no texts.", statusCode: StatusCodes.Status400BadRequest); }
            catch (Exception ex) { return Results.Text(ex.Message, statusCode: ex is IOException ? StatusCodes.Status409Conflict : StatusCodes.Status500InternalServerError); }
        });
        // The other way round: a text comes in, and its sound goes out while it is being made.
        app.MapPost("/brain/speak", async (string? voice, HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var text = await reader.ReadToEndAsync(context.RequestAborted);
            if (string.IsNullOrWhiteSpace(text) || NaturalVoice.Find(voice) is not { } chosen) { context.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
            context.Response.ContentType = "application/octet-stream";
            try
            {
                await brain.SpeakAsync(text, chosen, async sound =>
                {
                    await context.Response.Body.WriteAsync(System.Runtime.InteropServices.MemoryMarshal.AsBytes(sound.AsSpan()).ToArray(), context.RequestAborted);
                    await context.Response.Body.FlushAsync(context.RequestAborted);
                }, context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            catch (Exception ex) when (!context.Response.HasStarted)
            {
                (context.Response.StatusCode, context.Response.ContentType) = (ex is IOException ? StatusCodes.Status409Conflict : StatusCodes.Status500InternalServerError, "text/plain; charset=utf-8");
                await context.Response.WriteAsync(ex.Message);
            }
        });
        app.MapGet("/brain/activity", async () => Results.Json(await brain.ActivityAsync(), BrainJson.Default.ActivityState));
        app.MapDelete("/brain/activity/loaded", async () => await brain.FreeAsync() ? Results.NoContent() : Results.Text("A model is answering. Try again when it's done.", statusCode: StatusCodes.Status409Conflict));
        app.Map("/brain/ai/{**path}", (HttpContext context, string path) => AnswerAsync(context, "/" + path, brain.HandleAsync));
    }

    /// <summary>The assistants of this computer, for BrainSpawn's own window.</summary>
    public static void MapWorkshop(this WebApplication app, Workshop workshop)
    {
        app.MapGet("/brain/made", async () => Results.Json(await workshop.LookAsync(), BrainJson.Default.WorkshopState));
        app.MapPost("/brain/made", (Creation wish) => TryAsync(() => { workshop.Start(wish); return Task.FromResult(Results.Accepted()); }));
        app.MapPost("/brain/made/given", (string? name, HttpContext context) => TryAsync(async () =>
        {
            using var png = new MemoryStream();
            await context.Request.Body.CopyToAsync(png, context.RequestAborted);
            return Results.Json(await workshop.KeepAsync(png.ToArray(), name), BrainJson.Default.Creation);
        }));
        app.MapPost("/brain/made/voice", (string? name, HttpContext context) => TryAsync(async () =>
        {
            using var wave = new MemoryStream();
            await context.Request.Body.CopyToAsync(wave, context.RequestAborted);
            return Results.Json(await workshop.KeepVoiceAsync(wave.ToArray(), name, context.RequestAborted), BrainJson.Default.Creation);
        }));
        // What it is comes first, with its length before it, and then its file: the words of a speech are too long for an address.
        // (A handler that takes nothing but the context would be one whose result nobody looks at: every answer would be "OK".)
        app.MapPost("/brain/made/restored", (HttpContext context, CancellationToken stop) => TryAsync(async () =>
        {
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = BackupFiles.Largest; // it is written as it comes, and only the user's own window sends it
            var body = context.Request.Body;
            var length = new byte[4];
            await body.ReadExactlyAsync(length, stop);
            if (System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(length) is not (> 0 and <= 1 << 20) and var wrong) throw new ArgumentException($"{wrong} isn't a length.");
            var about = new byte[System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(length)];
            await body.ReadExactlyAsync(about, stop);
            await workshop.RestoreAsync(JsonSerializer.Deserialize(about, BrainJson.Default.Creation), body, stop);
            return Results.NoContent();
        }));
        app.MapDelete("/brain/made", (string id) => TryAsync(async () => { await workshop.DeleteAsync(id); return Results.NoContent(); }));
        app.MapDelete("/brain/made/work", async (string id) => { await workshop.StopAsync(id); return Results.NoContent(); });
        app.MapGet("/brain/made/file", async (string id) => await workshop.FileOfAsync(id) is { } file ? Results.File(file.Path, file.MediaType, enableRangeProcessing: true) : Results.NotFound()); // in ranges: the player jumps
    }

    /// <summary>Models that learn from the user's examples. For BrainSpawn's own window only.</summary>
    public static void MapSchool(this WebApplication app, School school)
    {
        app.MapGet("/brain/lessons", async () => Results.Json(await school.LookAsync(), BrainJson.Default.SchoolState));
        app.MapPost("/brain/lessons/examples", (string? name, HttpContext context) => TryAsync(async () =>
        {
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = 1L << 30; // it is read as it comes, and only the user's own window sends it
            return Results.Json(await school.BringAsync(context.Request.Body, name, context.RequestAborted), BrainJson.Default.LessonExamples);
        }));
        app.MapGet("/brain/lessons/examples", (string id, string model, int? from, int? count, int? longest, HttpContext context) => TryAsync(async () =>
            Results.Json(await school.PreviewAsync(id, model, from ?? 0, count ?? 3, longest ?? 1024, context.RequestAborted), BrainJson.Default.ListAiTrainingPreview)));
        app.MapPost("/brain/lessons", (Lesson wish, HttpContext context) => TryAsync(async () => { await school.StartAsync(wish, context.RequestAborted); return Results.Accepted(); }));
        app.MapDelete("/brain/lessons/work", (string id, bool? keep) => TryAsync(async () => { await school.StopAsync(id, keep == true); return Results.NoContent(); }));
        app.MapDelete("/brain/lessons", (string id) => TryAsync(async () => await school.DeleteAsync(id) ? Results.NoContent() : Results.NotFound()));
        app.MapGet("/brain/lessons/file", (string id, HttpContext context) => TryAsync(async () =>
        {
            var zip = new MemoryStream(); // a few megabytes
            return await school.PackAsync(id, zip, context.RequestAborted) is { } name ? Results.File(zip.ToArray(), "application/zip", name) : Results.NotFound();
        }));
    }

    /// <summary>What assistants learn from. For BrainSpawn's own window only, like the lessons: it is what the user has said and heard.</summary>
    public static void MapCoach(this WebApplication app, Coach coach)
    {
        app.MapGet("/brain/marks", (string assistant) => TryAsync(async () => Results.Json(await coach.MarksAsync(assistant), BrainJson.Default.ListMark)));
        app.MapPost("/brain/marks", (Mark mark) => TryAsync(async () => Results.Json(await coach.MarkAsync(mark), BrainJson.Default.Mark)));
        app.MapDelete("/brain/marks", (string assistant, string id) => TryAsync(async () => { await coach.UnmarkAsync(assistant, id); return Results.NoContent(); }));
        app.MapDelete("/brain/marks/chat", (string chat) => TryAsync(async () => { await coach.ForgetChatAsync(chat); return Results.NoContent(); }));
        app.MapPost("/brain/marks/learn", (string assistant, string? model, HttpContext context) => TryAsync(async () => { await coach.StartAsync(assistant, model, context.RequestAborted); return Results.Accepted(); }));
        app.MapPost("/brain/marks/forget", (string assistant) => TryAsync(async () => { await coach.ForgetDeletedAsync(assistant); return Results.NoContent(); }));
    }

    public static void MapAssistants(this WebApplication app, IAssistantStore assistants, Coach? coach)
    {
        app.MapGet("/brain/assistants", async () => Results.Json(await assistants.ListAsync(), BrainJson.Default.ListAssistant));
        app.MapPut("/brain/assistants", (Assistant assistant) => TryAsync(async () => { await assistants.SaveAsync(assistant); return Results.NoContent(); }));
        app.MapDelete("/brain/assistants", (string id) => TryAsync(async () =>
        {
            await assistants.DeleteAsync(id);
            if (coach is not null && Assistant.IsId(id)) await coach.ForgetAsync(id);
            return Results.NoContent();
        }));
    }

    /// <summary>What models are taught to do the user's way. For BrainSpawn's own window only.</summary>
    public static void MapSkills(this WebApplication app, ISkillStore skills)
    {
        app.MapGet("/brain/skills", async () => Results.Json(await skills.ListAsync(), BrainJson.Default.ListSavedSkill));
        app.MapGet("/brain/skills/others", () => TryAsync(async () => Results.Json(await skills.OthersAsync(), BrainJson.Default.ListSavedSkill)));
        app.MapPut("/brain/skills", (SavedSkill skill) => TryAsync(async () => { await skills.SaveAsync(skill); return Results.NoContent(); }));
        app.MapDelete("/brain/skills", (string id) => TryAsync(async () => { await skills.DeleteAsync(id); return Results.NoContent(); }));
    }

    /// <summary>What is asked by itself at certain times. For BrainSpawn's own window only: another program could have the models do things while nobody looks.</summary>
    public static void MapTasks(this WebApplication app, TaskDesk tasks)
    {
        app.MapGet("/brain/tasks", async () => Results.Json(await tasks.StateAsync(), BrainJson.Default.ListTaskState));
        app.MapPut("/brain/tasks", (ScheduledTask task) => TryAsync(async () => { await tasks.SaveAsync(task); return Results.NoContent(); }));
        app.MapPut("/brain/tasks/copy", (TaskCopy copy) => TryAsync(async () => { await tasks.Files.RestoreAsync(copy, DateTimeOffset.Now); return Results.NoContent(); }));
        app.MapDelete("/brain/tasks", (string id) => TryAsync(async () => { tasks.Stop(id); await tasks.Files.DeleteAsync(id); return Results.NoContent(); }));
        app.MapPost("/brain/tasks/run", (string id) => TryAsync(async () => { await tasks.RunNowAsync(id); return Results.Accepted(); }));
        app.MapPost("/brain/tasks/stop", (string id) => { tasks.Stop(id); return Results.NoContent(); });
        app.MapPost("/brain/tasks/read", (string id) => TryAsync(async () => { await tasks.Files.ReadAsync(id); return Results.NoContent(); }));
        app.MapGet("/brain/tasks/results", (string id) => TryAsync(async () => Results.Json(new TaskResults(id, await tasks.Files.ResultsAsync(id)), BrainJson.Default.TaskResults)));
    }

    /// <summary>What an assistant remembers. It is a page of text at most.</summary>
    public static void MapMemories(this WebApplication app, IMemoryStore memories, Coach? coach)
    {
        app.MapGet("/brain/memories", (string assistant) => TryAsync(async () => Results.Json(await memories.ReadAsync(assistant), BrainJson.Default.ListAiMemoryEntry)));
        app.MapPost("/brain/memories", (string assistant, MemoryChange change) => TryAsync(async () =>
        {
            var changed = await memories.ChangeAsync(assistant, change);
            if (coach is not null) await coach.NotesAsync(assistant, memories);
            return Results.Json(changed, BrainJson.Default.ListAiMemoryEntry);
        }));
        app.MapPut("/brain/memories", (string assistant, List<AiMemoryEntry> entries) => TryAsync(async () =>
        {
            await memories.WriteAsync(assistant, entries);
            if (coach is not null) await coach.NotesAsync(assistant, memories);
            return Results.NoContent();
        }));
    }

    /// <summary>Models that others run. For BrainSpawn's own window only: no other program and no other device may ask them with the user's key.</summary>
    public static void MapProviders(this WebApplication app, IProviders providers)
    {
        app.MapGet("/brain/providers", async () => Results.Json(await providers.ProvidersAsync(), BrainJson.Default.ListProvider));
        app.MapPut("/brain/providers", (Provider provider) => TryAsync(async () => { await providers.SaveAsync(provider); return Results.NoContent(); }));
        app.MapDelete("/brain/providers", (string id) => TryAsync(async () => { await providers.RemoveAsync(id); return Results.NoContent(); }));
        app.MapPost("/brain/providers/models", (Provider provider, HttpContext context) => TryAsync(async () => Results.Json(await providers.ModelsAsync(provider, context.RequestAborted), BrainJson.Default.ListProviderModel)));
        app.MapPost("/brain/providers/ask", async (string id, HttpContext context) =>
        {
            var stop = context.RequestAborted;
            try
            {
                using var reader = new StreamReader(context.Request.Body);
                using var answer = await providers.SendAsync(id, await reader.ReadToEndAsync(stop), stop);
                context.Response.StatusCode = (int)answer.StatusCode;
                context.Response.ContentType = answer.Content.Headers.ContentType?.ToString();
                await using var from = await answer.Content.ReadAsStreamAsync(stop);
                var some = new byte[16384];
                for (int read; (read = await from.ReadAsync(some, stop)) > 0;)
                {
                    await context.Response.Body.WriteAsync(some.AsMemory(0, read), stop);
                    await context.Response.Body.FlushAsync(stop); // each word as it comes
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { } // the user pressed stop
            catch (IOException ex) when (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
                await context.Response.WriteAsync(JsonSerializer.Serialize(new Dictionary<string, string> { ["error"] = ex.Message }, BrainJson.Default.DictionaryStringString), CancellationToken.None);
            }
        });
    }

    /// <summary>Other people's tools. For BrainSpawn's own window only: the listener for other programs has nothing of this.</summary>
    public static void MapTools(this WebApplication app, IToolServers tools, IWebPages pages, IWebRules rules, IWebSearch search)
    {
        app.MapGet("/brain/search/settings", async () => Results.Json(await search.SettingsAsync(), BrainJson.Default.SearchSettings));
        app.MapPut("/brain/search/settings", (SearchSettings settings) => TryAsync(async () => { await search.SaveAsync(settings); return Results.NoContent(); }));
        app.MapPost("/brain/search", async (ToolCall call, HttpContext context) =>
        {
            try { return Results.Json(await search.SearchAsync(call.Arguments, context.RequestAborted), BrainJson.Default.ToolResult); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { return Results.Empty; } // the user pressed stop
        });
        app.MapGet("/brain/pages/rules", () => TryAsync(async () => Results.Json(await rules.RulesAsync(), BrainJson.Default.WebRules)));
        app.MapPut("/brain/pages/rules", (WebRules wanted) => TryAsync(async () => { await rules.SaveAsync(wanted); return Results.NoContent(); }));
        app.MapPost("/brain/pages/read", async (PageWish wish, HttpContext context) =>
        {
            try { return Results.Json(await pages.ReadAsync(wish.Address, wish.LookingFor, context.RequestAborted), BrainJson.Default.ToolResult); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { return Results.Empty; } // the user pressed stop
        });
        app.MapGet("/brain/tools/servers", async () => Results.Json(await tools.ServersAsync(), BrainJson.Default.ListToolServer));
        app.MapPut("/brain/tools/servers", (ToolServer server) => TryAsync(async () => { await tools.SaveAsync(server); return Results.NoContent(); }));
        app.MapDelete("/brain/tools/servers", (string id) => TryAsync(async () => { await tools.RemoveAsync(id); return Results.NoContent(); }));
        app.MapPost("/brain/tools/servers/look", async (string id, bool? again) => Results.Json(await tools.LookAsync(id, again == true), BrainJson.Default.ToolServerState));
        app.MapPost("/brain/tools/servers/signin", (string id) => TryAsync(async () => Results.Json(await tools.SignInAsync(id), BrainJson.Default.SignInPage)));
        app.MapPost("/brain/tools/servers/signedin", async (string id, HttpContext context) =>
        {
            try { return Results.Json(await tools.SignedInAsync(id, context.RequestAborted), BrainJson.Default.ToolServerState); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { return Results.Empty; } // the user went to another page
        });
        app.MapPost("/brain/tools/servers/signout", async (string id) => { await tools.SignOutAsync(id); return Results.NoContent(); });
        app.MapPost("/brain/tools", async (List<string>? only) => Results.Json([.. await tools.ListAsync(only)], BrainJson.Default.ListToolInfo));
        app.MapPost("/brain/tools/use", async (ToolCall call, HttpContext context) =>
        {
            try { return Results.Json(await tools.UseAsync(call.Name, call.Arguments, context.RequestAborted), BrainJson.Default.ToolResult); }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { return Results.Empty; } // the user pressed stop
        });
    }

    /// <summary>
    /// The user comes back here in their own browser, which has no key of this app. What they bring says for itself whether anybody waits for it: it holds a secret that only the page
    /// they were sent to knows.
    /// </summary>
    public static void MapWayBack(this WebApplication app, WayBack back, Uri address)
    {
        back.Address = address;
        app.MapGet(address.AbsolutePath, (HttpContext context) =>
        {
            var (title, text) = back.Arrived(context.Request.QueryString.Value ?? "") ? ("You can close this page", "BrainSpawn will continue automatically.") : ("This sign-in has expired", "It may have taken too long. Sign in again in BrainSpawn, under Tools.");
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'";
            return Results.Content($"<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>BrainSpawn</title>"
                + $"<style>:root {{ color-scheme: light dark; font: 16px/1.5 system-ui, sans-serif }} body {{ display: grid; place-content: center; min-height: 90vh; margin: 0; padding: 20px; text-align: center }}</style></head><body><h1>{title}</h1><p>{text}</p></body></html>", "text/html");
        });
    }

    static async Task<IResult> TryAsync(Func<Task<IResult>> work)
    {
        try { return await work(); }
        catch (ArgumentException ex) { return Results.Text(ex.Message, statusCode: StatusCodes.Status400BadRequest); }
        catch (JsonException) { return Results.Text("The file with these notes is damaged. It wasn't changed.", statusCode: StatusCodes.Status409Conflict); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InsufficientMemoryException) { return Results.Text(ex.Message, statusCode: StatusCodes.Status409Conflict); }
    }

    public static async Task AnswerAsync(HttpContext context, string path, Func<string, string, JsonElement?, IAiServerTransport, Task<bool>> handle)
    {
        JsonElement? body = null;
        // The header says nothing: Ollama's own program announces JSON on requests without a body.
        if (context.Features.Get<IHttpRequestBodyDetectionFeature>() is { CanHaveBody: true } && context.Request.ContentLength != 0)
        {
            try
            {
                using var document = await JsonDocument.ParseAsync(context.Request.Body, default, context.RequestAborted);
                body = document.RootElement.Clone();
            }
            catch (JsonException) { context.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
        }
        var answer = new HttpAnswer(context);
        try
        {
            if (!await handle(context.Request.Method, path + context.Request.QueryString, body, answer)) context.Response.StatusCode = StatusCodes.Status404NotFound;
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { } // the user pressed stop, or left
        catch (Exception ex) { await answer.FailAsync(ex); }
    }

    /// <summary>Writes the engine's answers as HTTP. A client that reads text as it is written needs every piece at once, hence the flushing.</summary>
    sealed class HttpAnswer(HttpContext context) : IAiServerTransport
    {
        static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        AiEventStreamKind _kind;

        public CancellationToken Aborted => context.RequestAborted;

        public Task WriteJsonAsync(int statusCode, object payload) => WholeAsync(statusCode, "application/json", JsonSerializer.Serialize(payload, Json));

        public Task WriteJsonAsync(int statusCode, object payload, IReadOnlyDictionary<string, string> headers)
        {
            foreach (var (name, value) in headers) context.Response.Headers[name] = value;
            return WriteJsonAsync(statusCode, payload);
        }

        public Task WriteTextAsync(int statusCode, string text) => WholeAsync(statusCode, "text/plain", text);

        Task WholeAsync(int statusCode, string type, string text)
        {
            (context.Response.StatusCode, context.Response.ContentType) = (statusCode, type);
            return HttpMethods.IsHead(context.Request.Method) ? Task.CompletedTask : context.Response.WriteAsync(text, Aborted);
        }

        public Task StartEventStreamAsync(AiEventStreamKind kind)
        {
            _kind = kind;
            context.Response.ContentType = kind == AiEventStreamKind.Sse ? "text/event-stream" : "application/x-ndjson";
            context.Response.Headers.CacheControl = "no-cache";
            return context.Response.Body.FlushAsync(Aborted);
        }

        public Task WriteEventAsync(string? eventName, object payload)
        {
            var json = JsonSerializer.Serialize(payload, Json);
            return WriteRawAsync(_kind != AiEventStreamKind.Sse ? json + "\n" : (eventName is null ? "" : $"event: {eventName}\n") + $"data: {json}\n\n");
        }

        public async Task WriteRawAsync(string text)
        {
            await context.Response.WriteAsync(text, Aborted);
            await context.Response.Body.FlushAsync(Aborted);
        }

        /// <summary>An error before the answer is an error status. In the middle of one it is one last line, as Ollama does it.</summary>
        public Task FailAsync(Exception ex) => context.Response.HasStarted ? WriteEventAsync(null, new { error = ex.Message }) : WriteJsonAsync(ex is BusyException ? 503 : 500, new { error = ex.Message });
    }
}
