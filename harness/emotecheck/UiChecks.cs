// What the mod draws itself (Pictures.cs): the pictures have what they should where they should, and no name on the map covers another one.
// With UI_PICTURES=FOLDER each picture is written there as SIZE-NAME.rgba, from the lower left, to look at.
using Qcmp;
using static Qcmp.Pictures;

static class UiChecks
{
    private static readonly int[] Colors = [0xFF8C1A, 0x408CFF, 0x4DD959, 0xF24D4D, 0xCC66F2, 0xFFD933, 0x33E6E6, 0xFF73BF]; // as PlayerColors has them

    public static void Run(Action<bool, string> check)
    {
        const int size = 128;
        var folder = Environment.GetEnvironmentVariable("UI_PICTURES");
        byte[] Drawn(string name, byte[] pixels, int of = size)
        {
            int all = 0;
            for (int n = of; n > 0; n /= 2) all += n * n * 4;
            check(pixels.Length == all, $"{name}: room for all its smaller sizes");
            if (folder is { Length: > 0 }) File.WriteAllBytes(Path.Combine(folder, $"{of}-{name}.rgba"), pixels[..(of * of * 4)]);
            return pixels;
        }
        // x, y: of 1, from the lower left
        static Ink At(byte[] p, float x, float y, int of = size) { int i = ((int)(y * of) * of + (int)(x * of)) * 4; return new(p[i] / 255f, p[i + 1] / 255f, p[i + 2] / 255f, p[i + 3] / 255f); }
        static bool Like(Ink a, Ink b) => MathF.Abs(a.R - b.R) + MathF.Abs(a.G - b.G) + MathF.Abs(a.B - b.B) + MathF.Abs(a.A - b.A) < 0.05f;
        var (none, white, cream) = (default(Ink), new Ink(1, 1, 1), Hex(0xFFF7E7));

        var disc = Drawn("disc", Disc(size));
        check(Like(At(disc, 0.5f, 0.5f), white) && At(disc, 0.03f, 0.03f).A == 0 && At(disc, 0.5f, 0.99f).A > 0.5f && Enumerable.Range(0, size * size).All(i => disc[i * 4] == 255),
            "the disc goes to its edges, and is white also where it isn't solid: no dark seam around a pill");
        var mark = Drawn("mark", Mark(size));
        check(Like(At(mark, 0.5f, 0.5f), white) && At(mark, 0.5f, 0.03f) is { A: > 0.9f, R: < 0.6f } && At(mark, 0.5f, 0.2f).R == 1, "a player's mark has a darker rim");
        var ring = Drawn("gone", Ring(size, 0.14f));
        check(At(ring, 0.5f, 0.5f).A == 0 && At(ring, 0.5f, 0.03f).A == 1 && At(ring, 0.02f, 0.02f).A == 0, "who isn't here any more has an empty one");

        foreach (int color in Colors)
        {
            var pin = Drawn($"pin-{color:X6}", Pin(size, Hex(color)));
            bool right = Like(At(pin, 0.5f, PinHead), Hex(color)) && At(pin, 0.5f, 0.03f) is { A: > 0.8f, R: < 0.3f } && At(pin, 0.4f, 0.03f).A == 0 && Like(At(pin, 0.5f, PinHead + 39f / size), cream)
                && At(pin, 0.5f, PinHead + 44.5f / size) is { A: 1, R: < 0.2f } && At(pin, 0.03f, 0.97f).A == 0 && Like(At(pin, 0.5f - 0.27f * 0.9f, PinHead), Hex(color));
            var arrow = Drawn($"arrow-{color:X6}", Arrow(size, Hex(color)));
            right &= Like(At(arrow, 0.5f, 0.45f), Hex(color)) && At(arrow, 0.06f, 0.94f).A == 0 && Like(At(arrow, 0.5f, 0.055f), cream) && At(arrow, 0.5f, 0.5f).A == 1;
            check(right, $"#{color:X6}: pin and arrow have the player's colour, and around it a dark and a light rim");
        }
        check(new[] { "pin", "arrow" }.All(what => Enumerable.Range(0, size).All(y => Enumerable.Range(0, size / 2).All(x =>
        {
            var p = what == "pin" ? Pin(32, white) : Arrow(32, white);
            return p[(y / 4 * 32 + x / 4) * 4 + 3] == p[(y / 4 * 32 + 31 - x / 4) * 4 + 3];
        }))), "both are alike on their two sides");
        var tip = Drawn("arrow", Arrow(size, white));
        float Wide(byte[] p, float y) => Enumerable.Range(0, size).Count(x => p[((int)(y * size) * size + x) * 4 + 3] > 128) / (float)size;
        check(Wide(tip, 0.9f) < 0.4f && Wide(tip, 0.2f) > 0.8f, "the arrow points up");

        foreach (bool ribbons in new[] { false, true })
        {
            var rosette = Drawn(ribbons ? "winner" : "rosette", Rosette(256, ribbons), 256);
            float middle = ribbons ? 1 - 60f / 154 : 0.5f;
            check(Like(At(rosette, 0.5f, middle, 256), cream) && At(rosette, 0.5f, middle + (ribbons ? 44f / 154 : 42f / 120), 256) is { A: > 0.95f, R: > 0.9f, B: < 0.2f } && At(rosette, 0.5f, 0.02f, 256).A == 0
                && At(rosette, ribbons ? 0.69f : 0.97f, ribbons ? 0.14f : 0.03f, 256).A > 0.9f == ribbons, ribbons ? "the winner's rosette has two ribbons" : "a rosette: orange waves around a light middle");
        }

        check(new[] { ("Mia", "M"), ("élan", "É"), ("  <b>x", "B"), ("さくら", "さ"), ("---", "?"), ("", "?"), ("~7up", "7"), ("𝒜b", "𝒜"), ("\uD83E\uDD55k", "K") }.All(t => Letter(t.Item1) == t.Item2), "a mark has the first letter or digit of a name");

        // ---------------------------------------------------------------- names on the map

        const float half = 18, gap = 21;
        Span<Box> two = [new(0, 0, half, half)];
        var below = Beside(two, 0, 0, 40, 21, gap);
        check(below is { X: 0, Y: < 0 } && !below.Meets(two[0]), "a name is below its mark");
        Span<Box> crowded = [new(0, 0, half, half), new(0, -45, half, half)];
        check(Beside(crowded, 0, 0, 40, 21, gap) is { X: 0, Y: > 0 }, "above it, if another mark is there");
        crowded = [new(0, 0, half, half), new(0, -45, half, half), new(0, 45, half, half)];
        check(Beside(crowded, 0, 0, 40, 21, gap) is { X: > 0, Y: 0 }, "then beside it");
        var random = new Random(4);
        bool clear = true, near = true;
        for (int round = 0; round < 3000; round++)
        {
            int n = random.Next(1, 18);
            float world = random.Next(2) == 0 ? 60 : 900; // all at one place, or all over the map
            var (marks, names) = (Enumerable.Range(0, n).Select(_ => new Box(random.NextSingle() * world, random.NextSingle() * world, half, half)).ToList(), new List<Box>());
            foreach (var m in marks.ToArray())
            {
                var name = Beside([.. marks, .. names], m.X, m.Y, 20 + random.NextSingle() * 120, 21, gap);
                clear &= marks.Concat(names).All(b => !b.Meets(name));
                near &= world < 100 || MathF.Abs(name.Y - m.Y) < 500;
                names.Add(name);
            }
        }
        check(clear, "3000 maps with up to 17 players: no name covers a mark or another name");
        check(near, "and none ends up far away");

        // ---------------------------------------------------------------- several who point at the same place

        PingMark.Spot Spot(float x, float y, bool edge = false) => new(x, y, 0, edge);
        PingMark.Among[] Together(PingMark.Spot[] spots, params long[] ages) { var all = new PingMark.Among[spots.Length]; PingMark.Together(spots, ages, 16f / 9, all); return all; }
        var among = Together([Spot(0.5f, 0.5f), Spot(0.51f, 0.5f), Spot(0.7f, 0.5f), Spot(0.5f, 0.52f)], 300, 100, 50, 200);
        check(among[1] == new PingMark.Among(0, 3, 1) && among[3] == new PingMark.Among(1, 3, 1) && among[0] == new PingMark.Among(2, 3, 1) && among[2] == new PingMark.Among(0, 1, 2), "three at one place: the newest is the first, and one elsewhere is alone");
        check(Together([Spot(0.04f, 0.5f), Spot(0.04f, 0.5f, edge: true)], 1, 2).All(a => a.Count == 1), "one that can't be seen now doesn't count to one beside it");
        check(Together([.. Enumerable.Repeat(Spot(0.5f, 0.5f), 17)], [.. Enumerable.Repeat(5L, 17)]).Select(a => a.Level).Order().SequenceEqual(Enumerable.Range(0, 17)) && Together([]).Length == 0, "also all 17 at once, and nobody");
        float[] Turns(int count) => [.. Enumerable.Range(0, count).Select(level => PingMark.FanTurn(new(level, count, 0)))];
        check(Turns(1).SequenceEqual([0f]) && Turns(2).SequenceEqual([30f, -30f]) && Turns(3).SequenceEqual([46f, 0f, -46f]) && Turns(5).SequenceEqual([46f, 0f, -46f, 0f, 0f]), "their pins stand like a fan, at most three");
    }
}
