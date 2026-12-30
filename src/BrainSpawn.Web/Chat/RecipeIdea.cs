using BrainSpawn.Brain;

namespace BrainSpawn.Web.Chat;

/// <summary>A recipe to begin with.</summary>
/// <param name="Key">In the address: "#/recipes/new/questions".</param>
/// <param name="File">What the user has to bring. Null: nothing.</param>
public sealed record RecipeIdea(string Key, string Title, string About, string? File, Recipe Recipe)
{
    static Recipe Of(string name, string question, string answer, params RecipeStep[] steps) => new("", name, steps, question, answer);

    public static readonly IReadOnlyList<RecipeIdea> All =
    [
        new("document", "Questions about a document", "A model reads your document piece by piece, writes a question for each piece and answers it. Good for teaching a model what's in it.", "a document",
            Of("Questions about a document", "{{pair.question}}", "{{pair.answer}}",
                new("pair", StepKind.Fields, "Here is a piece of a text:\n\n{{text}}\n\nWrite one question that this piece answers, and the answer. The question has to make sense to someone who doesn't have the text in front of them.",
                    Fields: [new("question", "one question"), new("answer", "a complete answer in one to three sentences, using only what the text says")], Temperature: 0.6),
                new("faithful", StepKind.Score, "Text:\n{{text}}\n\nQuestion: {{pair.question}}\nAnswer: {{pair.answer}}\n\nIs the answer right, going only by the text?"),
                new("", StepKind.Check, Of: "faithful", Test: CheckKind.AtLeast, Low: 4),
                new("", StepKind.Check, Of: "pair.question", Test: CheckKind.New)) with { File = "", Columns = [RecipeSeed.Piece] }),
        new("topic", "Questions about your topics", "You list topics, and a model makes up questions that different people would ask, with answers.", null,
            Of("Questions about your topics", "{{question}}", "{{answer}}",
                new("topic", StepKind.Pick, "growing tomatoes\nrepairing a bicycle\nbaking bread"),
                new("person", StepKind.Pick, "a beginner\nsomeone in a hurry\nan expert who wants the details\na curious child"),
                new("question", StepKind.Write, "Write one question about {{topic}}, as {{person}} would ask it. Write only the question.", Temperature: 1, Longest: 128),
                new("answer", StepKind.Write, "{{question}}", System: "You know a lot about {{topic}}. Answer clearly and correctly, in one short paragraph.", Temperature: 0.5),
                new("", StepKind.Check, Of: "question", Test: CheckKind.New))),
        new("tone", "Answers in your tone", "A model makes up messages from customers and answers them the way you describe. Good for teaching a model how to sound.", null,
            Of("Answers in your tone", "{{message}}", "{{answer}}",
                new("reason", StepKind.Pick, "2x a late delivery\na broken item\na question about the price\na compliment\ncanceling an order"),
                new("mood", StepKind.Pick, "friendly\nannoyed\nvery short\nconfused"),
                new("message", StepKind.Write, "Write a short message from a customer to a shop. It's about {{reason}}. The customer is {{mood}}. Write only the message.", Temperature: 1, Longest: 200),
                new("answer", StepKind.Write, "{{message}}", System: "You answer the messages of a small shop. You're warm and direct, you never make excuses, and you always say what happens next. Use at most four sentences.", Temperature: 0.6, Longest: 300),
                new("", StepKind.Check, "as an AI\nlanguage model", Of: "answer", Test: CheckKind.HasNot))),
        new("answers", "Answers to your questions", "You have a table with questions. A model answers them, and another step sorts out the bad answers.", "a table with a column called question",
            Of("Answers to your questions", "{{question}}", "{{answer}}",
                new("answer", StepKind.Write, "{{question}}", Temperature: 0.5),
                new("mark", StepKind.Score, "Question: {{question}}\nAnswer: {{answer}}\n\nIs the answer correct, complete and easy to understand?"),
                new("", StepKind.Check, Of: "mark", Test: CheckKind.AtLeast, Low: 4)) with { File = "", Columns = ["question"] }),
        new("data", "Pick details out of messages", "A model writes orders in everyday words, together with the same details as JSON. Good for teaching a model to turn text into data.", null,
            Of("Pick details out of messages", "{{order.message}}", "{\"item\": \"{{item}}\", \"count\": {{count}}, \"city\": \"{{city}}\"}",
                new("item", StepKind.Pick, "blue mug\ndesk lamp\nwool scarf\nnotebook"),
                new("count", StepKind.Number, Low: 1, High: 12),
                new("city", StepKind.Pick, "Lisbon\nOslo\nToronto\nNairobi"),
                new("order", StepKind.Fields, "Write a message in which someone orders {{count}} x {{item}}, to be delivered to {{city}}. Mention all three, in everyday words.", Fields: [new("message", "the message")], Temperature: 1, Longest: 200),
                new("", StepKind.Check, "{{city}}", Of: "order.message", Test: CheckKind.Has))
                with { System = "Answer with the item, the count and the city of the order as JSON." }),
        new("empty", "Start from scratch", "An empty recipe.", null, Of("My recipe", "", "")),
    ];
}
