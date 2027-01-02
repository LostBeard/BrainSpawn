using System.Text.Json;
using BrainSpawn.Brain;
using System.Text.Json.Serialization;

namespace BrainSpawn.Server;

/// <summary>The settings of the desktop app and server, in settings.json.</summary>
public sealed class HostSettings
{
    /// <summary>The port the window uses. Kept, because the browser engine stores its own data per address: another port would lose it.</summary>
    public int AppPort { get; set; }
    /// <summary>Closing the window leaves BrainSpawn running in the tray.</summary>
    public bool CloseToTray { get; set; } = true;
    /// <summary>Answer other programs on this computer, in the words of Ollama, OpenAI and Anthropic.</summary>
    public bool Api { get; set; } = true;
    /// <summary>The port for that. Ollama's own by default, so that programs made for Ollama find it.</summary>
    public int ApiPort { get; set; } = ApiServer.OllamasPort;
    /// <summary>Answer other devices in the network too, those that have one of the <see cref="ApiKeys"/>.</summary>
    public bool ApiNetwork { get; set; }
    public List<ApiKey> ApiKeys { get; set; } = [];
    /// <summary>Offer them the models of the hive's other devices, too.</summary>
    public bool ApiHive { get; set; }
    /// <summary>What the models run on, in the words of <see cref="BrainSpawn.Brain.NativeBrain.Chips"/>. Null: the best there is.</summary>
    public string? Chip { get; set; }
    /// <summary>The most a model gets to see of a chat, in tokens. 0: what the graphics chip has room for.</summary>
    public int LongestChat { get; set; }
    /// <summary>What the chip had read of long chats stays on the disk when BrainSpawn is quit. Otherwise it is there only while it runs.</summary>
    public bool KeepReadChats { get; set; }
    /// <summary>What was chosen for single models, by name.</summary>
    public Dictionary<string, ModelChoice> Models { get; set; } = [];
    /// <summary>Where downloaded models are kept. Null: in this data folder.</summary>
    public string? ModelsFolder { get; set; }
    /// <summary>Also use the models that Ollama, LM Studio, Unsloth and Hugging Face's tools have downloaded.</summary>
    public bool OtherModels { get; set; } = true;
    /// <summary>A folder with model files of the user's own, which are used from there. Null: none.</summary>
    public string? OwnFolder { get; set; }
    /// <summary>Look for updates by itself.</summary>
    public bool AutoUpdate { get; set; } = true;
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(HostSettings))]
[JsonSerializable(typeof(Dictionary<string, Dictionary<DateOnly, long>>))] // what the keys have used
sealed partial class SettingsJson : JsonSerializerContext;

/// <summary>
/// Where everything of the user's is kept. Never inside the install folder: an update replaces that folder and an uninstall removes it.
/// </summary>
public sealed class DataFolder
{
    readonly Lock _lock = new();

    public DataFolder(string? path = null)
    {
        Path = System.IO.Path.GetFullPath(path ?? Environment.GetEnvironmentVariable("BRAINSPAWN_DATA")
            ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrainSpawnData"));
        Directory.CreateDirectory(Path);
        Settings = Load();
    }

    public string Path { get; }
    public HostSettings Settings { get; }

    string File => System.IO.Path.Combine(Path, "settings.json");

    HostSettings Load()
    {
        if (!System.IO.File.Exists(File)) return new();
        try { return JsonSerializer.Deserialize(System.IO.File.ReadAllText(File), SettingsJson.Default.HostSettings) ?? new(); }
        catch (JsonException)
        {
            // A damaged file is set aside, not overwritten: it may hold something the user wants back.
            System.IO.File.Move(File, File + ".damaged", overwrite: true);
            return new();
        }
    }

    /// <summary>Changes the settings and saves them, all of the file or none of it.</summary>
    public void Change(Action<HostSettings> change)
    {
        lock (_lock)
        {
            change(Settings);
            WholeFile.Write(File, JsonSerializer.SerializeToUtf8Bytes(Settings, SettingsJson.Default.HostSettings));
        }
    }
}
