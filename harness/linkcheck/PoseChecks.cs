// What the streams say of boxes, robots and creatures (Poses.cs), and where a player looks: that it comes out as it went in, and
// how much it is.
namespace Qcmp;

internal static class PoseChecks
{
    private static readonly Random Rng = new(11);
    private static readonly Vec3 Somewhere = new(812.345f, -17.25f, 2040.5f);

    private static Quat AnyTurn()
    {
        float N() => (float)(Rng.NextDouble() * 2 - 1);
        while (true)
        {
            var (x, y, z, w) = (N(), N(), N(), N());
            float length = MathF.Sqrt(x * x + y * y + z * z + w * w);
            if (length is > 0.1f and <= 1) return new(x / length, y / length, z / length, w / length);
        }
    }

    /// <summary>The angle between two rotations.</summary>
    private static double Off(Quat a, Quat b)
    {
        double dot = Math.Abs((double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z + (double)a.W * b.W);
        double Square(Quat q) => (double)q.X * q.X + (double)q.Y * q.Y + (double)q.Z * q.Z + (double)q.W * q.W;
        double apart = Math.Sqrt(Math.Max(0, Square(a) * Square(b) - dot * dot)); // the arc cosine of dot is of no use this close to 1
        return 2 * Math.Atan2(apart, dot) * 180 / Math.PI;
    }

    private static bool Same(Vec3 a, Vec3 b) => (a.X, a.Y, a.Z) == (b.X, b.Y, b.Z);

    private static List<T> Sent<T>(byte stream, List<T> poses, int most, Action<T, BinaryWriter> write, Func<BinaryReader, T> read, out int bytes, out bool fit)
    {
        var got = new List<T>();
        (bytes, fit) = (0, true);
        foreach (var packet in Poses.Packets(stream, poses, most, write))
        {
            bytes += packet.Length;
            fit &= packet.Length + 2 + 3 <= Guard.MaxBundle && Guard.Stream(0, packet); // its own head, and that of a bundle with it
            using var r = new BinaryReader(new MemoryStream(packet));
            fit &= r.ReadByte() == stream;
            for (int n = r.ReadUInt16(); n > 0; n--) got.Add(read(r));
            fit &= r.BaseStream.Position == packet.Length;
        }
        return got;
    }

    public static void Run(Action<bool, string> check)
    {
        double worst = 0;
        List<Quat> turns = [new(0, 0, 0, 1), new(0, 0, 0, -1), new(1, 0, 0, 0), new(0, -1, 0, 0), new(0.5f, 0.5f, 0.5f, 0.5f), new(-0.5f, 0.5f, -0.5f, 0.5f),
            new(0.70710678f, 0, 0, 0.70710678f), new(0, -0.70710678f, 0, 0.70710678f), .. Enumerable.Range(0, 100_000).Select(_ => AnyTurn())];
        var boxes = turns.Select((q, i) => new BoxPose(i, Somewhere, q, (byte)(i % 5))).ToList();
        var got = Sent(1, boxes, 40, (b, w) => b.Write(w), BoxPose.Read, out int bytes, out bool fit);
        for (int i = 0; i < boxes.Count; i++) worst = Math.Max(worst, Off(boxes[i].Turn, got[i].Turn));
        check(fit && worst < 0.01 && got.Count == boxes.Count && Off(new(0, 0, 0, 1), got[0].Turn) == 0
              && boxes.Zip(got).All(p => p.First.Id == p.Second.Id && p.First.Flags == p.Second.Flags && Same(p.First.At, p.Second.At)),
            $"boxes: {boxes.Count} poses come out as they went in, rotations at most {worst:F4} degrees off; {bytes / (double)boxes.Count:F1} bytes each");

        var robots = Enumerable.Range(0, 40).Select(i => new RobotPose((uint)i * 77, Somewhere, turns[i], i % 4 == 0 ? new RobotLook(-i, float.PositiveInfinity, i, 0.5f, 1u << 31 | 3) : null)).ToList();
        var robotsGot = Sent(2, robots, 20, (p, w) => p.Write(w), RobotPose.Read, out bytes, out fit);
        check(fit && robots.Zip(robotsGot).All(p => (p.First.Key, p.First.Look) == (p.Second.Key, p.Second.Look) && Same(p.First.At, p.Second.At) && Off(p.First.Turn, p.Second.Turn) < 0.01),
            "robots too, with and without what they look like");
        Sent(2, robots.ConvertAll(p => p with { Look = new() }), 20, (p, w) => p.Write(w), RobotPose.Read, out int most, out fit);
        Sent(2, robots.ConvertAll(p => p with { Look = null }), 20, (p, w) => p.Write(w), RobotPose.Read, out int least, out _);
        check(fit, $"robots: {least / 40.0:F1} bytes each while nothing but the place changes, else {most / 40.0:F1}");

        var creatures = Enumerable.Range(0, 16).Select(i => new CreaturePose((uint)i, i % 10 == 3 ? $"runtime/{Guid.NewGuid():N}" : null, Somewhere, turns[i], i, float.PositiveInfinity, (byte)(i % 4))).ToList();
        var creaturesGot = Sent(3, creatures, 16, (c, w) => c.Write(w), CreaturePose.Read, out bytes, out fit);
        check(fit && creatures.Zip(creaturesGot).All(p => (p.First.Key, p.First.Id, p.First.Anim, p.First.Time, p.First.Flags) == (p.Second.Key, p.Second.Id, p.Second.Anim, p.Second.Time, p.Second.Flags)
              && Same(p.First.At, p.Second.At) && Off(p.First.Turn, p.Second.Turn) < 0.01), $"creatures too, with and without their ids; {bytes / 16.0:F1} bytes each with that of every tenth");
        int ids = Sent(3, creatures.ConvertAll(c => c with { Id = "runtime/0123456789abcdef0123456789abcdef" }), 16, (c, w) => c.Write(w), CreaturePose.Read, out bytes, out _).Count;
        check(ids == 16 && bytes < 1300, $"and all ids in one packet, for someone who just came: {bytes} bytes");

        // A point and a whole rotation, as they are in many messages: one number of 4 bytes after the other.
        var told = new MemoryStream();
        using (var w = new BinaryWriter(told)) { w.WriteVec(new(1, -2.5f, float.MaxValue)); w.WriteQuat(new(0.25f, -0.0f, 3, 4)); }
        float[] numbers = [1, -2.5f, float.MaxValue, 0.25f, -0.0f, 3, 4];
        var back = new BinaryReader(new MemoryStream(told.ToArray()));
        var (point, whole) = (back.ReadVec(), back.ReadQuat());
        check(told.ToArray().SequenceEqual(numbers.SelectMany(BitConverter.GetBytes)) && Same(point, new(1, -2.5f, float.MaxValue))
              && (whole.X, whole.Y, whole.Z, whole.W) == (0.25f, -0.0f, 3, 4), "a point and a whole rotation are told number by number: 12 and 16 bytes");

        // Where a player is and looks, through a host.
        var s = new Session(2);
        s.Run(1000);
        float seen = 0;
        bool place = true;
        foreach (var (yaw, pitch) in new[] { (0f, 0f), (90, -89.9f), (179.99f, 89.9f), (-180, 12.34f), (359.5f, -45), (725.25f, 1), (-1000.5f, -1) })
        {
            s.EachFrame = g => { if (!g.IsHost && g.MyId == 1) g.SendLocalState(Somewhere, yaw, pitch, 5, 7, 201); };
            s.Run(100);
            foreach (var g in new[] { s.Games[0], s.Games[2] })
            {
                var last = g.Peers[1].Last;
                seen = Math.Max(seen, Math.Max(MathF.Abs(MathF.IEEERemainder(last.Yaw - yaw, 360)), MathF.Abs(last.Pitch - pitch)));
                place &= Same(last.Pos, Somewhere) && last is { Flags: 5, Tool: 7, Work: 201 };
            }
        }
        check(place && seen < 0.01f, $"where a player is and looks, and what their tool does, reaches the host and the others, at most {seen:F4} degrees off");

        // The number that tells an old packet from a new one starts again at 0 after an hour.
        bool still = true;
        int n = 0;
        s.Delay = (_, _) => Rng.Next(60);
        s.EachFrame = g =>
        {
            if (g.IsHost || g.MyId != 1) return;
            for (int k = 0; k < 20; k++) g.SendLocalState(new(++n, 0, 0), 0, 0, 1);
        };
        float before = 0;
        for (int i = 0; i < 400; i++)
        {
            s.Run(100);
            float at = s.Games[2].Peers[1].Last.Pos.X;
            still &= at > before;
            before = at;
        }
        check(still && n > 70_000, $"{n} places of a player, with packets overtaking each other: it never goes back or stops");
    }
}
