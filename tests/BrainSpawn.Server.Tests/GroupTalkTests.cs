using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Who speaks in a group, what each is told, and what of an answer is its own.</summary>
public sealed class GroupTalkTests
{
    static Assistant One(string name) => new(Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()), name, "", new($"You are the one called {name}."));

    static readonly Assistant Ann = One("Ann"), Marie = One("Ann Marie"), Ben = One("Ben");
    static readonly Assistant[] All = [Ann, Marie, Ben];

    [Theory]
    [InlineData("What do you think?", "Ann, Ann Marie, Ben")]
    [InlineData("Ben, what do you think?", "Ben")]
    [InlineData("  ben: and you?", "Ben")]
    [InlineData("Ben?", "Ben")]
    [InlineData("What did Ben say?", "Ann, Ann Marie, Ben")] // someone is spoken about, not to
    [InlineData("Ben said so, didn't he?", "Ann, Ann Marie, Ben")]
    [InlineData("Benjamin, are you there?", "Ann, Ann Marie, Ben")]
    [InlineData("Ann Marie, and you?", "Ann Marie")]
    [InlineData("What do you think, @Ben?", "Ben")]
    [InlineData("@Ben and @Ann, what do you think?", "Ben, Ann")] // in the order of the message
    [InlineData("@ann marie what now", "Ann Marie")]
    [InlineData("Write to ann@bennet.com", "Ann, Ann Marie, Ben")]
    public void A_name_asks_only_that_one(string message, string answer) => Assert.Equal(answer, string.Join(", ", GroupTalk.Asked(message, All).Select(m => m.Name)));

    [Fact]
    public void A_round_begins_after_who_spoke_last()
    {
        Assert.Equal([Ben, Ann, Marie], GroupTalk.Round(All, Marie.Id));
        Assert.Equal(All, GroupTalk.Round(All, Ben.Id));
        Assert.Equal(All, GroupTalk.Round(All, "someone who has left"));
    }

    [Theory]
    [InlineData(null, "Hello", "Ann, Ann Marie, Ben")]
    [InlineData(null, null, "Ann Marie, Ben, Ann")] // the round goes on after Ann
    [InlineData("nonsense", "Hello", "Ann, Ann Marie, Ben")]
    [InlineData("any", "Hello", "Ben, Ann Marie, Ann")] // chance takes the last of those there are, and Ann has just spoken
    [InlineData("any", null, "Ben, Ann Marie, Ann")]
    [InlineData("any", "@Ben and @Ann, what now?", "Ben, Ann")]
    [InlineData("any", "@Ann, @Ann Marie and @Ben!", "Ann, Ann Marie, Ben")] // all by name, so in that order
    [InlineData("one", "Hello", "Ben")]
    [InlineData("one", null, "Ben")]
    [InlineData("one", "Ann, and you?", "Ann")] // asked by name also twice in a row
    [InlineData("one", "What did Ann Marie say about Ben?", "Ann Marie")]
    public void The_group_decides_who_answers(string? order, string? message, string answer) =>
        Assert.Equal(answer, string.Join(", ", GroupTalk.Next(message, All, order, Ann.Id, n => n - 1).Select(m => m.Name)));

    [Fact]
    public void Everyone_gets_a_turn_in_any_order_and_the_only_one_answers_always()
    {
        for (var i = 0; i < 200; i++)
        {
            var turns = GroupTalk.Next("Hello", All, GroupTalk.AnyOrder, Ben.Id, Random.Shared.Next);
            Assert.Equal(All.OrderBy(m => m.Id), turns.OrderBy(m => m.Id));
            Assert.NotEqual(Ben, turns[0]);
        }
        Assert.Equal([Ben], GroupTalk.Next(null, [Ben], GroupTalk.OneOfThem, Ben.Id, Random.Shared.Next));
    }

    [Fact]
    public void Each_one_is_told_the_talk_first_then_who_it_is_and_last_the_question()
    {
        List<GroupLine> lines = [new(null, null, "Hello"), new(Ann.Id, "Ann", "Hi! "), new(Ben.Id, "Ben", "Good day."), new(null, null, "@Ben, how are you?"), new(Ann.Id, "Ann", "He is well.")];
        const string Talk = "This is a group chat of the user, Ann and Ben. It is about this: a trip This was said so far:\n\nUser: Hello\n\nAnn: Hi!\n\nBen: Good day.\n\n";
        const string End = "briefly and in your own words. Do not repeat what others said.";
        Assert.Equal([("system", Talk + "Ann: He is well.\n\n---\nYour name is Ben.\n\nYou are the one called Ben.\n\nThe user likes tea.\n\nAnswer as Ben, " + End), ("user", "how are you?")],
            GroupTalk.Told(Ben, Ben.Told() + "\n\nThe user likes tea.", [Ann, Ben], "a trip", lines).Select(m => (m.Role, m.Content)));

        // Ann has answered that already, so this is a round without the user.
        var ann = GroupTalk.Told(Ann, Ann.Told(), [Ann, Ben], "a trip", lines);
        Assert.StartsWith(Talk + "User: @Ben, how are you?\n\nAnn: He is well.\n\n---\nYour name is Ann.", ann[0].Content); // the same beginning for all, so the engine has read it
        Assert.Equal(("user", "Go on with the talk. Say something new to the others."), (ann[1].Role, ann[1].Content));

        Assert.Equal(("This is a group chat of the user, Ann and Ben.\n\n---\n\n\nAnswer as Ann, " + End, "Ben?"), GroupTalk.Told(Ann, "", [Ann, Ben], "", [new(null, null, "Ben?")]) is var first ? (first[0].Content, first[1].Content) : default);
        foreach (var (said, asked) in new[] { ("Ben?", "Ben?"), ("ben what now", "what now"), ("Benjamin, hello", "Benjamin, hello"), ("Hello @Ben", "Hello @Ben") })
            Assert.Equal(asked, GroupTalk.Told(Ben, "", [Ann, Ben], "", [new(null, null, said)])[1].Content);
    }

    /// <summary>All pictures stand with the last message, and the words say which is which. Who cannot see is told that there is one.</summary>
    [Fact]
    public void Pictures_go_to_those_who_see_and_the_others_are_told_of_them()
    {
        var A = Id('a');
        GroupLine first = new(null, null, "What is this?", [A]), said = new(Ann.Id, "Ann", "A dog."), second = new(null, null, "Ben, and these?", [Id('b'), Id('c')]), plain = new(null, null, "Ben, which was the first?");

        var asked = Told(true, first);
        Assert.Equal(("What is this?", "a"), (asked.Last, asked.Shown));
        Assert.DoesNotContain("picture", asked.Talk);
        Assert.Equal(("(The user shows a picture that you can't see.)\n\nWhat is this?", ""), Told(false, first) is var blind ? (blind.Last, blind.Shown) : default);

        var both = Told(true, first, said, second);
        Assert.Contains("User (shows picture 1): What is this?\n\nAnn: A dog.", both.Talk);
        Assert.Equal(("(Picture 1 is from the talk so far. This question is about pictures 2, 3.)\n\nand these?", "a b c"), (both.Last, both.Shown));
        var not = Told(false, first, said, second);
        Assert.Contains("User (shows a picture that you can't see): What is this?", not.Talk);
        Assert.Equal(("(The user shows 2 pictures that you can't see.)\n\nand these?", ""), (not.Last, not.Shown));

        Assert.Equal(("(Picture 1 is from the talk so far.)\n\nwhich was the first?", "a"), Told(true, first, said, plain) is var later ? (later.Last, later.Shown) : default);
        Assert.Equal(("(Picture 1 is from the talk so far. This question is about picture 1.)\n\nWhat is this?", "a"), Told(true, first, said, first) is var same ? (same.Last, same.Shown) : default); // the same one again is sent once
        Assert.Equal(("(Picture 1 is from the talk so far.)\n\nGo on with the talk. Say something new to the others.", "a"), Told(true, first, new(Ben.Id, "Ben", "A cat.")) is var on ? (on.Last, on.Shown) : default);

        static (string Talk, string Last, string Shown) Told(bool sees, params GroupLine[] lines)
        {
            var told = GroupTalk.Told(Ben, "", [Ann, Ben], "", lines, sees: sees);
            Assert.Null(told[0].Pictures);
            return (told[0].Content, told[1].Content, string.Join(" ", (told[1].Pictures ?? []).Select(p => p.Id[^1])));
        }
        static string Id(char one) => "sha256:" + new string(one, 64);
    }

    [Theory]
    [InlineData("I am well.", "I am well.")]
    [InlineData("Ben: I am well.", "I am well.")]
    [InlineData("**Ben:** I am well.", "I am well.")]
    [InlineData("**Ben**: I am well.", "I am well.")]
    [InlineData("I am well.\n\nAnn: Me too.", "I am well.")]
    [InlineData("I am well.\n**Ann Marie:** Me too.", "I am well.")]
    [InlineData("I am well.\nUser: Good.", "I am well.")]
    [InlineData("Ben: \"I am well.\"", "I am well.")]
    [InlineData("\"Yes\" and \"no\"", "\"Yes\" and \"no\"")]
    [InlineData("Three things:\nBread: 2\nMilk: 1", "Three things:\nBread: 2\nMilk: 1")]
    [InlineData("Ann: hello to you.", "Ann: hello to you.")] // it may address someone so
    public void What_a_model_writes_for_others_is_cut_off(string answer, string own)
    {
        Assert.Equal(own, GroupTalk.Own(answer, Ben, All));
        Assert.Equal(answer.Contains("Me too") || answer.Contains("User"), GroupTalk.SpeaksForOthers(answer, All));
    }

    [Theory]
    [InlineData("We need a plan.", "we need a plan", true)]
    [InlineData("I look around for any survivors.", "I looks around for any survivors.", true)]
    [InlineData("I don't know.", "I don't care.", false)]
    [InlineData("We need flour, butter and an oven.", "We need permits, a budget and an accountant.", false)]
    public void Saying_the_same_again_is_noticed(string answer, string earlier, bool repeats)
    {
        Assert.Equal(repeats, GroupTalk.Repeats(answer, earlier));
        var line = new GroupLine(Ben.Id, "Ben", earlier);
        Assert.Equal(repeats ? line : null, GroupTalk.Repeated(answer, Ann, [new(null, null, "Hello"), line]));
        Assert.Null(GroupTalk.Repeated(answer, Ben, [line])); // the same question may get the same answer
        Assert.Null(GroupTalk.Repeated(answer, Ann, [new(null, null, earlier)])); // a text of the user that needed no change
    }
}
