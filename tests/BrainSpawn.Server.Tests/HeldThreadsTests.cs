using System.Diagnostics;
using BrainSpawn.Brain;
using BrainSpawn.TestTools;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>Not beside other tests: they use the same pool.</summary>
[CollectionDefinition("Alone", DisableParallelization = true)]
public sealed class Alone;

[Collection("Alone")]
public sealed class HeldThreadsTests(ITestOutputHelper output)
{
    /// <summary>Each tool program holds two threads of the pool. With a few of them everything else in the app had to wait for .NET to add more, which it does slowly.</summary>
    [Fact]
    public async Task Tool_programs_leave_the_app_its_threads()
    {
        ThreadPool.GetMinThreads(out var before, out _);
        var programs = Environment.ProcessorCount / 2 + 1;
        var folder = Directory.CreateTempSubdirectory("brainspawn-held-").FullName;
        try
        {
            await using (var host = new AssistantsHost(folder, output.WriteLine))
            {
                for (var i = 0; i < programs; i++)
                {
                    await host.Tools.SaveAsync(new($"shop{i}", $"Shop {i}", Program: ToolsRig.Program, Arguments: [], Secrets: new Dictionary<string, string> { ["NOTES"] = Path.Combine(folder, $"{i}.txt") }));
                    Assert.Single(await host.Tools.ListAsync([$"shop{i}__add_note"]));
                }
                await Task.Delay(1500); // what the start has added is idle again
                var waited = await AllAtOnceAsync(Environment.ProcessorCount);
                output.WriteLine($"{programs} programs, {ThreadPool.ThreadCount} threads: {Environment.ProcessorCount} tasks were running at once after {waited:0} ms");
                Assert.InRange(waited, 0, 400); // the pool adds the first one after 500
            }
            for (var clock = Stopwatch.StartNew(); ; await Task.Delay(50))
            {
                ThreadPool.GetMinThreads(out var after, out _);
                if (after == before) break;
                Assert.True(clock.Elapsed.TotalSeconds < 10, $"The pool still begins with {after} threads and not with {before}.");
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>The milliseconds until so many tasks run at the same time.</summary>
    static async Task<double> AllAtOnceAsync(int tasks)
    {
        using var missing = new CountdownEvent(tasks);
        var (clock, all) = (Stopwatch.StartNew(), new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously));
        var ended = Enumerable.Range(0, tasks).Select(_ => Task.Run(() => { if (missing.Signal()) all.TrySetResult(clock.Elapsed.TotalMilliseconds); missing.Wait(20_000); })).ToList();
        var waited = await all.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Task.WhenAll(ended);
        return waited;
    }
}
