// Pointing at a place (PingMark.cs): which messages of another player count, how long a mark stays, and where on the screen it is.
using System.Numerics;
using Qcmp;
using static Qcmp.PingMark;

static class PingChecks
{
    private const float Wide = 16f / 9;

    public static void Run(Action<bool, string> check)
    {
        // ---------------------------------------------------------------- what counts

        var (a, b, c) = (new Vector3(1, 2, 3), new Vector3(4, 5, 6), new Vector3(7, 8, 9));
        long now = 50_000;
        var mark = new PingMark();
        check(!mark.Step(now) && !mark.Shown, "ping: nothing is there before anybody points");
        mark.Want(a);
        check(mark.Step(now) && mark.Shown && mark.At == a && !mark.Step(now), "a place is shown at once, and is news once");
        check(!mark.Step(now += ShowMs - 1) && mark.Shown && !mark.Step(now += 1) && !mark.Shown, "for 8 seconds");
        mark.Want(a);
        mark.Step(now);
        now += 5000;
        mark.Want(b);
        check(mark.Step(now) && mark.At == b && !mark.Step(now += ShowMs - 1) && mark.Shown, "a new place takes the old one's, and has its own 8 seconds");
        mark.Step(now += 1);

        mark.Want(a); // sent 500 ms apart, but after a hitch both come together
        mark.Step(now);
        mark.Want(c);
        bool early = mark.Step(now + 16);
        check(!early && mark.At == a && mark.Step(now + TakeGapMs) && mark.At == c, "two that come at once: the second a moment later, as it's the one that counts");

        now += 20_000;
        int shown = 0;
        long began = now;
        for (; now < began + 3000; now += 16)
        {
            for (int i = 0; i < 1000; i++) mark.Want(new Vector3(now, i, 0));
            if (mark.Step(now)) shown++;
        }
        check(shown is >= 9 and <= 3000 / TakeGapMs + 1, $"a flood from another PC, 1000 in every frame for 3 seconds: shown {shown} times");
        check(SendGapMs > TakeGapMs, "what a player can send is never too much for the others");

        check(Fits(a) && Fits(new(-900, -60, 1200)) && new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1e30f, -World * 1.01f }.All(
            x => !Fits(new(x, 0, 0)) && !Fits(new(0, x, 0)) && !Fits(new(0, 0, x))), "places outside of any world are left out");

        // ---------------------------------------------------------------- on the screen

        var ahead = Where(new(0, 0, 10), default, Quaternion.Identity, 60, Wide);
        check(Near(ahead.X, 0.5f) && Near(ahead.Y, 0.5f) && !ahead.Edge, "straight ahead is in the middle");
        // Unity's own numbers: with 90 degrees from bottom to top, as far up as ahead is the upper edge.
        var up = Where(new(0, 5, 10), default, Quaternion.Identity, 90, Wide);
        var right = Where(new(10, 0, 10), default, Quaternion.Identity, 90, Wide);
        check(Near(up.Y, 0.75f) && Near(right.X, 0.5f + 0.5f / Wide) && Near(right.Y, 0.5f), "half the way up, and as far to the right as a wide screen makes it");

        // Against another way to work it out: the camera's three directions, from its yaw and pitch.
        var random = new Random(5);
        float worst = 0;
        int seen = 0, outside = 0;
        for (int i = 0; i < 20_000; i++)
        {
            float yaw = Next(-180, 180), pitch = Next(-89, 89), fov = Next(40, 100), aspect = Next(1.2f, 3.6f);
            Vector3 eye = new(Next(-500, 500), Next(-50, 50), Next(-500, 500)), at = eye + new Vector3(Next(-200, 200), Next(-50, 50), Next(-200, 200));
            var s = Where(at, eye, Look(yaw, pitch), fov, aspect);
            if (!(s.X is >= 0.03f and <= 0.97f && s.Y is >= 0.07f and <= 0.93f)) outside++;
            var (sy, cy) = MathF.SinCos(yaw * MathF.PI / 180);
            var (sp, cp) = MathF.SinCos(pitch * MathF.PI / 180); // above 0 looks down, as in the game
            Vector3 forward = new(sy * cp, -sp, cy * cp), side = new(cy, 0, -sy), above = new(sy * sp, cp, cy * sp), d = at - eye;
            float z = Vector3.Dot(d, forward), half = MathF.Tan(fov * MathF.PI / 360);
            float x = Vector3.Dot(d, side) / (z * half * aspect), y = Vector3.Dot(d, above) / (z * half);
            bool inside = z > 0.1f && MathF.Abs(x) < 0.9f && MathF.Abs(y) < 0.74f;
            if (!inside) continue;
            seen++;
            worst = MathF.Max(worst, s.Edge ? 1 : MathF.Max(MathF.Abs(s.X - 0.5f - x / 2), MathF.Abs(s.Y - 0.5f - y / 2)));
        }
        check(seen > 1000 && worst < 0.001f, $"{seen} places in front of a camera that looks anywhere: off by {worst:F5} of the screen at most");
        check(outside == 0, "and none of the others is outside of the screen");

        Spot At(float x, float y, float z) => Where(new(x, y, z), default, Quaternion.Identity, 60, Wide);
        check(At(10, 0, -10) is { Edge: true, X: > 0.9f, Turn: -90 } && At(-10, 0, -10) is { Edge: true, X: < 0.1f, Turn: 90 }, "behind the player: to the side on which it is, and the tip points there");
        check(At(0.1f, 3, -40) is { X: > 0.9f } s1 && Near(s1.Y, 0.5f, 0.1f), "right behind, a little higher: the way is to turn round, not to look up");
        check(At(0, 30, 1) is { Edge: true, Y: > 0.85f, Turn: 180 or -180 } && At(0, -30, 1) is { Edge: true, Y: < 0.15f } s2 && Near(s2.Turn, 0), "above and below");
        check(At(0, 0, 0) is { Edge: true } s3 && !float.IsNaN(s3.X + s3.Y + s3.Turn), "the player's own eye is a place too");
        check(Side(0) == 0 && Side(90) == 1 && Side(180) == 2 && Side(-180) == 2 && Side(-90) == 3 && Side(44) == 0 && Side(-46) == 3, "the name is where the pin isn't");

        // Turning round slowly, it goes along the edge and never jumps, but from one side to the other behind the player.
        float jump = 0;
        int jumps = 0;
        for (float yaw = 0; yaw < 360; yaw += 0.1f)
        {
            var (one, two) = (Where(new(3, 4, 30), default, Look(yaw, 10), 60, Wide), Where(new(3, 4, 30), default, Look(yaw + 0.1f, 10), 60, Wide));
            float way = MathF.Max(MathF.Abs(one.X - two.X), MathF.Abs(one.Y - two.Y));
            if (way > 0.5f) jumps++; else jump = MathF.Max(jump, way);
        }
        check(jumps == 1 && jump < 0.01f, $"all the way round it jumps {jumps} time, and moves by {jump:F4} of the screen for a tenth of a degree");

        check(Alpha(100, 100) == 1 && Near(Alpha(100, 0.5f), 0.3f) && Alpha(ShowMs, 100) == 0 && Alpha(ShowMs - FadeMs / 2, 100) is > 0.4f and < 0.6f, "pale up close, and it fades at the end");
        check(Scale(0) > 1.5f && Scale(250) == 1 && Scale(5000) == 1, "it comes in large");

        // ---------------------------------------------------------------- the picture and the keys

        const int size = 128;
        var pixels = Picture(size);
        byte Opaque(int x, int y) => pixels[(y * size + x) * 4 + 3];
        byte Bright(int x, int y) => pixels[(y * size + x) * 4];
        int all = 0;
        for (int n = size; n > 0; n /= 2) all += n * n * 4;
        check(pixels.Length == all, "the picture has room for all its smaller sizes");
        check(Opaque(64, 4) > 200 && Opaque(50, 4) == 0 && Opaque(2, 2) == 0 && Opaque(125, 125) == 0 && Opaque(64, 87) == 255, "a pin: its tip is in the middle of the lower edge");
        check(Bright(64, 87) < 60 && Bright(84, 87) == 255 && Bright(64, 60) == 255, "white for the player's colour, with a dark rim and dot");
        if (Environment.GetEnvironmentVariable("PING_PICTURE") is { Length: > 0 } path) File.WriteAllBytes(path, pixels[..(size * size * 4)]);

        check(new[] { MiddleButton, FourthButton, FifthButton, 'V', 0x75 }.All(k => new[] { true, false }.All(down => Pressed(Message(k, down).Msg, Message(k, down).WParam) == (k, down))), "each key and button is known by what the window hears");
        check(Pressed(0x209, 0) == (MiddleButton, true) && Pressed(0x20D, 2 << 16 | 0x40) == (FifthButton, true), "also the second of two quick clicks");
        check(new uint[] { 0x200, 0x201, 0x202, 0x204, 0x205, 0x20A, 0x102, 0x104, 0x08 }.All(m => Pressed(m, 'V') == null), "and nothing else counts");

        float Next(float from, float to) => from + random.NextSingle() * (to - from);
    }

    private static bool Near(float a, float b, float by = 0.001f) => MathF.Abs(a - b) <= by;

    /// <summary>As Unity turns a camera: first down, then to the right.</summary>
    private static Quaternion Look(float yaw, float pitch) =>
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * MathF.PI / 180) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch * MathF.PI / 180);
}
