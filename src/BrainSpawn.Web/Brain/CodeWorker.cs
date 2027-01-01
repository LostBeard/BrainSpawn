using BrainSpawn.Brain;
using SpawnDev.SpawnJS.WebWorkers;

namespace BrainSpawn.Web.Brain;

/// <summary>A program of a model in a worker of its own. It is ended with the worker: after its time, when the user stops the answer, and when it has taken the worker down.</summary>
public sealed class CodeWorker(WebWorkerService workers) : ICodeRunner
{
    static readonly TimeSpan Start = TimeSpan.FromSeconds(60); // .NET begins once more in there, on a slow phone too

    public async Task<CodeResult> RunAsync(string code, string? tables, CancellationToken stop)
    {
        if (!workers.WebWorkerSupported) return new("This browser can't run programs apart from the page, so nothing was run.", Failed: true);
        var starting = workers.GetWebWorker();
        try { await starting.WaitAsync(Start, stop); }
        catch
        {
            _ = starting.ContinueWith(late => late.Result?.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Current); // it is not needed any more when it comes
            throw;
        }
        using var worker = await starting ?? throw new InvalidOperationException("The browser didn't start a worker.");
        try { return Read(await worker.Run(() => Work(code, tables)).WaitAsync(CodeTool.Patience(tables), stop)); }
        catch (TimeoutException) { return CodeTool.TooLong; }
    }

    static CodeResult Read(string said) => new(said[1..], said[0] == '-');

    static string Work(string code, string? tables)
    {
        var result = CodeTool.Run(code, tables);
        return (result.Failed ? "-" : "+") + result.Text;
    }
}
