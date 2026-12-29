using System.Diagnostics;
using System.Text;
using BrainSpawn.Brain;
using BrainSpawn.Web.Brain;
using BrainSpawn.Web.Services;
using SpawnDev.AI;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <summary>What is on the Translate page. It is no part of that page, because a long text takes a while, and the user may look at something else meanwhile.</summary>
public sealed class Translator(BrainClient brain, LocalStore store, SpawnJSRuntime js)
{
    const string FromKey = "brainspawn.translate.from", ToKey = "brainspawn.translate.to", ModelKey = "brainspawn.translate.model";
    const int Pause = 100; // between two draws, in milliseconds

    CancellationTokenSource? _stop;
    readonly StringBuilder _done = new(), _now = new();

    public event Action? Changed;

    public string Text { get; private set; } = "";
    /// <summary>The file that the text is from.</summary>
    public string? File { get; private set; }
    /// <summary>Only its beginning was read, because it is so long.</summary>
    public bool Cut { get; private set; }

    /// <summary>Null: the model finds out.</summary>
    public Language? From
    {
        get => Translation.Find(store.Get(FromKey));
        set { store.Set(FromKey, value?.Code); Changed?.Invoke(); }
    }

    /// <summary>Until the user chooses, the language of the browser. Who reads English in it has most likely something for others.</summary>
    public Language To
    {
        get => Translation.Find(store.Get(ToKey)) ?? (Usual() is { Code: not "en" } own ? own : Translation.Find("es")!);
        set { store.Set(ToKey, value.Code); Changed?.Invoke(); }
    }

    Language? Usual()
    {
        using var navigator = js.Get<Navigator>("navigator");
        return Translation.Find(navigator.Language);
    }

    /// <summary>Its own choice: who translates often may want another model for that than for chats. Until then it is the one of the chats.</summary>
    public ModelInfo Model
    {
        get => (store.Get(ModelKey) is { } name ? brain.Find(name) : null) ?? brain.Model;
        set { store.Set(ModelKey, value.Name); Changed?.Invoke(); }
    }

    public string Result => _done.ToString() + _now;
    public bool Busy => _stop is not null;
    /// <summary>Which part of the text is being translated, and of how many.</summary>
    public (int Now, int All) Part { get; private set; }
    /// <summary>What happens before the first word.</summary>
    public (string Text, int Percent)? Activity { get; private set; }
    public string? Error { get; private set; }
    /// <summary>What the user should know about the translation that is shown.</summary>
    public string? Note { get; private set; }

    public void Write(string text)
    {
        Text = text;
        if (text.Length == 0) (File, Cut) = (null, false);
        Changed?.Invoke();
    }

    public void Take(TextFile file)
    {
        (Text, File, Cut) = (string.Join("\n\n", file.Pages.Select(p => p.Trim()).Where(p => p.Length > 0)), file.Name, file.Cut);
        Clear();
        Changed?.Invoke();
    }

    /// <summary>The translation becomes the text, to be translated back.</summary>
    public void Swap()
    {
        if (Busy || From is not { } from) return;
        var result = Result;
        store.Set(FromKey, To.Code);
        store.Set(ToKey, from.Code);
        if (result.Length > 0) (Text, File, Cut) = (result, null, false);
        Clear();
        Changed?.Invoke();
    }

    void Clear()
    {
        _done.Clear();
        _now.Clear();
        (Error, Note, Part) = (null, null, default);
    }

    public void Stop() => _stop?.Cancel();

    public async Task TranslateAsync()
    {
        if (Busy || string.IsNullOrWhiteSpace(Text)) return;
        using var stop = _stop = new CancellationTokenSource();
        var (model, from, to, parts) = (Model, From, To, Translation.Parts(Text));
        var (all, at, unfinished) = (parts.Count(p => p.HasWords), 0, 0);
        (string Text, string Translated)? before = null;
        Clear();
        Activity = ("Starting", -1);
        Changed?.Invoke();
        var watching = WatchAsync(model, stop.Token);
        try
        {
            foreach (var part in parts)
            {
                if (part.HasWords)
                {
                    Part = (++at, all);
                    var drawn = Stopwatch.StartNew();
                    var end = await brain.AskAsync(model, Translation.Ask(part.Text, from, to, before), new() { MaxOutputTokens = Translation.LongestAnswer(part.Text), Strategy = "greedy", Temperature = 0 }, null, piece =>
                    {
                        _now.Append(piece);
                        if (Activity is null && drawn.ElapsedMilliseconds < Pause) return;
                        Activity = null;
                        drawn.Restart();
                        Changed?.Invoke();
                    }, _ => { }, stop.Token);
                    var said = Translation.Clean(_now.ToString(), part.Text);
                    _now.Clear();
                    _done.Append(said);
                    if (stop.IsCancellationRequested) break;
                    if (end == "length" || said.Length == 0) unfinished++;
                    before = said.Length > 0 && end != "length" ? (part.Text, said) : null;
                }
                else _done.Append(part.Text);
                _done.Append(part.After);
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[translate] {ex}");
            Error = await brain.ShortOfRoomAsync(model) ?? ex.Message;
        }
        _done.Append(_now);
        _now.Clear();
        if (stop.IsCancellationRequested) Note = "You stopped it here.";
        else if (unfinished > 0) Note = $"{model.Title} didn't finish {(all == 1 ? "this translation" : unfinished == 1 ? "one part of this" : $"{unfinished} parts of this")}. A larger model may do better.";
        stop.Cancel(); // ends the watching too
        await watching;
        (_stop, Activity, Part) = (null, null, default);
        Changed?.Invoke();
    }

    async Task WatchAsync(ModelInfo model, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(500, stop);
                if (Activity is null) return;
                var now = await brain.ProgressAsync(model);
                if (Activity is null || stop.IsCancellationRequested) return;
                Activity = now ?? ("Reading", -1);
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Console.WriteLine($"[translate] what the engine does is unknown: {ex.Message}"); }
    }

    /// <summary>What was translated becomes a text file. Subtitles stay subtitles, and Markdown stays Markdown.</summary>
    public void Save()
    {
        var kind = Path.GetExtension(File)?.ToLowerInvariant() is ".srt" or ".vtt" or ".md" ? Path.GetExtension(File)!.ToLowerInvariant() : ".txt";
        ChatFile.Save(js, $"{(File is null ? "Translation" : Path.GetFileNameWithoutExtension(File))}.{To.Code}{kind}", Result, "text/plain");
    }
}
