using System.Text.Json;
using System.Text.Json.Serialization;
using BrainSpawn.Brain;

namespace BrainSpawn.Hive;

/// <summary>All that a page needs to show the hive.</summary>
/// <param name="In">This device is in a hive.</param>
/// <param name="Owner">It may add and remove devices.</param>
/// <param name="Lends">The others may use its models.</param>
/// <param name="LendsAssistants">And talk with its assistants.</param>
/// <param name="TakesModels">Let other devices download models here.</param>
/// <param name="Elsewhere">Another tab of this browser has the hive open. Only one can.</param>
/// <param name="Said">The last thing that happened, in a sentence, until something else is done.</param>
/// <param name="Wrong">It was not what the user wanted.</param>
/// <param name="Name">What this device could be called.</param>
/// <param name="Version">Another number after every change.</param>
/// <param name="Claims">Two devices have each taken the place of the one that began the hive. The user has to say which one counts, and until then nothing can be changed. Null: no such thing.</param>
public sealed record HiveState(bool In, bool Owner, bool Lends, List<HiveDevice> Devices, HiveInvite? Invite = null, HiveJoining? Joining = null, bool Elsewhere = false, string? Said = null, bool Wrong = false, string Name = "", int Version = 0,
    bool LendsAssistants = false, bool TakesModels = false, List<HiveClaim>? Claims = null);

/// <summary>A device that says it has the first place now.</summary>
/// <param name="Name">As the hive knows it. Null: it is no longer in the hive.</param>
/// <param name="Code">What the user compares: every device shows the same letters for it.</param>
/// <param name="Me">It is this device.</param>
public sealed record HiveClaim(string Id, string? Name, string Code, bool Me);

/// <param name="Id">Its public key, in hexadecimal digits.</param>
/// <param name="Me">It is this device.</param>
/// <param name="Here">There is a connection to it now.</param>
/// <param name="Relayed">The connection goes through the hub, because the two found no direct way. It is encrypted from end to end all the same.</param>
/// <param name="Offer">What it said last, now or before it went away.</param>
public sealed record HiveDevice(string Id, string Name, bool Owner, bool Me, bool Here, bool Relayed = false, DeviceOffer? Offer = null);

/// <summary>What a device says of itself to the others.</summary>
/// <param name="Chip">What its models run on.</param>
/// <param name="Lends">The others may use its models. If not, it names none.</param>
/// <param name="Models">Those for chats that are complete on it.</param>
/// <param name="Assistants">Those the others may talk with. Null: none.</param>
/// <param name="Takes">The others may have it download models.</param>
/// <param name="Memory">What a model may take there, in bytes. 0 when nobody knows.</param>
/// <param name="Coming">The models it is downloading now, while the others may see to that. Null: none.</param>
/// <param name="Makes">Its models that make pictures and sound, by name. Null: it makes nothing for others.</param>
/// <param name="Doubtful">Those of <paramref name="Models"/>, by name, that may need more memory than it has. Null: none, or it does not know.</param>
/// <param name="Seeing">Those of <paramref name="Models"/>, by name, that can be shown pictures there. Null: none.</param>
/// <param name="Drafts">See <see cref="BrainState.Drafts"/>.</param>
/// <param name="Looks">What it looks up on the web for the others, by the names of the tools (<see cref="AssistantDesk.Look"/>). Null: nothing.</param>
public sealed record DeviceOffer(string? Chip, bool Lends, List<ModelInfo> Models, List<LentAssistant>? Assistants = null, bool Takes = false, long Memory = 0, List<ComingModel>? Coming = null, List<string>? Makes = null, List<string>? Doubtful = null, List<string>? Seeing = null, bool Drafts = false, List<string>? Looks = null);

/// <summary>Something that another device is to make.</summary>
/// <param name="Job">Names the files that belong to this: number 0 is what is made, and the pictures or the recording it is made from count from 1.</param>
/// <param name="Sources">How large those pictures are, in bytes. They are sent once the other device is ready for them.</param>
public sealed record MakeWish(Guid Job, Creation What, List<long>? Sources = null);

/// <summary>What is said while something is made: one of these at a time.</summary>
/// <param name="Done">Of <paramref name="Total"/>, as <see cref="JobReport"/> has them.</param>
/// <param name="Ready">The pictures can come now.</param>
/// <param name="Made">It is done, and <see cref="Creation.Bytes"/> long in all.</param>
/// <param name="Start">See <see cref="Brain.Made.Start"/>.</param>
/// <param name="Error">A sentence. Nothing comes after it.</param>
public sealed record MakeLine(long Done = 0, long Total = 0, string? Doing = null, bool Ready = false, Creation? Made = null, byte[]? Start = null, string? Error = null);

/// <summary>A model on its way to a device.</summary>
public sealed record ComingModel(ModelInfo Model, JobState State);

/// <summary>An invitation that waits for a device.</summary>
/// <param name="Link">Opens the web app, which then asks whether to join.</param>
/// <param name="Name">The device that has come with it, as soon as one has.</param>
/// <param name="Code">Six digits, which that device shows too.</param>
public sealed record HiveInvite(string Link, DateTimeOffset Until, string? Name = null, string? Code = null);

/// <summary>This device is on its way into a hive.</summary>
/// <param name="Code">Six digits, as soon as the other device was found. It shows them too.</param>
public sealed record HiveJoining(string? Code = null);

/// <summary>What a device needs to be in its hive again after a restart. Its key is not in here: the system or the browser keeps that.</summary>
/// <param name="Root">The key of the device that began the hive.</param>
/// <param name="Registry">Who belongs to it, signed by an owner.</param>
/// <param name="Tracker">The hub that introduces the devices to each other.</param>
/// <param name="Trust">What is known of changes of the owner.</param>
/// <param name="Offers">What the others said last, by their id.</param>
/// <param name="Changes">What this device has changed as an owner, the last ones.</param>
/// <param name="Lost">Which of these did not count, because another owner has changed the hive at the same time. They have to be made again.</param>
public sealed record HiveRecord(byte[] HiveId, byte[] Root, byte[] Registry, string Tracker, byte[]? Trust = null, bool Lends = true, Dictionary<string, DeviceOffer>? Offers = null, bool LendsAssistants = false, bool TakesModels = false, List<HiveChange>? Changes = null, List<HiveChange>? Lost = null);

/// <summary>One thing that an owner has changed.</summary>
/// <param name="List">The number of the list this device has signed for it.</param>
/// <param name="Removed">The id of a device.</param>
/// <param name="Added">A device as it stands in the list.</param>
/// <param name="MadeOwner">The id of a device.</param>
public sealed record HiveChange(ulong List, string? Removed = null, SpawnDev.Swarm.Registry.SwarmMember? Added = null, string? MadeOwner = null);

/// <summary>What the page wants of the hive, on its way to the desktop app.</summary>
public sealed record HiveWish(string? Name = null, string? Link = null, string? Id = null, bool Yes = false);

/// <summary>The hive, as the pages use it. What becomes of a wish is in <see cref="State"/>; one that cannot be tried at all is an <see cref="IOException"/> with a sentence.</summary>
public interface IHive
{
    HiveState State { get; }

    /// <summary>What another device has made can come here (<see cref="HivePaths.Make"/>).</summary>
    bool TakesFiles => false;

    /// <summary>Done as soon as it is known whether this device is in a hive, and who else is.</summary>
    Task Known { get; }

    /// <summary>Raised after every change, on any thread.</summary>
    event Action? Changed;

    /// <summary>Goes back into the hive this device belongs to. In a browser, this tab does so in the place of the one that was in it.</summary>
    Task ConnectAsync();

    /// <summary>Begins a hive. This device is its owner.</summary>
    /// <param name="name">What the others call this device.</param>
    Task BeginAsync(string name);

    /// <summary>Invites one device. <see cref="HiveState.Invite"/> has the link, and later the code to compare.</summary>
    Task InviteAsync();

    /// <summary>The user has compared the codes.</summary>
    Task AnswerAsync(bool same);
    Task StopInvitingAsync();

    /// <summary>Follows an invitation. Comes back at once; <see cref="HiveState.Joining"/> has the code to compare, and <see cref="HiveState.In"/> says when it is done.</summary>
    /// <param name="name">What the others will call this device.</param>
    Task JoinAsync(string link, string name);
    Task StopJoiningAsync();

    /// <summary>Forgets the hive. The others keep theirs, and an owner can remove this device from the list.</summary>
    Task LeaveAsync();

    /// <summary>Takes a device off the list. It learns that at once, or when it comes back. When it is the one that began the hive, this device takes its place.</summary>
    Task RemoveAsync(string id);

    /// <summary>Lets another device add and remove devices too, so that the hive survives the loss of this one.</summary>
    Task MakeOwnerAsync(string id);

    /// <summary>The user has said which of the two in <see cref="HiveState.Claims"/> has the first place. It counts for this device only.</summary>
    Task SettleAsync(string id);

    /// <summary>Whether the others may use this device's models.</summary>
    Task LendAsync(bool lends);

    /// <summary>Whether they may talk with its assistants, too. Those have notes and tools, so this is off until the user wants it.</summary>
    Task LendAssistantsAsync(bool lends);

    /// <summary>Whether they may have it download models, too. That takes room and time here, so this is off until the user wants it.</summary>
    Task TakeModelsAsync(bool takes);

    /// <summary>Where an answer of this model is there soonest, now. An empty text is this device, another one is the id of a device, and null: nobody has it who is here.</summary>
    /// <param name="without">Devices that have just failed.</param>
    Task<string?> ChooseAsync(string model, IReadOnlyCollection<string> without, CancellationToken stop);

    /// <summary>Asks another device, in Ollama's words.</summary>
    /// <param name="onLine">Gets the answer, line by line, as Ollama writes it. What went wrong there is a line with an "error" in it.</param>
    /// <exception cref="IOException">With a sentence: it is not here, or it has gone meanwhile.</exception>
    Task AskAsync(string device, string method, string path, string? body, Action<string> onLine, CancellationToken stop);
}

/// <summary>What a device can be asked besides Ollama's own questions. An assistant's are in <see cref="AssistantDesk"/>.</summary>
public static class HivePaths
{
    /// <summary>What it lends, and again whenever that changes.</summary>
    public const string Offer = "/hive/offer";
    /// <summary>How busy and how fast it is now.</summary>
    public const string Work = "/hive/work";
    /// <summary>To download a model, and to stop that.</summary>
    public const string Take = "/hive/take", StopTaking = "/hive/stop-taking";
    /// <summary>To make something (<see cref="MakeWish"/>). It answers with <see cref="MakeLine"/>s, and the file comes beside them.</summary>
    public const string Make = "/hive/make";

    /// <summary>What can be asked of a model that is lent, in the words of Ollama, OpenAI and Anthropic. None of it changes anything there.</summary>
    public static readonly IReadOnlySet<string> Chats = new HashSet<string> { "/api/chat", "/api/generate", "/api/show", "/v1/chat/completions", "/v1/completions", "/v1/responses", "/v1/messages", "/v1/messages/count_tokens" };
}

/// <summary>Where the <see cref="HiveRecord"/> is kept.</summary>
public interface IHiveRecords
{
    /// <summary>Null when this device is in no hive.</summary>
    Task<HiveRecord?> ReadAsync();
    /// <summary>Null: it has left.</summary>
    Task WriteAsync(HiveRecord? record);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(HiveState))]
[JsonSerializable(typeof(HiveRecord))]
[JsonSerializable(typeof(HiveWish))]
[JsonSerializable(typeof(DeviceWork))]
[JsonSerializable(typeof(MakeWish))]
[JsonSerializable(typeof(MakeLine))]
[JsonSerializable(typeof(ModelInfo))]
[JsonSerializable(typeof(string))]
public sealed partial class HiveJson : JsonSerializerContext;
