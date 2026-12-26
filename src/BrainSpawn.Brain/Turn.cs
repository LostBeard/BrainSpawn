using SpawnDev.AI;

namespace BrainSpawn.Brain;

/// <summary>One answer of a model that may use tools on the way. It is the same in this device's own chats and when another device talks with an assistant of this one.</summary>
public static class Turn
{
    /// <summary>Lets the model go on until it asks for no more tools. Returns why its last text ended: "stop", or "length" at the limit.</summary>
    /// <param name="messages">What it is told. What it does with its tools is added.</param>
    /// <param name="given">The tools it has.</param>
    /// <param name="ask">Asks it once, with the definitions of the tools it may use now, and hands over what it calls.</param>
    /// <param name="use">Does what it asks for.</param>
    public static async Task<string> RunAsync(List<AiChatMessage> messages, IReadOnlyList<ToolInfo> given, Func<IReadOnlyList<string>?, Action<AiToolCall>, Task<string>> ask, Func<AiToolCall, Task<ToolStep>> use)
    {
        for (var round = 0; ; round++)
        {
            var calls = new List<AiToolCall>();
            var offered = round < Tools.MostRounds && given.Count > 0 ? given.Select(Tools.Definition).ToList() : null; // at last it has to answer
            var end = await ask(offered, calls.Add);
            if (calls.Count == 0 || offered is null) return end;
            foreach (var call in calls) messages.AddRange(Tools.Told(await use(call)));
        }
    }

    /// <summary>Does what a model asks for, if its assistant may.</summary>
    /// <param name="who">Null: it is no assistant, and has only what came with the chat itself.</param>
    /// <param name="agreed">What the user has allowed for the rest of the chat.</param>
    /// <param name="before">What the model wrote before it asked.</param>
    /// <param name="mayIt">Asks the user.</param>
    /// <param name="begins">It may, and is being used now.</param>
    public static async Task<ToolStep> UseAsync(IToolBox box, Assistant? who, IReadOnlyList<ToolInfo> given, IReadOnlySet<string> agreed, AiToolCall call, string before, Func<ToolInfo, Task<bool>> mayIt, Action<ToolInfo> begins,
        CancellationToken stop)
    {
        var tool = given.FirstOrDefault(t => t.Name == call.Name);
        var decision = Tools.Decide(call.Name, given, who?.Permission ?? ToolPermission.AskWhenRisky, agreed);
        if (decision == ToolDecision.Ask && (who is null || !await mayIt(tool!))) return Step(new("The user did not allow this. Go on without it.", Failed: true));
        if (decision == ToolDecision.Refuse) return Step(new($"There is no tool named {call.Name}. You cannot do this. Say so.", Failed: true));
        begins(tool!);
        return Step(await box.UseAsync(call.Name, call.ArgumentsJson, stop));

        ToolStep Step(ToolResult result) => new(call.Name, tool?.FullTitle ?? call.Name, call.ArgumentsJson, Tools.Tame(result.Text), result.Failed, before.Length > 0 ? before : null, result.Made);
    }
}
