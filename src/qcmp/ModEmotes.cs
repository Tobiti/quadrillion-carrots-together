using System.Text;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// An emote that a mod brings: emotes/NAME.json in its zip (docs/MODS.md describes it), and a sound beside it if it has one.
/// Read and checked here. No game calls: the checks in harness compile this file.
/// </summary>
internal sealed class ModEmote
{
    public enum Meet : byte { Alone, Touch, Ask }

    /// <summary>What one player does, as tracks: each part of the body has its own keys, in order of time.</summary>
    public sealed class Moves
    {
        /// <summary>By Part: null = that part goes on as usual.</summary>
        public readonly (float At, float X, float Y, float Z)[]?[] Tracks = new (float, float, float, float)[Parts.Length][];
        public int Eyes;           // as AvatarPose.Eyes
        public bool FeetFree;      // the legs just go with the body, as when it sits
        public float Skirt = 1;

        /// <summary>Where a part is, t seconds in; loops from its last key back to the first within that length, if above 0.</summary>
        public (float X, float Y, float Z)? Get(Part part, float t, float loop)
        {
            if (Tracks[(int)part] is not { } keys) return null;
            var (from, to) = (keys[^1], keys[0]);
            int next = Array.FindIndex(keys, k => k.At > t);
            if (next > 0) (from, to) = (keys[next - 1], keys[next]);
            else if (loop <= 0) from = to = next == 0 ? keys[0] : keys[^1];
            else if (next == 0) from.At -= loop;
            else to.At += loop;
            float k = to.At > from.At ? Math.Clamp((t - from.At) / (to.At - from.At), 0, 1) : 0;
            k = k * k * (3 - 2 * k);
            return (from.X + (to.X - from.X) * k, from.Y + (to.Y - from.Y) * k, from.Z + (to.Z - from.Z) * k);
        }
    }

    public enum Part { Move, Body, Head, Tail, LeftLeg, RightLeg, LeftArm, RightArm, LeftPaw, RightPaw, LeftEar, RightEar, LeftFoot, RightFoot }
    private static readonly string[] Parts = ["move", "body", "head", "tail", "left_leg", "right_leg", "left_arm", "right_arm", "left_paw", "right_paw",
        "left_ear", "right_ear", "left_foot", "right_foot"];
    private static readonly string[] Texts = ["name", "hint", "text", "text_other", "question"];

    public const float MaxSeconds = 30;
    private const int MaxKeys = 200, MaxText = 120, MaxName = 24;

    /// <summary>MOD/FILE, the same for everyone: Mods sets it.</summary>
    public string Key = "";
    public string File = "";
    public Meet With;
    public bool Loop;
    /// <summary>Once through the keys, and how often that is done.</summary>
    public float Length = 2;
    public int Repeat = 1;
    public float Seconds => Length * Repeat;
    public Moves Own = new();
    /// <summary>What the other player does meanwhile; null: the same.</summary>
    public Moves? Other;
    public string SoundFile = "";
    public ContentFiles.Sound? Sound;
    public float SoundAt, Volume = 1;
    private readonly Dictionary<string, Dictionary<string, string>> _texts = new(); // language ("" = those outside "languages") -> what -> text
    private string _main = ""; // the language for players whose own isn't there

    /// <summary>One of Texts in the player's language, else in the emote's main one ("" if it has none).</summary>
    public string Text(string what)
    {
        string code = Lang.Code.ToLowerInvariant();
        foreach (var language in (string[])[code, code.Split('-')[0], _main])
            if (_texts.TryGetValue(language, out var texts) && texts.TryGetValue(what, out var text)) return text;
        return "";
    }

    public string Name => Text("name");

    // ---------------------------------------------------------------- reading

    /// <summary>Throws ContentFiles.BadFile, with what is wrong and where, if it isn't one.</summary>
    public static ModEmote Read(string file, byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(new MemoryStream(json), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var e = new ModEmote { File = file };
            e.Fill(doc.RootElement);
            return e;
        }
        catch (JsonException x) { throw Bad($"not readable as JSON, line {x.LineNumber + 1}"); }
        catch (InvalidOperationException) { throw Bad("a text in it isn't UTF-8"); }
    }

    private static ContentFiles.BadFile Bad(string why) => new(why);

    private void Fill(JsonElement root)
    {
        Own = Take(root, whole: true);
        // Only one language, wherever it is written, is for everyone.
        _main = new[] { "", "en" }.Concat(_texts.Keys).FirstOrDefault(l => _texts.TryGetValue(l, out var t) && t.ContainsKey("name")) ?? throw Bad("it has no \"name\"");
        if (Loop && With != Meet.Alone) throw Bad("\"loop\" is only for \"with\": \"nobody\"");
        if (Loop && Repeat > 1) throw Bad("\"loop\" and \"repeat\" don't go together");
        if (Seconds > MaxSeconds) throw Bad($"it is longer than {MaxSeconds} seconds");
        if (With == Meet.Alone && Other != null) throw Bad("\"other\" needs \"with\": \"touch\" or \"ask\"");
        foreach (var moves in new[] { Own, Other })
            if (moves != null && moves.Tracks.Any(t => t != null && t[^1].At > Length)) throw Bad("a key comes after the end (\"seconds\")");
    }

    /// <summary>whole: the emote itself, else only its "other".</summary>
    private Moves Take(JsonElement from, bool whole)
    {
        if (from.ValueKind != JsonValueKind.Object) throw Bad("{ } expected");
        var m = new Moves();
        foreach (var p in from.EnumerateObject())
        {
            var v = p.Value;
            switch (p.Name)
            {
                case "keys": Keys(m, v); break;
                case "eyes": m.Eyes = Choice(p, "open", "happy", "sad"); break;
                case "feet": m.FeetFree = Choice(p, "ground", "free") == 1; break;
                case "skirt": m.Skirt = Number(v, p.Name, 0.5f, 1); break;
                case "with" when whole: With = (Meet)Choice(p, "nobody", "touch", "ask"); break;
                case "loop" when whole: Loop = v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.False ? false : throw Bad("\"loop\" is true or false")); break;
                case "seconds" when whole: Length = Number(v, p.Name, 0.2f, MaxSeconds); break;
                case "repeat" when whole: Repeat = (int)Number(v, p.Name, 1, 20); break;
                case "other" when whole: Other = Take(v, whole: false); break;
                case "sound" when whole: SoundFile = Line(v, p.Name, MaxText); break;
                case "sound_at" when whole: SoundAt = Number(v, p.Name, 0, MaxSeconds); break;
                case "volume" when whole: Volume = Number(v, p.Name, 0, 1); break;
                case "languages" when whole:
                    if (v.ValueKind != JsonValueKind.Object) throw Bad("\"languages\": { } expected");
                    foreach (var language in v.EnumerateObject())
                    {
                        if (language.Value.ValueKind != JsonValueKind.Object) throw Bad($"\"{language.Name}\": {{ }} expected");
                        foreach (var t in language.Value.EnumerateObject()) Say(language.Name.ToLowerInvariant(), t);
                    }
                    break;
                default:
                    if (!whole || !Texts.Contains(p.Name)) throw Bad($"\"{Clean(p.Name, 24)}\" isn't something an emote has");
                    Say("", p);
                    break;
            }
        }
        return m;
    }

    private void Say(string language, JsonProperty p)
    {
        if (!Texts.Contains(p.Name)) throw Bad($"\"{Clean(p.Name, 24)}\" isn't a text of an emote");
        if (!_texts.TryGetValue(language, out var texts)) _texts[language] = texts = new();
        texts[p.Name] = Line(p.Value, p.Name, p.Name == "name" ? MaxName : MaxText);
    }

    private static void Keys(Moves m, JsonElement keys)
    {
        if (keys.ValueKind != JsonValueKind.Array) throw Bad("\"keys\": [ ] expected");
        if (keys.GetArrayLength() > MaxKeys) throw Bad($"more than {MaxKeys} keys");
        var tracks = new List<(float, float, float, float)>[Parts.Length];
        float last = -1;
        int n = 0;
        foreach (var key in keys.EnumerateArray())
        {
            n++;
            if (key.ValueKind != JsonValueKind.Object || !key.TryGetProperty("at", out var when)) throw Bad($"key {n} has no \"at\"");
            float at = Number(when, "at", 0, MaxSeconds);
            if (at <= last) throw Bad($"key {n}: \"at\" must be more than that of the key before");
            last = at;
            foreach (var p in key.EnumerateObject())
            {
                if (p.Name == "at") continue;
                int part = Array.IndexOf(Parts, p.Name);
                if (part < 0) throw Bad($"key {n}: \"{Clean(p.Name, 24)}\" isn't a part of the body");
                bool foot = part >= (int)Part.LeftFoot, metres = part is (int)Part.Move or (int)Part.LeftPaw or (int)Part.RightPaw;
                float most = metres ? 2 : foot ? 1 : 720;
                string where = $"key {n}, {p.Name}";
                float x = 0, y = 0, z = 0;
                if (foot) x = Number(p.Value, where, 0, most);
                else if (p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 3)
                    (x, y, z) = (Number(p.Value[0], where, -most, most), Number(p.Value[1], where, -most, most), Number(p.Value[2], where, -most, most));
                else throw Bad($"{where}: three numbers in [ ] expected");
                (tracks[part] ??= []).Add((at, x, y, z));
            }
        }
        for (int i = 0; i < tracks.Length; i++) m.Tracks[i] = tracks[i]?.ToArray();
        if (m.Tracks[(int)Part.LeftArm] != null && m.Tracks[(int)Part.LeftPaw] != null || m.Tracks[(int)Part.RightArm] != null && m.Tracks[(int)Part.RightPaw] != null)
            throw Bad("an arm has both its arm and its paw in the keys: use one of them");
    }

    private static int Choice(JsonProperty p, params string[] of)
    {
        int i = p.Value.ValueKind == JsonValueKind.String ? Array.IndexOf(of, p.Value.GetString()) : -1;
        return i >= 0 ? i : throw Bad($"\"{p.Name}\" is one of {string.Join(", ", of.Select(o => $"\"{o}\""))}");
    }

    private static float Number(JsonElement v, string what, float min, float max) =>
        v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out float f) && f >= min && f <= max ? f : throw Bad($"{what}: a number from {min} to {max} expected");

    private static string Line(JsonElement v, string what, int max)
    {
        var text = v.ValueKind == JsonValueKind.String ? Clean(v.GetString()!, max + 1) : "";
        return text.Length is > 0 && text.Length <= max ? text : throw Bad($"\"{what}\": a text of 1 to {max} characters expected");
    }

    private static string Clean(string s, int max)
    {
        var sb = new StringBuilder();
        foreach (char c in s) if (sb.Length < max) sb.Append(char.IsControl(c) ? ' ' : c);
        return sb.ToString().Trim();
    }
}

/// <summary>
/// The emotes of the mods in use, numbered after the game's own (Emote). Everyone in a game has the same mods and gets them in
/// the same order, so a number means the same emote everywhere. Changes in the main menu only, before anyone is connected.
/// </summary>
internal static class ModEmotes
{
    public const int First = 13, Last = 253; // from Emote.Patted + 1 to Emote.Point - 1

    private static (ModEmote Emote, bool Partner)[] _all = [];

    /// <summary>Those that fit, in order; returns how many didn't.</summary>
    public static int Use(IEnumerable<ModEmote> emotes)
    {
        var all = new List<(ModEmote, bool)>();
        int left = 0;
        foreach (var e in emotes)
        {
            // The other player's part is a number of its own, as Patted is for Pat.
            bool two = e.With != ModEmote.Meet.Alone;
            if (all.Count + (two ? 2 : 1) > Last - First + 1) { left++; continue; }
            all.Add((e, false));
            if (two) all.Add((e, true));
        }
        _all = [.. all];
        return left;
    }

    /// <summary>To choose from: every emote's number.</summary>
    public static IEnumerable<byte> Ids => Enumerable.Range(0, _all.Length).Where(i => !_all[i].Partner).Select(i => (byte)(i + First));

    /// <summary>The emote with this number, unless it's an own part of the other player.</summary>
    public static ModEmote? Get(byte id) => Find(id) is (var e, false) ? e : null;

    /// <summary>What a number has an avatar do.</summary>
    public static (ModEmote Emote, ModEmote.Moves Moves)? Play(byte id) => Find(id) is var (e, partner) ? (e, partner ? e.Other ?? e.Own : e.Own) : null;

    /// <summary>What the other player's avatar does then.</summary>
    public static byte OtherPart(byte id) => Get(id) is { With: not ModEmote.Meet.Alone } ? (byte)(id + 1) : id;

    private static (ModEmote Emote, bool Partner)? Find(byte id)
    {
        var all = _all;
        return id >= First && id - First < all.Length ? all[id - First] : null;
    }
}
