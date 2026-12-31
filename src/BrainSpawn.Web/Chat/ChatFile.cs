using System.Text;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <summary>A chat as a Markdown file, for reading it elsewhere.</summary>
public static class ChatFile
{
    /// <summary>The chat as it is shown: one version of each message. What a model reasoned is folded away, as it is here.</summary>
    public static string Text(SavedChat chat)
    {
        var text = new StringBuilder($"# {chat.Title}\n");
        foreach (var (_, message, _, _) in new ChatTree(chat.Messages, chat.Last).Shown)
        {
            text.Append(message.Role == "user" ? "\n## You\n\n" : $"\n## {message.Name ?? "Answer"}\n\n");
            if (message.Thought is { } thought) text.Append($"<details><summary>Thoughts</summary>\n\n{thought.Trim()}\n\n</details>\n\n");
            text.Append(message.Text).Append('\n');
            foreach (var picture in message.Pictures ?? []) text.Append($"\n*Picture: {picture.Name}*\n");
            if (message.Skill is { } skill) text.Append($"\n*Skill: {skill.Name}*\n");
            foreach (var read in message.Read ?? []) text.Append($"\n*{read.InShort()}*\n");
            if (message.Note is { Length: > 0 } note) text.Append($"\n*{note}*\n");
        }
        return text.ToString();
    }

    /// <summary>The title without what file systems refuse.</summary>
    public static string Name(SavedChat chat) => Safe(chat.Title, "Chat") + ".md";

    /// <summary>The same for any name.</summary>
    public static string Safe(string name, string otherwise)
    {
        name = string.Concat(name.Select(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c) ? ' ' : c)).Trim(' ', '.');
        return name.Length > 0 ? name : otherwise;
    }

    /// <summary>Hands the file to the browser, which saves it where downloads go.</summary>
    public static void Save(SpawnJSRuntime js, SavedChat chat) => Save(js, Name(chat), Text(chat), "text/markdown");

    /// <inheritdoc cref="Save(SpawnJSRuntime, SavedChat)"/>
    public static void Save(SpawnJSRuntime js, string name, string text, string type)
    {
        using var blob = new Blob([text], new BlobOptions { Type = type });
        Save(js, name, blob);
    }

    /// <inheritdoc cref="Save(SpawnJSRuntime, SavedChat)"/>
    public static void Save(SpawnJSRuntime js, string name, Blob blob)
    {
        var address = URL.CreateObjectURL(blob);
        using var document = js.Get<Document>("document");
        using var link = document.CreateElement<HTMLAnchorElement>("a");
        (link.Href, link.Download) = (address, name);
        link.Click();
        _ = ForgetAsync(address);
    }

    /// <summary>The browser reads the file after the click, so its address has to live a little longer.</summary>
    static async Task ForgetAsync(string address)
    {
        await Task.Delay(TimeSpan.FromMinutes(1));
        URL.RevokeObjectURL(address);
    }
}
