// Checks the farm animals other players see, as the mod reads and moves them. No game needed:
//   dotnet run -c Release --project harness/avatarcheck [-- build/qcmp/qcmp.dll]   checks (and that the built mod holds this data)
//   dotnet run -c Release --project harness/avatarcheck -- --clip [model...]       how deep parts sink into each other, in every animation
//   dotnet run -c Release --project harness/avatarcheck -- --film out.raw [clip...]    draws the animations (harness/film.py makes pictures of it)
//   dotnet run -c Release --project harness/avatarcheck -- --poses poses.json      poses and looks for assets/avatar/render_avatars.py
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Qcmp;

int bad = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) bad++; }

var data = new AvatarData();
string[] names = ["", "wave", "dance", "clap", "laugh", "sit", "sad", "thumbs up", "high five", "pat", "hug", "give", "patted"];
var still = AvatarPose.Moving(new AvatarMotion { Tool = 255 });
if (args is ["--poses", var file]) { WritePoses(file); return 0; }
if (args is ["--clip", ..]) return Math.Min(1, new Clipping(data).Run(args.Length > 1 ? [.. args[1..].Select(byte.Parse)] : [0, 1, 2, 3, 4, 5, 6, 7], 0.015f));
if (args is ["--film", var reel, ..]) { new Film(data).Run(reel, args[2..]); return 0; }
if (args is ["--paint", var folder, ..]) { WriteTextures(folder, args[2..]); return 0; }

// ---------------- meshes

Check(data.TextureWidth == 32 && data.Animals.All(l => l.Pixels.Length == data.TextureWidth * data.TextureHeight * 4), $"textures {data.TextureWidth}x{data.TextureHeight}");
for (int k = 0; k < data.Meshes.Length; k++)
{
    var m = data.Meshes[k];
    int n = m.Vertices.Length / 3;
    Vector3 At(float[] a, int i) => new(a[i * 3], a[i * 3 + 1], a[i * 3 + 2]);
    // Unity: clockwise seen from the front, so (b - a) x (c - a) points out, the way the normals do.
    int flipped = 0, thin = 0;
    for (int t = 0; t < m.Triangles.Length; t += 3)
    {
        var (a, b, c) = (m.Triangles[t], m.Triangles[t + 1], m.Triangles[t + 2]);
        if (a >= n || b >= n || c >= n) continue;
        var face = Vector3.Cross(At(m.Vertices, b) - At(m.Vertices, a), At(m.Vertices, c) - At(m.Vertices, a));
        if (face.Length() < 1e-9f) thin++;
        else if (Vector3.Dot(face, At(m.Normals, a) + At(m.Normals, b) + At(m.Normals, c)) < -0.05f * face.Length()) flipped++; // each may be a degree off (packer.py)
    }
    bool sound = n is > 0 and < 65536 && m.Triangles.Length % 3 == 0 && m.Triangles.All(i => i >= 0 && i < n) && m.Triangles.Distinct().Count() == n
                 && Enumerable.Range(0, n).All(i => MathF.Abs(At(m.Normals, i).Length() - 1) < 0.02f) && m.Uvs.All(u => u is > 0 and < 1)
                 && m.Density > 0 && m.Rows.All(r => r < data.Rows.Length) && m.Tones.All(t => t < 64) && m.Kinds.All(q => q < data.Kinds.Length || q == AvatarData.Painted);
    if (!sound || flipped > (m.ThumbOut != null ? 10 : 0) || thin > 0) // a folded thumb creases the skin at its root
        Check(false, $"mesh {k}: indices, unit normals, uvs {(sound ? "fine" : "wrong")}, {flipped} triangles against their normals, {thin} without area");
}
Check(true, $"{data.Meshes.Length} meshes looked at");

string[] always = ["Body", "LegL", "LegR", "ArmL", "ArmR", "Head", "Tail", "Grip", "View", "EarL", "EarR", "Eyes", "HappyEyes", "SadEyes"];
for (int id = 0; id < data.Animals.Length; id++)
{
    var look = data.Animals[id];
    var joints = look.Joints.ToDictionary(j => j.Name);
    Vec3 Place(string j) => j == "" ? default : Add(joints[j].At, Place(joints[j].Parent));
    Check(always.All(joints.ContainsKey) && look.Joints.Select((j, i) => j.Parent == "" || Array.FindIndex(look.Joints, x => x.Name == j.Parent) < i).All(x => x),
        $"model {id}: joints {string.Join(" ", joints.Keys)}");
    Check(Near(Place("ArmR"), AvatarPose.Shoulder) && Near(joints["Grip"].At, AvatarPose.Paw), $"model {id}: shoulder and paw where AvatarPose has them");
    // That every part starts out as a closed shell facing outwards is asserted when they are built; faces nobody sees are then left out.
    foreach (var piece in look.Pieces)
    {
        var name = look.Joints[piece.Joint].Name;
        var m = data.Meshes[piece.Mesh];
        Vector3 lo = new(9), hi = new(-9);
        var at = Place(name);
        for (int i = 0; i < m.Vertices.Length; i += 3)
        {
            var p = new Vector3(at.X + (piece.Mirrored ? -1 : 1) * m.Vertices[i], at.Y + m.Vertices[i + 1], at.Z + m.Vertices[i + 2]);
            (lo, hi) = (Vector3.Min(lo, p), Vector3.Max(hi, p));
        }
        if (lo.X < -0.6f || hi.X > 0.6f || lo.Y < -0.01f || hi.Y > 1.9f || lo.Z < -0.7f || hi.Z > 0.65f) Check(false, $"model {id} {name}: from {lo:F2} to {hi:F2}");
    }
    // The names in Look.cs are for what there is in the data, all of it. "None" and a plain coat have no piece of their own.
    var model = (byte)id;
    foreach (var (slot, listed) in new[] { (1, Look.Hairs(model)), (2, Look.Coats(model)), (3, Look.Outfits(model)), (4, Look.Accessories(model)) })
    {
        int made = look.Pieces.Where(p => p.Slot == slot).Aggregate(0, (all, p) => all | p.Options);
        // A wreath, a mouse or a carrot is made for each hairstyle, as a piece of hair that only shows with it: it covers something of its own.
        if (slot == 4)
            made |= look.Covers.Select((c, k) => c is 2 or 4 or 8 && look.Covers.Count(o => (o & c) != 0) == 1
                && look.Pieces.Where(p => p.Slot == 1 && p.Under >> 4 == c).Aggregate(0, (all, p) => all | p.Options) == (1 << Look.Hairs(model).Length) - 1 ? 1 << k : 0).Sum();
        bool match = made < 1 << listed.Length && listed.Select((n, k) => (made >> k & 1) != 0 || n == "None" || slot == 2).All(x => x);
        Check(match, $"model {id}: {string.Join(", ", listed)}");
    }
    Check(look.Covers.Length == Look.Accessories(model).Length, $"model {id}: {look.Covers.Length} accessories");
    int Tris(Look l) => look.Pieces.Where(p => l.Shows(p, look.Covers) && look.Joints[p.Joint].Name is not ("HappyEyes" or "SadEyes")).Sum(p => data.Meshes[p.Mesh].Triangles.Length / 3);
    var all = Every(model).Select(Tris).ToArray();
    Check(all.Min() > 8000 && all.Max() < 70000, $"model {id}: {Tris(new Look { Model = model })} triangles as designed, {all.Min()} to {all.Max()} otherwise, {look.Pieces.Length} pieces, {look.Height:F2} m");
}

// ---------------- emotes

for (byte e = 1; e <= AvatarPose.Patted; e++)
{
    // No jumps: at 60 frames a second no joint turns more than 25 degrees in a frame, no body moves more than 5 cm.
    float worst = 0, step = 0, end = AvatarPose.Loops(e) ? 8f : AvatarPose.Seconds(e);
    var last = still.With(e, 0, 0.55f, false);
    for (float t = 1 / 60f; t < end; t += 1 / 60f)
    {
        var p = still.With(e, t, 0.55f, false);
        foreach (var (a, b) in new[] { (p.Body, last.Body), (p.LegL, last.LegL), (p.LegR, last.LegR), (p.Head, last.Head), (p.Tail, last.Tail), (p.EarL, last.EarL), (p.EarR, last.EarR) })
            worst = MathF.Max(worst, MathF.Max(MathF.Abs(a.X - b.X), MathF.Max(MathF.Abs(a.Y - b.Y), MathF.Abs(a.Z - b.Z))));
        foreach (var (a, b) in new[] { (p.ArmL, last.ArmL), (p.ArmR, last.ArmR) })
            worst = MathF.Max(worst, AvatarArm.Turned(AvatarArm.Times(a, AvatarArm.Back(b))).DistanceTo(default));
        worst = MathF.Max(worst, MathF.Max(MathF.Abs(p.ElbowL - last.ElbowL), MathF.Abs(p.ElbowR - last.ElbowR)));
        step = MathF.Max(step, p.At.DistanceTo(last.At));
        last = p;
    }
    Check(worst < 25 && step < 0.05f && float.IsFinite(worst), $"{names[e]}: at most {worst:F1} degrees and {step * 100:F1} cm a frame{(AvatarPose.Loops(e) ? ", loops" : $", {end} s")}");
}
{
    // The thumb folds over the fingers and sticks out of the fist, going there without a jump; nothing else of the arm moves.
    foreach (var (a, id) in data.Animals.Select((a, id) => (a, id)))
    {
        var meshes = a.Pieces.Where(p => a.Joints[p.Joint].Name == "ArmR").Select(p => data.Meshes[p.Mesh]).Distinct().ToArray();
        var ways = Enumerable.Range(0, AvatarArm.ThumbSteps + 1).Select(k => meshes.Where(m => m.ThumbOut != null).SelectMany(m => AvatarArm.Bend(m, 0, false, k).Vertices).Chunk(3).ToArray()).ToArray();
        if (ways[0].Length == 0) { Check(false, $"model {id}: no thumb"); continue; }
        float Top(float[][] v) => v.Max(p => p[2]);
        float jump = ways.Zip(ways.Skip(1), (p, q) => p.Zip(q, (x, y) => new Vec3(x[0], x[1], x[2]).DistanceTo(new Vec3(y[0], y[1], y[2]))).Max()).Max();
        float elsewhere = ways[0].Zip(ways[^1]).Where(x => new Vec3(MathF.Abs(x.First[0]), x.First[1], x.First[2]).DistanceTo(AvatarPose.Paw) > 0.16f).Select(x => new Vec3(x.First[0], x.First[1], x.First[2]).DistanceTo(new Vec3(x.Second[0], x.Second[1], x.Second[2]))).DefaultIfEmpty().Max();
        Check(Top(ways[^1]) - Top(ways[0]) > 0.04f && jump < 0.02f && elsewhere < 0.001f, $"model {id}: thumb up {(Top(ways[^1]) - Top(ways[0])) * 100:F1} cm higher than folded, {jump * 1000:F0} mm a step, the rest of the arm {elsewhere * 1000:F1} mm");
    }
}
{
    // However the knee bends, the sole stays flat, under the hip and as high as AvatarLeg.For says.
    float off = 0, slide = 0;
    foreach (int k in data.Animals.SelectMany(a => a.Pieces.Where(p => a.Joints[p.Joint].Name == "LegL").Select(p => (int)p.Mesh)).Distinct())
        for (float shorter = 0; shorter < AvatarPose.CrouchDrop; shorter += 0.004f)
        {
            var (step, rest) = AvatarLeg.For(shorter);
            var (made, bent) = (data.Meshes[k].Vertices, AvatarLeg.Bend(data.Meshes[k], step).Vertices);
            slide = MathF.Max(slide, rest);
            for (int i = 0; i < made.Length; i += 3)
                if (made[i + 1] < -0.42f) off = MathF.Max(off, new Vec3(bent[i], bent[i + 1] + rest, bent[i + 2]).DistanceTo(new Vec3(made[i], made[i + 1] + shorter, made[i + 2])));
        }
    Check(off < 0.01f && slide < 0.03f, $"bent knees: soles at most {off * 1000:F1} mm from where they belong, legs slide at most {slide * 1000:F0} mm");
}
{
    // Ears and tail: still when it stands, lagging when it sets off, never beyond their limits, at rest soon after, and the
    // same at any frame rate; being put somewhere else by the game doesn't swing them.
    float idle = 0, most = 0, late = 0, apart = 0, thrown = 0, least = 99;
    foreach (byte model in Enumerable.Range(0, 8))
    {
        var shape = new AvatarShape(data, new Look { Model = model });
        var peaks = new List<float>();
        foreach (int rate in new[] { 25, 60, 144 })
        {
            var sway = new AvatarSway();
            float x = 0, peak = 0;
            for (int i = 0; i < rate * 9; i++)
            {
                float t = i / (float)rate, dt = 1f / rate;
                if (t is > 1 and < 3) x += 8 * MathF.Min(1, (t - 1) * 8) * dt; // sets off, runs, stops dead
                var p = new AvatarPose { Skirt = 1 };
                sway.Step(ref p, shape, new Vec3(x + (t > 6 ? 50 : 0), 0, 0), t < 5 ? 0 : MathF.Min(90, (t - 5) * 400), 1.39f, dt);
                float tail = p.Tail.DistanceTo(default), ears = MathF.Max(p.EarL.DistanceTo(default), p.EarR.DistanceTo(default));
                if (!(tail <= AvatarSway.TailMost && ears <= AvatarSway.EarMost)) most = 99;
                if (t < 1) idle = MathF.Max(idle, tail + ears);
                if (t < 4.9f) peak = MathF.Max(peak, tail);
                if (t is > 4.7f and < 5) late = MathF.Max(late, MathF.Max(tail, ears));
                if (t > 7.5f) thrown = MathF.Max(thrown, tail + ears);
            }
            peaks.Add(peak);
        }
        (apart, least) = (MathF.Max(apart, peaks.Max() - peaks.Min()), MathF.Min(least, peaks.Min()));
    }
    Check(idle < 0.01f && most == 0 && least > 5 && late < 1.5f && thrown < 1.5f && apart < 2.5f,
        $"ears and tail: {idle:F2} degrees when still, at least {least:F0} when it runs, {late:F1} two seconds later, {thrown:F1} after a teleport; {apart:F1} between 25 and 144 frames a second");
}
{
    // The elbow brings the paw where it is asked to be, as far as the arm is long, whichever step it is then shown in.
    float off = 0;
    for (float x = -0.3f; x <= 0.3f; x += 0.1f)
        for (float y = -0.3f; y <= 0.3f; y += 0.1f)
            for (float z = 0.05f; z <= 0.4f; z += 0.07f)
                foreach (bool left in new[] { false, true })
                {
                    var to = new Vec3(x, y, z);
                    float far = to.DistanceTo(default);
                    if (far is > 0.41f or < 0.2f) continue; // no arm folds up completely
                    var (arm, elbow) = AvatarArm.Reach(to, left, new Vec3(0.5f, -0.8f, -0.5f));
                    (arm, elbow) = AvatarArm.Settled(arm, elbow, left, false);
                    off = MathF.Max(off, AvatarPose.Turn(arm, AvatarArm.Paw(elbow, left)).DistanceTo(to));
                }
    Check(off < 0.006f, $"arms: the paw at most {off * 1000:F1} mm from where it is sent");
}
{
    // Steps: a foot on the ground stays where it is, whatever the way and the speed; the same at 25 and at 144 frames a second.
    float slide = 0, apart = 0;
    foreach (var (ahead, aside) in new[] { (3f, 0f), (-3f, 0f), (0f, 3f), (5f, -4f), (8f, 0f) })
    {
        var phases = new List<float>();
        foreach (int rate in new[] { 25, 144 })
        {
            var mover = new AvatarMover();
            float dt = 1f / rate, gone = 0;
            var was = new Vec3[2];
            for (int i = 0; i < rate * 4; i++)
            {
                var m = mover.Step(new Vec3(aside * i * dt, 0, ahead * i * dt), 0, false, false, false, false, 1.39f, dt);
                var p = AvatarPose.Moving(m);
                for (int side = 0; side < 2; side++)
                {
                    var leg = side == 0 ? p.LegL : p.LegR;
                    var foot = AvatarPose.Turn(Unity.Euler(p.Body.X, p.Body.Y, p.Body.Z), AvatarPose.Turn(Unity.Euler(leg.X, leg.Y, leg.Z), new Vec3(0, -0.44f, 0)));
                    bool down = (side == 0 ? p.FootL : p.FootR) == 0;
                    if (rate == 144 && i > rate * 2 && down && was[side].Y != 0)
                        gone = MathF.Max(gone, MathF.Sqrt(MathF.Pow((foot.X - was[side].X) * 1.39f / dt + aside, 2) + MathF.Pow((foot.Z - was[side].Z) * 1.39f / dt + ahead, 2)));
                    was[side] = down ? foot : default;
                }
            }
            slide = MathF.Max(slide, gone / MathF.Sqrt(ahead * ahead + aside * aside));
            phases.Add(mover.Phase);
        }
        apart = MathF.Max(apart, MathF.Abs(phases[0] - phases[1]));
    }
    Check(slide < 0.45f && apart < 1.2f, $"steps: a foot on the ground slides at most {slide * 100:F0} % of the way; {apart:F2} radians between 25 and 144 frames a second after 4 s");
}
{
    // Another player's tool (ToolWork), told 20 times a second and shown 100 times.
    const float dt = 0.01f;
    var work = new ToolWork();
    ushort seq = 65500; // it starts again at 0 on the way
    byte last = 0;
    int frame = 0;
    (int hits, int carrots, int runs) Run(float seconds, Func<float, byte?> says, float blows = 2, float lift = 0.25f, Action? each = null)
    {
        (int hits, int carrots, int runs) n = default;
        for (int i = 0; i < seconds / dt - 0.5f; i++, frame++)
        {
            if (frame % 5 == 0 && says(i * dt) is { } said) (seq, last) = ((ushort)(seq + 1), said);
            work.Step(seq, last, blows, lift, dt);
            if (work.Hit) { n.hits++; if (work.WithCarrot) n.carrots++; }
            if (work.Running) n.runs++;
            each?.Invoke();
        }
        return n;
    }
    int hits = 60;
    var first = Run(1, _ => ToolWork.Pack(false, false, hits));
    var dig = Run(5, t => ToolWork.Pack(true, t > 2.5f, hits + (int)(t * 2 + 0.5f)));
    hits += 10;
    Check(first == (0, 0, 0) && dig is { hits: 10, carrots: 5, runs: 500 }, $"a tool's hits: none for those before it was known, then {dig.hits} of 10, {dig.carrots} of 5 with a carrot");

    // Somebody who counts as fast as they can, and one whose packets stop coming while the tool runs.
    int n = 0;
    var flood = Run(2, _ => ToolWork.Pack(true, true, n += 31));
    var quiet = Run(3, _ => null);
    bool stopped = !work.Running && work.Idle > 2;
    var again = Run(1, _ => ToolWork.Pack(true, false, n + 7));
    Check(flood.hits <= 41 && quiet.hits == 0 && quiet.runs is > 50 and < 75 && stopped && again is { hits: 0, runs: > 90 },
        $"a flood of hits is at most one a packet ({flood.hits} in 2 s); without packets a tool stops after {quiet.runs * dt:F2} s, and nothing is made up for afterwards");

    // The arm comes down when it hits, at the pace of the tool, and holds the vacuum still.
    Run(1, _ => ToolWork.Pack(false, false, 0));
    var mover = new AvatarMover();
    float deepest = -99, low = 0, wide = 0, pace = 1.4f;
    int blow = 0;
    Run(6, t => ToolWork.Pack(true, false, (int)(t * pace + 0.75f)), pace, 0.25f, () =>
    {
        blow = work.Hit ? 0 : blow + 1;
        var m = mover.Step(default, 0, false, true, true, false, 1.39f, dt, work.Swing);
        float turned = m.UseTime * AvatarPose.StrokePace / MathF.Tau, part = turned - MathF.Floor(turned);
        if (work.Hit) low = MathF.Max(low, MathF.Abs(part - AvatarPose.Blow));
        deepest = MathF.Max(deepest, work.Swing);
    });
    Run(1, _ => ToolWork.Pack(true, false, 0), -1, 0, () => wide = MathF.Max(wide, MathF.Abs(work.Swing - AvatarPose.Level)));
    Check(low < 0.02f && deepest is > 0.9f and < 1 && wide == 0, $"a tool comes down when it hits (at most {low:F3} of a blow beside it), and a vacuum is held still");

    // How loud: less with every metre, never as loud as one's own, and sixteen at once are about two.
    bool falls = true;
    for (float d = 0; d < 250; d += 0.5f) falls &= ToolWork.Loudness(d + 0.5f) <= ToolWork.Loudness(d) && ToolWork.Loudness(d) is >= 0 and < 0.7f;
    float Sum(int all) => MathF.Sqrt(Enumerable.Range(0, all).Sum(i => MathF.Pow(ToolWork.Among(i, all), 2))); // sounds that have nothing to do with each other
    Check(falls && ToolWork.Loudness(1) > 0.5f && ToolWork.Loudness(200) == 0 && ToolWork.Loudness(20) is > 0.05f and < 0.2f && Sum(1) == 1 && Sum(16) < 1.5f,
        $"a tool beside is {ToolWork.Loudness(1):F2} as loud as one's own, at 20 m {ToolWork.Loudness(20):F2}, at 200 m not heard; 16 at once are {Sum(16):F2} of one");
}
{
    // In first person (AvatarView): the paws are in the picture, the open end of the arm never is, and nothing jumps.
    const float size = 1.39f, up = 0.70f, aside = up * 16 / 9; // tangents of half the picture, 70 degrees high
    static float Out(Vec3 p) => p.Z < 0.05f ? 9 : MathF.Max(MathF.Abs(p.X) / p.Z / aside, MathF.Abs(p.Y) / p.Z / up); // 1: at the edge
    float end = 9, jump = 0;
    string endOf = "", jumpOf = "";
    var hidden = new List<string>();
    var shown = new AvatarView.Shown();
    AvatarView.Arms last = default;
    var clips = Enumerable.Range(1, AvatarPose.Patted).Select(e => ($"emote {e}", (int)e, AvatarPose.Loops((byte)e) ? 8f : AvatarPose.Seconds((byte)e), (Func<float, AvatarView.Arms?>)(t => AvatarView.Emote((byte)e, t))))
        .Append(("pulling", 100, 2f, t => AvatarView.Pulling(t))).Append(("carrying", 101, 1f, _ => AvatarView.Carrying));
    foreach (var (name, id, seconds, arms) in clips)
    {
        if (arms(0) == null) { if (id != AvatarPose.Sit) hidden.Add(name); continue; }
        float seen = 9;
        for (float t = 0; t < seconds; t += 1 / 60f)
        {
            var a = shown.Step(id, arms(t)!.Value, 1 / 60f);
            foreach (bool left in new[] { true, false })
            {
                var arm = left ? a.L : a.R;
                if (arm.Shown < 0.99f) continue;
                var (shoulder, turn, elbow) = AvatarView.Place(arm, left, size);
                var paw = AvatarPose.Turn(turn, AvatarArm.Paw(elbow, left));
                if (new Vec3(shoulder.X + paw.X * size, shoulder.Y + paw.Y * size, shoulder.Z + paw.Z * size).DistanceTo(arm.Paw) > 0.001f) hidden.Add(name + " (the paw isn't where it should be)");
                seen = MathF.Min(seen, Out(arm.Paw));
                if (Out(shoulder) < end) (end, endOf) = (Out(shoulder), $"{name} at {t:F2} s");
            }
            foreach (var (now, was) in new[] { (a.L, last.L), (a.R, last.R) })
                if (now.Shown > 0.3f && was.Shown > 0.3f && now.Paw.DistanceTo(was.Paw) is var d && d > jump) (jump, jumpOf) = (d, $"{name} at {t:F2} s");
            last = a;
        }
        if (seen > 0.95f) hidden.Add(name);
    }
    Check(hidden.Count == 0 && end > 1.05f && jump < 0.08f, $"first person: paws in the picture{(hidden.Count > 0 ? ", but not in " + string.Join(", ", hidden.Distinct()) : "")}; the shoulder no nearer its edge than {end:F2} ({endOf}); at most {jump * 100:F1} cm a frame ({jumpOf})");
}
{
    var paws = Enumerable.Range(0, 80).Select(i => AvatarView.Pulling(i / 80f)).Min(a => a.L.Paw.DistanceTo(a.R.Paw));
    Check(paws > 0.28f, $"first person: pulling carrots, the paws' middles stay {paws * 100:F0} cm apart (they touch at 24)");
}
foreach (var line in new Clipping(data).Stance()) Check(line.Ok, line.What);
{
    var (jump, when) = new Clipping(data).Smooth();
    Check(jump < 0.08f, $"keeping the arms clear moves a paw at most {jump * 100:F1} cm more in a frame ({when})");
}
// Two avatars 1.2 m apart, face to face: a point (x, y, z) of one is (-x, y, 1.2 - z) for the other.
{
    var paw = still.With(AvatarPose.HighFive, 0.6f, 0.55f, false).PawAt(false);
    float gap = new Vec3(-paw.X, paw.Y, 1.2f - paw.Z).DistanceTo(paw);
    Check(gap is > 0.16f and < 0.25f, $"high five: paws' centres {gap * 100:F1} cm apart at {paw.Y:F2} m (with its fingers a paw reaches 10 to 12)");
}
foreach (var look in Enumerable.Range(0, 8).SelectMany(m => Every((byte)m)).Where(l => l.Outfit == 0 && l.Coat == 0))
{
    float crown = Crown(look);
    var p = still.With(AvatarPose.Patted, 1.2f, crown, false);
    var hand = still.With(AvatarPose.Pat, 1.2f, 0.55f, false).PawAt(false);
    var other = new Vec3(-hand.X, hand.Y, 1.2f - hand.Z);
    var top = HeadPoint(p, new Vec3(-0.06f, crown, 0.13f));
    // On a hat that others don't wear, the paw may sink a little into the crown or stop short of it.
    float gap = top.DistanceTo(other), most = look is { Hair: 0, Accessory: 0 } ? 0.19f : 0.21f;
    if (look is { Hair: 0, Accessory: 0 } || gap >= most) Check(gap < most, $"pat: paw {gap * 100:F1} cm from the top of the head of {Name(look)} ({other.Y - top.Y:F2} m above, {other.Z - top.Z:F2} in front)");
}

// ---------------- looks

{
    // Clamp takes whatever another player sends: every byte of every field, on every model.
    string[][] Lists(byte m) => [Look.Models, Look.Hairs(m), Look.HairColours, Look.Coats(m), Look.CoatColours(m), Look.Outfits(m), Look.OutfitColours, Look.Accents, Look.Accessories(m), Look.EyeColours];
    bool right = true;
    for (int m = 0; m < 8; m++)
        for (int f = 1; f < Look.Size; f++)
            for (int v = 0; v < 256; v++)
                right &= With((byte)m, f, (byte)v).Clamp() == With((byte)m, f, (byte)(v < Lists((byte)m)[f].Length ? v : 0));
    for (int v = 0; v < 256; v++) // all at once, and nothing in what comes out is out of range
    {
        var bytes = Enumerable.Repeat((byte)v, Look.Size).ToArray();
        var c = MemoryMarshal.Read<Look>(bytes).Clamp();
        MemoryMarshal.Write(bytes, c);
        right &= c.Clamp() == c && bytes.Select((b, f) => b < Lists(c.Model)[f].Length).All(x => x) && (v < 8 || c.Model == 0);
    }
    unsafe { Check(right && sizeof(Look) == Look.Size, $"Clamp over every byte of every field; {sizeof(Look)} bytes"); }
    var random = Enumerable.Range(0, 5000).Select(_ => Look.Random()).ToArray();
    Check(random.All(l => l.Clamp() == l) && random.Select(l => l.Model).Distinct().Count() == 8 && random.Distinct().Count() > 4900, "Random: 5000 looks, all valid, hardly any twice");

    var lists = Enumerable.Range(0, 8).SelectMany(m => Lists((byte)m)).ToArray();
    Check(lists.All(l => l.All(n => n is { Length: > 1 and < 20 }) && l.Distinct().Count() == l.Length) && Look.Models.Length == data.Animals.Length,
        $"names: {string.Join(", ", lists.Take(Look.Size).Select(l => l.Length))} for a cat, all different");

    // Every entry of every palette, on every model: it changes the rows it should, only those, and is no other entry's.
    int painted = 0;
    var player = PlayerColors.For(0);
    string[] skin = ["fur", "mark", "stripe", "white", "ear", "ear2", "band", "paw", "toe", "tip", "tail", "back", "back2", "mark2", "hair"];
    foreach (var (field, rows) in new (int, string[])[] { (2, ["hair"]), (3, skin), (4, skin), (6, ["player", "player2", "player3"]), (7, ["player2", "player3", "trim"]), (9, ["iris"]) })
        for (byte m = 0; m < 8; m++)
        {
            var plain = new Look { Model = m }.Paint(data, player);
            var seen = new HashSet<string>();
            for (int v = 0; v < Lists(m)[field].Length; v++, painted++)
            {
                var pixels = With(m, field, (byte)v).Paint(data, player);
                bool alone = true;
                for (int i = 0; i < pixels.Length; i++)
                    alone &= pixels[i] == plain[i] || rows.Contains(data.Rows[i / (data.TextureWidth * 4) * data.Rows.Length / data.TextureHeight]);
                if (!alone || !seen.Add(Convert.ToHexString(pixels)) || pixels.Length != plain.Length || pixels.Where((_, i) => i % 4 == 3).Any(a => a != 255))
                    Check(false, $"{Look.Models[m]}: {Lists(m)[field][v]}");
            }
        }
    Check(true, $"{painted} palette entries painted");

    // Painting happens between two frames, whenever somebody's look changes.
    var texture = new byte[AvatarPaint.Bytes(data.Atlas)];
    var times = new List<double>();
    foreach (var look in random.Take(80))
    {
        double fastest = double.MaxValue; // of three: the others may have waited for another program (checks.py runs many at once)
        for (int i = 0; i < 3; i++)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            unsafe { fixed (byte* to = texture) AvatarPaint.Paint(data, look, player, to); }
            fastest = Math.Min(fastest, clock.Elapsed.TotalMilliseconds);
        }
        times.Add(fastest);
    }
    times = [.. times.Skip(20).Order()]; // the first ones compile the code and draw the surfaces
    Check(times[^1] < 60, $"textures of {data.Atlas} x {data.Atlas} painted in {times[times.Count / 2]:F0} ms, {times[^1]:F0} at most");

    // Hair or skin through a hat: from the middle of the head outwards, nothing under a hat may lie beyond it.
    // Except the cat's own headscarf, which her parted fringe is combed over.
    foreach (var look in Enumerable.Range(0, 8).SelectMany(m => Every((byte)m)).Where(l => l.Outfit == 0 && l.Coat == 0 && l is not { Model: 1, Hair: 0, Accessory: 0 }).AsParallel().AsOrdered().Select(l => (Look: l, Out: Through(l))))
        if (look.Out.Count > 0) Check(false, $"{Name(look.Look)}: {look.Out.Count} points through it, {look.Out.Max * 1000:F0} mm at most, at {look.Out.Where:F2}");
    Check(true, "every hair under every hat looked at");
}

if (args.Length > 0)
{
    using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("avatars.bin")!;
    var bytes = new byte[s.Length];
    s.ReadExactly(bytes);
    Check(File.ReadAllBytes(args[0]).AsSpan().IndexOf(bytes) >= 0, $"{args[0]} holds this avatars.bin ({bytes.Length} bytes)");
}
Console.WriteLine(bad == 0 ? "PASS" : $"FAIL ({bad})");
return bad == 0 ? 0 : 1;

Look With(byte model, int field, byte value)
{
    var bytes = new byte[Look.Size];
    (bytes[0], bytes[field]) = (model, value);
    return MemoryMarshal.Read<Look>(bytes);
}

string Name(Look l) => $"{Look.Models[l.Model]}, {Look.Hairs(l.Model)[l.Hair]}, {Look.Accessories(l.Model)[l.Accessory]}";

// Every combination of shapes a model has.
IEnumerable<Look> Every(byte m) => from h in Enumerable.Range(0, Look.Hairs(m).Length) from c in Enumerable.Range(0, Look.Coats(m).Length) from o in Enumerable.Range(0, Look.Outfits(m).Length)
    from a in Enumerable.Range(0, Look.Accessories(m).Length) select new Look { Model = m, Hair = (byte)h, Coat = (byte)c, Outfit = (byte)o, Accessory = (byte)a };

float Crown(Look look) => data.Animals[look.Model] is var animal ? animal.Pieces.Where(p => look.Shows(p, animal.Covers)).Max(p => p.Crown) : 0;

(int Count, float Max, Vector3 Where) Through(Look look)
{
    var animal = data.Animals[look.Model];
    var onHead = animal.Pieces.Where(p => animal.Joints[p.Joint].Name == "Head" && look.Shows(p, animal.Covers)).ToArray();
    Vector3 V(AvatarData.Mesh m, int i) => new(m.Vertices[i * 3], m.Vertices[i * 3 + 1], m.Vertices[i * 3 + 2]);
    var middle = new Vector3(0, 0.30f, 0);
    var shell = (animal.Covers[look.Accessory] & 1) == 0 ? [] : onHead.Where(p => p.Slot == 4).Select(p => data.Meshes[p.Mesh]).SelectMany(m => m.Triangles.Chunk(3).Select(t => (A: V(m, t[0]) - middle, B: V(m, t[1]) - middle, C: V(m, t[2]) - middle))).ToArray();
    var skin = onHead.Where(p => p.Slot != 4).Select(p => data.Meshes[p.Mesh]).SelectMany(m => m.Triangles.Chunk(3).SelectMany(t => new[] { (V(m, t[0]) - middle, false), (V(m, t[1]) - middle, false), (V(m, t[2]) - middle, false), ((V(m, t[0]) + V(m, t[1])) / 2 - middle, true), ((V(m, t[1]) + V(m, t[2])) / 2 - middle, true), ((V(m, t[2]) + V(m, t[0])) / 2 - middle, true) })).Where(v => v.Item1.Y > -0.25f).Distinct();
    // The middle of an edge may cut a little through a brim it comes out under, and all fringes lie over the front of the cat's headscarf.
    float spare = look is { Model: 1, Accessory: 0 } ? 1 : 0.012f;
    int count = 0; float most = 0; Vector3 where = default;
    float Far(Vector3 d) // where a ray from the middle leaves the hat, 0 = misses it
    {
        float far = 0;
        foreach (var (a, b, c) in shell)
        {
            Vector3 ab = b - a, ac = c - a, p = Vector3.Cross(d, ac);
            float det = Vector3.Dot(ab, p);
            if (MathF.Abs(det) < 1e-12f) continue;
            float u = -Vector3.Dot(a, p) / det;
            if (u is < 0 or > 1) continue;
            var q = Vector3.Cross(-a, ab);
            float w = Vector3.Dot(d, q) / det;
            if (w >= 0 && u + w <= 1) far = MathF.Max(far, Vector3.Dot(ac, q) / det);
        }
        return far;
    }
    foreach (var (v, edge) in skin.Take(shell.Length == 0 ? 0 : int.MaxValue))
    {
        float r = v.Length(), far = Far(v / r);
        if (far <= 0 || r < far + (edge ? spare : 0)) continue;
        // Hair coming out from under an edge is as it should be: look 8 degrees below and to the sides for more hat.
        var side = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, v)) * 0.14f;
        var down = Vector3.Cross(v / r, side);
        if (down.Y > 0) down = -down;
        if (new[] { side, -side, down }.Any(t => Far(Vector3.Normalize(v / r + t)) <= 0)) continue;
        count++;
        if (r - far > most) (most, where) = (r - far, v + middle);
    }
    return (count, most, where);
}

static Vec3 Add(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
static bool Near(Vec3 a, Vec3 b) => a.DistanceTo(b) < 0.001f;

static Vec3 HeadPoint(in AvatarPose p, Vec3 v)
{
    v = Add(AvatarPose.Turn(Unity.Euler(p.Head.X, p.Head.Y, p.Head.Z), v), new Vec3(0, 0.93f, 0));
    return Add(AvatarPose.Turn(Unity.Euler(p.Body.X, p.Body.Y, p.Body.Z), v), p.At);
}

// Looks named as in WritePoses; a file each, 0 to n, of RGBA pixels.
unsafe void WriteTextures(string to, string[] looks)
{
    var pixels = new byte[AvatarPaint.Bytes(data.Atlas)];
    for (int i = 0; i < looks.Length; i++)
    {
        var bytes = looks[i].Split(' ').Select(byte.Parse).ToArray();
        fixed (byte* p = pixels) AvatarPaint.Paint(data, MemoryMarshal.Read<Look>(bytes), PlayerColors.Palette[bytes[^1]], p);
        using var f = File.Create(Path.Combine(to, i.ToString()));
        f.Write(pixels, 0, data.Atlas * data.Atlas * 4);
    }
}

void WritePoses(string path)
{
    var all = new SortedDictionary<string, object>(StringComparer.Ordinal);
    int order = 0;
    void Put(string kind, string name, AvatarPose p, byte emote = 0, bool tool = false, int model = 0)
    {
        AvatarPose.Kept turned = default;
        p.KeepClear(new AvatarShape(data, new Look { Model = (byte)model }), ref turned, 9); // for what the animal wears first
        float[] J(Vec3 r, float x = 0, float y = 0, float z = 0) => [x, y, z, r.X, r.Y, r.Z];
        all[$"{kind} {order++:D2} {name}"] = new Dictionary<string, object>
        {
            ["Body"] = J(p.Body, p.At.X, p.At.Y, p.At.Z), ["LegL"] = J(p.LegL, -0.115f, 0.44f + p.RiseL), ["LegR"] = J(p.LegR, 0.115f, 0.44f + p.RiseR),
            ["ArmL"] = J(AvatarArm.Euler(p.ArmL), -0.185f, 0.835f), ["ArmR"] = J(AvatarArm.Euler(p.ArmR), 0.185f, 0.835f), ["Head"] = J(p.Head, 0, 0.93f), ["Tail"] = J(p.Tail, 0, 0.47f, -0.17f),
            ["Grip"] = J(AvatarArm.Euler(p.Grip()), AvatarArm.Paw(p.ElbowR, false).X, AvatarArm.Paw(p.ElbowR, false).Y, AvatarArm.Paw(p.ElbowR, false).Z), ["EarL"] = J(p.EarL), ["EarR"] = J(p.EarR), ["Skirt"] = J(default, 0, 0.62f), ["skirt"] = new[] { p.SkirtWidth, p.Skirt },
            ["eyes"] = AvatarPose.Eyes(emote) switch { 1 => "HappyEyes", 2 => "SadEyes", _ => "Eyes" }, ["tool"] = tool,
        };
    }
    AvatarMotion M(float speed = 0, float phase = 0, float crouch = 0, float air = 0, float use = 0, float useTime = 0, byte tool = 255, float pitch = 0) =>
        new() { Time = 0.7f, Speed = speed, Phase = phase, Crouch = crouch, Air = air, Use = use, UseTime = useTime, Tool = tool, Holding = tool is not (0 or 255), Pitch = pitch };
    foreach (var (name, m) in new[]
             {
                 ("idle", M()), ("walk 0", M(3)), ("walk 1", M(3, 0.8f)), ("walk 2", M(3, 1.6f)), ("walk 3", M(3, 2.4f)), ("run 0", M(8)), ("run 1", M(8, 0.8f)), ("run 2", M(8, 1.6f)), ("run 3", M(8, 2.4f)), ("crouch", M(crouch: 1)), ("jump", M(air: 1)), ("up", M(pitch: -60)), ("down", M(pitch: 60)),
                 ("fork", M(tool: 1)), ("dig", M(tool: 1, use: 1, useTime: 0.17f, pitch: 25)), ("pull", M(tool: 0, use: 1, pitch: 45)), ("fork up", M(tool: 1, pitch: -50)),
             }) Put("move", name, AvatarPose.Moving(m), tool: m.Holding);
    order = 0;
    foreach (var (e, t) in new (byte, float)[]
             {
                 (1, 0.6f), (1, 0.82f), (2, 0.25f), (2, 0.5f), (2, 0.75f), (3, 0.62f), (3, 0.78f), (4, 0.75f), (5, 1f), (6, 0.6f), (7, 0.9f), (8, 0.2f), (8, 0.6f), (9, 1.2f), (10, 1.2f), (11, 0.9f), (12, 1.2f),
             }) Put("emote", $"{names[e]} {t}", still.With(e, t, 0.55f, false), e);
    order = 0;
    foreach (var (a, b, t) in new (byte, byte, float)[] { (8, 8, 0.25f), (8, 8, 0.6f), (9, 12, 0.6f), (9, 12, 1.33f), (10, 10, 0.3f), (10, 10, 1.2f), (11, 0, 0.9f) })
    {
        for (int id = 0; id < data.Animals.Length; id++)
        {
            order = 0;
            Put($"pair A {t:F2}", names[a], still.With(a, t, 0, false), a);
            order = 0;
            Put($"pair B {id} {t:F2}", names[a], still.With(b, t, Crown(new Look { Model = (byte)id }), false), b, model: id);
        }
    }
    // Looks as the renderer names them: the ten fields, then whose colour it is.
    var looks = new Dictionary<string, object>();
    void Dress(Look l, int p)
    {
        var bytes = new byte[Look.Size];
        MemoryMarshal.Write(bytes, l);
        var animal = data.Animals[l.Model];
        looks[string.Join(" ", bytes) + " " + p] = new
        {
            shown = Enumerable.Range(0, animal.Pieces.Length).Where(i => l.Shows(animal.Pieces[i], animal.Covers)),
        };
    }
    for (byte m = 0; m < 8; m++)
    {
        for (int p = 0; p < 8; p++) Dress(new Look { Model = m }, p);
        for (int f = 1; f < Look.Size; f++) // every entry of every list by itself
            for (int v = 0; v < 13; v++) if (With(m, f, (byte)v) is var l && l.Clamp() == l) Dress(l, m);
        for (byte h = 0; h < Look.Hairs(m).Length; h++) // every hair under every hat
            for (byte a = 0; a < Look.Accessories(m).Length; a++) Dress(new Look { Model = m, Hair = h, Accessory = a }, m);
        for (byte h = 0; h < Look.Hairs(m).Length; h++) for (byte o = 0; o < Look.Outfits(m).Length; o++) Dress(new Look { Model = m, Hair = h, Outfit = o }, m);
        for (byte c = 0; c < Look.Coats(m).Length; c++) // coats without hair in the way
            for (byte v = 0; v < Look.CoatColours(m).Length; v++) Dress(new Look { Model = m, Hair = (byte)(Look.Hairs(m).Length - 1), Coat = c, CoatColour = v, Accessory = (byte)Array.IndexOf(Look.Accessories(m), "None") }, m);
        for (int k = 1; k <= 8; k++) // eight that differ in everything
        {
            byte Of(string[] names, int step) => (byte)((k * step + m) % names.Length);
            Dress(new Look
            {
                Model = m, Hair = Of(Look.Hairs(m), 1), HairColour = Of(Look.HairColours, 5), Coat = Of(Look.Coats(m), 1), CoatColour = Of(Look.CoatColours(m), 2), Outfit = Of(Look.Outfits(m), 1),
                OutfitColour = Of(Look.OutfitColours, 5), Accent = Of(Look.Accents, 7), Accessory = Of(Look.Accessories(m), 3), Eyes = Of(Look.EyeColours, 1),
            }, 7 - m);
        }
    }
    all["bald"] = JsonSerializer.Serialize(Enumerable.Range(0, 8).Select(m => Look.Hairs((byte)m).Length - 1));
    all["none"] = JsonSerializer.Serialize(Enumerable.Range(0, 8).Select(m => Array.IndexOf(Look.Accessories((byte)m), "None")));
    all["looks"] = looks;
    File.WriteAllText(path, JsonSerializer.Serialize(all));
}
