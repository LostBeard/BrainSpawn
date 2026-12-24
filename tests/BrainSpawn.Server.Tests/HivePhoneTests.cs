using System.Diagnostics;
using System.Text.Json;
using BrainSpawn.Hive;
using BrainSpawn.TestTools;
using SpawnDev.SpawnJS.Cryptography;
using SpawnDev.Swarm.Identity;
using Xunit.Abstractions;

namespace BrainSpawn.Server.Tests;

/// <summary>What M3 is for: a real phone, in another network, with the real hub between it and this computer.</summary>
public sealed class HivePhoneTests(ITestOutputHelper output)
{
    [PhoneFact]
    public async Task A_real_phone_chats_with_a_model_here_and_lends_its_own()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "BrainSpawn.slnx"))) root = root.Parent;
        var folder = Path.Combine(Path.GetTempPath(), "brainspawn-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "data"));
        File.WriteAllText(Path.Combine(folder, "data", "settings.json"), JsonSerializer.Serialize(new { modelsFolder = ModelsFactAttribute.Folder }));
        var data = new DataFolder(Path.Combine(folder, "data"));
        var clock = Stopwatch.StartNew();
        void Write(string line) { lock (output) output.WriteLine($"{clock.Elapsed.TotalSeconds:0.0} s {line}"); }
        await using var site = await LocalHub.StartAsync(Path.Combine(root.FullName, "artifacts", "web", "wwwroot")); // only for its files: the hub is the real one
        var models = new ModelsHost(data, Write, Environment.GetEnvironmentVariable("BRAINSPAWN_DEVICE") is { Length: > 0 } chip ? chip : null, () => []);
        var hive = HiveHost.Create(data, models.Brain, Write);
        try
        {
            await hive.BeginAsync("The PC");
            var port = new Uri(site.Site).Port;
            await using var phone = await RealPhone.StartAsync(port);
            Write("the phone is there: " + PhoneFactAttribute.Phone);
            await hive.InviteAsync();
            var link = hive.State.Invite!.Link;
            await phone.OpenAsync($"http://localhost:{port}/{link[link.IndexOf('#')..]}");
            await phone.TextAsync("#join", _ => true, 180);
            var facts = (await phone.RunAsync("return (async () => { const a = await navigator.gpu?.requestAdapter(); return navigator.userAgent + ' | WebGPU: ' + (a ? a.info.vendor + ' ' + a.info.architecture : 'none') + ' | memory: ' + navigator.deviceMemory + ' GB'; })()")).GetString()!;
            Write("the app has started: " + facts);
            await phone.ShotAsync("hive-real-phone-join");
            await phone.FillAsync("#join #my-name", "The phone");
            await phone.ClickAsync("#join-go");
            var code = await phone.TextAsync("#join-code", t => t.Length == 7, 90);
            Assert.Equal(hive.State.Invite?.Code, code.Replace(" ", ""));
            await hive.AnswerAsync(true);
            await phone.TextAsync("#devices [data-device='The PC']", t => t.Contains("Connected"), 90);
            Write("in the hive: " + (await phone.TextAsync("#devices", _ => true)).ReplaceLineEndings(" | "));
            await phone.ShotAsync("hive-real-phone-in");

            async Task<string> AskAsync(string model, string question, bool download)
            {
                await phone.RunAsync("location.hash = '#/'");
                await phone.TextAsync("#model", t => t.Contains(model));
                await phone.RunAsync("const s = document.querySelector('#model'); s.value = [...s.options].find(o => o.text.trim() === arguments[0]).value; s.dispatchEvent(new Event('change', { bubbles: true }));", model);
                await phone.FillAsync("#composer", question);
                var before = (await phone.RunAsync("return document.querySelectorAll('.message.assistant .prose').length")).GetInt32();
                await phone.TextAsync("#send:not([disabled])", _ => true);
                await phone.ClickAsync("#send");
                if (download) { await phone.TextAsync("#agree", _ => true); await phone.ClickAsync("#agree"); }
                await phone.TextAsync("#again", _ => true, 240);
                Assert.Equal(before + 1, (await phone.RunAsync("return document.querySelectorAll('.message.assistant .prose').length")).GetInt32());
                return (await phone.RunAsync("return [...document.querySelectorAll('.message.assistant')].pop().innerText")).GetString()!.ReplaceLineEndings(" | ");
            }

            var answer = await AskAsync("Qwen3 0.6B on The PC", "What is the capital of France? Answer with one word.", false);
            Write("the phone asked the PC: " + answer);
            Assert.Contains("Paris", answer);
            await phone.ShotAsync("hive-real-phone-answer");

            Write(JsonSerializer.Serialize(hive.State.Devices.Select(d => new { d.Name, d.Here, d.Relayed })));
            if (facts.Contains("WebGPU: none")) return; // an older phone has nothing to lend: the PC's models are all it can use, and that is what the hive is for

            // And its own model, for the PC.
            Write("on the phone itself: " + await AskAsync("Story toy", "Tell me about a dog", true));
            var there = await UntilAsync(() => hive.State.Devices.Find(d => d is { Name: "The phone", Offer.Models.Count: > 0 }), "a model on the phone");
            var story = new System.Text.StringBuilder();
            await hive.AskAsync(there.Id, "POST", "/api/chat", """{"model":"tinystories:260k","messages":[{"role":"user","content":"Tell me about a bird"}],"options":{"num_predict":60}}""", line =>
            {
                using var json = JsonDocument.Parse(line);
                story.Append(json.RootElement.TryGetProperty("error", out var error) ? "ERROR " + error : json.RootElement.GetProperty("message").GetProperty("content").GetString());
            }, default);
            Write("the PC asked the phone: " + story.ToString().ReplaceLineEndings(" | "));
            Assert.DoesNotContain("ERROR", story.ToString());
            Assert.True(story.Length > 20);
        }
        finally
        {
            await hive.DisposeAsync();
            await models.DisposeAsync();
            await SwarmKey.DeleteAsync(new DotNetCrypto(), HiveHost.KeyFor(data.Path));
            Directory.Delete(folder, recursive: true);
        }

        static async Task<T> UntilAsync<T>(Func<T?> look, string what) where T : class
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed.TotalSeconds < 60) { if (look() is { } found) return found; await Task.Delay(300); }
            throw new TimeoutException(what + " did not appear.");
        }
    }
}
