using System.Globalization;
using System.Text;

namespace Qcmp;

/// <summary>A setting on the panel's Options pages: its key in qcmp.ini, range, default, and the values clicking steps
/// through. Multipliers can be any number in the range, the others are whole numbers (0..1: off, on).</summary>
internal sealed record Option(string Key, string Label, bool Multiplier, float Min, float Max, float Default, float[] Steps)
{
    public const int Tweaks = 0, Coins = 1, Prices = 2, ToolDamage = 3, Toughness = 4, PlayerSpeed = 5, RobotSpeed = 6,
        MaxPlayers = 7, BossPlayers = 8, NameTags = 9, Chat = 10, Emotes = 11, OwnBody = 12, UpdateCheck = 13, FriendsMayHost = 14;
    /// <summary>The options that follow the host, and only count while Tweaks is on.</summary>
    public const int FirstGameplay = Coins, LastGameplay = RobotSpeed;

    private static readonly float[] Amounts = [0.5f, 0.75f, 1, 1.5f, 2, 3, 5], Speeds = [0.5f, 0.75f, 1, 1.25f, 1.5f, 2, 3], OffOn = [0, 1];

    public static readonly Option[] All =
    [
        new("tweaks", "Gameplay options", false, 0, 1, 0, OffOn),
        new("coin_multiplier", "Coins earned", true, 0.1f, 10, 1, Amounts),
        new("price_multiplier", "Prices", true, 0.1f, 10, 1, Amounts),
        new("tool_damage", "Tool damage", true, 0.1f, 10, 1, Amounts),
        new("creature_toughness", "Mandragora toughness", true, 0.1f, 10, 1, Amounts),
        new("player_speed", "Player speed", true, 0.5f, 3, 1, Speeds),
        new("robot_speed", "Robot speed", true, 0.5f, 3, 1, Speeds),
        new("max_players", "Players at most", false, 2, 17, 17, [2, 3, 4, 6, 8, 12, 17]),
        new("boss_players", "Players the boss counts", false, 1, 17, 17, [1, 2, 3, 4, 5, 6, 8, 17]),
        new("name_tags", "Names above players", false, 0, 1, 1, OffOn),
        new("chat", "Chat", false, 0, 1, 1, OffOn),
        new("emotes", "Emotes and interactions", false, 0, 1, 1, OffOn),
        new("own_body", "See your own body", false, 0, 1, 1, OffOn),
        new("update_check", "Look for updates", false, 0, 1, 1, OffOn),
        new("friends_may_host", "Friends may go on hosting", false, 0, 1, 0, OffOn),
    ];

    /// <summary>Values for Tweaks to LastGameplay, in that order. Normal is the game as it is.</summary>
    public static readonly (string Name, float[] Values)[] Presets =
    [
        ("Easy", [1, 1.5f, 0.75f, 1.5f, 0.75f, 1.25f, 1.25f]),
        ("Normal", Defaults()[..(LastGameplay + 1)]),
        ("Hard", [1, 0.75f, 1.5f, 0.75f, 1.5f, 1, 0.75f]),
    ];

    public static float[] Defaults() => All.Select(o => o.Default).ToArray();

    public bool InRange(float v) => v >= Min && v <= Max && (Multiplier || v == MathF.Floor(v));
    public bool TryParse(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && InRange(v);
    /// <summary>As written in qcmp.ini: always with a point, whatever the PC's language.</summary>
    public static string Text(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    public string Show(float v) => Multiplier ? "x" + Text(v) : Max == 1 ? v != 0 ? Tr("on") : Tr("off") : Text(v);
}

/// <summary>Settings from QCMP\qcmp.ini, overridable by QCMP_* environment variables (used by the test harness).</summary>
internal sealed class Config
{
    public string Role = "steam";        // off | steam (in-game menu) | host | client (plain UDP)
    public string HostAddress = "127.0.0.1";
    public int Port = 1234;              // UDP game port (host listens here)
    public string Password = "";          // of the games hosted over UDP; role = client answers with it
    public int ControlPort = 0;           // TCP JSON control port on 127.0.0.1, 0 = disabled
    public string Name = Environment.UserName;
    public bool NameSet;                  // name given in the ini/env (else Steam mode uses the Steam name)
    public int SendRateHz = 20;
    public string Tag = "game";           // used in log file names
    public string SaveDir = "";           // redirect the game's save files here (testing), "" = default
    public bool SaveDirSet;               // save_dir given: a copy of the game for tests, which never goes back to the normal saves
    public bool SaveAll;                  // every save file goes there (else only the world, as for clients)
    public bool AutoJoin = true;          // client: load the host's world from the main menu
    public int WindowWidth, WindowHeight; // force windowed mode at this size (testing), 0 = leave alone
    public bool SkipIntro;                // a new game starts without its intro
    public int TimeoutSec = 15;           // silence after which another player (or the host) counts as gone
    public int HoldSec = 120;             // how long the place of one who was in the world is kept all the same, 0 = not at all
    public float[] Options = Option.Defaults(); // the panel's Options, in the order of Option.All
    public int EmoteKey = 'B';          // the key that opens the emote wheel, as a virtual-key code
    public int PingKey = PingMark.MiddleButton; // the key or mouse button that points at a place
    public int EmoteButton;             // the same on a controller: which of EmoteButtons, -1 = none
    public string Look = "";              // how this player's animal is dressed (Wardrobe.Text), "" = never chosen
    public string Warning = "";           // a problem with the settings, logged at startup

    public static Config Load(string dir)
    {
        var c = new Config();
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ini = Path.Combine(dir, "qcmp.ini");
        if (File.Exists(ini))
        {
            foreach (var line in File.ReadAllLines(ini))
                if (ParseLine(line) is var (key, from, to)) values[key] = line[from..to];
        }
        foreach (var key in new[] { "role", "host", "port", "control_port", "name", "send_rate", "tag", "window", "save_dir", "join", "timeout", "hold", "save_all", "emote_key", "emote_button", "ping_key", "look", "skip_intro", "password" }
                     .Concat(Option.All.Select(o => o.Key)))
        {
            var env = Environment.GetEnvironmentVariable("QCMP_" + key.ToUpperInvariant());
            if (!string.IsNullOrEmpty(env)) values[key] = env;
        }
        if (values.TryGetValue("role", out var v)) c.Role = v.ToLowerInvariant();
        void Warn(string what) => c.Warning += (c.Warning.Length > 0 ? "; " : "") + what;
        if (c.Role is not ("off" or "steam" or "host" or "client"))
        {
            Warn($"unknown role '{c.Role}' in qcmp.ini (use steam, host, client or off): using steam");
            c.Role = "steam";
        }
        if (values.TryGetValue("host", out v)) c.HostAddress = v;
        if (values.TryGetValue("port", out v) && int.TryParse(v, out var i) && i is > 0 and < 65536) c.Port = i;
        if (values.TryGetValue("password", out v))
        {
            c.Password = v;
            if (v.Length > Chat.FieldMax) Warn($"password in qcmp.ini: friends can only type {Chat.FieldMax} characters");
        }
        if (values.TryGetValue("control_port", out v) && int.TryParse(v, out i)) c.ControlPort = i;
        if (values.TryGetValue("name", out v) && v.Length > 0) { c.Name = v; c.NameSet = true; }
        if (values.TryGetValue("send_rate", out v) && int.TryParse(v, out i) && i > 0) c.SendRateHz = i;
        if (values.TryGetValue("tag", out v)) c.Tag = v;
        if (values.TryGetValue("timeout", out v) && int.TryParse(v, out i) && i >= 2) c.TimeoutSec = i;
        if (values.TryGetValue("hold", out v) && int.TryParse(v, out i) && i >= 0) c.HoldSec = Math.Min(i, 600);
        if (values.TryGetValue("save_dir", out v) && v.Length > 0) { c.SaveDir = v; c.SaveDirSet = c.SaveAll = true; }
        // save_all = 0: save_dir only takes the world (as for a client in a friend's world); used by the tests.
        if (values.TryGetValue("save_all", out v) && v is "0" or "off" or "false") c.SaveAll = false;
        if (values.TryGetValue("emote_key", out v) && v.Length > 0)
        {
            if (KeyOf(v) is var key && key != 0) c.EmoteKey = key;
            else Warn($"emote_key = '{v}' in qcmp.ini isn't a letter, a digit or F1 to F12 (but F10): using {KeyName(c.EmoteKey)}");
        }
        if (values.TryGetValue("emote_button", out v) && v.Length > 0)
        {
            c.EmoteButton = Array.IndexOf(EmoteButtons, v.ToLowerInvariant());
            if (c.EmoteButton < 0 && !v.Equals(NoButton, StringComparison.OrdinalIgnoreCase))
            {
                c.EmoteButton = 0;
                Warn($"emote_button = '{v}' in qcmp.ini isn't {string.Join(", ", EmoteButtons)} or {NoButton}: using {EmoteButtons[0]}");
            }
        }
        if (values.TryGetValue("ping_key", out v) && v.Length > 0)
        {
            if (PointKeyOf(v) is var key && key != 0) c.PingKey = key;
            else Warn($"ping_key = '{v}' in qcmp.ini isn't a letter, a digit, F1 to F12 (but F10), {string.Join(", ", MouseButtons)}: using {KeyName(c.PingKey)}");
        }
        if (c.PingKey == c.EmoteKey)
        {
            c.PingKey = PingMark.MiddleButton;
            Warn($"ping_key in qcmp.ini is the emote_key too: using {KeyName(c.PingKey)}");
        }
        if (values.TryGetValue("look", out v)) c.Look = v;
        if (values.TryGetValue("skip_intro", out v)) c.SkipIntro = v is "1" or "on" or "true";
        if (values.TryGetValue("join", out v)) c.AutoJoin = v is not ("0" or "off" or "false");
        // A client's world comes from the host, so keep it away from the player's own single-player save.
        if (c.SaveDir.Length == 0 && c.Role == "client") c.SaveDir = Path.Combine(dir, "client-save");
        if (values.TryGetValue("window", out v))
        {
            var parts = v.ToLowerInvariant().Split('x');
            if (parts.Length == 2 && int.TryParse(parts[0], out var ww) && int.TryParse(parts[1], out var hh)) { c.WindowWidth = ww; c.WindowHeight = hh; }
        }
        for (int o = 0; o < Option.All.Length; o++)
        {
            var option = Option.All[o];
            if (!values.TryGetValue(option.Key, out v)) continue;
            if (option.TryParse(v, out var number)) c.Options[o] = number;
            else Warn($"{option.Key} = '{v}' in qcmp.ini isn't a {(option.Multiplier ? "" : "whole ")}number " +
                      $"from {Option.Text(option.Min)} to {Option.Text(option.Max)}: using {Option.Text(option.Default)}");
        }
        return c;
    }

    /// <summary>What a controller has that the game doesn't use while the player walks around (Controller.Opener).</summary>
    public static readonly string[] EmoteButtons = ["dpad_up", "dpad_left", "dpad_right", "right_stick", "left_trigger"];
    public const string NoButton = "none";

    /// <summary>The mouse buttons that ping_key can be, from PingMark.MiddleButton on.</summary>
    private static readonly string[] MouseButtons = ["mouse_middle", "mouse_4", "mouse_5"];
    private static bool IsMouse(int key) => key is >= PingMark.MiddleButton and <= PingMark.FifthButton;

    public static string KeyName(int key) => IsMouse(key) ? MouseButtons[key - PingMark.MiddleButton] : key is >= 0x70 and <= 0x7B ? $"F{key - 0x6F}" : ((char)key).ToString();

    /// <summary>The virtual-key code of a letter, a digit or F1 to F12; 0 for anything else, and for F10, which Windows keeps for menus.</summary>
    public static int KeyOf(string name) =>
        name.Length == 1 && char.IsAsciiLetterOrDigit(name[0]) ? char.ToUpperInvariant(name[0])
        : name.Length is 2 or 3 && name[0] is 'F' or 'f' && int.TryParse(name[1..], out int n) && n is >= 1 and <= 12 and not 10 ? 0x6F + n : 0;

    /// <summary>The same for ping_key, which can also be a mouse button.</summary>
    public static int PointKeyOf(string name) =>
        Array.IndexOf(MouseButtons, name.ToLowerInvariant()) is >= 0 and var i ? PingMark.MiddleButton + i : KeyOf(name);

    /// <summary>What the player calls it.</summary>
    public static string KeyShown(int key) => key == PingMark.MiddleButton ? Tr("Middle mouse button") : IsMouse(key) ? Trf($"Mouse button {key - 1}") : KeyName(key);

    /// <summary>The key of a "key = value   # comment" line and where its value is, or null for any other line.
    /// A comment only starts after whitespace, so paths with # survive. Only ASCII is whitespace: SetValues sees the bytes of
    /// UTF-8 as characters of their own, and has to find the same place.</summary>
    private static (string key, int from, int to)? ParseLine(string line)
    {
        int eq = line.IndexOf('=');
        var key = eq < 0 ? "" : line[..eq].Trim();
        if (key.Length == 0 || key[0] is '#' or ';' or '[') return null;
        static bool Blank(char c) => c is ' ' or '\t' or '\r';
        int from = eq + 1, to = from;
        while (to < line.Length && !(line[to] is '#' or ';' && (to == from || Blank(line[to - 1])))) to++;
        while (to > from && Blank(line[to - 1])) to--;
        while (from < to && Blank(line[from])) from++;
        return (key, from, to);
    }

    /// <summary>Changes these values in qcmp.ini and nothing else in it (keys it doesn't have go at the end).</summary>
    public static void SetValues(string ini, IEnumerable<(string key, string value)> changes)
    {
        var (text, encoding, newline) = File.Exists(ini) ? OldFiles.ReadText(ini) : ("", Encoding.Latin1, "\r\n");
        var lines = text.Split('\n').ToList();
        foreach (var (key, plain) in changes)
        {
            // Without that mark Load reads UTF-8: the bytes of it, as one character each.
            var value = encoding == Encoding.Latin1 ? encoding.GetString(Encoding.UTF8.GetBytes(plain)) : plain;
            bool found = false;
            for (int i = 0; i < lines.Count; i++)
                if (ParseLine(lines[i]) is var (k, from, to) && k.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = lines[i][..from] + (from == to && lines[i][from - 1] == '=' ? " " : "") + value + lines[i][to..];
                    found = true;
                }
            if (found) continue;
            if (lines[^1].Length > 0) { lines[^1] += newline[..^1]; lines.Add(""); }
            lines[^1] = $"{key} = {value}{newline[..^1]}";
            lines.Add("");
        }
        File.WriteAllText(ini + ".tmp", string.Join('\n', lines), encoding);
        File.Move(ini + ".tmp", ini, overwrite: true);
    }

    public override string ToString() =>
        $"role={Role} host={HostAddress} port={Port} control_port={ControlPort} name={Name} send_rate={SendRateHz} save_dir={SaveDir} join={AutoJoin} timeout={TimeoutSec}s hold={HoldSec}s";
}
