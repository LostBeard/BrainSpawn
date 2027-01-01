using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BrainSpawn.Server;

/// <summary>Starts Claude Code, when the user has it, so that it works with a model of this computer. Nothing of its own settings is changed: what it has to know is told to this one start only.</summary>
public static partial class ClaudeCode
{
    /// <summary>Nothing else may get into the command line.</summary>
    [GeneratedRegex(@"^[\w.:/-]{1,200}$")] private static partial Regex ModelName();

    /// <summary>Where it is. Null: it is not installed.</summary>
    public static string? Find(Func<string, string?>? variable = null)
    {
        variable ??= Environment.GetEnvironmentVariable;
        var names = OperatingSystem.IsWindows() ? new[] { "claude.exe", "claude.cmd" } : ["claude"];
        var places = (variable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        // Its installer adds its folder to PATH, but a program that was started before doesn't see that.
        if (variable("USERPROFILE") is { Length: > 0 } home) places.Add(Path.Combine(home, ".local", "bin"));
        if (variable("APPDATA") is { Length: > 0 } data) places.Add(Path.Combine(data, "npm"));
        return places.Where(Path.IsPathFullyQualified).SelectMany(p => names.Select(n => Path.Combine(p, n))).FirstOrDefault(File.Exists);
    }

    /// <summary>In a console window of its own, which stays open when it ends, so that a message of it can be read.</summary>
    /// <param name="address">Where our server for other programs is.</param>
    /// <param name="chat">How many tokens of a chat the model can see here. 0: not known.</param>
    /// <exception cref="ArgumentException">The name of the model cannot be one.</exception>
    public static ProcessStartInfo Command(string program, string folder, string address, string model, int chat = 0)
    {
        if (!ModelName().IsMatch(model)) throw new ArgumentException($"{model} is no name of a model.", nameof(model));
        var start = new ProcessStartInfo("cmd.exe", $"/d /s /k \"\"{program}\" --model \"{model}\"\"") { WorkingDirectory = folder, UseShellExecute = false };
        foreach (var (name, value) in new[]
        {
            ("ANTHROPIC_BASE_URL", address), ("ANTHROPIC_AUTH_TOKEN", "brainspawn"), ("ANTHROPIC_API_KEY", ""),
            // It uses smaller models for titles and the like. Here there is one.
            ("ANTHROPIC_MODEL", model), ("ANTHROPIC_DEFAULT_OPUS_MODEL", model), ("ANTHROPIC_DEFAULT_SONNET_MODEL", model), ("ANTHROPIC_DEFAULT_HAIKU_MODEL", model),
            ("CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC", "1"),
            // A model here may need long until its first word. After 10 minutes of silence it would ask again from the start, and never get an answer.
            ("API_TIMEOUT_MS", "7200000"), ("CLAUDE_STREAM_IDLE_TIMEOUT_MS", "1800000"), ("CLAUDE_STREAM_FIRST_BYTE_TIMEOUT_MS", "1800000"),
        }) start.Environment[name] = value;
        if (chat > 0)
        {
            // It doesn't know the model, and would think that a million tokens fit. Of what fits it keeps the longest answer free, and some 13,000 more.
            start.Environment["CLAUDE_CODE_MAX_CONTEXT_TOKENS"] = chat.ToString(CultureInfo.InvariantCulture);
            start.Environment["CLAUDE_CODE_MAX_OUTPUT_TOKENS"] = Math.Clamp(chat / 8, 1024, 32_000).ToString(CultureInfo.InvariantCulture);
        }
        start.Environment.Remove("CLAUDECODE"); // it does not start inside another one
        return start;
    }
}
