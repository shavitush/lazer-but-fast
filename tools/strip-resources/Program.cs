using Mono.Cecil;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: strip-resources <input-osu.Game.Resources.dll> <output-dll>");
    return 2;
}

string[] forbiddenPrefixes =
[
    "osu.Game.Resources.Fonts.Torus.",
    "osu.Game.Resources.Fonts.Torus_Alternate.",
    "osu.Game.Resources.Fonts.Venera.",
];

string[] forbiddenExact =
[
    "osu.Game.Resources.Textures.Icons.Logo.png",
    "osu.Game.Resources.Textures.Intro.Triangles.logo-background.png",
    "osu.Game.Resources.Textures.Intro.Triangles.logo-highlight.png",
    "osu.Game.Resources.Textures.Menu.logo.png",
];

var missing = forbiddenPrefixes.Concat(forbiddenExact).ToHashSet(StringComparer.Ordinal);

using var assembly = AssemblyDefinition.ReadAssembly(args[0], new ReaderParameters { InMemory = true });
var resources = assembly.MainModule.Resources;
int originalCount = resources.Count;

for (int i = resources.Count - 1; i >= 0; i--)
{
    string name = resources[i].Name;
    string? prefix = Array.Find(forbiddenPrefixes, p => name.StartsWith(p, StringComparison.Ordinal));
    if (prefix is null && !forbiddenExact.Contains(name))
        continue;

    missing.Remove(prefix ?? name);
    resources.RemoveAt(i);
}

if (missing.Count > 0)
{
    Console.Error.WriteLine($"ERROR: expected resource pattern did not match: {missing.First()}");
    return 1;
}

string? outDir = Path.GetDirectoryName(Path.GetFullPath(args[1]));
if (!string.IsNullOrEmpty(outDir))
    Directory.CreateDirectory(outDir);

assembly.Write(args[1]);
Console.WriteLine($"Stripped {originalCount - resources.Count} resources -> {args[1]} ({resources.Count} remaining)");
return 0;
