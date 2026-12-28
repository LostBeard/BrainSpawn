using System.Net;
using System.Net.Http.Json;
using System.Text;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Moving the models to a folder of the user's choice, with real files and the real 1 MB model.</summary>
public sealed class ModelsFolderTests : IDisposable
{
    const string Toy = "tinystories:260k";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;
    readonly string _place = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "brainspawn-folder-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_place, recursive: true);

    static async Task<string> AskAsync(HttpClient window, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/brain/ai/api/chat")
        {
            Headers = { { "Origin", window.BaseAddress!.GetLeftPart(UriPartial.Authority) } },
            Content = new StringContent($$$"""{"model":"{{{Toy}}}","stream":false,"messages":[{"role":"user","content":"Tell me about a dog"}],"options":{"num_predict":20}}""", Encoding.UTF8, "application/json"),
        };
        using var response = await window.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    async Task MovedAsync(ServerRig rig)
    {
        for (var i = 0; i < 600 && rig.Models.State.Moving is not null; i++) await Task.Delay(50);
        Assert.Null(rig.Models.State.Moving);
    }

    [Fact]
    public async Task The_models_move_to_the_chosen_folder_and_answer_from_there()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        await AskAsync(window);
        var before = rig.Models.State;
        Assert.Equal(Path.Combine(rig.DataPath, "models"), before.Folder);
        Assert.True(before.Bytes >= ModelCatalogue.Find(Toy)!.Bytes && before.Free > 0);

        File.WriteAllText(Path.Combine(_place, "holiday.txt"), "mine"); // the folder is used for other things
        await rig.Models.MoveAsync(_place);
        await MovedAsync(rig);

        var after = rig.Models.State;
        Assert.Null(after.Problem);
        Assert.Equal((Path.Combine(_place, ModelsFolder.Name), before.Bytes), (after.Folder, after.Bytes));
        Assert.Empty(Directory.GetFiles(before.Folder));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(_place, "holiday.txt")));
        Assert.Equal(after.Folder, new DataFolder(rig.DataPath).Settings.ModelsFolder);
        Assert.True((await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models.Single(m => m.Name == Toy).Complete);
        var written = new DirectoryInfo(after.Folder).GetFiles().Max(f => f.LastWriteTimeUtc);
        await AskAsync(window);
        Assert.Equal(written, new DirectoryInfo(after.Folder).GetFiles().Max(f => f.LastWriteTimeUtc)); // read from there, not downloaded again

        // And back again: our own folder is used as it is, no second one inside it.
        await rig.Models.MoveAsync(before.Folder);
        await MovedAsync(rig);
        Assert.Equal((before.Folder, before.Bytes, null), (rig.Models.State.Folder, rig.Models.State.Bytes, rig.Models.State.Problem));
    }

    [Fact]
    public async Task A_folder_that_cannot_be_used_is_explained_and_nothing_changes()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        var before = rig.Models.State;
        var file = Path.Combine(_place, "a file");
        File.WriteAllText(file, "");
        var unused = Enumerable.Range('A', 26).Select(c => $"{(char)c}:\\").Except(Directory.GetLogicalDrives()).First();
        foreach (var (chosen, reason) in new[] { ("models", "full path"), (file, "is a file"), (unused + "models", "isn't available") })
        {
            await rig.Models.MoveAsync(chosen);
            await MovedAsync(rig);
            Assert.Contains(reason, rig.Models.State.Problem);
            Assert.Equal(before.Folder, rig.Models.State.Folder);
            Assert.Null(rig.Data.Settings.ModelsFolder);
        }
        await rig.Models.MoveAsync(before.Folder); // the one it has: fine, and the old problem is gone
        Assert.Null(rig.Models.State.Problem);
    }

    [Fact]
    public async Task A_missing_drive_does_not_keep_it_from_starting_and_the_choice_is_kept()
    {
        var data = new DataFolder(Path.Combine(_place, "data"));
        var gone = Path.Combine(_place, "unplugged");
        data.Change(s => s.ModelsFolder = gone);
        await using (var models = new ModelsHost(data, _ => { }, Device, () => []))
        {
            Assert.Equal(Path.Combine(data.Path, "models"), models.State.Folder);
            Assert.Contains(gone, models.State.Problem);
        }
        Assert.Equal(gone, data.Settings.ModelsFolder);
        Directory.CreateDirectory(gone);
        await using var again = new ModelsHost(data, _ => { }, Device, () => []);
        Assert.Equal((gone, null), (again.State.Folder, again.State.Problem));
    }

    [Fact]
    public async Task A_move_that_breaks_off_leaves_the_old_folder_whole_and_the_new_one_empty()
    {
        var (from, to) = (Directory.CreateDirectory(Path.Combine(_place, "from")).FullName, Directory.CreateDirectory(Path.Combine(_place, "to")).FullName);
        File.WriteAllBytes(Path.Combine(from, "model"), new byte[20_000_000]);
        File.WriteAllText(Path.Combine(from, "model.meta"), "complete=1");
        using var stop = new CancellationTokenSource();
        var seen = 0.0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ModelsFolder.CopyAsync(from, to, 0, share => { if ((seen = share) > 0.4) stop.Cancel(); }, stop.Token));
        Assert.InRange(seen, 0.4, 0.9);
        Assert.Empty(Directory.GetFiles(to));
        Assert.Equal(2, Directory.GetFiles(from).Length);
        var noRoom = await Assert.ThrowsAsync<IOException>(() => ModelsFolder.CopyAsync(from, to, long.MaxValue / 2, _ => { }, default));
        Assert.Contains("isn't enough space", noRoom.Message);
    }

    [Fact]
    public async Task While_the_models_move_a_question_is_told_so_and_while_one_answers_they_do_not_move()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        await AskAsync(window);
        var (halfway, goOn) = (new TaskCompletionSource(), new TaskCompletionSource());
        var move = rig.Brain.MoveAsync(_place, _ => { halfway.SetResult(); goOn.Task.Wait(); });
        await halfway.Task;
        Assert.Contains("being moved", await AskAsync(window, HttpStatusCode.InternalServerError));
        foreach (var (method, path) in new[] { (HttpMethod.Post, "/brain/models/download?name="), (HttpMethod.Delete, "/brain/models?name=") })
        {
            using var refused = await window.SendAsync(new HttpRequestMessage(method, path + Toy) { Headers = { { "Origin", rig.Server.Address } } });
            Assert.Equal((HttpStatusCode.Conflict, "The models are being moved to another folder. Try again when that's finished."), (refused.StatusCode, await refused.Content.ReadAsStringAsync()));
        }
        goOn.SetResult();
        await move;
        Assert.Contains("done", await AskAsync(window));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/brain/ai/api/chat")
        {
            Headers = { { "Origin", rig.Server.Address } },
            Content = new StringContent($$$"""{"model":"{{{Toy}}}","messages":[{"role":"user","content":"Tell me about a dog"}],"options":{"num_predict":1500}}""", Encoding.UTF8, "application/json"),
        };
        using var response = await window.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        Assert.Contains("message", await reader.ReadLineAsync());
        Assert.Contains("answering", (await Assert.ThrowsAsync<IOException>(() => rig.Brain.MoveAsync(Path.Combine(_place, "other"), _ => { }))).Message);
        Assert.Contains("\"done\":true", await reader.ReadToEndAsync());
    }
}
