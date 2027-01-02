using System.Numerics;

namespace Qcmp;

/// <summary>What of pointing at a place needs no game (Pings.cs has the rest): which messages of another player count and for how long
/// a mark stays, and where it is on the screen. Pictures.cs has its picture. harness/emotecheck tests it.</summary>
internal sealed class PingMark
{
    public const int ShowMs = 8000, FadeMs = 600;
    /// <summary>A player can send one this often. Two that were sent so far apart can arrive closer together, so the others take them at a shorter distance.</summary>
    public const int SendGapMs = 500, TakeGapMs = 300;
    /// <summary>How far a player can point, and how far from the middle of the world a place can be: the farthest ground is at about 1000.</summary>
    public const float Reach = 500, World = 10_000;

    public static bool Fits(Vector3 at) => MathF.Abs(at.X) <= World && MathF.Abs(at.Y) <= World && MathF.Abs(at.Z) <= World; // not with NaN either

    public Vector3 At { get; private set; }
    public bool Shown { get; private set; }
    private Vector3 _next;
    private bool _waiting;
    private long _sinceMs = -TakeGapMs;

    /// <summary>The player points there. However many of these come, the last one counts and nothing piles up.</summary>
    public void Want(Vector3 at) => (_next, _waiting) = (at, true);

    public long Age(long now) => now - _sinceMs;

    /// <summary>Every frame. True: from now on it is somewhere else, or there again.</summary>
    public bool Step(long now)
    {
        if (_waiting && Age(now) >= TakeGapMs)
        {
            (At, _waiting, _sinceMs, Shown) = (_next, false, now, true);
            return true;
        }
        if (Shown && Age(now) >= ShowMs) Shown = false;
        return false;
    }

    // ---------------------------------------------------------------- on the screen

    /// <summary>X, Y: from (0, 0) at the bottom left of the screen to (1, 1). Turn: which way the tip points, in degrees, clockwise from
    /// straight down. At the edge, for a place that can't be seen now, that is the way to turn.</summary>
    public readonly record struct Spot(float X, float Y, float Turn, bool Edge);

    private const float SideEdge = 0.92f, TopEdge = 0.72f; // of the way from the middle: above it there is room for the pin and the name

    /// <summary>fov: from the bottom to the top, in degrees, as Unity has it. aspect: width by height.</summary>
    public static Spot Where(Vector3 at, Vector3 eye, Quaternion look, float fov, float aspect)
    {
        var d = Vector3.Transform(at - eye, Quaternion.Conjugate(look)); // X to the right, Y up, Z ahead
        float half = MathF.Tan(fov * (MathF.PI / 360)), wide = aspect * SideEdge;
        if (d.Z > 0.01f)
        {
            float x = d.X / (d.Z * half), y = d.Y / (d.Z * half); // the top is at 1
            if (MathF.Abs(x) <= wide && MathF.Abs(y) <= TopEdge) return new(0.5f + x / aspect / 2, 0.5f + y / 2, 0, false);
        }
        // Behind the player it is to the left or to the right, not above, however little it is to the side.
        float side = d.Z >= 0 ? d.X : MathF.CopySign(MathF.Sqrt(d.X * d.X + d.Z * d.Z), d.X), up = d.Y;
        float length = MathF.Sqrt(side * side + up * up);
        if (!(length > 0.001f)) return new(0.5f, 0.5f - TopEdge / 2, 0, true); // at the player's own eye
        (side, up) = (side / length, up / length);
        float far = MathF.Min(wide / MathF.Max(MathF.Abs(side), 1e-6f), TopEdge / MathF.Max(MathF.Abs(up), 1e-6f));
        return new(0.5f + side * far / aspect / 2, 0.5f + up * far / 2, MathF.Atan2(-side, -up) * (180 / MathF.PI), true);
    }

    /// <summary>Where its name has room: 0 above the pin, 1 to the right of it, 2 below, 3 to the left.</summary>
    public static int Side(float turn) => (int)MathF.Round(turn / 90) & 3;

    /// <summary>How much of it is to be seen: it goes out at its end, and up close it mustn't hide what it is about.</summary>
    public static float Alpha(long age, float metres) =>
        Math.Clamp((ShowMs - age) / (float)FadeMs, 0, 1) * Math.Clamp(0.3f + (metres - 2) / 8, 0.3f, 1);

    /// <summary>It comes in large, so that it is noticed.</summary>
    public static float Scale(long age) => 1 + 0.8f * (1 - Math.Clamp(age / 250f, 0, 1));

    // ---------------------------------------------------------------- several at the same place

    /// <summary>Which of those at the same place one is, 0 is the newest, and how many there are. First: where the newest is among all.</summary>
    public readonly record struct Among(int Level, int Count, int First);

    /// <summary>So many pins stand around a place. Of more than that there are only the names.</summary>
    public const int Fan = 3;
    private const float Near = 0.045f; // of the screen's height: then one pin hides the other

    /// <summary>ages: how long each is there. No more than 32 of them.</summary>
    public static void Together(ReadOnlySpan<Spot> spots, ReadOnlySpan<long> ages, float aspect, Span<Among> among)
    {
        Span<int> count = stackalloc int[spots.Length]; // of those around it, for the newest of them
        int done = 0;
        for (int round = 0; round < spots.Length; round++)
        {
            int next = -1;
            for (int i = 0; i < spots.Length; i++)
                if ((done >> i & 1) == 0 && (next < 0 || ages[i] < ages[next])) next = i;
            done |= 1 << next;
            int first = next;
            for (int i = 0; i < spots.Length; i++)
                if (count[i] > 0 && spots[i].Edge == spots[next].Edge && MathF.Abs(spots[i].X - spots[next].X) * aspect < Near && MathF.Abs(spots[i].Y - spots[next].Y) < Near) { first = i; break; }
            among[next] = new(count[first]++, 0, first);
        }
        for (int i = 0; i < spots.Length; i++) among[i] = among[i] with { Count = count[among[i].First] };
    }

    /// <summary>How far its pin leans to the right, in degrees: each tip stays at its place, and every head is seen.</summary>
    public static float FanTurn(Among among)
    {
        int pins = Math.Min(among.Count, Fan);
        return among.Level >= pins ? 0 : ((pins - 1) / 2f - among.Level) * (pins > 2 ? 46 : 60);
    }

    // ---------------------------------------------------------------- its key

    public const int MiddleButton = 0x04, FourthButton = 0x05, FifthButton = 0x06; // virtual-key codes

    /// <summary>The key or mouse button in a message of the window, and whether it went down; null for any other message.</summary>
    public static (int Key, bool Down)? Pressed(uint msg, int wParam) => msg switch
    {
        0x100 or 0x101 => (wParam, msg == 0x100),                                            // WM_KEYDOWN, WM_KEYUP
        0x207 or 0x208 or 0x209 => (MiddleButton, msg != 0x208),                             // WM_MBUTTONDOWN, UP, DBLCLK: the second of two quick clicks
        0x20B or 0x20C or 0x20D => ((wParam >> 16) == 1 ? FourthButton : FifthButton, msg != 0x20C), // WM_XBUTTON...
        _ => null,
    };

    /// <summary>The other way round, for the tests.</summary>
    public static (uint Msg, int WParam) Message(int key, bool down) => key switch
    {
        MiddleButton => (down ? 0x207u : 0x208u, 0),
        FourthButton or FifthButton => (down ? 0x20Bu : 0x20Cu, key - FourthButton + 1 << 16),
        _ => (down ? 0x100u : 0x101u, key),
    };
}
