namespace BrainSpawn.Brain;

/// <summary>How models should answer. The defaults suit the small models on offer.</summary>
/// <param name="Instructions">Told to the model before every chat. Empty: nothing is.</param>
/// <param name="Temperature">How freely it picks its words. At 0 it always takes the likeliest, so the same question gets the same answer.</param>
/// <param name="TopP">It picks among the likeliest words that together have this share.</param>
/// <param name="Repetition">Above 1, words it has just used become less likely.</param>
/// <param name="LongestAnswer">In tokens. 0: what suits the model.</param>
/// <param name="Think">Models that can are to reason before they answer.</param>
public sealed record ChatChoices(string Instructions = "", double Temperature = 0.7, double TopP = 0.9, double Repetition = 1.05, int LongestAnswer = 0, bool Think = false)
{
    public const int LongestInstructions = 4000;

    /// <summary>What another version or a curious user may have stored, brought back to what the engine takes.</summary>
    public ChatChoices Checked() => new(
        Instructions is { Length: > LongestInstructions } ? Instructions[..LongestInstructions] : Instructions ?? "",
        Within(Temperature, 0, 2, 0.7), Within(TopP, 0.05, 1, 0.9), Within(Repetition, 1, 2, 1.05), Math.Clamp(LongestAnswer, 0, 32768), Think);

    static double Within(double value, double least, double most, double otherwise) => double.IsFinite(value) ? Math.Clamp(value, least, most) : otherwise;
}

/// <summary>Someone to talk to: a name, what it is told about itself, and how it answers.</summary>
/// <param name="Id">32 hexadecimal digits. Also the name of its file.</param>
/// <param name="About">One line for the user. The model is not told of it.</param>
/// <param name="Model">The name of the model it answers with. Null: the one chosen for chats.</param>
/// <param name="Color">Of its picture, one of <see cref="Colors"/>.</param>
/// <param name="Tools">The names of those it has. What is not among them it cannot use, whatever it is asked.</param>
/// <param name="Permission">When the user is asked before it uses one.</param>
/// <param name="Voice">The id of the voice it speaks with, on the device where it was chosen. Null: the one chosen in the settings.</param>
/// <param name="ReadsAloud">Its answers are read aloud as soon as they are written.</param>
/// <param name="Learns">It takes notes of what the user says about themselves. What it knows already it is told either way.</param>
/// <param name="Shares">It is told what all know that share their notes, and what it notes goes there.</param>
/// <param name="Plays">It is a character, with a page of its own.</param>
/// <param name="Picture">Its picture, small, as a data address.</param>
/// <param name="Skills">The ids of those it is offered with, also of ones that are switched off for other chats. Null: all that are switched on.</param>
/// <param name="Coached">Its answers can be marked as good or written better, and its model learns from those. In the desktop app.</param>
public sealed record Assistant(string Id, string Name, string About, ChatChoices Choices, string? Model = null, int Color = 0, DateTime Updated = default, bool Learns = false, IReadOnlyList<string>? Tools = null, ToolPermission Permission = ToolPermission.AskWhenRisky,
    string? Voice = null, bool ReadsAloud = false, bool Coached = false, bool Shares = false,
    Character? Plays = null, string? Picture = null, IReadOnlyList<string>? Skills = null)
{
    public const int LongestName = 40, LongestAbout = 120, Colors = 6, LongestPicture = 1 << 20;

    /// <summary>The device of the hive where it lives, by its id. Null: this one. Of another device's only the name and the look are known here.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? On { get; init; }

    /// <summary>What that device is called.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? Place { get; init; }

    /// <summary>Whether that device takes pictures for it. See LentAssistant.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool TakesPictures { get; init; }

    /// <summary>Whether that device takes no notes from a chat that is not kept. See LentAssistant.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool Forgets { get; init; }

    /// <summary>Its id there. Here it has one of its own, because two devices may have the same assistant.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string IdThere => On is null ? Id : Id[..Id.LastIndexOf('@')];

    /// <summary>One that lives on another device.</summary>
    /// <param name="model">What its model is called there.</param>
    public static Assistant There(string device, string place, string id, string name, string about, int color, string model, bool thinks, bool takesPictures = false, bool forgets = false) =>
        new($"{id}@{device[..8]}", Short(name, LongestName), Short(about, LongestAbout), new(Think: thinks), $"{model}@{device[..8]}", Math.Clamp(color, 0, Colors - 1)) { On = device, TakesPictures = takesPictures, Forgets = forgets, Place = place };

    /// <summary>Nothing else may become the name of a file.</summary>
    public static bool IsId(string? id) => id is { Length: 32 } && id.All(char.IsAsciiHexDigitLower);

    /// <summary>What the model is told before every chat with it.</summary>
    /// <param name="me">Who the user is. Only characters are told.</param>
    public string Told(Me? me = null) => Plays is { } plays ? plays.Told(me ?? new(), Choices.Instructions) : $"Your name is {Name}." + (Choices.Instructions.Trim() is { Length: > 0 } text ? "\n\n" + text : "");

    /// <summary>What another version or a curious user may have stored, brought back to what the app takes. Null when it is no assistant.</summary>
    public static Assistant? Checked(Assistant? read) => read is null || !IsId(read.Id) || read.Id == Memories.Shared || string.IsNullOrWhiteSpace(read.Name) ? null : read with
    {
        Name = Short(read.Name, LongestName),
        About = Short(read.About ?? "", LongestAbout),
        Choices = (read.Choices ?? new()).Checked(),
        Model = string.IsNullOrWhiteSpace(read.Model) ? null : read.Model,
        Voice = string.IsNullOrWhiteSpace(read.Voice) ? null : read.Voice,
        Color = Math.Clamp(read.Color, 0, Colors - 1),
        Plays = read.Plays?.Checked(Short(read.Name, LongestName)),
        Picture = IsPicture(read.Picture) ? read.Picture : null,
        Tools = read.Tools is { Count: > 0 } tools ? [.. tools.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct()] : null,
        Skills = read.Skills is { Count: > 0 } skills ? [.. skills.Where(IsId).Distinct()] : null,
        Permission = Enum.IsDefined(read.Permission) ? read.Permission : ToolPermission.AskWhenRisky,
    };

    /// <summary>A small picture as an address with everything in it. No other address: opening it would tell somebody.</summary>
    static bool IsPicture(string? address) => address is { Length: < LongestPicture } && System.Text.RegularExpressions.Regex.IsMatch(address, @"^data:image/(webp|png|jpeg);base64,[A-Za-z0-9+/]+=*$");

    static string Short(string text, int longest) => text.Trim() is var trimmed && trimmed.Length > longest ? trimmed[..longest] : trimmed;
}

/// <summary>Where the assistants of this device are kept.</summary>
public interface IAssistantStore
{
    /// <summary>All of them, by name. One that cannot be read is left alone and skipped.</summary>
    Task<List<Assistant>> ListAsync();
    /// <summary>Adds it, or replaces the one with its id.</summary>
    Task SaveAsync(Assistant assistant);
    Task DeleteAsync(string id);
    /// <summary>One was saved or deleted, on any thread.</summary>
    event Action? Changed;
}
