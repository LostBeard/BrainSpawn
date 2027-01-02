using BrainSpawn.Brain;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Brain;

/// <summary>What the user has made and is making, for all pages that show it.</summary>
/// <param name="brain">Asked for only when it is needed: it needs the hive, whose assistants use tools, and one of those draws with this.</param>
public sealed class Library(IWorkshop workshop, IEngine engine, Func<BrainClient> brain) : IPictures
{
    bool _following;

    public event Action? Changed;

    /// <summary>In work, waiting, or failed.</summary>
    public List<Making> Making { get; private set; } = [];

    /// <summary>The newest first. Null: not known yet.</summary>
    public List<Creation>? Made { get; private set; }

    /// <summary>Why they could not be read.</summary>
    public string? Problem { get; private set; }

    public bool NeedsPage => workshop.NeedsPage;

    /// <summary>What was typed and chosen on the Create page and not made yet. It is there again when the user comes back to that page.</summary>
    public string Kind { get; private set; } = Creation.Picture;
    public string Text { get; set; } = "";

    /// <summary>The id of a <see cref="NaturalVoice"/>, or that of a recording in the library.</summary>
    public string? Voice { get; set; }

    /// <summary>What a conversation is to be about that a model writes.</summary>
    public string Topic { get; set; } = "";

    /// <summary>Whose lines are said with which voice, as the user has chosen it, by name.</summary>
    public Dictionary<string, string> Cast { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each person in the text has an own voice. Null: the user has not said.</summary>
    public bool? Casting { get; set; }

    /// <summary>The voices of people in the library, the newest first.</summary>
    public List<Creation> Voices => Made?.FindAll(c => c.Kind == Creation.Recording) ?? [];

    /// <summary>The device that speaks, by its id. Null: this one, if it can.</summary>
    public string? Speaker { get; set; }

    /// <summary>For a picture, like all that follow.</summary>
    public string Words { get; set; } = "";
    public string? Painter { get; set; }

    /// <summary>"512x512"</summary>
    public string? Size { get; set; }
    public int Count { get; set; } = 1;
    public string Seed { get; set; } = "";
    public bool SeedIsFine => Seed.Length == 0 || Seed.All(char.IsAsciiDigit) && int.TryParse(Seed, out _);
    public int? SeedNumber => Seed.Length > 0 ? int.Parse(Seed) : null;

    /// <summary>Of a video, whose words and seed are those of a picture.</summary>
    public int Seconds { get; set; } = 4;

    /// <summary>"704x480"</summary>
    public string? VideoSize { get; set; }

    /// <summary>The device that makes the video, by its id. Null: this one, if it can.</summary>
    public string? Camera { get; set; }

    /// <summary>The device that makes the 3D object, likewise.</summary>
    public string? Sculptor { get; set; }

    /// <summary>The 3D object that can be turned now, by its id. It is one at a time: browsers draw only a few such things at once.</summary>
    public string? Turning { get; private set; }

    public void Turn(string? id)
    {
        Turning = id;
        Changed?.Invoke();
    }

    /// <summary>The ids of the pictures it is to be made from.</summary>
    public List<string> From { get; } = [];
    public List<Creation> Sources => [.. From.Select(id => Made?.Find(c => c.Id == id)).OfType<Creation>()];

    /// <summary>What the Create page is to make next.</summary>
    public void Show(string kind)
    {
        Kind = kind;
        var most = kind switch { Creation.Video => Creation.MostEnds, Creation.Object => 1, _ => Creation.MostSources };
        if (From.Count > most) From.RemoveRange(0, From.Count - most);
    }

    /// <summary>What the pictures were chosen for has begun, and the next one starts without them.</summary>
    public void LeaveSources()
    {
        From.Clear();
        Changed?.Invoke(); // the list of them is drawn again only for this
    }

    /// <summary>Puts a picture of the user's into the library, and among those the next one is made from.</summary>
    public async Task BringAsync(Blob file, string name)
    {
        var (png, width, height) = await PictureFile.ReadAsync(file);
        using (png)
        {
            var given = await workshop.KeepAsync(png, name, width, height);
            await LookAsync();
            From.Add(given.Id);
        }
        Changed?.Invoke();
    }

    /// <summary>Puts the voice of a person into the library, and chooses it for the next speech.</summary>
    public async Task BringVoiceAsync(Blob wave, string name)
    {
        var voice = await workshop.KeepVoiceAsync(wave, name);
        await LookAsync();
        TakeVoice(voice);
    }

    /// <summary>The next speech is made with this voice.</summary>
    public void TakeVoice(Creation recording)
    {
        Show(Creation.Speech);
        Voice = recording.Id;
        Changed?.Invoke();
    }

    /// <summary>The next picture, video or object is made from this picture.</summary>
    public void Take(Creation picture, string kind)
    {
        if (!From.Contains(picture.Id)) From.Add(picture.Id);
        Show(kind);
        (Size, VideoSize) = (null, null); // like it
        Changed?.Invoke();
    }

    /// <summary>Puts what something was made of on the Create page again.</summary>
    public void TakeAgain(Creation made)
    {
        Kind = made.Kind;
        if (made.Kind == Creation.Speech)
        {
            (Text, Voice, Speaker, Casting) = (made.Prompt, made is { IsInOwnVoice: true, Cast: null } ? made.From : made.Voice, made.On, made.Cast is not null);
            foreach (var role in made.Cast ?? []) Cast[role.Name] = role.Voice;
        }
        else
        {
            (Words, Seed) = (made.Kind == Creation.Object ? Words : made.Prompt, "");
            if (made.Kind == Creation.Video) (Seconds, VideoSize, Camera) = ((int)Math.Round(made.Seconds), $"{made.Width}x{made.Height}", made.On);
            else if (made.Kind == Creation.Object) Sculptor = made.On;
            else (Painter, Size) = (ModelInfo.NameAt(made.Model, made.On), $"{made.Width}x{made.Height}");
            From.Clear();
            From.AddRange(made.Sources().Where(id => Made?.Exists(c => c.Id == id) == true));
        }
        Changed?.Invoke();
    }

    public async Task LookAsync()
    {
        try { ((Making, Made), Problem) = (await workshop.LookAsync(), null); }
        catch (Exception ex) { Problem = ex.Message; }
        Changed?.Invoke();
        if (Busy) _ = FollowAsync();
    }

    /// <summary>What the chip of this device is busy with, so that a question has to wait, in words. Null: nothing that is known here. <see cref="LookAsync"/> finds out, and it is kept up to date from then on.</summary>
    public string? InTheWay
    {
        get
        {
            if (Making.Find(m => m is { What.On: null, State: { Waiting: false, Error: null } }) is not { } now) return null;
            var what = now.What.Kind switch { Creation.Picture => "picture", Creation.Video => "video", Creation.Object => "3D object", _ => "recording" };
            return now.State.Ending ? $"Waiting for the {what} to stop" : $"Waiting for the current {what} to finish";
        }
    }

    bool Busy => Making.Exists(m => m.State.Error is null);

    /// <summary>It is made without this page's doing, so it asks until everything is done.</summary>
    async Task FollowAsync()
    {
        if (_following) return;
        _following = true;
        while (Busy)
        {
            await Task.Delay(500);
            await LookAsync();
        }
        _following = false;
    }

    public async Task StartAsync(Creation wish)
    {
        await workshop.StartAsync(wish);
        await LookAsync();
    }

    public async Task StopAsync(string id)
    {
        await workshop.StopAsync(id);
        await LookAsync();
    }

    public async Task DeleteAsync(Creation made)
    {
        await workshop.DeleteAsync(made.Id);
        From.Remove(made.Id);
        await LookAsync();
    }

    async Task<ModelInfo?> IPictures.PainterAsync()
    {
        var here = await engine.OnDeviceAsync();
        return ModelCatalogue.Painters.Where(m => here.GetValueOrDefault(m.Name) is { Complete: true }).OrderBy(m => here[m.Name].TooLarge).FirstOrDefault()
            ?? ModelCatalogue.Painters.SelectMany(brain().Makers).FirstOrDefault(m => m.On is not null);
    }

    async Task<Creation> IPictures.DrawAsync(Creation wish, CancellationToken stop)
    {
        await StartAsync(wish);
        return await IPictures.WaitAsync(wish.Id, async () =>
        {
            await LookAsync();
            return Problem is { } problem ? throw new IOException(problem) : new(Making, Made!);
        }, StopAsync, stop);
    }

    public Task<string> AddressAsync(Creation made) => workshop.AddressAsync(made);
}
