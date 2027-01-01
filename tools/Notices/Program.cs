using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Makes src/BrainSpawn.Web/wwwroot/THIRD-PARTY-NOTICES.txt, which the page shows and the installer carries: the licence of every package that goes
// along, direct or not, of .NET, and of what lies in wwwroot. After a build, when a package is new:
//   dotnet run --project tools/Notices
// A package that has its licence inside is done: that text counts, whatever its label says. For one that only names it, its text has to be put into texts/<package>.txt, from its own repository:
// with "MIT" alone nobody is named, and the licence wants just that. NoticesTests fails as long as a package is missing in the file.

var root = Path.GetFullPath(Path.Combine(Here(), "..", ".."));
var (texts, missing) = (new Dictionary<string, (string Text, SortedSet<string> Of)>(), new List<string>());

foreach (var project in (string[])["BrainSpawn.Desktop", "BrainSpawn.Web"])
{
    using var assets = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src", project, "obj", "project.assets.json")));
    var folder = assets.RootElement.GetProperty("packageFolders").EnumerateObject().First().Name;
    foreach (var package in assets.RootElement.GetProperty("libraries").EnumerateObject().Where(l => l.Value.GetProperty("type").GetString() == "package"))
    {
        var (name, place) = (package.Name.Split('/')[0], Path.Combine(folder, package.Value.GetProperty("path").GetString()!));
        var files = package.Value.GetProperty("files").EnumerateArray().Select(f => f.GetString()!).ToList();
        var spec = File.ReadAllText(Path.Combine(place, files.First(f => f.EndsWith(".nuspec", StringComparison.Ordinal))));
        var inside = files.Where(f => Notice().IsMatch(Path.GetFileName(f))).ToList();
        var own = Path.Combine(Here(), "texts", name + ".txt");
        if (Regex.Match(spec, "<license type=\"file\">([^<]+)") is { Success: true } file) { Add(File.ReadAllText(Path.Combine(place, file.Groups[1].Value)), name); inside.Remove(file.Groups[1].Value); }
        else if (inside.Find(f => Path.GetFileName(f).StartsWith("LICEN", StringComparison.OrdinalIgnoreCase)) is { } text) { Add(File.ReadAllText(Path.Combine(place, text)), name); inside.Remove(text); }
        else if (File.Exists(own)) Add(File.ReadAllText(own), name);
        else if (Regex.IsMatch(spec, "<copyright>© Microsoft Corporation") && spec.Contains("\"expression\">MIT<")) Add(File.ReadAllText(Path.Combine(Here(), "texts", ".NET.txt")), name);
        else missing.Add(name);
        foreach (var more in inside) Add(File.ReadAllText(Path.Combine(place, more)), name);
    }
}
foreach (var file in Directory.GetFiles(Path.Combine(Here(), "texts"), ".NET*.txt")) Add(File.ReadAllText(file), ".NET");
foreach (var (name, file) in new[] { ("Python", "python/LICENSE.txt"), ("PDF.js", "pdfjs/LICENSE"), ("three.js", "three/LICENSE") }) Add(File.ReadAllText(Path.Combine(root, "src", "BrainSpawn.Web", "wwwroot", file)), name);
if (missing.Count > 0) { Console.Error.WriteLine($"No licence text for {string.Join(", ", missing.Distinct())}: put it into tools/Notices/texts/<package>.txt, from the package's own repository."); return 1; }

var made = new StringBuilder("BrainSpawn is made with the work of others. This is what it contains, and the terms it comes with.\nAI models are not part of it: each has its own license, which the Models page shows.\n");
foreach (var (text, of) in texts.Values.OrderBy(t => t.Of.Min, StringComparer.OrdinalIgnoreCase)) made.Append($"\n{new string('=', 100)}\n{string.Join("\n", of)}\n{new string('=', 100)}\n\n{text}\n");
var to = Path.Combine(root, "src", "BrainSpawn.Web", "wwwroot", "THIRD-PARTY-NOTICES.txt");
File.WriteAllText(to, made.ToString());
Console.WriteLine($"{texts.Values.SelectMany(t => t.Of).Distinct().Count()} names, {texts.Count} texts, {new FileInfo(to).Length / 1000} KB: {to}");
return 0;

// The same text only once, under the names of all that have it.
void Add(string text, string name)
{
    text = text.Replace("\r\n", "\n").Trim('\uFEFF', '\n', ' ');
    var same = Regex.Replace(text, @"\s+", " ");
    if (!texts.TryGetValue(same, out var found)) texts[same] = found = (text, new(StringComparer.OrdinalIgnoreCase));
    found.Of.Add(name);
}

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

partial class Program { [GeneratedRegex("^(licen[cs]e|notice|third-party|copying)", RegexOptions.IgnoreCase)] private static partial Regex Notice(); }
