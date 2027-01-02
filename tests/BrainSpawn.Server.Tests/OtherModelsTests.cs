using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BrainSpawn.Brain;
using SpawnDev.AI.Server;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>A test that needs links to files. On Windows only administrators and those with the developer mode may make them.</summary>
public sealed class LinksFactAttribute : FactAttribute
{
    static readonly bool Allowed = Try();
    public LinksFactAttribute() { if (!Allowed) Skip = "This user may not make links to files. GitHub's computers can"; }

    static bool Try()
    {
        var link = Path.Combine(Path.GetTempPath(), "brainspawn-link-" + Guid.NewGuid().ToString("N"));
        try { File.CreateSymbolicLink(link, "nowhere"); File.Delete(link); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>Models that other programs have downloaded, with the real 1 MB model in folders laid out like theirs.</summary>
public sealed class OtherModelsTests(ITestOutputHelper output) : IAsyncLifetime
{
    const string Toy = "tinystories:260k", Theirs = "hf.co/some-one/Stories-GGUF:Q8_0";
    static readonly string? Device = Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } name ? name : null;
    readonly string _place = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "brainspawn-others-" + Guid.NewGuid().ToString("N"))).FullName;
    string _toy = "";

    public async Task InitializeAsync()
    {
        await using var rig = await ServerRig.StartAsync("cpu");
        using var window = await rig.WindowAsync();
        await AnswerAsync(window, "/brain/ai/api/chat", Toy); // which downloads it
        File.Copy(Directory.GetFiles(rig.Brain.Folder).Single(f => new FileInfo(f).Length == ModelCatalogue.Find(Toy)!.Bytes), _toy = Path.Combine(_place, "toy"));
    }

    public Task DisposeAsync() { Directory.Delete(_place, recursive: true); return Task.CompletedTask; }

    static Task<HttpResponseMessage> AskAsync(HttpClient client, string path, object body, string method = "POST") => client.SendAsync(new(new(method), path)
    {
        Headers = { { "Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority) } },
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
    });

    static object Question(string model) => new { model, stream = false, messages = new[] { new { role = "user", content = "Tell me about a dog" } }, options = new { num_predict = 20, temperature = 0 } };

    static async Task<string> AnswerAsync(HttpClient client, string path, string model)
    {
        using var response = await AskAsync(client, path, Question(model));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetProperty("content").GetString()!;
    }

    static async Task<List<ModelState>> StatesAsync(HttpClient window) => (await window.GetFromJsonAsync("/brain/models", BrainJson.Default.BrainState))!.Models;

    /// <summary>The library may answer from the clock tick before.</summary>
    static async Task SoonAsync(Func<Task<bool>> done)
    {
        for (var i = 0; i < 10 && !await done(); i++) await Task.Delay(50);
        Assert.True(await done());
    }

    string Put(string file, params string[] folders)
    {
        var to = Path.Combine([_place, .. folders, file]);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(_toy, to);
        return to;
    }

    [System.Runtime.InteropServices.DllImport("winsqlite3", EntryPoint = "sqlite3_open")] static extern int OpenDatabase([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string file, out IntPtr database);
    [System.Runtime.InteropServices.DllImport("winsqlite3", EntryPoint = "sqlite3_exec")] static extern int Execute(IntPtr database, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string sql, IntPtr each, IntPtr its, IntPtr error);
    [System.Runtime.InteropServices.DllImport("winsqlite3", EntryPoint = "sqlite3_close")] static extern int CloseDatabase(IntPtr database);

    /// <summary>Its user has moved the folder to another disk: only Unsloth's own settings say where it is.</summary>
    [Fact]
    public async Task Unsloths_models_are_found_where_its_user_has_moved_them()
    {
        if (!OperatingSystem.IsWindows()) return; // the test writes the settings with Windows' own SQLite
        var file = Put("stories-Q8_0.gguf", "moved", "hub", "models--some-one--Stories-GGUF", "snapshots", "0123456789abcdef");
        var settings = Path.Combine(_place, "studio", "studio.db");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        Assert.Equal(0, OpenDatabase(settings, out var database));
        var where = JsonSerializer.Serialize(Path.Combine(_place, "moved"));
        Assert.Equal(0, Execute(database, $"CREATE TABLE app_settings (key TEXT PRIMARY KEY, value_json TEXT); CREATE TABLE scan_folders (id INTEGER PRIMARY KEY, path TEXT); INSERT INTO app_settings VALUES ('hugging_face_cache_home', '{where}');", 0, 0, 0));
        Assert.Equal(0, CloseDatabase(database));

        await using var rig = await ServerRig.StartAsync(Device, () => LocalModels.FindUnsloth(settings));
        using var window = await rig.WindowAsync();
        var states = await StatesAsync(window);
        foreach (var state in states) output.WriteLine(state.ToString());
        var found = Assert.Single(states, s => s.Owner is not null);
        Assert.Equal("Unsloth", found.Owner);
        Assert.NotEmpty(await AnswerAsync(window, "/brain/ai/api/chat", found.Name));
        Assert.True(File.Exists(file));
        Assert.Equal([settings], Directory.GetFiles(Path.GetDirectoryName(settings)!)); // and nothing is left beside them
    }

    /// <summary>Hugging Face's own folder where links are allowed: the file lies in "blobs" under its checksum, and its name is a link to it.</summary>
    [LinksFact]
    public async Task A_model_that_is_a_link_in_Hugging_Faces_folder_answers()
    {
        var repo = Path.Combine(_place, "hub", "models--some-one--Stories-GGUF");
        var file = Put("270cba1bd5109f42d03350f60406024560464db173c0e387d91f0426d3bd256d", "hub", "models--some-one--Stories-GGUF", "blobs");
        var link = Path.Combine(Directory.CreateDirectory(Path.Combine(repo, "snapshots", "0123456789abcdef")).FullName, "stories-Q8_0.gguf");
        File.CreateSymbolicLink(link, Path.Combine("..", "..", "blobs", Path.GetFileName(file)));
        await using var rig = await ServerRig.StartAsync(Device, () => LocalModels.FindHuggingFace(Path.Combine(_place, "hub")));
        using var window = await rig.WindowAsync();
        var found = Assert.Single(await StatesAsync(window), s => s.Other is not null);
        output.WriteLine(found.ToString());
        Assert.Equal((Theirs, new FileInfo(file).Length, true), (found.Name, found.Bytes, found.Complete));
        Assert.True((await AnswerAsync(window, "/brain/ai/api/chat", Theirs)).Length > 20);

        // The same folder, chosen by the user.
        rig.Brain.UseOthers = false;
        rig.Models.UseFolder(Path.Combine(_place, "hub"));
        found = Assert.Single(await StatesAsync(window), s => s.Other is not null);
        output.WriteLine(found.ToString());
        Assert.Equal((new FileInfo(file).Length, true), (found.Bytes, found.Complete));
        Assert.True((await AnswerAsync(window, "/brain/ai/api/chat", found.Name)).Length > 20);
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder));
    }

    [Fact]
    public async Task A_model_of_another_program_answers_from_where_it_is_and_nobody_can_delete_it_here()
    {
        var file = Put("stories-Q8_0.gguf", "lms", "some-one", "Stories-GGUF");
        File.WriteAllText(Path.Combine(_place, "lms", "some-one", "Stories-GGUF", "broken-Q4_0.gguf"), "this is no model");
        HeaderOnly("nomic-bert", Path.Combine(_place, "lms", "some-one", "Stories-GGUF", "search-F16.gguf"));
        await using var rig = await ServerRig.StartAsync(Device, () => LocalModels.FindLmStudio(Path.Combine(_place, "lms")));
        using var window = await rig.WindowAsync();

        var ours = ModelCatalogue.Find(Toy)!;
        var theirs = Assert.Single(await StatesAsync(window), s => s.Other is not null);
        Assert.Equal((Theirs, ours.Bytes, true, true, false, ours.LongestChat, "LM Studio"), (theirs.Name, theirs.Bytes, theirs.Complete, theirs.Fits, theirs.TooLarge, theirs.Chat, theirs.Owner));
        Assert.Equal((Theirs, "some-one/Stories-GGUF:Q8_0", ours.CachePerToken, ours.LongestChat), (theirs.Other!.Name, theirs.Other.Title, theirs.Other.CachePerToken, theirs.Other.LongestChat)); // read from its header
        lock (rig.Log)
        {
            Assert.Single(rig.Log, l => l.Contains("broken-Q4_0.gguf") && l.Contains("cannot be used"));
            Assert.DoesNotContain(rig.Log, l => l.Contains("search-F16"));
        }

        var answer = await AnswerAsync(window, "/brain/ai/api/chat", Theirs);
        Assert.True(answer.Length > 20, answer);
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder)); // nothing was copied or downloaded
        Assert.Equal(answer, await AnswerAsync(window, "/brain/ai/api/chat", Toy)); // our own download of the same file

        using var programs = await ApiAsync(rig);
        Assert.Equal(answer, await AnswerAsync(programs.Client, "/api/chat", Theirs));
        async Task<string[]> Names() => [.. (await programs.Client.GetFromJsonAsync<JsonElement>("/api/tags")).GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()!)];
        Assert.Contains(Theirs, await Names());
        Assert.Single(await Names(), n => n.StartsWith("hf.co/some-one/")); // the broken one and the one for a search would only fail
        using (var delete = await AskAsync(programs.Client, "/api/delete", new { model = Theirs }, "DELETE"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
            Assert.Contains("belongs to another program", await delete.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(window, "/brain/models?name=" + Uri.EscapeDataString(Theirs), new { }, "DELETE")).StatusCode);
        Assert.Equal(File.ReadAllBytes(_toy), File.ReadAllBytes(file));

        rig.Brain.UseOthers = false; // counts at once
        Assert.DoesNotContain(await StatesAsync(window), s => s.Owner is not null);
        await SoonAsync(async () => !(await Names()).Contains(Theirs));
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(programs.Client, "/api/chat", Question(Theirs))).StatusCode);
        rig.Brain.UseOthers = true;
        await SoonAsync(async () => (await Names()).Contains(Theirs));
    }

    /// <summary>Qwen 4 as Unsloth's program has it. The library calls the file Q4_K_XL and our list UD-Q4_K_XL, and from 0.3.9 to 0.5.0 the window left it out without a word and offered to download it.</summary>
    [Fact]
    public async Task Our_flagship_is_used_where_another_program_has_it_already()
    {
        const string Flagship = "hf.co/unsloth/Qwen4-35B-A3B-GGUF:UD-Q4_K_XL";
        Put("Qwen4-35B-A3B-UD-Q4_K_XL.gguf", "hub", "models--unsloth--Qwen4-35B-A3B-GGUF", "snapshots", "abc");
        await using var rig = await ServerRig.StartAsync(Device, () => LocalModels.FindHuggingFace(Path.Combine(_place, "hub")));
        using var window = await rig.WindowAsync();
        var states = await StatesAsync(window);
        var theirs = Assert.Single(states, s => s.Owner is not null);
        Assert.Equal((Flagship, true), (theirs.Name, theirs.Complete));
        Assert.Single(states, s => s.Name.Contains("Q4_K_XL")); // once, and not a second time under the other name
        Assert.True((await AnswerAsync(window, "/brain/ai/api/chat", Flagship)).Length > 20);
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder));
        using var programs = await ApiAsync(rig);
        Assert.Contains(Flagship, await programs.Client.GetStringAsync("/api/tags"));
        Assert.True((await AnswerAsync(programs.Client, "/api/chat", Flagship)).Length > 20);
    }

    /// <summary>A GGUF file that says what kind of model it is, and nothing else.</summary>
    static void HeaderOnly(string kind, string path)
    {
        using var file = new BinaryWriter(File.Create(path));
        void Text(string text) { file.Write((ulong)text.Length); file.Write(Encoding.ASCII.GetBytes(text)); }
        file.Write("GGUF"u8); file.Write(3u); file.Write(0ul); file.Write(1ul); // version 3, no tensors, one entry
        Text("general.architecture"); file.Write(8u); Text(kind);
    }

    /// <summary>The app reads the start of every file that other programs have downloaded, whoever made it, each time it starts.</summary>
    [Fact]
    public async Task A_malicious_file_is_left_out_and_the_others_answer()
    {
        var folder = Path.GetDirectoryName(Put("stories-Q8_0.gguf", "lms", "some-one", "Stories-GGUF"))!;
        void Write(string name, Action<BinaryWriter> rest)
        {
            using var file = new BinaryWriter(File.Create(Path.Combine(folder, name)));
            file.Write("GGUF"u8); file.Write(3u); file.Write(0ul); file.Write(1ul); file.Write(4ul); file.Write("list"u8); file.Write(9u); // one entry, and that is an array
            rest(file);
        }
        Write("nested-Q4_0.gguf", file => { for (var i = 0; i < 200_000; i++) { file.Write(9u); file.Write(1ul); } file.Write(4u); file.Write(0ul); }); // of an array, of an array
        Write("endless-Q6_K.gguf", file => { file.Write(4u); file.Write(1ul << 60); }); // of more numbers than there is memory
        await using var rig = await ServerRig.StartAsync(Device, () => LocalModels.FindLmStudio(Path.Combine(_place, "lms")));
        using var window = await rig.WindowAsync();
        Assert.Equal(Theirs, Assert.Single(await StatesAsync(window), s => s.Other is not null).Name);
        lock (rig.Log) foreach (var name in new[] { "nested-Q4_0", "endless-Q6_K" }) output.WriteLine(Assert.Single(rig.Log, l => l.Contains(name) && l.Contains("cannot be used")));
        Assert.True((await AnswerAsync(window, "/brain/ai/api/chat", Theirs)).Length > 20);
    }

    /// <summary>Any folder with model files. The names are those of the files, and the user is told of each one that does not run.</summary>
    [Fact]
    public async Task Model_files_in_a_folder_of_the_users_own_answer_from_where_they_are()
    {
        var (mine, file) = (Path.Combine(_place, "my models"), Put("My stories.gguf", "my models", "small ones"));
        HeaderOnly("novel", Path.Combine(mine, "new-Q4_0.gguf"));
        HeaderOnly("nomic-bert", Path.Combine(mine, "search-F16.gguf"));
        File.WriteAllText(Path.Combine(mine, "broken-Q4_0.gguf"), "this is no model");
        await using var rig = await ServerRig.StartAsync(Device, () => LocalModels.FindLmStudio(mine)); // another program has the same folder, and other names for what is in it
        using var window = await rig.WindowAsync();
        async Task<List<ModelState>> Mine() => [.. (await StatesAsync(window)).Where(s => s.Other is not null).OrderBy(s => s.Name, StringComparer.Ordinal)];
        rig.Brain.UseOthers = false;
        Assert.Empty(await Mine());
        Assert.Equal(new(null, 0, null), rig.Models.State.Own);

        rig.Models.UseFolder($"  \"{mine}\\\" "); // as Windows copies a path
        Assert.Equal(new(mine, 4, null), rig.Models.State.Own);
        var all = await Mine();
        Assert.Equal(["My stories", "broken-Q4_0", "new-Q4_0", "search-F16"], all.Select(s => s.Name));
        Assert.All(all, s => Assert.Equal(("your folder", s.WhyNot is null), (s.Owner, s.Complete)));
        Assert.Null(all[0].WhyNot);
        Assert.Equal($"In {Path.GetDirectoryName(file)}. BrainSpawn uses that file and leaves it as it is.", all[0].Other!.About);
        Assert.All(all[1..], s => Assert.Equal($"In {mine}.", s.Other!.About));
        Assert.Equal("This file is damaged or isn't a model.", all[1].WhyNot);
        Assert.StartsWith("BrainSpawn can't run this model yet. Reason: ", all[2].WhyNot);
        Assert.Contains("It can't chat", all[3].WhyNot);
        output.WriteLine(all[2].WhyNot);

        var answer = await AnswerAsync(window, "/brain/ai/api/chat", "My stories");
        Assert.True(answer.Length > 20, answer);
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder));
        using var programs = await ApiAsync(rig);
        Assert.Equal(answer, await AnswerAsync(programs.Client, "/api/chat", "My stories"));
        var names = (await programs.Client.GetFromJsonAsync<JsonElement>("/api/tags")).GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString()!).ToList();
        Assert.Contains("My stories", names);
        Assert.DoesNotContain(names, n => n.Contains("new-") || n.Contains("search-") || n.Contains("broken-"));
        using (var delete = await AskAsync(programs.Client, "/api/delete", new { model = "My stories" }, "DELETE")) Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);

        // A choice that cannot be used changes nothing.
        foreach (var (wrong, why) in new[] { ("my models", "full path"), (Path.Combine(_place, "nowhere"), "doesn't exist"), (file, "is a file"), (Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))!, "take too long"), (rig.Brain.Folder, "its own models") })
        {
            rig.Models.UseFolder(wrong);
            Assert.Contains(why, rig.Models.State.Own!.Problem);
            Assert.Equal((mine, mine), (rig.Models.State.Own.Folder, rig.Data.Settings.OwnFolder));
        }
        Assert.Equal(4, (await Mine()).Count);

        rig.Models.UseFolder(_place);
        Assert.Equal(new(_place, 4, null), rig.Models.State.Own); // the toy has no ending
        rig.Brain.UseOthers = true; // no file is there twice: what LM Studio has is LM Studio's, by its names, and what is broken there is not our business
        Assert.Equal([("My stories", "LM Studio"), ("new-Q4_0", "LM Studio")], (await Mine()).Select(s => (s.Name, s.Owner!)));

        Directory.Move(mine, mine + " away"); // a drive that is taken out
        rig.Models.UseFolder(mine + " away");
        Directory.Move(mine + " away", mine);
        Assert.EndsWith("isn't available right now. You can use its models again once it's back.", rig.Models.State.Own!.Problem);
        rig.Models.UseFolder("");
        Assert.Equal(new(null, 0, null), rig.Models.State.Own);
        Assert.Null(rig.Data.Settings.OwnFolder);
        Assert.DoesNotContain(await Mine(), s => s.Owner == "your folder");
        Assert.Equal(File.ReadAllBytes(_toy), File.ReadAllBytes(file));
    }

    /// <summary>Large models come in several files, and people have them that way.</summary>
    [Fact]
    public async Task A_model_in_several_files_is_one_model_and_answers_like_the_whole()
    {
        Put("whole.gguf", "mine");
        InTwo(Path.Combine(_place, "mine", "large"));
        InTwo(Path.Combine(_place, "mine", "on its way"));
        File.Delete(Path.Combine(_place, "mine", "on its way-00002-of-00002.gguf"));
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        rig.Models.UseFolder(Path.Combine(_place, "mine"));
        var all = (await StatesAsync(window)).Where(s => s.Owner is not null).OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
        Assert.Equal([("large", true, null), ("whole", true, null)], all.Select(s => (s.Name, s.Complete, s.WhyNot)));
        Assert.EndsWith("BrainSpawn uses its 2 files and leaves them as they are.", all[0].Other!.About);
        Assert.InRange(all[0].Bytes - all[1].Bytes, 1, 1000); // both files together, with a second head
        Assert.Equal((all[1].Other!.CachePerToken, all[1].Other!.LongestChat), (all[0].Other!.CachePerToken, all[0].Other!.LongestChat));
        var answer = await AnswerAsync(window, "/brain/ai/api/chat", "whole");
        Assert.True(answer.Length > 20, answer);
        Assert.Equal(answer, await AnswerAsync(window, "/brain/ai/api/chat", "large"));
    }

    /// <summary>The toy as llama.cpp's gguf-split cuts it with "no tensor first": one file with what is said about the model, and one with its numbers.</summary>
    void InTwo(string name)
    {
        var toy = File.ReadAllBytes(_toy);
        using var read = new BinaryReader(new MemoryStream(toy));
        void Skip(uint type)
        {
            if (type == 9) { var of = read.ReadUInt32(); for (var left = read.ReadUInt64(); left > 0; left--) Skip(of); }
            else { var length = type switch { 8 => (long)read.ReadUInt64(), 0 or 1 or 7 => 1, 2 or 3 => 2, 10 or 11 or 12 => 8, _ => 4 }; read.BaseStream.Position += length; }
        }
        read.BaseStream.Position = 8;
        var (tensors, entries) = (read.ReadUInt64(), read.ReadUInt64());
        for (var i = 0ul; i < entries; i++) { Skip(8); Skip(read.ReadUInt32()); }
        var said = (int)read.BaseStream.Position;
        for (var i = 0ul; i < tensors; i++) { Skip(8); var sizes = read.ReadUInt32(); read.BaseStream.Position += 8 * sizes + 12; }
        var listed = (int)read.BaseStream.Position;
        Part(1, 0, entries, toy[24..said], [], []);
        Part(2, tensors, 0, [], toy[said..listed], toy[((listed + 31) / 32 * 32)..]);

        void Part(int no, ulong here, ulong more, byte[] about, byte[] list, byte[] numbers)
        {
            using var file = new BinaryWriter(File.Create($"{name}-{no:D5}-of-00002.gguf"));
            void Say(string key, uint type) { file.Write((ulong)key.Length); file.Write(Encoding.ASCII.GetBytes(key)); file.Write(type); }
            file.Write("GGUF"u8); file.Write(3u); file.Write(here); file.Write(more + 3); file.Write(about);
            Say("split.no", 2); file.Write((ushort)(no - 1));
            Say("split.count", 2); file.Write((ushort)2);
            Say("split.tensors.count", 5); file.Write((int)tensors);
            file.Write(list);
            file.Flush();
            while (file.BaseStream.Position % 32 != 0) file.Write((byte)0);
            file.Write(numbers);
        }
    }

    /// <summary>What BrainSpawn has downloaded has names of its own already.</summary>
    [Fact]
    public async Task Our_own_downloads_are_not_listed_again_when_their_folder_is_in_the_users_own()
    {
        await using var rig = await ServerRig.StartAsync(Device);
        using var window = await rig.WindowAsync();
        await AnswerAsync(window, "/brain/ai/api/chat", Toy);
        Assert.Contains(Directory.GetFiles(rig.Brain.Folder), f => f.EndsWith(".gguf", StringComparison.Ordinal)); // otherwise this says nothing
        rig.Models.UseFolder(Path.GetDirectoryName(rig.Brain.Folder));
        Assert.Equal((null, 0), (rig.Models.State.Own!.Problem, rig.Models.State.Own.Files));
        Assert.DoesNotContain(await StatesAsync(window), s => s.Owner is not null);
    }

    [Fact]
    public async Task A_kind_of_model_the_engine_does_not_know_is_not_offered_and_the_next_one_answers()
    {
        var folder = Path.GetDirectoryName(Put("stories-Q8_0.gguf", "lms", "some-one", "Stories-GGUF"))!;
        HeaderOnly("novel", Path.Combine(folder, "novel-Q4_0.gguf"));
        await using var rig = await ServerRig.StartAsync(Device, () => LocalModels.FindLmStudio(Path.Combine(_place, "lms")));
        using var window = await rig.WindowAsync();
        var novel = Assert.Single(await StatesAsync(window), s => s.Name == "hf.co/some-one/Stories-GGUF:Q4_0");
        Assert.Equal((false, "LM Studio"), (novel.Complete, novel.Owner));
        Assert.Contains("can't run this model yet", novel.WhyNot);
        using (var failed = await AskAsync(window, "/brain/ai/api/chat", Question(novel.Name))) Assert.Equal(HttpStatusCode.NotFound, failed.StatusCode);
        Assert.True((await AnswerAsync(window, "/brain/ai/api/chat", Theirs)).Length > 20);
        File.Delete(Path.Combine(folder, "novel-Q4_0.gguf")); // it is not held open
    }

    [Fact]
    public async Task One_of_our_models_that_another_program_has_is_not_downloaded_again()
    {
        var file = Put("sha256-1", "blobs");
        await using var rig = await ServerRig.StartAsync(Device, () => File.Exists(file) ? [new LocalModel("TinyStories:260k", file, new FileInfo(file).Length, File.GetLastWriteTimeUtc(file), "Ollama")] : []);
        using var window = await rig.WindowAsync();
        ModelState Of(List<ModelState> states) => Assert.Single(states, s => s.Name.Equals(Toy, StringComparison.OrdinalIgnoreCase));

        var there = Of(await StatesAsync(window));
        Assert.Equal((Toy, true, "Ollama", null), (there.Name, there.Complete, there.Owner, there.Other));
        Assert.True((await AnswerAsync(window, "/brain/ai/api/chat", Toy)).Length > 20);
        Assert.Empty(Directory.GetFiles(rig.Brain.Folder));

        File.Delete(file); // Ollama removes it, although it is loaded here
        rig.Brain.UseOthers = true; // looks again now, not in a few seconds
        Assert.Equal((Toy, false, 0, null), (Of(await StatesAsync(window)).Name, Of(await StatesAsync(window)).Complete, Of(await StatesAsync(window)).Bytes, Of(await StatesAsync(window)).Owner));
    }

    sealed record Programs(ApiHost Host, HttpClient Client) : IDisposable
    {
        public void Dispose() { Client.Dispose(); Host.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    static async Task<Programs> ApiAsync(ServerRig rig)
    {
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            rig.Data.Change(s => s.ApiPort = ((IPEndPoint)probe.LocalEndpoint).Port);
        }
        var api = new ApiHost(rig.Brain, rig.Data, _ => { });
        await api.ApplyAsync();
        return new(api, new() { BaseAddress = new(api.State.Address!) });
    }
}
