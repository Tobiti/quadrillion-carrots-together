// Checks what the mod lets through from other PCs (Guard.cs), who may come into a game (Door.cs) and which worlds it loads (WorldCheck.cs). No game needed:
//   dotnet run -c Release --project harness/guardcheck [World.bin ...]
// Every message the mod sends has to pass, and must not pass from the wrong player, cut short or with broken numbers.
// Give it saved worlds of your own to see that they pass too.
using System.Text;
using System.Text.RegularExpressions;
using Qcmp;

int bad = 0;
void Check(bool ok, string what) { if (!ok) bad++; Console.WriteLine((ok ? "ok   " : "FAIL ") + what); }

// ---------------------------------------------------------------- messages, written as the mod writes them

const string Id = "cdba73e262e242689f54bdde0f280f45/FieldArea/ExplosiveCarrot[0]";
Message[] events =
[
    new(1, "CoinsDelta", Who.Anyone, w => w.F(-12.5f)),
    new(2, "FieldCollect", Who.Anyone, w => w.I(3).I(24500)),
    new(4, "CarrotDug", Who.Anyone, w => w.T("Carrots").I(81234).I(-1).B(2)) { Least = 17 }, // how it came out may be missing
    new(10, "WorldRequest", Who.Client, w => w.T("0123456789abcdef0123456789abcdef")) { Least = 1 },
    new(11, "WorldSnapshot", Who.Host, _ => { }) { Least = 1 },
    new(12, "WorldChunk", Who.Host, w => w.I(1000).Raw(1000)) { Least = 5 },
    new(13, "WorldDone", Who.Host, w => w.I(20_000).I(-5)),
    new(14, "WorldPad", Who.Host, w => w.Raw(1000)) { Least = 1 },
    new(20, "GateUnlocked", Who.Anyone, w => w.T(Id)),
    new(21, "ChestOpened", Who.Anyone, w => w.T(Id)),
    new(22, "FieldKeyClaimed", Who.Anyone, w => w.T(Id)),
    new(23, "LooseKeyTaken", Who.Anyone, w => w.F(617.2f).F(-3).F(12)),
    new(24, "ToolUnlocked", Who.Anyone, w => w.I(4)),
    new(25, "UpgradeUnlocked", Who.Anyone, w => w.T("robots_speed").I(3)),
    new(26, "Objective", Who.Anyone, w => w.T("").B(2).T("sell_carrots").I(12).T("open_gate").I(1)),
    new(27, "PickedUp", Who.Anyone, w => w.B(1).T("Boomerang")),
    new(28, "ZoneUnlocked", Who.Anyone, w => w.T("Zone 2").F(1.5f)),
    new(29, "PropPulled", Who.Anyone, w => w.T("Giant").F(0.4f).B(0)),
    new(30, "InvReport", Who.Client, w => w.T("0123456789abcdef").Raw(40)) { Least = 18 },
    new(31, "InvAssign", Who.Host, w => w.T("0123456789abcdef").B(0)) { Least = 18 },
    new(32, "Chat", Who.Anyone, w => w.T("Me").T("Hello there")),
    new(34, "BossField", Who.Host, w => w.I(7).I(-20)),
    new(40, "DoorState", Who.Anyone, w => w.T(Id).B(1).F(0).F(0.7f).F(0).F(0.7f)),
    new(41, "HingeDoorState", Who.Anyone, w => w.T(Id).B(1).F(-90)),
    new(42, "CoinPileTaken", Who.Anyone, w => w.T(Id)),
    new(43, "SellPointUnlocked", Who.Anyone, w => w.T(Id)),
    new(44, "TeleportStoneActivated", Who.Anyone, w => w.T(Id)),
    new(45, "ChainStoneActivated", Who.Anyone, w => w.T(Id)),
    new(46, "RabbitHoleFed", Who.Anyone, w => w.T(Id).I(3)),
    new(47, "GreatGateOpened", Who.Anyone, w => w.T(Id)),
    new(48, "SafeOpened", Who.Anyone, w => w.T(Id)),
    new(50, "RaftReleased", Who.Anyone, w => w.T(Id)),
    new(51, "BridgePopped", Who.Anyone, w => w.T(Id).B(1)),
    new(52, "TargetShattered", Who.Anyone, w => w.T(Id)),
    new(53, "WildCarrotGone", Who.Anyone, w => w.T(Id).B(1)),
    new(54, "BossHit", Who.Client, w => w.F(35).B(1).Vec().Vec()),
    new(55, "BossWave", Who.Host, w => w.Vec().Vec().F(8).F(2).I(1 << 8).F(5).F(2).F(0.1f)),
    new(56, "BossEffect", Who.Host, w => w.B(1).Vec().F(3).F(1)),
    new(57, "BossCarrotOut (thrown)", Who.Host, w => w.I(5).B(1).Vec().Vec().F(4).F(1.2f).I(-1)),
    new(57, "BossCarrotOut (summoned)", Who.Host, w => w.I(6).B(0).Vec().Vec().F(4).B(2).T("")),
    new(58, "BossCarrotEnded", Who.Anyone, w => w.I(5).B(1)),
    new(59, "BossLoot (from it)", Who.Host, w => w.B(0).Vec().Vec().I(40).F(1).F(2).F(3).F(4).F(5).B(2).I(1).I(2)),
    new(59, "BossLoot (at a place)", Who.Host, w => w.B(1).Vec().Vec().I(40).F(1).F(2).F(3).B(1).I(1)),
    new(60, "CarrotBlast", Who.Anyone, w => w.T("Carrots").Vec().F(6).F(2).F(2).F(1).Any(float.PositiveInfinity)),
    new(61, "CarrotTaken", Who.Anyone, w => w.T("Carrots").I(81234).I(7).F(1.5f)),
    new(62, "BoxSpawn", Who.Anyone, w => w.I(w.Me << 24 | 17).Vec().Rot().I(250).S(3).I(100).I(0).I(150)),
    new(63, "BoxDespawn", Who.Anyone, w => w.I(2 << 24 | 17)),
    new(64, "BoxOwner", Who.Anyone, w => w.I(3 << 24 | 17).Self().I(250).S(1).I(250).B(1)),
    new(65, "BoxTable", Who.Host, w => w.S(2).I(1).B(0).Vec().I(2 << 24 | 1).B(2).Vec()),
    new(66, "RobotPurchased", Who.Anyone, w => w.T(Id)),
    new(67, "MandraDamage", Who.Anyone, w => w.T(Id).Any(float.PositiveInfinity).B(1)),
    new(68, "MandraCaught", Who.Anyone, w => w.T(Id)),
    new(69, "RobotCarry", Who.Anyone, w => w.T(Id).Self()) { HostSpeaksForAll = true },
    new(70, "RobotRelease", Who.Anyone, w => w.T(Id).Vec().Rot()),
    new(71, "ElevatorCall", Who.Client, w => w.I(-77).B(1).B(1)),
    new(72, "HatchOpened", Who.Anyone, w => w.T(Id)),
    new(73, "Explosion", Who.Anyone, w => w.Vec().Vec().F(6).B(1)),
    new(74, "PropTakeAsk", Who.Client, w => w.I(3).Self()),
    new(75, "PropTaken", Who.Host, w => w.I(3).B(2)),
    new(76, "PropPlaced", Who.Anyone, w => w.I(3).Self().Vec()),
    new(77, "PropInstallAsk", Who.Client, w => w.T(Id).I(-1).Self()),
    new(78, "PropInstalled", Who.Host, w => w.T(Id).I(3).B(2)),
    new(79, "PropRefused", Who.Host, w => w.I(3).B(2).B(1)),
    new(80, "BeaconPlaced", Who.Anyone, w => w.Vec()),
    new(81, "CarrotMoved", Who.Anyone, w => w.T("Carrots").I(81234).Vec().Rot().F(1.1f).I(-1)),
    new(82, "CarrotAsk", Who.Client, w => w.T("Carrots").I(0).I(int.MaxValue).S(2).I(1).I(-9).I(2).I(9)),
    new(83, "CarrotBlock", Who.Host, w => w.T("Carrots").I(4).Raw(384)),
    new(84, "CarrotWant", Who.Client, w => w.T("Carrots").S(2).I(81234).I(81235)),
    new(85, "CarrotRestore", Who.Host, w => w.T("Carrots").I(81234).Vec().Rot().F(1.1f).I(3)),
    new(86, "WildCarrotWoke", Who.Anyone, w => w.T(Id).Self().Vec().T("")),
    new(87, "LootShare", Who.Host, w => w.T("Carrots").S(2).I(-1000).Vec().Rot().F(1.1f).I(7).B(1).Vec().Vec().I(-1001).Vec().Rot().F(1.1f).I(-1).B(0)),
    new(88, "LootAsk", Who.Client, _ => { }) { Least = 1 },
    new(89, "LootTaken", Who.Anyone, w => w.S(2).I(-1000).I(7).I(-1001).I(-1)),
    new(93, "LootMoved", Who.Anyone, w => w.S(2).I(-1000).Vec().Rot().F(1.1f).I(7).I(-5000).Vec().Rot().F(1.1f).I(-1)),
    new(94, "CarrotLate", Who.Host, w => w.I(12).I(7)),
    new(95, "CarrotUnsold", Who.Anyone, w => w.I(7)),
    new(90, "options", Who.Anyone, w => w.Raw(24)) { Least = 1 },
    new(91, "emotes", Who.Anyone, w => w.Raw(24)) { Least = 1 },
    new(92, "messages of mods", Who.Anyone, w => w.Raw(24)) { Least = 1 },
];
Message[] streams =
[
    new(1, "boxes", Who.Anyone, w => w.S(2).I(1).Vec().Rot().B(0).I(2).Vec().Rot().B(1)),
    new(2, "robots", Who.Anyone, w => w.S(1).I(5).Vec().Rot().I(7).Any(float.PositiveInfinity).I(0).Any(0).I(3)),
    new(3, "creatures", Who.Host, w => w.S(1).T(Id).Vec().Rot().I(7).Any(float.PositiveInfinity).B(1)),
    new(4, "the wallet", Who.Host, w => w.I(12).D(1e15)),
    new(5, "elevators", Who.Host, w => w.S(1).I(-77).B(1).B(1).Vec().Vec()),
    new(6, "carrot check", Who.Host, w => w.B(2).T("Carrots").I(1).T("Big carrots").I(-1)),
    new(7, "the boss", Who.Host, w => w.B(3).B(2).I(5000).B(4).Vec().Rot().Vec().Any(0.5f).I(9).B(2).I(1).Any(1).I(2).Any(2)),
];

foreach (var (what, all, pass) in new (string, Message[], Rule)[] { ("event", events, Guard.Event), ("stream", streams, Guard.Stream) })
{
    foreach (var m in all)
    {
        var wrong = new List<string>();
        foreach (byte from in new byte[] { 0, 2, 16 })
        {
            bool may = m.Sender == Who.Anyone || m.Sender == Who.Host == (from == 0);
            if (pass(from, m.Write(from).Data) != may) wrong.Add($"{(may ? "refused" : "taken")} from player {from}");
        }
        byte sender = m.Sender == Who.Host ? (byte)0 : (byte)2;
        var good = m.Write(sender);
        for (int n = 0; n < (m.Least ?? good.Data.Length); n++)
            if (pass(sender, good.Data.AsSpan(0, n))) wrong.Add($"taken with {n} of {good.Data.Length} bytes");
        foreach (int at in good.Floats)
            foreach (var v in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                var broken = (byte[])good.Data.Clone();
                BitConverter.TryWriteBytes(broken.AsSpan(at), v);
                if (pass(sender, broken)) wrong.Add($"taken with {v} at {at}");
            }
        if (good.SelfAt is int self)
        {
            var other = (byte[])good.Data.Clone();
            other[self] = 5;
            if (pass(2, other)) wrong.Add("taken in the name of another player");
            other = m.Write(0).Data;
            other[self] = 5;
            if (m.Sender != Who.Client && pass(0, other) != m.HostSpeaksForAll) wrong.Add("the host in the name of another player");
        }
        Check(wrong.Count == 0, $"{what} {m.Kind} {m.Name}{(wrong.Count > 0 ? ": " + string.Join(", ", wrong.Take(4)) : "")}");
    }
    Check(!Enumerable.Range(0, 256).Any(k => all.All(m => m.Kind != k) && (pass(0, new byte[2000].Also(b => b[0] = (byte)k)) || pass(2, new byte[2000].Also(b => b[0] = (byte)k)))),
        $"any other {what} is refused");
}

// Numbers no healthy game sends.
bool Event(byte from, byte kind, Action<W> body) => Guard.Event(from, new Message(kind, "", Who.Anyone, body).Write(from).Data);
Check(!Guard.Event(2, []) && !Guard.Stream(2, []), "an empty message is refused");
Check(!Event(2, 2, w => w.I(3).I(-5)) && !Event(2, 2, w => w.I(3).I(int.MaxValue)), "carrots sold: not less than one, not enough to overflow");
Check(!Event(2, 4, w => w.T("Carrots").I(int.MaxValue).I(1).B(0)) && !Event(2, 61, w => w.T("Carrots").I(-1).I(7).F(0)), "impossible carrot numbers");
Check(Event(2, 61, w => w.T("Carrots").I(81234).I(-1).F(0)) && !Event(2, 61, w => w.T("Carrots").I(81234).I(7).F(-1)) && !Event(2, 95, w => w.I(int.MaxValue)),
    "a carrot sold for less than nothing, one of a field that can't be");
Check(!Event(2, 89, w => w.S(1).I(81234).I(7)) && !Event(2, 89, w => w.S(1).I(-1).I(7)) && !Event(2, 89, w => w.S(1).I(int.MinValue).I(7)), "ids the boss's carrots don't have");
Check(!Event(2, 60, w => w.T("Carrots").Vec().F(5000).F(2).F(2).F(1).F(1000)) && !Event(2, 73, w => w.Vec().Vec().F(5000).B(1)), "a blast over the whole world");
Check(!Event(2, 67, w => w.T(Id).Any(float.NaN).B(0)) && !Event(2, 67, w => w.T(Id).Any(-5).B(0)) && Event(2, 67, w => w.T(Id).Any(12).B(0)), "damage that isn't a number or heals");
Check(!Event(2, 23, w => w.F(1e30f).F(0).F(0)) && !Guard.State(1e30f, 0, 0, 0, 0) && !Guard.State(0, float.NaN, 0, 0, 0) && !Guard.State(0, 0, 0, float.NaN, 0)
    && Guard.State(600, -50_000, 3, 270, -20), "places far outside of any world");
Check(!Event(0, 34, w => w.I(7).I(int.MinValue)), "a count without an absolute value");
Check(!Event(2, 62, w => w.I(0 << 24 | 17).Vec().Rot().I(250).S(0)) && !Event(2, 62, w => w.I(2 << 24 | 17).Vec().Rot().I(-1).S(0)), "a box in the host's name, a box with less than nothing");
Check(!Event(2, 20, w => w.Raw(6, 0xFF)), "a text that never says how long it is");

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

// ---------------------------------------------------------------- does every message in the code have a rule?

var src = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/qcmp"));
if (!Directory.Exists(src)) src = Path.GetFullPath("src/qcmp");
var code = string.Join("\n", Directory.GetFiles(src, "*.cs").Where(f => Path.GetFileName(f) != "Guard.cs").Select(File.ReadAllText));
var ids = Regex.Matches(code, @"\(Ev\)(\d+)").Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();
ids.UnionWith(Regex.Matches(Regex.Match(code, @"enum Ev : byte \{(.*?)\}", RegexOptions.Singleline).Groups[1].Value, @"\w+ = (\d+)").Select(m => int.Parse(m.Groups[1].Value)));
foreach (Match line in Regex.Matches(code, @"const byte [^;]*\b(?:Ev[A-Z]\w*|Event) = [^;]*;"))
    ids.UnionWith(Regex.Matches(line.Value, @"\b(?:Ev[A-Z]\w*|Event) = (\d+)").Select(m => int.Parse(m.Groups[1].Value)));
var streamIds = Regex.Matches(code, @"const byte Stream\w+ = (\d+)").Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();
var missing = ids.Where(i => events.All(m => m.Kind != i)).Order().ToList();
var gone = events.Select(m => (int)m.Kind).Distinct().Where(i => !ids.Contains(i)).Order().ToList();
Check(ids.Count > 50 && missing.Count == 0 && gone.Count == 0, $"all {ids.Count} events in the code are checked here{(missing.Count > 0 ? ", but not " + string.Join(", ", missing) : "")}{(gone.Count > 0 ? "; no longer there: " + string.Join(", ", gone) : "")}");
Check(streamIds.SetEquals(streams.Select(m => (int)m.Kind)), $"all {streamIds.Count} streams in the code are checked here");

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

enum Who { Anyone, Host, Client }

record Message(byte Kind, string Name, Who Sender, Action<W> Body)
{
    /// <summary>So many bytes pass already; null = only all of them.</summary>
    public int? Least;
    public bool HostSpeaksForAll;

    public (byte[] Data, List<int> Floats, int? SelfAt) Write(byte me)
    {
        var w = new W(me);
        w.B(Kind);
        Body(w);
        return (w.Data, w.Floats, w.SelfAt);
    }
}

/// <summary>Writes a message and remembers where its numbers with a point are.</summary>
class W(byte me)
{
    private readonly MemoryStream _ms = new();
    private BinaryWriter Out => new(_ms);
    public readonly byte Me = me;
    public readonly List<int> Floats = [];
    public int? SelfAt;
    public byte[] Data => _ms.ToArray();
    public W B(byte v) { Out.Write(v); return this; }
    public W S(ushort v) { Out.Write(v); return this; }
    public W I(int v) { Out.Write(v); return this; }
    public W D(double v) { Out.Write(v); return this; }
    public W T(string v) { Out.Write(v); return this; }
    public W F(float v) { Floats.Add((int)_ms.Length); Out.Write(v); return this; }
    public W Any(float v) { Out.Write(v); return this; }
    public W Vec() => F(120.5f).F(-3).F(617.2f);
    public W Rot() => F(0).F(0.7f).F(0).F(0.7f);
    public W Self() { SelfAt = (int)_ms.Length; return B(Me); }
    public W Raw(int n, byte v = 0) { _ms.Write(Enumerable.Repeat(v, n).ToArray()); return this; }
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
