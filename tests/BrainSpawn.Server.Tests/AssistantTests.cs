using System.Net;
using System.Net.Http.Json;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Assistants are files in the app's data folder, and only the app's own window gets to them.</summary>
public sealed class AssistantTests
{
    static Assistant New(string name, string? id = null) => new(id ?? Guid.NewGuid().ToString("N"), name, "", new ChatChoices("Be brief."));

    [Fact]
    public async Task The_window_keeps_changes_and_deletes_them()
    {
        await using var rig = await ServerRig.StartAsync();
        using var window = await rig.WindowAsync();
        window.DefaultRequestHeaders.Add("Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority)); // as a browser does
        Task<List<Assistant>?> ListAsync() => window.GetFromJsonAsync("/brain/assistants", BrainJson.Default.ListAssistant);
        async Task<HttpStatusCode> SaveAsync(object assistant) => (await window.PutAsJsonAsync("/brain/assistants", assistant)).StatusCode;
        var folder = Path.Combine(rig.DataPath, "assistants");

        Assert.Empty((await ListAsync())!);
        Assert.False(Directory.Exists(folder)); // asking leaves nothing behind
        var (zoe, anna) = (New("Zoë"), New("  Anna ") with { Model = "qwen3:0.6b-q8_0", Color = 99, Choices = new("Be kind.", Temperature: 77, Think: true) });
        Assert.Equal(HttpStatusCode.NoContent, await SaveAsync(zoe));
        Assert.Equal(HttpStatusCode.NoContent, await SaveAsync(anna));
        var both = (await ListAsync())!;
        Assert.Equal(["Anna", "Zoë"], both.Select(a => a.Name));
        Assert.Equal(anna with { Name = "Anna", Color = Assistant.Colors - 1, Choices = new("Be kind.", Temperature: 2, Think: true) }, both[0]);
        Assert.Equal(HttpStatusCode.NoContent, await SaveAsync(zoe with { Name = "Zoe" }));
        Assert.Equal(["Anna", "Zoe"], (await ListAsync())!.Select(a => a.Name));
        Assert.Equal(2, Directory.GetFiles(folder).Length);

        // A name for a file comes only from the app itself, and a damaged file hides no other.
        foreach (var id in new[] { "", "../settings", "..\\settings", "con", new string('A', 32), new string('a', 33) }) Assert.Equal((id, HttpStatusCode.BadRequest), (id, await SaveAsync(New("Bad", id))));
        Assert.Equal(HttpStatusCode.BadRequest, await SaveAsync(New("  ")));
        await window.DeleteAsync("/brain/assistants?id=" + Uri.EscapeDataString("../settings"));
        Assert.True(File.Exists(Path.Combine(rig.DataPath, "settings.json")));
        await File.WriteAllTextAsync(Path.Combine(folder, new string('b', 32) + ".json"), "{ broken");
        await File.WriteAllTextAsync(Path.Combine(folder, new string('c', 32) + ".json"), "null");
        Assert.Equal(2, (await ListAsync())!.Count);

        Assert.Equal(HttpStatusCode.NoContent, (await window.DeleteAsync("/brain/assistants?id=" + anna.Id)).StatusCode);
        Assert.Equal(["Zoe"], (await ListAsync())!.Select(a => a.Name));
        using var stranger = new HttpClient { BaseAddress = window.BaseAddress };
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("/brain/assistants")).StatusCode);
    }

    [Fact]
    public void A_model_is_told_the_name_and_the_instructions()
    {
        Assert.Equal("Your name is Anna.\n\nBe brief.", New("Anna").Told());
        Assert.Equal("Your name is Anna.", (New("Anna") with { Choices = new(" ") }).Told());
    }
}
