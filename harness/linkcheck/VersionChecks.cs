// Other versions of the mod and of the original, for linkcheck: whichever side is which, they don't play together, and both are told
// in words. What older ones send and read is written here as their code has it, as they can't be changed any more.
using System.Text;

namespace Qcmp;

internal static class VersionChecks
{
    private static byte[] Text(string s) => [(byte)Encoding.UTF8.GetByteCount(s), .. Encoding.UTF8.GetBytes(s)];

    public static void Run(Action<bool, string> check)
    {
        // Someone knocks at our game.
        byte[] v102 = [1, 17, .. Text("Möhre"), .. Text("1.0.2"), .. new byte[32], 1, 2, 3, 4];
        foreach (var (version, hello, name, says) in new (string, byte[], string, string)[]
        {
            ("0.x", [1, 2, .. Text("Möhre")], "Möhre", "?"),
            ("1.0.2 or 1.0.2.1", v102, "Möhre", "1.0.2"),
            ("1.0.2.2", [1, 17, .. Text("Möhre"), .. Text("1.0.2.2"), .. new byte[32], 1, 2, 3, 4, 0], "Möhre", "1.0.2.2"),
            ("1.0.2.3", [1, 17, .. Text("Möhre"), .. Text("1.0.2.3"), .. new byte[32], 1, 2, 3, 4, 0, 1], "Möhre", "1.0.2.3"),
            ("the original's next", [1, 18, .. Text("Möhre"), .. Text("1.0.3"), 1, 2, 3], "Möhre", "1.0.3"),
            ("a later one that says hello in another way", [1, 30, .. Enumerable.Repeat((byte)255, 40)], "7", "?"),
            ("one that says no more than its number", [1, 31], "7", "?"),
        })
        {
            var line = new BundleChecks.Line(false);
            var host = new Net(line, true, 0, "host") { Password = "x" }; // which is none of their business
            var told = new List<(string, string)>();
            host.OnOtherVersion = (n, v) => told.Add((n, v));
            for (int i = 0; i < 60; i++) { Environment.TickCount64 += 1000; line.In.Enqueue((7, hello)); host.Pump(); } // they ask every second
            var heard = line.Out.Select(p => OldReject(p.data)).Distinct().ToList();
            check(heard is [(Net.ProtocolVersion, "linkcheck (home)", false)] && line.Out.Count is >= 15 and <= 21 && line.Out.All(p => p.to == 7) && host.Peers.Count == 0
                && told is [var t] && t == (name, says), $"{version}: told that it needs {heard.FirstOrDefault().Version}, and the host that {told.FirstOrDefault()} wanted to join");
        }

        // We knock at theirs. What 1.0.2 to 1.0.2.3 read of a Hello before they look at the number, and how they answer.
        {
            var line = new BundleChecks.Line(false);
            var us = new Net(line, false, 7, "Möhre");
            us.Pump();
            using var r = new BinaryReader(new MemoryStream(line.Out[0].data));
            check(line.Out.Count == 1 && r.ReadByte() == 1 && r.ReadByte() is not (>= 17 and <= 100) && r.ReadString() == "Möhre" && r.ReadString() == Mod.Version,
                "an older host understands who we are, and that we are another version");
            void Answer(byte[] data) { Environment.TickCount64 += 1100; line.In.Enqueue((7, data)); us.Pump(); }
            foreach (var (number, theirs, more) in new[] { (17, "1.0.2", 0), (17, "1.0.2.3", 0), (18, "1.0.3", 0), (30, "2.0", 9) })
            {
                Answer([9, (byte)number, .. Text(theirs), .. new byte[more]]);
                check(us.Refused == Net.Refusal.OtherVersion && us.RejectedBy == theirs && !us.Connected, $"a host with {theirs}: our player is told that it has {us.RejectedBy}");
            }
            line.Out.Clear();
            for (int i = 0; i < 5; i++) Answer([8]); // "say Hello again"
            check(line.Out.Count is >= 4 and <= 6 && line.Out.All(p => p.data[0] == 1), "and asks on, for when the host has updated");
        }

        // The other reason why friends of the same version can't come in, and that can change by itself.
        int limit = Net.ClientLimit;
        Net.ClientLimit = 1;
        var s = new Session(2);
        s.Run(7000);
        var (one, two) = s.Games[1].Connected ? (s.Games[1], s.Games[2]) : (s.Games[2], s.Games[1]);
        check(one.Connected && !two.Connected && two.Refused == Net.Refusal.Full, "a full game: the one too many is told so");
        s.Games[0].Remove(one.MyId);
        s.Run(7000);
        check(two.Connected && two.Refused == Net.Refusal.None && one.Refused == Net.Refusal.Removed, "and comes in when someone has gone");
        Net.ClientLimit = limit;
    }

    /// <summary>A Reject as 1.0.2 to 1.0.2.3 read it: the version is shown to the player, and whatever follows it is taken for the host's mods.</summary>
    private static (byte Number, string Version, bool Mods) OldReject(byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
        if (r.ReadByte() != 9) return default;
        return (r.ReadByte(), r.ReadString(), r.BaseStream.Position < r.BaseStream.Length);
    }
}
