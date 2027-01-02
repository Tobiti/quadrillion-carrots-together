using System.Numerics;
using System.Text;

namespace Qcmp;

/// <summary>
/// What the mod draws itself, and where names go that would cover each other. All else on its cards are the game's own pictures (Ui.cs).
/// No game calls in here: harness/emotecheck looks at it (UiChecks.cs).
/// </summary>
internal static class Pictures
{
    /// <summary>A colour and how solid it is, each from 0 to 1.</summary>
    public readonly record struct Ink(float R, float G, float B, float A = 1)
    {
        public Ink Dim(float by) => new(R * by, G * by, B * by, A);
        /// <summary>This one over another, as solid as part says.</summary>
        public Ink Over(Ink below, float part)
        {
            float a = A * part, all = a + below.A * (1 - a);
            if (all <= 0) return default;
            float Mix(float own, float other) => (own * a + other * below.A * (1 - a)) / all;
            return new(Mix(R, below.R), Mix(G, below.G), Mix(B, below.B), all);
        }
    }

    public static Ink Hex(int rgb) => new((rgb >> 16) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f);

    private static readonly Ink White = new(1, 1, 1), Cream = Hex(0xFFF7E7), Darkest = Hex(0x1F3323), Orange = Hex(0xFF8F02), Gold = Hex(0xFFC64E);

    /// <summary>A square one as Unity takes it: RGBA from the lower left, and behind it room for its smaller sizes. look: what is at a place,
    /// from -1 to 1 to the right and up.</summary>
    public static byte[] Paint(int size, Func<float, float, Ink> look)
    {
        var pixels = new byte[(size * size * 4 * 4 - 4) / 3];
        for (int i = 0; i < size * size; i++)
        {
            var ink = look((i % size + 0.5f) * 2 / size - 1, (i / size + 0.5f) * 2 / size - 1);
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = (Byte(ink.R), Byte(ink.G), Byte(ink.B), Byte(ink.A));
        }
        return pixels;
        static byte Byte(float v) => (byte)(Math.Clamp(v, 0, 1) * 255 + 0.5f);
    }

    /// <summary>How much of a pixel is covered. inside: how far it is within a shape's edge, less than 0 outside. pixels: how many make 1.</summary>
    private static float Cover(float inside, float pixels) => Math.Clamp(inside * pixels + 0.5f, 0, 1);

    /// <summary>A white disc. Cut in nine it is every pill, row and round card.</summary>
    public static byte[] Disc(int size) => Paint(size, (x, y) => White with { A = Cover(1 - MathF.Sqrt(x * x + y * y), size / 2f) });

    /// <summary>For a player's mark: white, with a darker rim. Multiplied with their colour both are right.</summary>
    public static byte[] Mark(int size) => Paint(size, (x, y) =>
    {
        float inside = 1 - MathF.Sqrt(x * x + y * y);
        return White.Dim(0.55f + 0.45f * Cover(inside - 0.15f, size / 2f)) with { A = Cover(inside, size / 2f) };
    });

    /// <summary>The mark of who isn't here any more, and (thin) the ring around a place that somebody just pointed at.</summary>
    public static byte[] Ring(int size, float width) => Paint(size, (x, y) =>
    {
        float inside = 1 - MathF.Sqrt(x * x + y * y);
        return White with { A = Cover(inside, size / 2f) * Cover(width - inside, size / 2f) };
    });

    /// <summary>The first letter or digit of a name, for its mark: colours alone don't tell eight players apart, and seventeen share them.</summary>
    public static string Letter(string name)
    {
        foreach (var rune in name.EnumerateRunes())
            if (Rune.IsLetterOrDigit(rune)) return Rune.ToUpperInvariant(rune).ToString();
        return "?";
    }

    // ---------------------------------------------------------------- the pin

    /// <summary>A pin is as high as its picture, and its tip is in the middle of the lower edge. Its head, which has the letter, is so far above
    /// that, and so wide (both of the height).</summary>
    public const float PinHead = 82f / 128, PinWidth = 92f / 128;

    /// <summary>In a player's colour, with a light and a dark rim: one of them can be seen on anything.</summary>
    public static byte[] Pin(int size, Ink color) => Paint(size, (x, y) =>
    {
        float px = MathF.Abs(x) * 64, up = (y + 1) * 64; // of 128: the head's middle is 82 above the tip
        float unit = size / 128f;
        var ink = Darkest.Over(default, Cover(Drop(px, up, 46, 2), unit));
        ink = Cream.Over(ink, Cover(Drop(px, up, 42.5f, 9), unit));
        return color.Over(ink, Cover(Drop(px, up, 35, 22), unit));
    });

    /// <summary>How far inside a drop: a ball around the head's middle, and what is between it and its tip.</summary>
    private static float Drop(float x, float up, float round, float tip)
    {
        const float head = 82;
        float ball = round - MathF.Sqrt(x * x + (up - head) * (up - head)), sin = round / (head - tip), cos = MathF.Sqrt(1 - sin * sin);
        float along = x * sin + (up - tip) * cos;
        return along > 0 && along < (head - tip) * cos ? MathF.Max(ball, (up - tip) * sin - x * cos) : ball;
    }

    // ---------------------------------------------------------------- the rosette

    /// <summary>Of a harvest festival, for whoever earned something. What it is for goes on its light middle. With ribbons: for the winner, a
    /// rosette as wide as the picture's upper part of 120 / 154, and they hang below.</summary>
    public static byte[] Rosette(int size, bool ribbons)
    {
        float all = ribbons ? 154 : 120, unit = size / all;
        Vector2[] band = [new(6, 30), new(34, 22), new(50, 84), new(33, 78), new(22, 92)], stripe = [new(14, 30), new(20, 28), new(36, 82), new(33, 78), new(31, 81)];
        return Paint(size, (x, y) =>
        {
            float px = x * all / 2, down = (1 - y) * all / 2 - 60; // from the rosette's middle
            Ink ink = default;
            if (ribbons)
            {
                var at = new Vector2(MathF.Abs(px), down);
                ink = Hex(0xE07400).Over(ink, Cover(Within(at, band), unit));
                ink = Hex(0xFFB23E).Over(ink, 0.75f * Cover(Within(at, stripe), unit));
            }
            float far = MathF.Sqrt(px * px + down * down);
            ink = Hex(0xC96300).Over(ink, Cover(Waves(px, down - 2.5f), unit)); // its shadow
            ink = Orange.Over(ink, Cover(Waves(px, down), unit));
            if (ribbons) ink = Gold.Over(ink, Cover(40 - far, unit));
            return Cream.Over(ink, Cover(36 - far, unit));
        });
        static float Waves(float x, float y) => 50 * (0.935f + 0.065f * MathF.Cos(18 * MathF.Atan2(x, -y))) - MathF.Sqrt(x * x + y * y);
    }

    /// <summary>How far inside of these corners, less than 0 outside.</summary>
    private static float Within(Vector2 at, Vector2[] corners)
    {
        float near = float.MaxValue;
        bool inside = false;
        for (int i = 0, j = corners.Length - 1; i < corners.Length; j = i++)
        {
            Vector2 a = corners[i], b = corners[j], side = b - a;
            near = MathF.Min(near, Vector2.Distance(at, a + side * Math.Clamp(Vector2.Dot(at - a, side) / side.LengthSquared(), 0, 1)));
            if (a.Y > at.Y != b.Y > at.Y && at.X < a.X + side.X * (at.Y - a.Y) / side.Y) inside = !inside;
        }
        return inside ? near : -near;
    }

    // ---------------------------------------------------------------- the map's arrow

    /// <summary>A friend on the map: an arrow that points up, where they look, with round corners, in their colour and with a dark and a light rim.</summary>
    public static byte[] Arrow(int size, Ink color) => Paint(size, (x, y) =>
    {
        const float top = 0.5f, bottom = -0.5f, side = 0.5f;
        float ax = MathF.Abs(x);
        // To its lower edge, and to the one from the lower corner to the top.
        float dx = side, dy = bottom - top, along = Math.Clamp((ax * dx + (y - top) * dy) / (dx * dx + dy * dy), 0, 1);
        float near = MathF.Min(Far(ax - along * dx, y - top - along * dy), Far(MathF.Max(ax - side, 0), y - bottom));
        float inside = y > bottom && ax * -dy + (y - top) * dx < 0 ? near : -near, unit = size / 2f;
        var ink = Cream.Over(default, Cover(inside + 0.44f, unit));
        ink = color.Dim(0.5f).Over(ink, Cover(inside + 0.3f, unit));
        return color.Over(ink, Cover(inside + 0.13f, unit));
        static float Far(float a, float b) => MathF.Sqrt(a * a + b * b);
    });

    // ---------------------------------------------------------------- names

    /// <summary>A name or a mark on the map: its middle, and how far it goes to each side.</summary>
    public readonly record struct Box(float X, float Y, float Wide, float High)
    {
        public bool Meets(Box o) => MathF.Abs(X - o.X) < Wide + o.Wide && MathF.Abs(Y - o.Y) < High + o.High;
    }

    /// <summary>Where the name of the mark at (x, y) goes: below it, above it, to its right, to its left, or if something is in all of these
    /// places, as far down as there is none. Up is more. mark: how far the mark and the gap beside it go.</summary>
    public static Box Beside(ReadOnlySpan<Box> taken, float x, float y, float wide, float high, float mark)
    {
        ReadOnlySpan<Box> places = [new(x, y - mark - high, wide, high), new(x, y + mark + high, wide, high), new(x + mark + wide, y, wide, high), new(x - mark - wide, y, wide, high)];
        foreach (var place in places)
            if (Free(taken, place) < 0) return place;
        var at = places[0];
        while (Free(taken, at) is >= 0 and var i) at = at with { Y = taken[i].Y - taken[i].High - high - 0.5f }; // always further down, so it ends
        return at;
    }

    private static int Free(ReadOnlySpan<Box> taken, Box place)
    {
        for (int i = 0; i < taken.Length; i++)
            if (place.Meets(taken[i])) return i;
        return -1;
    }
}
