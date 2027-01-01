// Checks what the mod lets through from other PCs (Guard.cs), who may come into a game (Door.cs) and which worlds it loads (WorldCheck.cs). No game needed:
//   dotnet run -c Release --project harness/guardcheck [World.bin ...]
// Every message in the mod's table has to pass, and must not pass from the wrong player, cut short or with broken numbers.
// Give it saved worlds of your own to see that they pass too.
using System.Text;
using System.Text.RegularExpressions;
using Qcmp;

int bad = 0;
void Check(bool ok, string what) { if (!ok) bad++; Console.WriteLine((ok ? "ok   " : "FAIL ") + what); }

// ---------------------------------------------------------------- messages: every line of the table (Messages.cs)

const string Id = W.Id;
foreach (var (what, names, lines, pass) in new (string, Dictionary<byte, string>, Message[], Rule)[]
    { ("event", Names<Ev>(), Messages.Events, Guard.Event), ("stream", Names<StreamKind>(), Messages.Streams, Guard.Stream) })
{
    var missing = names.Where(n => lines.All(m => m.Number != n.Key)).Select(n => n.Value).ToList();
    Check(missing.Count == 0 && lines.Length == names.Count, $"each {what} has one line in the table{(missing.Count > 0 ? ", but not " + string.Join(", ", missing) : "")}");
    foreach (var m in lines)
    {
        var wrong = new List<string>();
        int times = Array.FindIndex(m.Layout, IsTimes), rest = Array.IndexOf(m.Layout, Part.Rest);
        if (times >= 0 && (times == m.Layout.Length - 1 || Array.FindLastIndex(m.Layout, IsTimes) != times)) wrong.Add("one list, and it has to say of what");
        if (rest >= 0 && rest != m.Layout.Length - 1) wrong.Add("something behind the rest");
        foreach (bool more in new[] { false, true })
            foreach (byte from in new byte[] { 0, 2, 16 })
            {
                var w = new W(from, more).B(m.Number);
                w.Parts(m.Layout);
                var good = w.Data;
                bool may = from == 0 ? m.Way != Way.ToHost : m.Way != Way.FromHost;
                if (pass(from, good) != may) wrong.Add($"{(may ? "refused" : "taken")} from player {from}");
                if (!may) continue;
                for (int n = 0; n < (w.RestAt ?? good.Length); n++)
                    if (pass(from, good.AsSpan(0, n))) wrong.Add($"taken with {n} of {good.Length} bytes");
                foreach (var (at, bytes, value) in w.Wrong)
                {
                    var broken = (byte[])good.Clone();
                    bytes.CopyTo(broken, at);
                    if (pass(from, broken)) wrong.Add($"taken with {value} at {at} from player {from}");
                }
            }
        Check(wrong.Count == 0, $"{what} {m.Number} {names.GetValueOrDefault(m.Number)}{(wrong.Count > 0 ? ": " + string.Join(", ", wrong.Take(4)) : "")}");
    }
    Check(!Enumerable.Range(0, 256).Any(k => !names.ContainsKey((byte)k) && (pass(0, new byte[2000].Also(b => b[0] = (byte)k)) || pass(2, new byte[2000].Also(b => b[0] = (byte)k)))),
        $"any other {what} is refused");
}

// Whoever has to apply one has a case for it.
{
    var src = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/qcmp"));
    if (!Directory.Exists(src)) src = Path.GetFullPath("src/qcmp");
    string Code(string file) => File.Exists(Path.Combine(src, file)) ? File.ReadAllText(Path.Combine(src, file)) : "";
    var (toFiles, streamsToFiles) = (Code("Sync.cs"), Code("Movers.cs"));
    var unknown = Messages.Streams.Where(m => !streamsToFiles.Contains($"case By.{m.By}:")).Select(m => $"{(StreamKind)m.Number}").ToList();
    foreach (var file in Messages.Events.GroupBy(m => m.By))
    {
        if (file.Key != By.Sync && !Regex.IsMatch(toFiles, $@"\bBy\.{file.Key}( =>|:)")) unknown.Add($"{file.Key}.cs");
        // The only one a file applies needs no case of its own.
        if (file.Count() > 1) unknown.AddRange(file.Select(m => (Ev)m.Number).Where(k => !Regex.IsMatch(Code($"{file.Key}.cs"), $@"case Ev\.{k}:|kind [!=]= Ev\.{k}\b")).Select(k => $"{k}"));
    }
    Check(unknown.Count == 0, $"each is applied by the file that the table names{(unknown.Count > 0 ? ", but not " + string.Join(", ", unknown) : "")}");
}
static Dictionary<byte, string> Names<T>() where T : struct, Enum => Enum.GetValues<T>().ToDictionary(k => Convert.ToByte(k), k => k.ToString());
static bool IsTimes(Part p) => p is Part.TimesU8 or Part.TimesU16;

// Numbers no healthy game sends, in messages written out as the mod writes them.
bool Event(byte from, byte kind, Action<W> body) => Guard.Event(from, new W(from).B(kind).Also(body).Data);
Check(!Guard.Event(2, []) && !Guard.Stream(2, []), "an empty message is refused");
Check(!Event(2, 2, w => w.I(3).I(-5)) && !Event(2, 2, w => w.I(3).I(int.MaxValue)), "carrots sold: not less than one, not enough to overflow");
Check(!Event(2, 4, w => w.T("Carrots").I(int.MaxValue).I(1).B(0)) && !Event(2, 61, w => w.T("Carrots").I(-1).I(7).F(0)), "impossible carrot numbers");
Check(Event(2, 61, w => w.T("Carrots").I(81234).I(-1).F(0)) && !Event(2, 61, w => w.T("Carrots").I(81234).I(7).F(-1)) && !Event(2, 95, w => w.I(int.MaxValue).I(1)) && !Event(2, 95, w => w.I(7).I(0)),
    "a carrot sold for less than nothing, one of a field that can't be");
Check(!Event(2, 89, w => w.S(1).I(81234).I(7)) && !Event(2, 89, w => w.S(1).I(-1).I(7)) && !Event(2, 89, w => w.S(1).I(int.MinValue).I(7)), "ids the boss's carrots don't have");
Check(!Event(2, 60, w => w.T("Carrots").Vec().F(5000).F(2).F(2).F(1).F(1000)) && !Event(2, 73, w => w.Vec().Vec().F(5000).B(1)), "a blast over the whole world");
Check(!Event(2, 67, w => w.T(Id).Any(float.NaN).B(0)) && !Event(2, 67, w => w.T(Id).Any(-5).B(0)) && Event(2, 67, w => w.T(Id).Any(12).B(0)), "damage that isn't a number or heals");
Check(!Event(2, 23, w => w.F(1e30f).F(0).F(0)) && !Guard.Place(1e30f, 0, 0) && !Guard.Place(0, float.NaN, 0) && Guard.Place(600, -50_000, 3), "places far outside of any world");
Check(!Event(0, 34, w => w.I(7).I(int.MinValue)), "a count without an absolute value");
Check(!Event(2, 62, w => w.I(0 << 24 | 17).Vec().Rot().I(250).S(0)) && !Event(2, 62, w => w.I(2 << 24 | 17).Vec().Rot().I(-1).S(0)), "a box in the host's name, a box with less than nothing");
Check(!Event(2, 20, w => w.Raw(6, 0xFF)), "a text that never says how long it is");

// ---------------------------------------------------------------- a part of the mod that is off (Groups.cs)

{
    static bool Known(Message m, bool stream) => (stream ? Messages.Stream(m.Number) : Messages.Event(m.Number)) == m;
    byte[] hit = new W(2).B((byte)Ev.BossHit).Also(w => w.Parts(Messages.Of(Ev.BossHit).Layout)).Data;
    bool before = Guard.Event(2, hit);
    Messages.Without(By.Boss);
    Check(before && !Guard.Event(2, hit), "a message of the boss is refused once that part is off");
    Check(Messages.Events.All(m => Known(m, false) == (m.By != By.Boss)) && Messages.Streams.All(m => Known(m, true) == (m.By != By.Boss)), "and no other message is");
}

// ---------------------------------------------------------------- several messages in one packet (Bundle.cs)

{
    const byte Type = 21;
    byte[] Of(params byte[][] messages) => [Type, .. messages.SelectMany(m => (byte[])[.. BitConverter.GetBytes((ushort)m.Length), .. m])];
    byte[] One(int length, byte type = 3) => new byte[length].Also(m => m[0] = type);
    var whole = Of(One(28), One(1), One(38, 20), One(300, 6));
    Check(Guard.Bundle(whole) && Guard.Bundle(Of(One(1))) && Guard.Bundle(Of(One(600), One(545))), "a bundle: whole messages, up to 1150 bytes");
    Check(!Guard.Bundle(Of(One(600), One(546))) && !Guard.Bundle(Of(Enumerable.Repeat(One(1), 20_000).ToArray())), "a bundle longer than the mod makes them is refused");
    var ends = new HashSet<int>(); // between two messages: what is there is whole
    for (int at = 1; at < whole.Length; at += 2 + BitConverter.ToUInt16(whole, at)) ends.Add(at);
    ends.Remove(1);
    Check(Enumerable.Range(0, whole.Length).All(n => Guard.Bundle(whole.AsSpan(0, n)) == ends.Contains(n)), "and one that is cut short inside a message");
    Check(!Guard.Bundle([]) && !Guard.Bundle([Type]) && !Guard.Bundle([Type, 0, 0]) && !Guard.Bundle([Type, 0, 0, 1, 0, 3]) && !Guard.Bundle([.. whole, 0]) && !Guard.Bundle([.. whole, 0, 0]),
        "and one with nothing in it, with an empty message, with something after the last one");
    Check(!Guard.Bundle(Of(whole)) && !Guard.Bundle(Of(One(5), One(1, Type), One(5))), "and one inside another");
    var rng = new Random(5);
    int taken = 0;
    for (int i = 0; i < 300_000; i++)
    {
        var broken = (byte[])whole.Clone();
        for (int k = rng.Next(1, 4); k > 0; k--) broken[rng.Next(4) == 0 ? rng.Next(broken.Length) : new[] { 1, 2, 31, 32, 34, 35, 74, 75 }[rng.Next(8)]] = (byte)rng.Next(256);
        if (!Guard.Bundle(broken)) continue;
        // Then whoever takes it apart comes out exactly at its end, and finds no other bundle in it.
        taken++;
        int at = 1;
        while (at < broken.Length) { if (broken[at + 2] == Type || BitConverter.ToUInt16(broken, at) == 0) break; at += 2 + BitConverter.ToUInt16(broken, at); }
        if (at != broken.Length) { Check(false, "a damaged one was taken: " + Convert.ToHexString(broken)); break; }
    }
    Check(taken is > 1000 and < 300_000, $"300000 damaged bundles: each is judged, and the {taken} taken are whole");
}

// ---------------------------------------------------------------- who may come in (Door.cs)

{
    const ulong Ann = 0xC0A8_0001_1000, AnnAgain = 0xC0A8_0001_2000, Bob = 0xC0A8_0002_1000; // address and port
    var door = new Door(ep => ep >> 16);
    byte[] Answers(ulong ep, string password) => Door.Sign(password, door.Challenge(ep));
    Check(door.Ask(Ann, [], 0) == Door.Answer.In, "no password: anyone comes in");
    door.Password = "carrots";
    Check(door.Ask(Ann, [], 0) == Door.Answer.NeedsPassword, "a password: asked for it");
    Check(door.Ask(Ann, Answers(Ann, "Carrots"), 0) == Door.Answer.WrongPassword, "a wrong one stays out");
    Check(door.Ask(Ann, Answers(Ann, "carrots"), 1999) == Door.Answer.Wait && door.Ask(AnnAgain, Answers(AnnAgain, "carrots"), 1999) == Door.Answer.Wait,
        "no other try for two seconds, from another port neither");
    Check(door.Ask(Bob, Answers(Bob, "carrots"), 1) == Door.Answer.In, "someone else needn't wait");
    Check(door.Ask(Ann, Answers(Ann, "carrots"), 2000) == Door.Answer.In, "the right one comes in after that");
    Check(door.Ask(Bob, Answers(Ann, "carrots"), 5000) == Door.Answer.WrongPassword, "an answer that was overheard is no use at another address");
    Check(new Door(ep => ep).Challenge(Ann) is var other && !other.AsSpan().SequenceEqual(door.Challenge(Ann)), "nor in another session");
    Check(door.Ask(Bob, new byte[255], 9000) == Door.Answer.WrongPassword && door.Ask(Bob, [1], 12000) == Door.Answer.WrongPassword, "answers of any length are only wrong");
    door.LetIn(Ann);
    door.Password = "other";
    Check(door.Ask(Ann, [], 20000) == Door.Answer.In, "whoever is in connects again without being asked");
    door.LetIn(AnnAgain); // two friends in one house
    door.Remove(Ann);
    Check(door.Removed == 1 && door.Ask(Ann, Answers(Ann, "other"), 20000) == Door.Answer.Removed && door.Ask(0xC0A8_0001_3000, Answers(0xC0A8_0001_3000, "other"), 20000) == Door.Answer.Removed,
        "a removed player stays out, with another port too");
    Check(door.Ask(AnnAgain, [], 20000) == Door.Answer.In, "but not who else is in from there");
    door.LetAllBack();
    Check(door.Removed == 0 && door.Ask(Ann, [], 20000) == Door.Answer.NeedsPassword && door.Ask(Ann, Answers(Ann, "other"), 20000) == Door.Answer.In, "let back in: the password counts as for anyone");
}

// ---------------------------------------------------------------- worlds

const string World = "TryMyGames.Platform.GenericFile`1+Serialized[[QuadrillionCarrots.WorldSave, Assembly-CSharp, Version=0.0.0.0]]",
    Vector = "QuadrillionCarrots.SerializableVector3", Evil = "System.Diagnostics.Process";

string? Look(Action<Nrbf> body, string root = World) => WorldCheck.Problem(new Nrbf().Also(f => { f.Start(root); body(f); }).End());
void Good(string what, Action<Nrbf> body) => Check(Look(body) is null, $"world: {what}{(Look(body) is { } why ? ": " + why : "")}");
void Refused(string what, Action<Nrbf> body, string because = "doesn't belong in a world") =>
    Check(Look(body) is { } why && why.Contains(because), $"world with {what}: {Look(body) ?? "taken"}");

Good("nothing in it", f => f.Null());
Good("objects, lists, texts and plain values", f =>
{
    f.Ref(2);
    f.Class(2, "QuadrillionCarrots.WorldSave", ("Money", 6), ("Name", 0), ("Fields", 0), ("Ids", 0), ("Places", 0), ("Any", 0));
    f.Plain(6); f.Text(3, "a name"); f.Ref(4); f.Ref(5); f.Ref(6); f.Typed(8);
    f.Class(4, "System.Collections.Generic.List`1[[System.String, mscorlib]]", ("_items", 0), ("_size", 8)); f.Ref(7); f.Plain(8);
    f.Plains(5, 16, 100);
    f.List(6, Vector + "[]", 1); f.Ref(8);
    f.List(8, Vector, 4); f.Class(-1, Vector, ("x", 11)); f.Plain(11); f.Again(-2, -1); f.Plain(11); f.Nulls(2);
    f.Texts(7, 300); f.Nulls(300);
});
Refused("a class of Windows", f => { f.Class(2, Evil, ("a", 8)); f.Plain(8); });
Refused("a list of them", f => f.List(2, Evil, 0));
Refused("a delegate", f => f.Class(2, "System.DelegateSerializationHolder"));
Refused("a class that only looks like the game's", f => f.Class(2, "QuadrillionCarrots.X, Evil"));
Refused("one inside a class of the game", f => { f.Class(2, Vector, ("x", 0)); f.Class(3, Evil); });
Refused("one behind another object with the same number", f => { f.Class(2, Vector, ("x", 0), ("y", 0)); f.Class(-1, Evil); f.Class(-1, Vector); });
Refused("one that nothing refers to", f => { f.Null(); f.Class(9, Evil); });
Refused("one in place of the empty places of a list", f => { f.Ref(2); f.List(2, Vector, 3); f.Nulls(2); f.Class(3, Evil); });
Refused("a list bigger than memory", f => f.Texts(2, int.MaxValue), "impossible length");
Refused("many lists bigger than memory", f => { f.Ref(2); for (int i = 2; i < 30; i++) { f.Texts(i, 1_000_000); f.Nulls(1_000_000); } }, "impossible length");
Refused("more empty places than the list has", f => { f.Texts(2, 3); f.Nulls(4); }, "empty places");
Refused("a class without its types", f => f.Raw(3), "record 3");
Refused("a method call", f => f.Raw(21), "record 21");
Check(Look(f => f.Null(), "QuadrillionCarrots.PlayerSave")?.Contains("not a world") == true, "another file of the game isn't a world");
{
    var whole = new Nrbf().Also(f => { f.Start(World); f.Class(2, Vector, ("x", 11), ("y", 0)); f.Plain(11); f.Texts(3, 2); f.Text(4, "a"); f.Null(); }).End();
    int cut = Enumerable.Range(0, whole.Length).Count(n => WorldCheck.Problem(whole[..n]) != null);
    Check(WorldCheck.Problem(whole) == null && cut == whole.Length, "a world cut short anywhere is refused");
    var rng = new Random(5);
    for (int i = 0; i < 200_000; i++)
    {
        var broken = (byte[])whole.Clone();
        for (int k = rng.Next(1, 5); k > 0; k--) broken[rng.Next(broken.Length)] = (byte)rng.Next(256);
        WorldCheck.Problem(broken); // must neither throw anything else nor hang
    }
    Check(true, "200000 damaged worlds: each is judged");
}
if (args.Length == 0) Console.WriteLine("SKIPPED: real worlds, as QC_WORLDS names no folder with some");
foreach (var path in args)
{
    var world = File.ReadAllBytes(path);
    var time = System.Diagnostics.Stopwatch.StartNew();
    var why = WorldCheck.Problem(world);
    Check(why == null, $"{path}: {world.Length} bytes in {time.Elapsed.TotalMilliseconds:0.0} ms{(why != null ? ": " + why : "")}");
    // All of them: in what a list is made for, the name doesn't matter.
    int renamed = 0;
    for (int at; (at = world.AsSpan().IndexOf("QuadrillionCarrots.FieldSave"u8)) >= 0; renamed++) world[at] = (byte)'X';
    if (renamed > 0) Check(WorldCheck.Problem(world) != null, "  the same with a class of another name is refused");
}

Console.WriteLine(bad == 0 ? "all good" : $"{bad} FAILED");
return bad == 0 ? 0 : 1;

delegate bool Rule(byte from, ReadOnlySpan<byte> payload);

/// <summary>Writes a message, and remembers what must not stand in it where.</summary>
class W(byte me, bool more = true)
{
    public const string Id = "cdba73e262e242689f54bdde0f280f45/FieldArea/ExplosiveCarrot[0]";
    private readonly MemoryStream _ms = new();
    private BinaryWriter Out => new(_ms);
    private bool _more = more;
    public readonly List<(int At, byte[] Bytes, string Value)> Wrong = [];
    /// <summary>From here on nobody minds what there is, or if there is anything.</summary>
    public int? RestAt;
    public byte[] Data => _ms.ToArray();
    private void Not(byte[] bytes, object value) => Wrong.Add(((int)_ms.Length, bytes, $"{value}"));

    public W B(byte v, params byte[] wrong) { foreach (var x in wrong) Not([x], x); Out.Write(v); return this; }
    public W S(ushort v) { Out.Write(v); return this; }
    public W I(int v, params int[] wrong) { foreach (int x in wrong) Not(BitConverter.GetBytes(x), x); Out.Write(v); return this; }
    public W T(string v) { Out.Write(v); return this; }
    public W F(float v, params float[] wrong) { foreach (float x in (float[])[float.NaN, float.PositiveInfinity, float.NegativeInfinity, .. wrong]) Not(BitConverter.GetBytes(x), x); return Any(v); }
    public W Any(float v, params float[] wrong) { foreach (float x in wrong) Not(BitConverter.GetBytes(x), x); Out.Write(v); return this; }
    public W D(double v) { foreach (double x in new[] { double.NaN, double.PositiveInfinity }) Not(BitConverter.GetBytes(x), x); Out.Write(v); return this; }
    public W Vec(params float[] wrong) => F(120.5f, wrong).F(-3, wrong).F(617.2f, wrong);
    public W Rot() => F(0).F(0.7f).F(0).F(0.7f);
    public W Raw(int n, byte v = 0) { _ms.Write(Enumerable.Repeat(v, n).ToArray()); return this; }

    public void Parts(ReadOnlySpan<Part> parts)
    {
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] == Part.TimesU8) B(2); else if (parts[i] == Part.TimesU16) S(2); else { One(parts[i]); continue; }
            for (int n = 0; n < 2; n++) Parts(parts[(i + 1)..]);
            return;
        }
    }

    /// <summary>A good one of each, and what is wrong in its place. What is only there if a byte says so is there every other time.</summary>
    private W One(Part part) => part switch
    {
        Part.U8 => B(1),
        Part.I32 => I(-77),
        Part.F32 => F(-12.5f),
        Part.F64 => D(1e15),
        Part.Text => T(Id),
        Part.AnyF32 => Any(float.PositiveInfinity),
        Part.Place => Vec(1e30f),
        Part.Triple => Vec(),
        Part.Rotation => Rot(),
        Part.Turn => Raw(6, 255),
        Part.Field => I(-1, -2, 100_001),
        Part.Carrot => I(81234, -1, int.MaxValue),
        Part.Loot => I(-1000, -999, 81234, int.MinValue),
        Part.Pose => Vec(1e30f).Rot().F(1.1f, -1, 1001).I(7, -2, 100_001),
        Part.Amount => I(0, -1, int.MaxValue),
        Part.Some => I(1, 0, -5, int.MaxValue),
        Part.Change => I(-20, int.MinValue, int.MaxValue),
        Part.Amounts => S(3).I(100, -1).I(0, -1).I(150, -1, int.MaxValue),
        Part.Block => I(4, -1, 390_626),
        Part.Hashes => S(2).I(1, -1, 390_626).I(-9).I(2, -1).I(9),
        Part.Bits => B(_more ? (byte)5 : (byte)0).Raw(_more ? 16 : 0),
        Part.Level => I(3, 0, 10_001),
        Part.Blast => F(6, -1, 5000),
        Part.Speed => Vec(1001, -5000),
        Part.Damage => Any(float.PositiveInfinity, float.NaN, -5),
        Part.NotNegative => F(0, -1),
        Part.Positive => F(35, 0, -1),
        Part.Size => I(0, -1),
        Part.UpTo3 => B(3, 4),
        Part.Self => B(me, 5),
        Part.SelfOrHost => me == 0 ? B(5) : B(me, 5),
        Part.OwnBox => I(me << 24 | 17, 5 << 24 | 17),
        Part.Flight => Next() ? B(1).Vec().Vec() : B(0),
        Part.Animation => Next() ? B(1).I(7).Any(float.PositiveInfinity).I(0).Any(0).I(3) : B(0),
        Part.Caught => Next() ? B(5).T(Id) : B(3),
        Part.BossCarrot => Next() ? B(1).Vec(1e30f).Vec(1e30f).F(4).F(1.2f).I(-1) : B(0).Vec(1e30f).Vec(1e30f).F(4).B(2).T(""),
        Part.Rest => this.Also(w => w.RestAt = Math.Max(1, (int)_ms.Length)).Raw(24),
        _ => throw new NotImplementedException($"{part}: say here what a good one is, and what isn't"),
    };

    private bool Next() => _more = !_more;
}

/// <summary>Writes a file as BinaryFormatter does.</summary>
class Nrbf
{
    private readonly MemoryStream _ms = new();
    private BinaryWriter Out => new(_ms, Encoding.UTF8);

    /// <summary>The header and the first object, which has one member that is still to come.</summary>
    public void Start(string root)
    {
        Raw(0); Out.Write(1); Out.Write(-1); Out.Write(1); Out.Write(0);
        Raw(12); Out.Write(100); Out.Write("Assembly-CSharp, Version=0.0.0.0");
        Class(1, root, ("Value", 0));
    }

    public byte[] End() { Raw(11); return _ms.ToArray(); }
    public void Raw(byte b) => Out.Write(b);

    /// <summary>Members: the number of the plain type, 0 = an object.</summary>
    public void Class(int id, string name, params (string Name, byte Plain)[] members)
    {
        Raw(5); Out.Write(id); Out.Write(name); Out.Write(members.Length);
        foreach (var m in members) Out.Write(m.Name);
        foreach (var m in members) Raw(m.Plain == 0 ? (byte)2 : (byte)0);
        foreach (var m in members) if (m.Plain != 0) Raw(m.Plain);
        Out.Write(100);
    }

    public void Again(int id, int of) { Raw(1); Out.Write(id); Out.Write(of); }
    public void Text(int id, string s) { Raw(6); Out.Write(id); Out.Write(s); }
    public void Ref(int id) { Raw(9); Out.Write(id); }
    public void Null() => Raw(10);
    public void Nulls(int n) { if (n < 256) { Raw(13); Raw((byte)n); } else { Raw(14); Out.Write(n); } }
    public void Typed(byte type) { Raw(8); Raw(type); Plain(type); }
    public void Plain(byte type) => Out.Write(new byte[type is 6 or 16 ? 8 : 4]);
    public void Plains(int id, byte type, int n) { Raw(15); Out.Write(id); Out.Write(n); Raw(type); for (int i = 0; i < n; i++) Plain(type); }
    public void Texts(int id, int n) { Raw(17); Out.Write(id); Out.Write(n); }
    public void List(int id, string of, int n) { Raw(7); Out.Write(id); Raw(0); Out.Write(1); Out.Write(n); Raw(4); Out.Write(of); Out.Write(100); }
}

static class Extensions
{
    public static T Also<T>(this T it, Action<T> then) { then(it); return it; }
}
