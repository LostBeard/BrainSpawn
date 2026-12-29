using System.Text.Json;
using BrainSpawn.Brain;

namespace BrainSpawn.Server.Tests;

/// <summary>Models that a user added and that are on our own list today.</summary>
public sealed class AddedModelsTests
{
    [Fact]
    public async Task One_that_has_come_onto_our_list_is_there_once_and_is_known_by_its_old_name()
    {
        const string Repo = "unsloth/Qwen4-35B-A3B-GGUF", File4 = "UD-Q4_K_XL/Qwen4-35B-A3B-UD-Q4_K_XL-00001-of-00002.gguf";
        var folder = Directory.CreateTempSubdirectory("brainspawn-added-").FullName;
        try
        {
            var file = Path.Combine(folder, "added.json");
            ModelInfo[] added = [new($"hf.co/{Repo}:Q4_K_XL", "Old", "", 1, Repo, File4, 1), new($"hf.co/{Repo}:another", "Same file", "", 1, Repo, File4, 1), new("hf.co/someone/other-GGUF:Q4_K_M", "Other", "", 1, "someone/other-GGUF", "other-Q4_K_M.gguf", 1)];
            await System.IO.File.WriteAllTextAsync(file, JsonSerializer.Serialize([.. added], BrainJson.Default.ListModelInfo));
            await using var brain = new NativeBrain(Path.Combine(folder, "models"), _ => { }, "cpu", () => [], file);
            Assert.Equal([$"hf.co/{Repo}:UD-Q2_K_XL", $"hf.co/{Repo}:UD-Q4_K_XL"], brain.Names.Where(n => n.Contains(Repo)).Order());
            Assert.Contains("hf.co/someone/other-GGUF:Q4_K_M", brain.Names);
            Assert.Equal($"hf.co/{Repo}:UD-Q4_K_XL", brain.Known($"hf.co/{Repo}:Q4_K_XL")?.Name);
            Assert.DoesNotContain("another", await System.IO.File.ReadAllTextAsync(file)); // it does not come back with the next start
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
