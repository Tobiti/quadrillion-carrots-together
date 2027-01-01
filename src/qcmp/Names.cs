using System.Reflection;

namespace Qcmp;

/// <summary>
/// Since the December 2026 expansion the game ships with most of its method names (and some class names) scrambled.
/// The mod keeps asking for speaking names; names.txt says what the current build calls them, and what each method takes
/// and returns. Fields, Unity messages and most class names are unchanged. The scrambled names are others in every build:
/// after a game update harness/names/adapt.py makes names.txt again (docs/DEVELOPING.md, "When the game is updated").
/// </summary>
internal static class Names
{
    private static readonly Dictionary<string, string> Classes = new(), ClassesBack = new();
    private static readonly Dictionary<(string klass, string method), List<(string Name, string Signature, string[] Types)>> Methods = new();

    /// <summary>Returns the build of the game that the names are for (Il2Cpp.BuildStamp).</summary>
    public static uint Load()
    {
        uint build = 0;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("names.txt")
                      ?? throw new InvalidOperationException("names.txt is missing from the mod");
        using var r = new StreamReader(s);
        while (r.ReadLine() is { } line)
        {
            var p = line.Split(' ');
            if (p[0] == "b") build = Convert.ToUInt32(p[1], 16);
            else if (p[0] == "c") { Classes[p[1]] = p[2]; ClassesBack[p[2]] = p[1]; }
            else if (p[0] == "m")
            {
                if (!Methods.TryGetValue((p[1], p[2]), out var list)) Methods[(p[1], p[2])] = list = new();
                list.Add((p[3], p[4], p[4][(p[4].IndexOf('(') + 1)..^1].Split(';', StringSplitOptions.RemoveEmptyEntries)));
            }
        }
        Log.Info($"names: {Classes.Count} classes, {Methods.Count} methods");
        return build;
    }

    /// <summary>For the tests, as if an update had changed the game. QCMP_SPOIL=Class.name=other,...: whoever asks for that method or field of
    /// the class gets the other one, or none if there is no such.</summary>
    public static readonly Dictionary<string, string> Spoiled = (Environment.GetEnvironmentVariable("QCMP_SPOIL") ?? "")
        .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split('=')).ToDictionary(s => s[0], s => s[^1]);

    /// <summary>What this build calls a class ("Namespace.Name"), or null if the table doesn't rename it.</summary>
    public static string? Class(string fullName) => Classes.GetValueOrDefault(fullName);

    /// <summary>The same for one inside another, which is given as this build has it.</summary>
    public static string? Nested(string outer, string name) =>
        Class(ClassesBack.GetValueOrDefault(outer, outer) + "/" + name) is { } now ? now[(now.LastIndexOf('/') + 1)..] : null;

    /// <summary>The real short name of a class of this build.</summary>
    public static string RealClassName(string ns, string name) =>
        ClassesBack.TryGetValue(ns + "." + name, out var real) ? real[(real.LastIndexOf('.') + 1)..] : name;

    /// <summary>What this build calls a method with this many parameters (as they are now), or null.</summary>
    public static string? Method(string klass, string name, int argc)
    {
        if (Methods.TryGetValue((klass, name), out var list))
            foreach (var (n, _, types) in list) if (types.Length == argc) return n;
        return null;
    }

    public static string? Method(string klass, string name, string[] paramTypes)
    {
        if (Methods.TryGetValue((klass, name), out var list))
            foreach (var (n, _, types) in list) if (types.SequenceEqual(paramTypes)) return n;
        return null;
    }

    /// <summary>What a method with this many parameters may take and return, "System.Single(System.Int32;System.Boolean)":
    /// what the mod's code is written for. Empty if the table doesn't know it.</summary>
    public static IEnumerable<string> Signatures(string klass, string name, int argc) =>
        Methods.TryGetValue((klass, name), out var list) ? list.Where(m => m.Types.Length == argc).Select(m => m.Signature) : [];
}
