// Another player's boomerang and plane (ThrowPath.cs). That the way is the game's own was compared with the game's code when it was written;
// here is what has to stay so: it goes as far as it should, follows the ground, comes back to its player, always ends, and costs little
// whatever comes in.
using System.Diagnostics;

namespace Qcmp;

internal static class ThrowChecks
{
    private static readonly ThrowPath.Settings Own = new(1, 0.5f, 10); // what the game has

    public static void Run(Action<bool, string> check)
    {
        static float? Flat(Vec3 from, float far) => from.Y is >= 0 && from.Y <= far ? 0 : null;
        Vec3 eye = new(100, 1.6f, -50), home = new(100, 1, -51);

        // As the game throws them, at 30 and 144 frames a second.
        string wrong = "";
        float worst = 0;
        foreach (var (speed, reach) in new[] { (10f, 8f), (14f, 15.5f), (20f, 30f) })
            foreach (bool left in new[] { true, false })
            {
                var ends = new List<(float Took, Vec3 Tip)>();
                foreach (float fps in new[] { 30f, 144f })
                {
                    var t = new ThrowPath(1, 1, eye, new(0, 0, speed), reach, left, default, 0, Own);
                    float took = 0, far = 0;
                    Vec3 tip = default;
                    while (took < 20 && t.Fly(1 / fps, home, Flat))
                    {
                        took += 1 / fps;
                        if (t.At.DistanceTo(eye) > far) (far, tip) = (t.At.DistanceTo(eye), t.At);
                        if (took > 1 && MathF.Abs(t.At.Y - 1) > 0.1f) wrong += $" {t.At.Y:F2} m above the ground after {took:F1} s;";
                    }
                    if (took > 4 || MathF.Abs(far - reach) > 0.5f || tip.X < 100 != left || t.At.DistanceTo(home) > 1.5f) wrong += $" {speed} m/s, {reach} m: {took:F1} s, {far:F1} m, ends {t.At.DistanceTo(home):F1} m from its player;";
                    ends.Add((took, tip));
                }
                worst = Math.Max(worst, ends[0].Tip.DistanceTo(ends[1].Tip));
                if (MathF.Abs(ends[0].Took - ends[1].Took) > 0.1f) wrong += $" {ends[0].Took:F2} s or {ends[1].Took:F2} s;";
            }
        check(wrong == "" && worst < 1, $"a boomerang goes as far as it should, a metre above the ground, and comes back to its player, at any frame rate{wrong}");

        // Told of a wall a little before or after it is there.
        var hits = new ThrowPath(1, 1, eye, new(0, 0, 16), 20, false, default, 0, Own);
        for (int i = 0; i < 30; i++) hits.Fly(1 / 60f, home, Flat);
        var (was, at) = (hits.Shown, hits.At);
        hits.Turn(new(at.X, at.Y, at.Z + 0.8f), new(0, 0, -12));
        float jump = hits.Shown.DistanceTo(was);
        hits.Fly(1 / 60f, home, Flat);
        float back = 1 / 60f;
        while (back < 20 && hits.Fly(1 / 60f, home, Flat)) back += 1 / 60f;
        check(jump < 0.01f && back < 3, $"one that hits a wall comes back from there, without a jump ({jump * 100:F0} cm), after {back:F1} s");

        // Its player runs from it, or is gone high above: after the longest time it comes straight, and in the end it is gone.
        var chases = new ThrowPath(1, 1, eye, new(0, 0, 10), 8, false, default, 0, Own);
        float chased = 0;
        while (chased < 60 && chases.Fly(1 / 60f, new(100, 1, -51 - 9.5f * MathF.Min(chased, 11)), Flat)) chased += 1 / 60f;
        var never = new ThrowPath(1, 1, eye, new(0, 0, 10), 8, false, default, 0, Own);
        float ends2 = 0;
        while (ends2 < 60 && never.Fly(1 / 60f, new(9000, 9000, 0), Flat)) ends2 += 1 / 60f;
        check(chased is > 10 and < 15.1f && ends2 < 15.1f, $"and always ends: after {chased:F1} s behind one who runs, after {ends2:F1} s if they are out of reach");

        // Whatever Guard lets through: numbers stay numbers, and none of them makes it work long.
        var rng = new Random(7);
        float[] odd = [0, 1e-30f, -1e-30f, 0.01f, 1, -1, 1000, -1000, 99];
        float Any() => odd[rng.Next(odd.Length)];
        int asked = 0, nonsense = 0;
        float? Counted(Vec3 from, float far) { asked++; return rng.Next(3) == 0 ? null : from.Y - rng.NextSingle() * far; }
        var clock = Stopwatch.StartNew();
        for (int n = 0; n < 2000; n++)
        {
            var place = new Vec3(Any() * 1e6f, Any() * 1e6f, Any());
            var t = new ThrowPath(1, 1, place, new(Any(), Any(), Any()), Math.Abs(Any()), n % 2 == 0, default, 0, Own);
            for (int i = 0; i < 20; i++)
            {
                if (rng.Next(5) == 0) t.Turn(new(Any(), Any(), Any()), new(Any(), Any(), Any()));
                if (!t.Fly(i % 7 == 0 ? 1 : 1 / 60f, rng.Next(2) == 0 ? place : home, Counted)) break;
                if (!float.IsFinite(t.Shown.X + t.Shown.Y + t.Shown.Z + t.Ahead.X + t.Ahead.Y + t.Ahead.Z)) nonsense++;
            }
        }
        check(nonsense == 0 && asked / 2000 < 20 * 200, $"odd numbers do no harm: {asked / 2000} looks at the ground for each of 2000 with seconds to catch up, {clock.ElapsedMilliseconds} ms in all");

        // A plane, 84 m and another 60 to leave.
        var plane = new PlanePath(1, new(0, 22, 0), new(45, 0, 0), 84, 60, 100.5f, 0.8f);
        var over = plane.Where(100.5f + 84 / 45f);
        var gone = plane.Where(100.5f + 145 / 45f);
        check(!plane.Comes(100.4f) && plane.Comes(100.5f) && plane.Where(100.5f).Loud == 0 && over is { Size: 1, Loud: 1, Gone: false } && over.At.DistanceTo(new(84, 22, 0)) < 0.01f
            && MathF.Abs(over.Heading - 90) < 0.01f && gone is { Gone: true, Size: 0, Loud: 0 }, "a plane comes when it should, flies straight over, and is small, silent and gone at the end");
        check(new PlanePath(1, default, default, float.MaxValue, 1e-30f, 0, 0).Where(21).Gone, "and one that never gets on goes as well");
    }
}
