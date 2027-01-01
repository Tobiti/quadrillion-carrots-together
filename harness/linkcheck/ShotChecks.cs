// Another player's grenade (ShotPath.cs): that it flies as the game's own does, leaves the launcher smoothly, and that the right one goes
// when one is told to have gone off.
namespace Qcmp;

internal static class ShotChecks
{
    private static readonly Vec3 Down = new(0, -12, 0); // what the game has

    public static void Run(Action<bool, string> check)
    {
        // The game's physics: first the speed changes, then the place, 50 times a second.
        float worst = 0, length = 0;
        foreach (var start in new Vec3[] { new(0, 4, 13), new(18, 21, -3), new(-2, 29, 1), new(20, -8, 15) })
        {
            var (pos, speed) = (new Vec3(510, 8, -340), start);
            var path = new ShotPath(1, pos, start, default, 100, 0);
            for (int step = 1; step <= 400; step++) // the 8 s that it has at most
            {
                speed = Plus(speed, Down, ShotPath.Step);
                var was = pos;
                pos = Plus(pos, speed, ShotPath.Step);
                length += pos.DistanceTo(was);
                worst = Math.Max(worst, pos.DistanceTo(path.Where(100 + step * ShotPath.Step, Down)));
            }
        }
        check(worst < 0.02f, $"a grenade's copy is where the game's steps take the real one, for 8 s: {worst * 1000:F1} mm off at most on {length:F0} m");

        // From the figure's launcher, a metre off, onto that way.
        var shot = new ShotPath(1, new(0, 2, 0), new(0, 4, 13), new(0.3f, -0.6f, -0.7f), 0, 0);
        var seen = shot.Shown(0);
        bool starts = seen.DistanceTo(new(0.3f, 1.4f, -0.7f)) < 0.001f;
        float fastest = 0;
        for (float t = 1 / 60f; t < 0.5f; t += 1 / 60f)
        {
            shot.At = shot.Where(t, Down);
            var now = shot.Shown(t);
            fastest = Math.Max(fastest, now.DistanceTo(seen) * 60);
            seen = now;
        }
        check(starts && seen.DistanceTo(shot.At) == 0 && fastest < 22, $"it starts in the figure's hands and is soon on its way, without a jump ({fastest:F0} m/s at most, the real one {13.6f})");

        // Two players side by side, as fast as the game lets them and twice that, each told a little later or sooner than it happened.
        int wrong = 0, left = 0, all = 0, others = 0;
        for (int seed = 0; seed < 200; seed++)
        {
            var rng = new Random(seed);
            var flying = new List<ShotPath>();
            var todo = new PriorityQueue<(bool Fired, int Number, byte By, Vec3 Speed, Vec3 Place), float>();
            foreach (byte by in new byte[] { 1, 2 })
            {
                float told = 0;
                for (int n = 0; n < 40; n++)
                {
                    float at = n * 0.35f + rng.NextSingle() * 0.02f, flies = 1 + rng.NextSingle();
                    var speed = new Vec3(rng.NextSingle() * 2, 6, 25);
                    var from = new Vec3(by * 1.5f, 2, 0);
                    todo.Enqueue((true, by * 1000 + n, by, speed, from), told = Math.Max(told, at + 0.04f + rng.NextSingle() * 0.06f)); // in order
                    todo.Enqueue((false, by * 1000 + n, by, speed, new ShotPath(by, from, speed, default, 0, 0).Where(flies, Down)), at + flies + 0.04f + rng.NextSingle() * 0.06f);
                }
            }
            while (todo.TryDequeue(out var e, out float now))
            {
                foreach (var s in flying) s.At = s.Where(now, Down);
                if (e.Fired) { flying.Add(new(e.By, e.Place, e.Speed, default, now, e.Number)); continue; }
                int i = ShotPath.WentOff(flying, e.By, e.Place);
                all++;
                if (i < 0) { left++; continue; }
                if (flying[i].By != e.By) others++;
                if (flying[i].Body != e.Number) wrong++;
                flying.RemoveAt(i);
            }
            left += flying.Count;
        }
        check(others == 0 && left == 0 && wrong <= all / 100, $"{all} grenades of two players at once: {wrong} times another one of the same player went, {left} stayed");
        check(ShotPath.WentOff([new(2, default, default, default, 0, 0)], 1, default) == -1 && ShotPath.WentOff([new(1, default, default, default, 0, 0)], 1, new(0, 9, 0)) == -1,
            "an explosion far from any, or of somebody else, takes none");
    }

    private static Vec3 Plus(Vec3 a, Vec3 b, float times) => new(a.X + b.X * times, a.Y + b.Y * times, a.Z + b.Z * times);
}
