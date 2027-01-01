using System.Security.Cryptography;
using System.Text;
using BrainSpawn.Brain;
using SpawnDev.SpawnJS;
using SpawnDev.SpawnJS.JSObjects;

namespace BrainSpawn.Web.Chat;

/// <summary>What bringing chats from another app would do.</summary>
/// <param name="From">What that app is called.</param>
/// <param name="Chats">What would be saved: those that are not here, and those that went on over there since they were brought.</param>
/// <param name="Here">How many are here already and stay as they are.</param>
public sealed record ImportPlan(string From, List<SavedChat> Chats, int Here);

/// <summary>Chats that the user had in other apps. See Plans/chats-of-other-apps.md.</summary>
public sealed class ChatImport(ChatSession chat, SpawnJSRuntime js)
{
    /// <summary>In bytes. It is read into memory as a whole.</summary>
    const long Largest = 500_000_000;

    /// <summary>Looks what is in the file. Changes nothing.</summary>
    /// <exception cref="IOException">With a sentence for the user.</exception>
    public async Task<ImportPlan> LookAsync(Blob file)
    {
        if (file.Size > Largest) throw new IOException("This file is too large to open here. Unzip it, then choose the file conversations.json from it.");
        byte[] bytes;
        using (var buffer = await file.ArrayBuffer()) using (var content = new Uint8Array(buffer)) bytes = content.ToArray();
        var found = await OtherChats.ReadAsync(new MemoryStream(bytes), new Pauses(js).TakeAsync);
        if (found.Count == 0) throw new IOException("There are no chats in this file.");
        var (ours, chats) = (chat.Saved.ToDictionary(c => c.Id), new List<SavedChat>());
        foreach (var one in found)
        {
            var theirs = Of(one);
            if (!ours.TryGetValue(one.Id, out var here)) chats.Add(theirs);
            else if (WentOn(here, theirs)) chats.Add(theirs with { Project = here.Project });
        }
        return new(found[0].From, chats, found.Count - chats.Count);
    }

    static SavedChat Of(OtherChat one) => new(one.Id, one.Title, one.Updated, [.. one.Messages.Select((m, i) => new ChatMessage(m.Role, m.Text, m.Model, After: m.After == i - 1 ? null : m.After))], one.Last, From: one.From);

    /// <summary>All that is here is there too, and more. One that the user has gone on with here stays.</summary>
    static bool WentOn(SavedChat here, SavedChat there) => there.Messages.Count > here.Messages.Count && Ways(here).IsSubsetOf(Ways(there));

    /// <summary>Each message with all that leads to it. Their places in the list say nothing: a chat that goes on after its first answer gets new ones before those of the second.</summary>
    static HashSet<string> Ways(SavedChat chat)
    {
        var ways = new List<string>();
        foreach (var (i, m) in chat.Messages.Index())
        {
            var before = (m.After ?? i - 1) is >= 0 and var at && at < i ? ways[at] : "";
            ways.Add(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{before}{m.Role}:{m.Text}"))));
        }
        return [.. ways];
    }

    public Task TakeAsync(ImportPlan plan, Action<int> progress) => chat.TakeAsync(plan.Chats, progress);
}
