namespace BrainSpawn.Brain;

/// <summary>What the user has chosen for one model. What is 0 or null is automatic, and nothing of it is a condition: what a model or its engine does not have changes nothing.</summary>
/// <param name="Chat">The most it sees of a chat, in tokens. It counts instead of the length that was chosen for all models.</param>
/// <param name="KvBits">How exactly it remembers the chat: 16 bits a value, 32 with twice the memory, or 8 with about half of it. A model that cannot do 8 gets 16, and what it runs with says so.</param>
/// <param name="ExpertBytes">Of a mixture of experts, how much graphics memory its experts get. The others wait in ordinary memory.</param>
/// <param name="Drafts">Whether it guesses its next words ahead, if it was made for that (multi-token prediction).</param>
public sealed record ModelChoice(int Chat = 0, int KvBits = 0, long ExpertBytes = 0, bool? Drafts = null)
{
    public static readonly ModelChoice Automatic = new();

    /// <summary>In words, what is wrong with it. Null: nothing.</summary>
    public string? Problem() => Chat != 0 && Chat < 512 ? "A chat needs at least 512 tokens."
        : KvBits is not (0 or 8 or 16 or 32) ? "The memory for the chat has 8, 16 or 32 bits." : ExpertBytes < 0 ? "The memory for experts can't be negative." : null;
}

/// <summary>What a model that is in memory really runs with.</summary>
/// <param name="Chat">In tokens, its answer included.</param>
/// <param name="KvBits">0: the engine does not say.</param>
/// <param name="Drafts">Whether it guesses its next words ahead.</param>
/// <param name="ExpertBytes">Graphics memory for its experts. 0: it has none, or all of them are there.</param>
/// <param name="FromFile">Its experts are read from the disk while it answers, because there was not enough ordinary memory for them. That is slow.</param>
public sealed record ModelRun(int Chat, int KvBits, bool Drafts, long ExpertBytes, bool FromFile);
