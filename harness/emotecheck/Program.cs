// Emotes, interactions and giving carrots (EmoteNode.cs) between a host and three clients, and the files that inventories are
// in (FileChecks.cs), the copies of the world (CopyChecks.cs) and taking one back (RestoreChecks.cs). No game needed:
//   dotnet run -c Release --project harness/emotecheck
// The network here does what the real one can do: any delay, everything on its way lost with a connection, a connection
// replaced without the host noticing. Players crash back to their last saved inventory, lose that file, fill up.
// Whoever comes back has their own inventory (a host without a copy), or the host's, and the most of both if the host
// has loaded an older world since.
using System.Text;
using System.Text.Json;
using Qcmp;

int bad = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) bad++; }

// ---------------------------------------------------------------- messages and rules

byte[] Msg(int kind, params object[] parts)
{
    var ms = new MemoryStream();
    var w = new BinaryWriter(ms);
    w.Write((byte)Ev.Emotes);
    w.Write((byte)kind);
    foreach (var p in parts)
        if (p is int b) w.Write((byte)b); else if (p is ulong u) w.Write(u); else if (p is string s) w.Write(s); else if (p is ushort f) w.Write(f);
    return ms.ToArray();
}

{
    var s = new Sim(1);
    var (h, a, b, c) = (s.All[0], s.All[1], s.All[2], s.All[3]);
    s.Settle();
    a.Node.Do(Emote.Wave);
    s.Settle();
    Check(s.All.All(p => p.Shown.Contains((1, Emote.Wave))) && a.Flashed.Contains("You wave."), "a wave: everyone sees it, the waver gets a line");
    a.Node.Do(Emote.Sit);
    s.Settle();
    Check(s.All.All(p => p.Node.Looping.GetValueOrDefault((byte)1) == Emote.Sit), "sitting goes on");
    s.Reconnect(c); s.Settle();
    Check(c.Node.Looping.GetValueOrDefault((byte)1) == Emote.Sit, "a player who comes later sees who is sitting");
    a.Node.Do(Emote.None);
    s.Settle();
    Check(s.All.All(p => p.Node.Looping.Count == 0 && p.Shown[^1] == (1, Emote.None)), "and it ends for everyone");

    s.Clear();
    a.Node.Do(Emote.Pat, 2); s.Settle();
    Check(s.All.All(p => p.Shown.SequenceEqual([(1, Emote.Pat), (2, Emote.Patted)])) && b.Said.SequenceEqual(["P1 pats your head."])
          && a.Said.SequenceEqual(["You pat P2's head."]) && h.Said.Count == 0, "a pat plays at once, 12 on the target; only those two get a line");
    s.Now += 2000; s.Clear();
    a.Node.Do(Emote.HighFive, 0); s.Settle();
    Check(h.Shown.Count == 0 && h.Node.Question is var (qf, qe, _) && qf == 1 && qe == Emote.HighFive, "a high five asks first (here the host)");
    h.Node.Accept(); s.Settle();
    Check(s.All.All(p => p.Shown.SequenceEqual([(1, Emote.HighFive), (0, Emote.HighFive)])) && h.Node.Question == null, "accepted: it plays for both");
    s.Clear();
    s.Now += 2000;
    a.Node.Do(Emote.Hug, 2); s.Settle(); s.Now += EmoteNode.AskMs + 1; s.Settle();
    Check(!b.Node.Accept() && b.Node.Question == null, "the question goes away after 6 seconds");
    b.Node.Receive(0, Msg(21, 1, 10)); s.Now += 3000; b.Node.Accept(); s.Settle();
    Check(s.All.All(p => p.Shown.Count == 0), "an answer the host no longer waits for does nothing");
    s.Now += 2000;
    a.Node.Do(Emote.Hug, 2); s.Settle(); b.Node.Do(Emote.Hug, 1); s.Settle();
    Check(c.Shown.Count == 2 && b.Node.Question == null, "both asking each other counts as yes");

    s.Now += 2000; s.Clear();
    s.Far = true;
    a.Node.Do(Emote.Pat, 2); a.Node.Do(Emote.Hug, 2); a.Node.Do(Emote.Give, 2); s.Settle();
    Check(s.All.All(p => p.Shown.Count == 0) && a.Flashed.Contains("P2 is too far away or busy.") && a.Total == 20 && b.Total == 20, "too far away: refused, carrots back");
    s.Far = false; s.Now += 2000; s.Clear();
    b.On = false; s.Settle();
    a.Node.Do(Emote.Pat, 2); a.Node.Do(Emote.Hug, 2); a.Node.Do(Emote.Give, 2); s.Settle();
    Check(s.All.All(p => p.Shown.Count == 0) && b.Node.Question == null && b.Total == 20 && a.Total == 20, "switched off: nothing reaches that player");
    b.On = true; s.Settle(); s.Now += 2000; s.Clear();

    for (int i = 0; i < 10; i++) h.Node.Receive(1, Msg(1, 1, 255));
    s.Settle();
    Check(b.Shown.Count == EmoteNode.MaxPerSecond, $"ten waves in one moment: {b.Shown.Count} go through");
    s.Now += 2000; s.Clear();
    h.Node.Receive(1, Msg(1, 5, 255)); h.Node.Receive(1, Msg(1, 1, 255)); h.Node.Receive(1, Msg(1, 2, 255)); h.Node.Receive(1, Msg(1, 0, 255));
    s.Settle();
    Check(b.Node.Looping.Count == 0, "a stop is never held back");

    s.Now += 2000; s.Clear();
    foreach (var m in new[] { Msg(1, 12, 2), Msg(1, 11, 2), Msg(1, 13, 2), Msg(1, 255, 2), Msg(1, 9, 1), Msg(1, 9, 77), Msg(2, 2), Msg(99), Msg(20, 2, 1, 255) })
        h.Node.Receive(1, m);
    s.Settle();
    Check(s.All.All(p => p.Shown.Count == 0), "unknown emotes, 'being patted', oneself, unknown players and host-only messages: ignored");
    b.Node.Receive(1, Msg(20, 1, 1, 255)); b.Node.Receive(0, Msg(20, 77, 1, 255)); b.Node.Receive(0, Msg(20, 1, 12, 255));
    Check(b.Shown.Count == 0, "a client believes only the host, and only about players and emotes there are");

    byte[][] whole = [Msg(1, 1, 255), Msg(2, 1), Msg(3, 5ul, 2, 1, (ushort)3), Msg(4, 5ul, 1), Msg(5, 5ul), Msg(6, "k", 1, 1, 5ul), Msg(20, 1, 1, 255), Msg(21, 1, 8), Msg(22, 5ul, 1, 1, (ushort)3), Msg(23, 5ul, 1), Msg(24, 1)];
    s.Now += 2000;
    foreach (var m in whole)
        for (int n = 0; n < m.Length; n++) { h.Node.Receive(1, m[..n]); b.Node.Receive(0, m[..n]); }
    s.Settle();
    Check(s.All.All(p => p.Shown.Count == 0 && p.Total == 20 && p.Node.Gifts.Count == 0) && h.Node.Deals.Count == 0, "every message cut short anywhere: ignored");
    h.Node.Receive(1, Msg(3, 6ul, 2, 11, (ushort)1, (ushort)1, (ushort)1, (ushort)1, (ushort)1, (ushort)1, (ushort)1, (ushort)1, (ushort)1, (ushort)1, (ushort)1));
    h.Node.Receive(1, Msg(3, 7ul, 2, 1, (ushort)60000)); h.Node.Receive(1, Msg(3, 8ul, 2, 0)); h.Node.Receive(1, Msg(4, 9ul, 200));
    s.Settle();
    Check(h.Node.Deals.Count == 0 && b.Total == 20, "gifts that are too big, empty or of impossible fields: refused");
    var rnd = new Random(5);
    for (int i = 0; i < 300_000; i++)
    {
        var m = new byte[rnd.Next(40)];
        rnd.NextBytes(m);
        if (m.Length > 1) { m[0] = (byte)Ev.Emotes; m[1] = (byte)rnd.Next(1, 7); }
        h.Node.Receive((byte)rnd.Next(1, 4), m);
        if (i % 50 == 0) { s.Now += 500; s.Settle(); }
    }
    Check(h.Total == 20, "300000 random messages to the host: no exception, its carrots untouched");
}

// ---------------------------------------------------------------- emotes of mods

{
    ModEmote Emo(string file, string json) => ModEmote.Read(file, Encoding.UTF8.GetBytes(json));
    string Why(string json) { try { Emo("x", json); return ""; } catch (ContentFiles.BadFile e) { return e.Message; } }
    var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
    var examples = Directory.GetFiles(Path.Combine(root, "examples/emotes/emotes"), "*.json").Order(StringComparer.Ordinal).Select(f => Emo(Path.GetFileNameWithoutExtension(f), File.ReadAllText(f))).ToArray();
    Check(examples.Length >= 4 && Enum.GetValues<ModEmote.Meet>().All(m => examples.Any(e => e.With == m)) && examples.Any(e => e.Loop), $"the {examples.Length} examples can be read and have every kind");

    foreach (var (json, why) in new[]
    {
        ("[]", "{ } expected"), ("{", "JSON"), ("{}", "no \"name\""), ("""{"name":""}""", "1 to 24"), ("""{"name":"a","nme":"b"}""", "\"nme\" isn't"),
        ("""{"name":"a","with":"all"}""", "one of \"nobody\""), ("""{"name":"a","with":"ask","loop":true}""", "\"loop\" is only"), ("""{"name":"a","seconds":31}""", "from 0.2 to 30"),
        ("""{"name":"a","seconds":10,"repeat":4}""", "longer than"), ("""{"name":"a","keys":[{"head":[0,0,0]}]}""", "key 1 has no \"at\""),
        ("""{"name":"a","keys":[{"at":1},{"at":1}]}""", "key 2: \"at\" must"), ("""{"name":"a","keys":[{"at":0,"hed":[0,0,0]}]}""", "isn't a part"),
        ("""{"name":"a","keys":[{"at":0,"head":[0,0]}]}""", "three numbers"), ("""{"name":"a","keys":[{"at":0,"head":[0,0,1e30]}]}""", "from -720"), ("""{"name":"a","keys":[{"at":0,"move":[0,3,0]}]}""", "from -2"),
        ("""{"name":"a","seconds":1,"keys":[{"at":2,"head":[0,0,0]}]}""", "after the end"), ("""{"name":"a","other":{}}""", "\"other\" needs"), ("""{"name":"a","with":"ask","other":{"name":"b"}}""", "isn't something"),
        ("""{"name":"a","keys":[{"at":0,"left_arm":[0,0,0]},{"at":1,"left_paw":[0,0,0]}]}""", "both its arm"), ("""{"name":"a","languages":{"fr":{"nom":"b"}}}""", "isn't a text"), ("""{"name":"a","sound":3}""", "1 to 120"),
    })
        Check(Why(json).Contains(why), $"refused: {json}: {Why(json)}");

    var e = Emo("spin", """{"name":"Spin","seconds":2,"loop":true,"keys":[{"at":0.5,"head":[0,10,0],"left_foot":0.2},{"at":1.5,"head":[0,30,0]}],"languages":{"fr":{"name":"Toupie"}}}""");
    float Head(float t, float loop) => e.Own.Get(ModEmote.Part.Head, t, loop)!.Value.Y;
    Check(Head(0.5f, 2) == 10 && Head(1, 2) == 20 && Head(1.5f, 2) == 30 && Head(0, 2) == 20 && Head(2, 2) == 20 && Head(0, 0) == 10 && Head(2, 0) == 30
          && e.Own.Get(ModEmote.Part.LeftFoot, 1.7f, 2) == (0.2f, 0, 0) && e.Own.Get(ModEmote.Part.Tail, 1, 2) == null, "between the keys, around the end of a loop, and held at the ends without one");
    Lang.Use("fr"); var french = e.Name; Lang.Use("fr-CA"); french += e.Name; Lang.Use("de"); french += e.Name; Lang.Use("en");
    Check(french == "ToupieToupieSpin", "a mod's own translation, else its own words");
    string In(string code, string json) { Lang.Use(code); var m = Emo("a", json); var read = $"{m.Name}/{m.Text("text")}"; Lang.Use("en"); return read; }
    Check(new[] { "en", "fr", "ja", "pt-BR" }.All(c => In(c, """{"name":"Nod","text":"You nod."}""") == "Nod/You nod." && In(c, """{"languages":{"fr":{"name":"Oui","text":"Vous."}}}""") == "Oui/Vous."),
          "only one language: everyone reads it, wherever it is written");
    const string three = """{"languages":{"fr":{"name":"Oui","text":"Vous."},"en":{"name":"Nod"},"de":{"name":"Ja"}}}""";
    Check(In("fr", three) == "Oui/Vous." && In("de", three) == "Ja/" && In("ja", three) == "Nod/" && In("en", three) == "Nod/", "several: one's own, else English, and never two mixed");
    Check(Why("""{"languages":{"fr":{"hint":"b"}}}""").Contains("no \"name\""), "refused: no name in any language");

    foreach (var x in examples) x.Key = "Example/" + x.File;
    Check(ModEmotes.Use(examples) == 0 && ModEmotes.Ids.Count() == examples.Length, "each has a number of its own");
    byte Id(ModEmote.Meet m, bool loop = false) => ModEmotes.Ids.First(i => ModEmotes.Get(i)!.With == m && ModEmotes.Get(i)!.Loop == loop);
    byte alone = Id(ModEmote.Meet.Alone), loops = Id(ModEmote.Meet.Alone, true), touch = Id(ModEmote.Meet.Touch), ask = Id(ModEmote.Meet.Ask);
    Check(Emote.ByKey(Emote.KeyOf(touch)) == touch && Emote.ByKey("wave") == Emote.Wave && Emote.ByKey("") == 0 && Emote.ByKey("x/y") == 0, "found by its name, MOD/FILE");

    var s = new Sim(7);
    var (h, a, b, c) = (s.All[0], s.All[1], s.All[2], s.All[3]);
    s.Settle();
    void Fresh() { s.Now += 2000; s.Clear(); foreach (var p in s.All) p.Heard.Clear(); }
    a.Node.Do(alone); s.Settle();
    Check(s.All.All(p => p.Shown.SequenceEqual([(1, alone)]) && p.Heard.SequenceEqual([(1, Emote.KeyOf(alone), 255)])) && a.Flashed.Count == 1 && b.Flashed.Count == 0, "alone: everyone sees it");
    a.Node.Do(loops); s.Settle();
    Check(c.Node.Looping.GetValueOrDefault((byte)1) == loops, "one that goes on"); a.Node.Do(0); s.Settle();
    Fresh(); a.Node.Do(touch, 2); s.Settle();
    Check(s.All.All(p => p.Shown.SequenceEqual([(1, touch), (2, (byte)(touch + 1))])) && a.Said.Count == 1 && b.Said.Count == 1 && a.Said[0] != b.Said[0] && a.Said[0].Contains("P2") && b.Said[0].Contains("P1") && c.Said.Count == 0, $"touch: {a.Said[0]} / {b.Said[0]}");
    Fresh(); a.Node.Do(ask, 2); s.Settle();
    Check(b.Node.Question is var (qf, qe, _) && qf == 1 && qe == ask && s.All.All(p => p.Shown.Count == 0), "ask: the other is asked first");
    b.Node.Accept(); s.Settle();
    Check(s.All.All(p => p.Shown.SequenceEqual([(1, ask), (2, (byte)(ask + 1))])) && b.Node.Question == null, "accepted: it plays for both");
    Fresh();
    foreach (var m in new[] { Msg(1, touch + 1, 255), Msg(1, ask + 1, 2), Msg(1, 254, 255) }) h.Node.Receive(1, m);
    b.Node.Receive(0, Msg(20, 1, touch + 1, 255)); s.Settle();
    Check(s.All.All(p => p.Shown.Count == 0), "the other player's part, and numbers without an emote, can't be asked for");

    Check(ModEmotes.Use(Enumerable.Repeat(examples.First(x => x.With == ModEmote.Meet.Ask), 200)) == 200 - 120 && ModEmotes.Ids.Max() == 251, "more than there are numbers: the rest is left out");
    ModEmotes.Use([]);

    // Damaged files may only ever be refused.
    var rnd = new Random(3);
    var good = examples.Select(x => File.ReadAllBytes(Path.Combine(root, $"examples/emotes/emotes/{x.File}.json"))).ToArray();
    string? wrong = null;
    for (int i = 0; i < 100_000 && wrong == null; i++)
    {
        var d = (byte[])good[i % good.Length].Clone();
        for (int k = rnd.Next(4); k >= 0; k--) d[rnd.Next(d.Length)] = rnd.Next(2) == 0 ? (byte)rnd.Next(256) : (byte)"0123456789-.e,:[]{}\""[rnd.Next(20)];
        try { var x = ModEmote.Read("x", d); for (float t = 0; t < x.Seconds; t += 0.3f) foreach (var p in Enum.GetValues<ModEmote.Part>()) if (x.Own.Get(p, t, x.Length) is var (v, _, _) && !float.IsFinite(v)) wrong = "not a number"; }
        catch (ContentFiles.BadFile) { }
        catch (Exception x) { wrong = $"{x.GetType().Name} for {Encoding.UTF8.GetString(d)}"; }
    }
    Check(wrong == null, $"100000 damaged emotes: read or refused {wrong}");
}

// ---------------------------------------------------------------- giving carrots, one case at a time

bool hostsCopy = false;
void Case(string what, Action<Sim> act, params int[] totals)
{
    var s = new Sim(2, hostsCopy);
    s.Settle();
    act(s);
    s.Finish();
    var now = s.All.Select(p => p.Total).ToArray();
    Check(now.SequenceEqual(totals) && s.All.All(p => p.Node.Gifts.Count == 0) && s.All[0].Node.Deals.Count == 0, $"{what}: {string.Join(" ", now)} (host and three clients)");
}
Case("client to client", s => s.All[1].Node.Do(Emote.Give, 2), 20, 10, 30, 20);
Case("host to client", s => s.All[0].Node.Do(Emote.Give, 2), 10, 20, 30, 20);
Case("client to host", s => s.All[1].Node.Do(Emote.Give, 0), 30, 10, 20, 20);
Case("fewer than a full gift", s => { s.All[1].Inv = [0, 3, 1]; s.All[1].Node.Do(Emote.Give, 2); }, 20, 0, 24, 20);
Case("no carrots", s => { s.All[1].Inv = [0, 0, 0]; s.All[1].Node.Do(Emote.Give, 2); }, 20, 0, 20, 20);
Case("a full receiver", s => { s.All[2].Cap = 20; s.All[1].Node.Do(Emote.Give, 2); }, 20, 20, 20, 20);
Case("room for 4", s => { s.All[2].Cap = 24; s.All[1].Node.Do(Emote.Give, 2); }, 20, 16, 24, 20);
Case("two gifts at once to a player with room for 14", s => { s.All[2].Cap = 34; s.All[1].Node.Do(Emote.Give, 2); s.All[3].Node.Do(Emote.Give, 2); }, 20, 10, 34, 16);
Case("two players giving to each other", s => { s.All[1].Node.Do(Emote.Give, 2); s.All[2].Node.Do(Emote.Give, 1); }, 20, 20, 20, 20);
Case("asked twice in a row: the second waits", s => { s.All[1].Node.Do(Emote.Give, 2); s.All[1].Node.Do(Emote.Give, 2); }, 20, 10, 30, 20);
Case("the giver goes before the host hears of it", s => { s.All[1].Node.Do(Emote.Give, 2); s.Reconnect(s.All[1]); }, 20, 20, 20, 20);
Case("the receiver goes before the offer arrives", s => { s.All[1].Node.Do(Emote.Give, 2); s.Deliver(1, 0); s.Reconnect(s.All[2]); }, 20, 20, 20, 20);
Case("the receiver goes with its answer on the way", s => { s.All[1].Node.Do(Emote.Give, 2); s.Deliver(1, 0); s.Deliver(0, 2); s.Reconnect(s.All[2]); }, 20, 20, 20, 20);
Case("... and it never comes back", s => { s.All[1].Node.Do(Emote.Give, 2); s.Deliver(1, 0); s.Deliver(0, 2); s.Drop(s.All[2]); s.Settle(); Check(s.All[1].Total == 20, "the giver has them back without the receiver"); s.Reconnect(s.All[2]); }, 20, 20, 20, 20);
Case("the receiver crashes right after taking them", s => { s.All[1].Node.Do(Emote.Give, 2); s.Deliver(1, 0); s.Deliver(0, 2); s.Deliver(2, 0); s.Crash(s.All[2], false); }, 20, 10, 30, 20);
Case("... and has lost its own file", s => { s.All[1].Node.Do(Emote.Give, 2); s.Deliver(1, 0); s.Deliver(0, 2); s.Deliver(2, 0); s.Crash(s.All[2], true); }, 20, 10, 30, 20);
Case("the giver crashes, the gift arrives without it", s => { s.All[1].Node.Do(Emote.Give, 2); s.Deliver(1, 0); s.Crash(s.All[1], false); }, 20, 10, 30, 20);
Case("the giver is full again when they come back", s =>
{
    s.All[1].Cap = 20; s.All[2].Cap = 20;
    s.All[1].Node.Do(Emote.Give, 2);
    s.All[1].Add(10);
    s.Settle();
    Check(s.All[1].Total == 20 && s.All[1].Node.Gifts.Sum(g => g.Fields.Length) == 10, "what has no room waits with the giver");
    s.Crash(s.All[1], false); s.Settle();
    s.All[1].Cap = 40; s.Now += 2000;
}, 20, 30, 20, 20);
Case("carrots of a gift that falls through were sold: paid from the next ones", s =>
{
    s.All[2].Inv = [0, 0, 0];
    s.All[1].Node.Do(Emote.Give, 2);
    s.Deliver(1, 0); s.Deliver(0, 2);
    s.All[2].Take(6); s.All[2].Commit();
    s.Reconnect(s.All[2]); s.Settle();
    Check(s.All[1].Total == 20 && s.All[2].Total == 0 && s.All[2].Owed == 6, "6 sold, 6 owed");
    s.Crash(s.All[2], false);
    s.All[2].Add(9);
}, 20, 20, 3, 20);
Case("the host quits in the middle and hosts again", s => { s.All[1].Node.Do(Emote.Give, 2); s.Deliver(1, 0); s.All[0].Node.Do(Emote.Give, 3); s.RestartHost(); }, 20, 20, 20, 20);

Console.WriteLine("whoever comes back gets the host's copy:");
hostsCopy = true;
Case("the giver goes before the host hears of it", s => { s.All[1].Node.Do(Emote.Give, 2); s.Reconnect(s.All[1]); }, 20, 20, 20, 20);
Case("the receiver goes with its answer on the way", s => { s.All[1].Node.Do(Emote.Give, 2); s.Deliver(1, 0); s.Deliver(0, 2); s.Reconnect(s.All[2]); }, 20, 20, 20, 20);
Case("the receiver crashes right after taking them", s => { s.All[1].Node.Do(Emote.Give, 2); s.Deliver(1, 0); s.Deliver(0, 2); s.Deliver(2, 0); s.Crash(s.All[2], false); }, 20, 10, 30, 20);
Case("the giver goes before it hears that they arrived", s => { s.All[1].Node.Do(Emote.Give, 2); s.Deliver(1, 0); s.Deliver(0, 2); s.Deliver(2, 0); s.Reconnect(s.All[1]); }, 20, 10, 30, 20);
Case("the host crashes before the world with the gift is saved: the givers have them again, the receivers keep them", s => { s.SaveWorld(); s.All[1].Node.Do(Emote.Give, 2); s.All[0].Node.Do(Emote.Give, 3); s.Settle(); s.CrashHost(); }, 20, 20, 30, 30);
Case("the host crashes, the world was saved halfway through the gift: the same", s => { s.All[1].Node.Do(Emote.Give, 2); s.Deliver(1, 0); s.SaveWorld(); s.Settle(); s.CrashHost(); }, 20, 20, 30, 20);
Case("... and after the receiver took them", s => { s.All[1].Node.Do(Emote.Give, 2); s.Deliver(1, 0); s.Deliver(0, 2); s.Deliver(2, 0); s.SaveWorld(); s.Settle(); s.CrashHost(); }, 20, 10, 30, 20);
Case("what was picked up after the save stays, whether the world was saved in between or not", s => { s.All[1].Add(5); s.Settle(); s.SaveWorld(); s.All[1].Add(7); s.All[2].Add(7); s.Settle(); s.CrashHost(); }, 20, 32, 27, 20);
Case("what was sold after the save is back", s => { s.SaveWorld(); s.All[1].Take(5); s.All[1].Commit(); s.Settle(); s.CrashHost(); }, 20, 20, 20, 20);
Case("what was picked up while cut off is gone: the host's world never heard of it", s => { s.Drop(s.All[1]); s.All[1].Add(7); }, 20, 20, 20, 20);

// ---------------------------------------------------------------- and everything at random

int games = 20_000;
long gifts = 0, breaks = 0, off = 0, owed = 0;
int known = 0, underway = 0, miscounted = 0;
for (int seed = 0; seed < games; seed++)
{
    // Even games: messages about gifts also arrive again, at any later time. Odd ones: carrots are sold meanwhile.
    // Half of them with the host's copy for whoever comes back, and with hosts that crash back to their last save.
    var s = new Sim(seed, hostsCopy: seed % 4 >= 2) { Repeats = seed % 2 == 0, Sales = seed % 2 == 1 };
    s.Settle();
    for (int step = 0; step < 120; step++) s.Random();
    // As soon as the host's copies are up to date, what it counts is what there is once every gift has ended. (What there
    // should be is checked below.)
    bool copies = s.HostKnowsAll;
    for (int step = 0; step < 60 && !copies; step++) { s.Random(); copies = s.HostKnowsAll; }
    var before = s.Count(out bool gone, out bool exact);
    s.Finish();
    if (copies)
    {
        known++; if (gone) underway++;
        var after = s.Count(out _, out _);
        if ((exact ? !before.SequenceEqual(after) : before.Sum() != after.Sum()) && miscounted++ < 12)
            Console.WriteLine($"     game {seed}: the host counts {string.Join(" ", before)}, in the end there are {string.Join(" ", after)}");
    }
    gifts += s.Gifts; breaks += s.Breaks;
    // Who sold carrots of a gift that fell through owes them, until they have some again.
    owed += s.All.Sum(p => p.Owed);
    int total = s.All.Sum(p => p.Total - p.Owed) + s.Sold;
    // A sale that never reached the host is gone with its coins, like every action in a gap. With the host's copy it
    // never happened, nor did a pickup: what everyone has fits the host's world exactly. What a player kept from before the
    // host's crash counts as picked up anew.
    var (should, lost) = s.HostsCopy ? (80 + s.All.Sum(p => p.Added), 0) : (s.Expected, s.SalesLost);
    bool right = total <= should && total >= should - lost && (!s.HostsCopy || s.Sold == s.All.Sum(p => p.SoldOwn)) && s.All.All(p => p.Node.Gifts.All(g => g.Is == Gift.State.Owed && p.Total == 0)) && s.All[0].Node.Deals.Count == 0;
    if (!right && off++ < 12) Console.WriteLine($"     game {seed}: {total} carrots, should be {should} (-{lost}), open gifts {s.All.Sum(p => p.Node.Gifts.Count)}, deals {s.All[0].Node.Deals.Count}");
}
Check(off == 0 && gifts > games && breaks > games, $"{games} random games, {gifts} carrots moved, {breaks} connections, players and hosts cut off: no carrot lost or doubled ({owed} still owed)");
Check(miscounted == 0 && underway > 1000, $"{known} times the host knew every inventory, {underway} times with carrots in none of them: it counted them right");
// ---------------------------------------------------------------- files of older versions

PadChecks.Run(Check);
PingChecks.Run(Check);
UiChecks.Run(Check);
Check(ModEmotes.Last < Emote.Point && !Emote.Known(Emote.Point) && !Emote.Alone(Emote.Point), "\"Point here\" on the wheel is no emote, and no mod's has its number");
FileChecks.Run(Check);
CopyChecks.Run(Check);
WorldChecks.Run(Check);
RestoreChecks.Run(Check);
LogChecks.Run(Check);

Console.WriteLine(bad == 0 ? "all good" : $"{bad} FAILED");
return bad;

// ---------------------------------------------------------------- the fake game

sealed class Player(Sim sim, byte id) : IEmoteGame
{
    public EmoteNode Node = null!;
    public int[] Inv = [5, 10, 5]; // carrots by field
    public int Cap = 1000;
    public bool On = true, Loaded = true;
    public object? Conn;            // the client's side of its connection
    public string File = "";        // the inventory with its gifts, as last saved
    public int Added, SoldOwn;      // what was ever put into and sold from this inventory
    public int Total => Inv.Sum();
    public readonly List<(int, byte)> Shown = [];
    public readonly List<string> Said = [], Flashed = [];

    public long NowMs => sim.Now;
    public bool IsHost => id == 0;
    public byte MyId => id;
    public IEnumerable<byte> Others => sim.All.Where(p => p.MyId != id && (sim.HostSide.ContainsKey(p.MyId) || p.MyId == 0)).Select(p => p.MyId).ToList();
    public object? Link(byte player) => !IsHost ? Conn : player == 0 ? this : sim.HostSide.GetValueOrDefault(player);
    public void Send(byte player, byte[] m) => sim.Post(id, player, m);
    public bool InWorld(byte player) => true;
    public bool Near(byte a, byte b) => !sim.Far;
    public bool Enabled => On;
    public bool Ready => Loaded;
    public string PlayerKey => id == 0 ? "" : "key" + id;

    public int[] Take(int n)
    {
        var fields = new List<int>();
        for (int f = 0; f < Inv.Length; f++) while (fields.Count < n && Inv[f] > 0) { Inv[f]--; fields.Add(f); }
        return fields.ToArray();
    }
    public int Put(int[] fields)
    {
        int n = 0;
        foreach (var f in fields) { if (Total >= Cap || f >= Inv.Length) break; Inv[f]++; n++; }
        sim.Gifts += n;
        return n;
    }
    public int[] Undo(int[] fields)
    {
        int n = 0;
        foreach (var w in fields) { int f = Inv[w] > 0 ? w : Array.FindIndex(Inv, c => c > 0); if (f < 0) break; Inv[f]--; n++; }
        return fields[n..];
    }
    public int Owed => Node.Gifts.Where(g => g.Is == Gift.State.Owed).Sum(g => g.Fields.Length);
    public void Add(int n) { Inv[0] += n; Added += n; sim.Expected += n; Commit(); }

    public string Pack()
    {
        var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteStartArray("inv"); foreach (var c in Inv) w.WriteNumberValue(c); w.WriteEndArray();
            w.WriteStartArray("gifts"); foreach (var g in Node.Gifts) g.WriteJson(w); w.WriteEndArray();
            w.WriteNumber("added", Added); w.WriteNumber("sold", SoldOwn);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
    public void Load(string state)
    {
        using var doc = JsonDocument.Parse(state);
        Inv = doc.RootElement.GetProperty("inv").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        Node.Gifts = Gift.ListFrom(doc.RootElement, "gifts");
        (Added, SoldOwn) = (doc.RootElement.GetProperty("added").GetInt32(), doc.RootElement.GetProperty("sold").GetInt32());
    }
    /// <summary>The most of what this player has and what is in their file (WithMoreOf in Players.cs).</summary>
    public void KeepMoreOf(string file)
    {
        using var doc = JsonDocument.Parse(file);
        var other = doc.RootElement.GetProperty("inv").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        for (int f = 0; f < Inv.Length; f++)
            if (other[f] > Inv[f]) { Added += other[f] - Inv[f]; Inv[f] = other[f]; }
    }
    // The host's own inventory only gets into its world save (Sim.SaveWorld).
    public void Commit() { if (IsHost) return; File = Pack(); if (Conn != null) sim.Post(id, 0, [Sim.Report, .. Encoding.UTF8.GetBytes(File)]); }
    public string PackDeals()
    {
        var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) { w.WriteStartArray(); foreach (var d in Node.Deals) d.WriteJson(w); w.WriteEndArray(); }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public void Show(byte player, byte emote) => Shown.Add((player, emote));
    public readonly List<(int, string, int)> Heard = [];
    public void Played(byte player, byte emote, byte other) => Heard.Add((player, Emote.KeyOf(emote), other));
    public string Name(byte player) => "P" + player;
    public void Say(string text) => Said.Add(text);
    public void Flash(string text) => Flashed.Add(text);
}

sealed class Sim
{
    public const byte Report = 200, Sale = 201;
    public readonly Player[] All;
    public readonly Dictionary<byte, object> HostSide = new(); // the host's side of each connection
    public long Now = 1000;
    public bool Far, Repeats, Sales;
    public int Expected = 80, Sold, SalesLost, Gifts, Breaks;

    private readonly Random _rnd;
    private readonly Dictionary<(byte from, byte to), Queue<byte[]>> _wire = new();
    private readonly List<(byte from, byte to, byte[] m)> _old = [];
    private Dictionary<byte, string> _reports = new();
    private readonly HashSet<byte> _inWorld = [1, 2, 3]; // whose reports are from the world that runs now
    private (string world, string deals, Dictionary<byte, string> reports, int sold) _saved;
    public readonly bool HostsCopy;

    public Sim(int seed, bool hostsCopy = false)
    {
        _rnd = new Random(seed);
        HostsCopy = hostsCopy;
        All = Enumerable.Range(0, 4).Select(i => new Player(this, (byte)i)).ToArray();
        foreach (var p in All) { p.Node = new EmoteNode(p); if (!p.IsHost) { p.File = p.Pack(); Connect(p); } }
        if (hostsCopy) foreach (var p in All.Skip(1)) _reports[p.MyId] = p.File; // what they came with
        SaveWorld();
    }

    private Queue<byte[]> Wire(byte from, byte to) => _wire.TryGetValue((from, to), out var q) ? q : _wire[(from, to)] = new();

    public void Post(byte from, byte to, byte[] m)
    {
        byte client = from == 0 ? to : from;
        if (from == 0 ? HostSide.ContainsKey(client) : All[client].Conn != null) Wire(from, to).Enqueue(m);
    }

    private void Cut(byte client)
    {
        SalesLost += Wire(client, 0).Where(m => m[0] == Sale).Sum(m => m[1]);
        Wire(client, 0).Clear();
        Wire(0, client).Clear();
        _old.RemoveAll(o => o.from == client || o.to == client); // nothing of an old connection gets into a new one
    }

    private void Connect(Player p)
    {
        p.Conn = new object();
        HostSide[p.MyId] = new object();
        if (HostsCopy && _reports.ContainsKey(p.MyId)) TakeHostsCopy(p);
    }

    /// <summary>SendInventoryAssignment and ApplyAssignedInventory in Players.cs, and the report that follows at once.</summary>
    private void TakeHostsCopy(Player p)
    {
        p.Load(_reports[p.MyId]);
        if (!_inWorld.Contains(p.MyId)) p.KeepMoreOf(p.File);
        p.Commit();
    }

    /// <summary>The client is gone, and the host has noticed.</summary>
    public void Drop(Player p) { Breaks++; Cut(p.MyId); p.Conn = null; HostSide.Remove(p.MyId); }

    /// <summary>A new connection, maybe before the host noticed that the old one was gone.</summary>
    public void Reconnect(Player p) { Breaks++; Cut(p.MyId); Connect(p); }

    /// <summary>The client's game dies and comes back with its saved inventory, or without that file the host's copy.</summary>
    public void Crash(Player p, bool fileLost)
    {
        if (HostsCopy) { p.Node = new EmoteNode(p); Reconnect(p); return; }
        Reconnect(p);
        p.Node = new EmoteNode(p);
        p.Load(fileLost && _reports.TryGetValue(p.MyId, out var copy) ? copy : p.File);
    }

    /// <summary>The world, with what everyone has in it and the gifts on their way (OnWorldCaptured in Players.cs).</summary>
    public void SaveWorld() => _saved = (All[0].Pack(), All[0].PackDeals(), new(_reports), Sold);

    /// <summary>The host goes back to its menu (which saves its world), quits, and hosts that world again.</summary>
    public void RestartHost()
    {
        SaveWorld();
        All[0].Loaded = false;
        All[0].Node.Stop();
        CrashHost();
    }

    /// <summary>The host's game dies, and hosts the world again as it was last saved.</summary>
    public void CrashHost()
    {
        var h = All[0];
        foreach (var p in All.Skip(1)) Drop(p);
        h.Node = new EmoteNode(h);
        h.Load(_saved.world);
        (_reports, Sold) = (new(_saved.reports), _saved.sold);
        _inWorld.Clear();
        using (var doc = JsonDocument.Parse(_saved.deals)) h.Node.Deals = doc.RootElement.EnumerateArray().Select(Deal.FromJson).ToList();
        h.Loaded = true;
    }

    public bool Deliver(byte from, byte to)
    {
        if (!Wire(from, to).TryDequeue(out var m)) return false;
        Arrive(from, to, m);
        // Not the client's hello (6) and reports: the reliable channel delivers once, and these describe a moment.
        if (Repeats && m[0] == (byte)Ev.Emotes && m[1] is 3 or 4 or 5 or 22 or 23) _old.Add((from, to, m));
        // One frame delivers all that has arrived; the reports come right before what they belong to. Rarely the datagram
        // with the rest comes later, or not at all.
        if (m[0] == Report && HostsCopy && !Sales && _rnd.Next(8) == 0) return true;
        return m[0] != Report || Deliver(from, to);
    }

    private void Arrive(byte from, byte to, byte[] m)
    {
        if (m[0] == Report)
        {
            _reports[from] = Encoding.UTF8.GetString(m.AsSpan(1));
            if (_inWorld.Add(from)) _saved.reports[from] = _reports[from]; // what they came with goes with the last save, too
        }
        else if (m[0] == Sale) Sold += m[1];
        else All[to].Node.Receive(from, m);
    }

    public void Random()
    {
        var p = All[_rnd.Next(4)];
        byte other = (byte)_rnd.Next(4);
        Now += _rnd.Next(400);
        switch (_rnd.Next(26))
        {
            case 0 or 1 or 2 or 3: p.Node.Do(Emote.Give, other); break;
            case 4: p.Cap = p.Total + _rnd.Next(12); break;
            case 5: if (p.Total < p.Cap && !p.IsHost) p.Add(1 + _rnd.Next(p.Cap - p.Total > 5 ? 5 : 1)); break;
            case 6 when !p.IsHost: Reconnect(p); break;
            case 7 when !p.IsHost: Drop(p); break;
            case 8 when !p.IsHost: Crash(p, _rnd.Next(2) == 0 && _reports.GetValueOrDefault(p.MyId) == p.File); break; // an older copy has lost more than gifts
            case 9 when _rnd.Next(4) == 0: RestartHost(); break;
            case 10 when !p.IsHost: p.Loaded = !p.Loaded; break; // in the menu for a while
            case 11: p.On = !p.On; break;
            case 12 when Repeats && _old.Count > 0: { var (f, t, m) = _old[_rnd.Next(_old.Count)]; Arrive(f, t, m); break; }
            case 13 when Sales && !p.IsHost && p.Loaded && p.Total > 0:
                { int n = p.Take(1 + _rnd.Next(8)).Length; p.SoldOwn += n; p.Commit(); if (p.Conn != null) Post(p.MyId, 0, [Sale, (byte)n]); else SalesLost += n; break; }
            case 14 when !p.IsHost && p.Conn == null: Connect(p); break;
            case 15 or 16 or 17: p.Node.Tick(); break;
            case 18 when HostsCopy: SaveWorld(); break;
            case 19 when HostsCopy && _rnd.Next(4) == 0: CrashHost(); break;
            default: if (p.IsHost) Deliver(0, (byte)_rnd.Next(1, 4)); else Deliver(p.MyId, 0); break;
        }
    }

    /// <summary>Until nothing is on its way any more.</summary>
    public void Settle()
    {
        for (int quiet = 0; quiet < 3; quiet++)
        {
            Now += 10;
            foreach (var p in All) p.Node.Tick();
            for (byte i = 1; i < 4; i++) { while (Deliver(i, 0)) quiet = 0; while (Deliver(0, i)) quiet = 0; }
        }
    }

    /// <summary>Everyone is back, in the world, with room.</summary>
    public void Finish()
    {
        Settle();
        foreach (var p in All)
        {
            p.Loaded = p.On = true;
            if (!p.IsHost && p.Conn == null) Connect(p);
        }
        Settle();
        foreach (var p in All.Where(p => p.Node.Gifts.Count > 0)) p.Cap = 100_000;
        for (int i = 0; i < 2; i++) { Now += 2000; Settle(); } // twice: carrots that only arrive now may pay what is owed
    }

    /// <summary>Everyone is connected, and the host's copies of their inventories are what they have right now.</summary>
    public bool HostKnowsAll => All.Skip(1).All(p => p.Conn != null && _reports.GetValueOrDefault(p.MyId) == p.Pack());

    /// <summary>The carrots of each field that all players have or that are underway, less those owed. gone: some are
    /// underway. exact: nothing is to be taken back, for which carrots of another field may have to do.</summary>
    public int[] Count(out bool gone, out bool exact)
    {
        gone = false;
        var host = All[0].Node;
        var notes = All.SelectMany(p => p.Node.Gifts).ToList();
        var n = new int[3];
        foreach (var p in All) for (int f = 0; f < n.Length; f++) n[f] += p.Inv[f];
        foreach (var f in host.Underway(All.Skip(1).SelectMany(p => p.Node.Gifts))) { n[f]++; gone = true; }
        foreach (var g in notes.Where(g => g.Is is Gift.State.In or Gift.State.Owed))
        {
            var deal = g.Is == Gift.State.In ? host.Deals.Find(d => d.Id == g.Id) : null; // null: all of it goes back
            foreach (var f in g.Fields.Skip(deal == null ? 0 : deal.Taken < 0 ? g.Fields.Length : deal.Taken)) n[f]--;
        }
        exact = notes.All(g => g.Is is Gift.State.Out or Gift.State.Back);
        return n;
    }

    public void Clear() { foreach (var p in All) { p.Shown.Clear(); p.Said.Clear(); p.Flashed.Clear(); } }
}

namespace Qcmp
{
    internal static class Log
    {
        public const string PrivateLine = "private: ";
        public static int Errors;
        public static void Info(string _) { }
        public static void Warn(string _) { }
        public static void Error(string _, Exception e) => Errors++;
    }
}
