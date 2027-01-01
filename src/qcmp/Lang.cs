using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The mod's texts in the player's language. The code has them in English; lang/CODE.json gives each one in another
/// language, and what isn't there stays English. harness/langcheck.py compares the files with the code. No game calls here.
/// </summary>
internal static class Lang
{
    private static Dictionary<string, string>? _texts;

    public static string Code { get; private set; } = "en";
    /// <summary>Goes up when the language changes: texts that are written once have to be written again.</summary>
    public static int Revision { get; private set; }

    /// <summary>For the tests: this language, whatever the game's is ("": the game's). They can change it ("tune").</summary>
    public static string Fixed = Environment.GetEnvironmentVariable("QCMP_LANG") ?? "";

    public static string Tr(string english) => _texts?.GetValueOrDefault(english) ?? english;

    /// <summary>For a text with values in it: Trf($"Join {name}") looks for "Join {0}".</summary>
    public static string Trf(FormattableString text) => string.Format(CultureInfo.InvariantCulture, Tr(text.Format), text.GetArguments());

    /// <summary>A language of the game ("fr", "pt-BR"...), or of Windows.</summary>
    public static void Use(string code)
    {
        if (Fixed.Length > 0) code = Fixed;
        if (code == Code) return;
        Code = code;
        _texts = Read(code.ToLowerInvariant()) ?? Read(code.ToLowerInvariant().Split('-')[0]);
        Revision++;
    }

    /// <summary>Where there is no game to ask (the setup, and the messages that the mod didn't start).</summary>
    public static unsafe void UseWindows()
    {
        var name = stackalloc char[85];
        int n = LCIDToLocaleName(GetUserDefaultUILanguage(), name, 85, 0); // with the zero at its end
        if (n > 1) Use(new string(name, 0, n - 1));
    }

    [DllImport("kernel32")] private static extern ushort GetUserDefaultUILanguage();
    [DllImport("kernel32")] private static extern unsafe int LCIDToLocaleName(uint id, char* name, int size, uint flags);

    private static Dictionary<string, string>? Read(string code)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"lang.{code}.json");
        if (s == null) return null;
        using var json = JsonDocument.Parse(s);
        return json.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
    }
}
