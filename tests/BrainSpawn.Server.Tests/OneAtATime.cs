using System.Collections.Concurrent;
using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: CollectionBehavior("BrainSpawn.Server.Tests.OneAtATime", "BrainSpawn.Server.Tests")]

namespace BrainSpawn.Server.Tests;

/// <summary>
/// With real models (BRAINSPAWN_TEST_MODELS) all tests run one after another; without them the classes run beside each other, as xUnit does it. On 2026-12-28 a training, a long file and a long chat shared a
/// chip of 2 GB: each took many times as long as alone, the driver was reset, and the computer froze.
/// </summary>
public sealed class OneAtATime(ITestAssembly assembly, IMessageSink messages) : IXunitTestCollectionFactory
{
    readonly ConcurrentDictionary<string, ITestCollection> _collections = new();
    /// <summary>What "[Collection]" asks for. xUnit leaves that to the factory: without this, a class that must not run beside others did.</summary>
    readonly Dictionary<string, ITypeInfo> _defined = TestCollectionFactoryHelper.GetTestCollectionDefinitions(assembly.Assembly, messages);
    readonly bool _real = ModelsFactAttribute.Folder is { Length: > 0 };

    public string DisplayName => _real ? "one at a time, because of real models" : "classes beside each other";
    public ITestCollection Get(ITypeInfo testClass)
    {
        var asked = _real ? null : testClass.GetCustomAttributes(typeof(CollectionAttribute)).SingleOrDefault()?.GetConstructorArguments().Single() as string;
        return _collections.GetOrAdd(asked ?? Name(testClass.Name, _real), name => new TestCollection(assembly, asked is null ? null : _defined.GetValueOrDefault(asked), name));
    }
    public static string Name(string testClass, bool real) => real ? "Real models" : "Test collection for " + testClass;
}

public sealed class TestSafetyTests
{
    [Fact]
    public void With_real_models_no_test_runs_beside_another()
    {
        Assert.Equal(OneAtATime.Name("A", real: true), OneAtATime.Name("B", real: true));
        Assert.NotEqual(OneAtATime.Name("A", real: false), OneAtATime.Name("B", real: false));
        Assert.Single(typeof(OneAtATime).Assembly.GetCustomAttributes(typeof(CollectionBehaviorAttribute), false)); // or xUnit would not ask it
    }

    [Fact]
    public void A_class_that_must_be_alone_is()
    {
        var factory = new OneAtATime(new TestAssembly(Reflector.Wrap(typeof(OneAtATime).Assembly)), new NullMessageSink());
        var alone = factory.Get(Reflector.Wrap(typeof(HeldThreadsTests))).CollectionDefinition;
        if (ModelsFactAttribute.Folder is { Length: > 0 }) Assert.Null(alone); // everything is, then
        else Assert.True(alone.GetCustomAttributes(typeof(CollectionDefinitionAttribute)).Single().GetNamedArgument<bool>(nameof(CollectionDefinitionAttribute.DisableParallelization)));
    }

    /// <summary>A real event in a real log: nobody but Windows may write one of a graphics driver.</summary>
    [Fact]
    public async Task A_new_event_is_noticed_at_once()
    {
        if (!OperatingSystem.IsWindows()) return;
        var seen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        const int Id = 941; // none of .NET's own
        using var watch = BrainSpawn.TestTools.DriverWatch.Watch("Application", $"*[System[Provider[@Name='.NET Runtime'] and (EventID={Id})]]", seen.SetResult);
        System.Diagnostics.EventLog.WriteEntry(".NET Runtime", "A test of BrainSpawn wrote this to see that a new event is noticed. Nothing is wrong.", System.Diagnostics.EventLogEntryType.Information, Id);
        Assert.Contains(Id.ToString(), await seen.Task.WaitAsync(TimeSpan.FromSeconds(20)));
    }
}
