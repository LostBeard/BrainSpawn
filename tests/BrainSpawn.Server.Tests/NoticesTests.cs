using System.Text.Json;
using Xunit;

namespace BrainSpawn.Server.Tests;

/// <summary>Everybody whose work goes along is named, with the terms of it.</summary>
public sealed class NoticesTests
{
    static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Theory]
    [InlineData("BrainSpawn.Desktop")]
    [InlineData("BrainSpawn.Web")]
    public void Every_package_is_in_the_notices(string project)
    {
        var named = File.ReadAllLines(Path.Combine(Root, "src", "BrainSpawn.Web", "wwwroot", "THIRD-PARTY-NOTICES.txt")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var assets = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "src", project, "obj", "project.assets.json")));
        var packages = assets.RootElement.GetProperty("libraries").EnumerateObject().Where(l => l.Value.GetProperty("type").GetString() == "package").Select(l => l.Name.Split('/')[0]).ToList();
        Assert.NotEmpty(packages);
        var missing = packages.Where(p => !named.Contains(p)).ToList();
        Assert.True(missing.Count == 0, $"Not in THIRD-PARTY-NOTICES.txt: {string.Join(", ", missing)}. Run: dotnet run --project tools/Notices");
    }
}
