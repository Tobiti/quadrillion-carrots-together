namespace Qcmp;

/// <summary>What an avatar's walk cycle is made from: the synced state, smoothed (AvatarMover).</summary>
internal struct AvatarMotion
{
    public float Time, Phase, Speed, Crouch, Air, Land, Use, UseTime, Pitch; // Land: 1 = the deepest of the knees after a jump, below 0 on tiptoe
    public float Way = 1;      // 1 = steps forwards, -1 = backwards
    public float Rise;         // in the air: 1 = going up, -1 = falling
    public float FeetL, FeetR; // where the feet point, in degrees from where it looks
    public float StepL, StepR; // 0 to 1: how far up each is while it turns on the spot
    public float LeanAhead, LeanAside; // degrees: into a start, into a bend
    public byte Tool;
    public bool Holding;
    /// <summary>The plain figure of primitives rather than one of the animals: longer legs, no tail.</summary>
    public bool Figure;

    public AvatarMotion() { }
}

/// <summary>
/// How an avatar holds itself: turns of its joints, in degrees, computed from the player's movement and the emote.
/// No game calls here: harness/avatarcheck compiles this file to check it, to film it and to draw it in Blender.
/// </summary>
internal struct AvatarPose
{
    public Vec3 At;       // the body, from where the player stands
    public Vec3 Body, LegL, LegR, Head, View, Tail, EarL, EarR;
    public Quat ArmL, ArmR;
    public float ElbowL, ElbowR; // how far they are bent (AvatarArm)
    public float Thumb;   // the right one: 0 = folded over the fingers, 1 = up
    public Vec3 Hold;     // how a tool is turned, seen from the body, whatever the arm does
    public float FootL, FootR; // how high each foot is meant to be above the ground
    public float Stand;        // 1 = the feet are held there, whatever the body does; 0 = the legs just go with it
    public float TuckL, TuckR; // how much shorter each leg is pulled up in the air
    public float RiseL, RiseR; // how much shorter each leg is for all that, by bending the knee (AvatarLeg): KeepClear works it out
    public float Skirt;   // its length, 1 = as made
    public readonly float SkirtWidth => 1 + 0.75f * (1 - Skirt); // squatting spreads it

    public const float CrouchDrop = 0.26f, FigureCrouchDrop = 0.38f;

    private static float Sin(float turns) => MathF.Sin(turns * (MathF.PI * 2f));

    // ---------------------------------------------------------------- moving about

    // A step: how much of the time a foot is on the ground, and how far it swings to each side of straight down, in degrees.
    private static (float Ground, float Swing) Gait(float speed)
    {
        float run = Ease(speed, 4f, 6.5f);
        return (Mix(0.58f, 0.38f, run), Mix(29f, 43f, run) * MathF.Sqrt(Math.Clamp(speed / 2.4f, 0, 1)));
    }

    /// <summary>How fast Phase goes, in radians a second, for the feet on the ground to stay where they are. speed: for one as big as made.</summary>
    public static float Pace(float speed)
    {
        if (speed < 0.05f) return 0;
        var (ground, swing) = Gait(speed * 1.39f);
        return 0.92f * MathF.Tau * ground * speed / (2 * Hip.Y * MathF.Sin(swing / Deg));
    }

    /// <summary>One foot's way around: how far ahead it is (1 to -1, evenly while it is on the ground), and how far up.</summary>
    private static (float Ahead, float Up) Foot(float turns, float ground)
    {
        turns -= MathF.Floor(turns);
        if (turns < ground) return (1 - 2 * turns / ground, 0);
        float t = (turns - ground) / (1 - ground);
        return (-MathF.Cos(MathF.PI * t) + 0.18f * MathF.Sin(MathF.Tau * t) * -1, MathF.Sin(MathF.PI * MathF.Pow(t, 0.8f))); // up early, the heel first
    }

    private const float Deg = 180f / MathF.PI;
    public const float StrokePace = 9f; // radians a second

    public static AvatarPose Moving(in AvatarMotion m)
    {
        // Pulling carrots by hand, it squats and bends down to them; less so on the way to the next ones.
        float hands = m.Holding ? 0 : m.Use, low = MathF.Max(m.Crouch, 0.60f * hands * (1 - 0.65f * Ease(m.Speed, 0.5f, 4f)) * (1 - m.Air));
        var (pullL, pullR) = (Pull(m.UseTime), Pull(m.UseTime + NextPaw));
        var p = new AvatarPose { Skirt = 1f - 0.3f * low - 0.08f * MathF.Max(0, m.Land), Stand = 1 - m.Air };
        float pitch = Math.Clamp(m.Pitch, -70f, 70f);

        float walk = Ease(m.Speed, 0.1f, 1.4f) * (1 - m.Air), run = Ease(m.Speed, 4f, 6.5f) * walk, still = 1 - Math.Max(Ease(m.Speed, 0, 1f), m.Air);
        var (ground, swing) = Gait(m.Speed);
        float turns = m.Phase / MathF.Tau, small = 1 - 0.35f * low;
        var (aheadL, upL) = Foot(turns, ground);
        var (aheadR, upR) = Foot(turns + 0.5f, ground);
        swing *= walk * small * m.Way;
        float high = Mix(0.075f, 0.17f, run) * walk * small;
        (p.FootL, p.FootR) = (high * upL + 0.06f * m.StepL * still, high * upR + 0.06f * m.StepR * still);
        // The weight: over the left foot at 1, over the right one at -1; twice a turn, the body is highest over a foot walking and lowest running.
        float middle = m.Phase - MathF.PI * ground, weight = MathF.Cos(middle), bounce = MathF.Cos(2 * middle);
        float opposite = MathF.Cos(m.Phase - 0.25f), late = MathF.Cos(m.Phase - 0.6f); // of the left foot being ahead: body and arms follow

        // Standing still: breathing, and the weight going slowly from one foot to the other. The feet stay where they are.
        float breath = MathF.Sin(m.Time * 1.9f), shift = MathF.Sin(m.Time * 0.55f) * still * (1 - low);
        shift *= 1.5f - 0.5f * shift * shift; // it rests on each
        float cycle = m.Holding ? Stroke(m.UseTime * StrokePace) * m.Use : 0, bow = m.Holding ? 6f * m.Use : (22f - 4f * (pullL.Up + pullR.Up)) * hands;
        float feet = (m.FeetL + m.FeetR) / 2, air = m.Air, up = air * MathF.Max(0, m.Rise), down = air * MathF.Max(0, -m.Rise), top = air - up - down;

        float forward = MathF.Max(m.Way, -0.4f);
        p.Body.X = 0.6f * breath * still + (4f * walk + 9f * run) * forward + 1.5f * bounce * run + 10f * low + bow + 7f * up - 3f * down + 7f * m.Land + 4f * cycle + m.LeanAhead;
        p.Body.Y = -7f * opposite * walk * m.Way + feet * (m.Holding ? 0.25f : 0.5f) + 6f * (pullL.Up - pullR.Up) * hands; // the shoulder of the paw that pulls goes back
        p.Body.Z = 1.8f * shift + Mix(3.2f, 1.6f, run) * weight * walk - m.LeanAside;
        float drop = (m.Figure ? FigureCrouchDrop : CrouchDrop) * low + 0.085f * m.Land;
        p.At.Y = 0.006f * (breath - 1) - 0.01f * MathF.Abs(shift) + 0.012f * (bounce - 1.6f) * (walk - run) + (0.018f - 0.036f * bounce) * run - drop;
        // It leans from the hips, not from the ground, and carries them over the foot it stands on.
        float hip = m.Figure ? 0.86f : Hip.Y, over = -0.020f * shift - 0.016f * weight * (walk - 0.6f * run);
        var at = Turn(Unity.Euler(p.Body.X, p.Body.Y, p.Body.Z), new Vec3(0, hip, 0));
        p.At = new Vec3(over - at.X, p.At.Y + hip - at.Y, p.At.Z - at.Z - (m.Figure ? 0 : 0.05f * low));

        // The legs undo that, so that the feet stay flat and point where it goes.
        float bend = m.Figure ? -55f * low : 0, apart = m.Figure ? 0 : 38f * low; // a squat: knees and toes outwards
        float across = -over / hip * Deg;
        float pass = 12f * MathF.Abs(MathF.Sin(feet / Deg)) * walk; // sideways the legs go past one another: further apart
        var level = AvatarArm.Back(Unity.Euler(p.Body.X, p.Body.Y, p.Body.Z));
        p.LegL = AvatarArm.Euler(AvatarArm.Times(level, Unity.Euler(-aheadL * swing + bend - 34f * up - 24f * top - 16f * down, m.FeetL - apart, across - pass)));
        p.LegR = AvatarArm.Euler(AvatarArm.Times(level, Unity.Euler(-aheadR * swing + bend + 22f * up + 12f * top + 4f * down, m.FeetR + apart, across + pass)));
        (p.TuckL, p.TuckR) = (0.13f * up + 0.10f * top + 0.05f * down, 0.07f * up + 0.07f * top + 0.02f * down);

        p.Tail.X = MathF.Sin(m.Time * 2.1f) * 4f - 14f * (walk - run) + 6f * bounce * run + 20f * down - 6f * up; // up when it sprints, out of the way of the legs
        p.Tail.Y = MathF.Sin(m.Time * 1.7f) * 12f * (1 - 0.6f * walk) + 11f * late * walk - feet * 0.25f;
        // An ear flicks now and then.
        float flick = MathF.Pow(MathF.Max(0, MathF.Sin(m.Time * 0.83f)), 60) * MathF.Sin(m.Time * 34f) * still;
        p.EarL = new Vec3(-9f * up + 9f * down, 0, 7f * MathF.Max(0, flick));
        p.EarR = new Vec3(-9f * up + 9f * down, 0, 7f * MathF.Min(0, flick));

        // The head stays level, looks where the player does (positive pitch: down), and about a little when nothing else happens.
        float idle = still * (1 - m.Use) * (1 - low) * (m.Holding ? 0 : 1);
        p.Head.X = Math.Clamp(pitch * 0.6f - p.Body.X * 0.7f + 7f * m.Land - 1.5f * bounce * walk, -HeadBack, 70f);
        p.Head.Y = -p.Body.Y + 9f * MathF.Sin(m.Time * 0.37f) * MathF.Sin(m.Time * 0.23f) * idle;
        p.Head.Z = -0.7f * p.Body.Z;
        p.View.X = pitch - p.Body.X - p.Head.X;

        // The arms swing against the legs, a little later, the elbows more bent the faster it goes and when they come forward.
        float reach = Mix(24f, 40f, run) * walk * small * m.Way * Math.Clamp(m.Speed / 2.4f, 0, 1), wide = 2f + 1f * breath * still + 6f * run + 4f * m.Land + 0.7f * pass;
        float back = -3f * still + 10f * run + 14f * up;
        p.ArmL = Unity.Euler(back + reach * late, 10f * run, -wide - 1.5f * shift - 62f * down - 34f * top - 12f * up);
        p.ArmR = Unity.Euler(back - reach * late, -10f * run, wide - 1.5f * shift + 62f * down + 34f * top + 12f * up);
        float elbow = 13f + 2f * breath * still + 9f * walk + 62f * run + 45f * up + 32f * top + 12f * down + 14f * MathF.Max(0, m.Land), more = Mix(10f, 18f, run) * walk;
        (p.ElbowL, p.ElbowR) = (elbow - more * late * m.Way, elbow + more * late * m.Way);
        if (down > 0) // it paddles
        {
            float paddle = 9f * MathF.Sin(m.Time * 15f) * down;
            (p.ArmL, p.ArmR) = (AvatarArm.Times(Unity.Euler(0, 0, -paddle), p.ArmL), AvatarArm.Times(Unity.Euler(0, 0, paddle), p.ArmR));
        }
        if (m.Crouch > 0 && !m.Figure) // the paws rest on the knees
        {
            float swinging = 0.05f * late * walk * m.Way;
            p.Reach(true, new Vec3(-0.225f, 0.53f, 0.24f - swinging), m.Crouch * (1 - air));
            p.Reach(false, new Vec3(0.225f, 0.53f, 0.24f + swinging), m.Crouch * (1 - air));
        }
        if (m.Holding)
            p.Reach(false, new Vec3(m.Figure ? 0.14f : 0.25f, 0.665f - 0.0042f * pitch + 0.02f * bounce * walk - 0.10f * cycle, 0.335f - 0.012f * late * walk + 0.05f * cycle), 1);
        if (m.Use > 0.01f)
        {
            if (m.Holding) p.Reach(true, new Vec3(-0.24f, 0.66f - 0.03f * cycle, 0.30f), m.Use); // for balance
            else // one paw after the other: down to the ground in front, and up with the carrot to its own side
            {
                Vec3 To(float side, (float Up, float Round) pull) => new((0.13f + 0.15f * pull.Up + 0.07f * pull.Round) * side, 0.13f + 0.42f * pull.Up + 0.06f * pull.Round, 0.44f - 0.17f * pull.Up);
                p.ReachFrom(true, To(-1, pullL), hands);
                p.ReachFrom(false, To(1, pullR), hands);
            }
        }
        // The tool keeps facing the view direction, plus a swing while in use.
        p.Hold = new Vec3(-p.Body.X + pitch * 0.6f + cycle * 17f, -p.Body.Y, 0);
        return p;
    }

    private const float PullSeconds = 0.8f;
    public const float NextPaw = PullSeconds / 2;

    /// <summary>One paw pulling carrots, over and over: how far it is up (0: it has a carrot by its leaves), and how far around on
    /// the way back down. For the player's own eyes too (AvatarView).</summary>
    public static (float Up, float Round) Pull(float seconds)
    {
        float t = seconds / PullSeconds;
        t -= MathF.Floor(t);
        float back = Ease(t, 0.52f, 0.96f);
        return (Ease(t, 0.12f, 0.42f) * (1 - back), MathF.Sin(MathF.PI * back));
    }

    /// <summary>When a blow lands, as a part of the time from one to the next; and so long after it the tool is held as if there were none.</summary>
    public const float Blow = 0.88f, Level = 1 - (Blow - Down) / 2;
    private const float Down = 0.62f;

    /// <summary>A blow, over and over: slowly up (-1), quickly down (1). turned: radians.</summary>
    private static float Stroke(float turned)
    {
        float t = turned / MathF.Tau - MathF.Floor(turned / MathF.Tau);
        return t < Down ? 1 - 2 * Ease(t, 0, 0.55f) : 2 * Ease(t, Down, Blow) - 1;
    }

    // ---------------------------------------------------------------- emotes

    public const byte Wave = 1, Dance = 2, Clap = 3, Laugh = 4, Sit = 5, Sad = 6, ThumbsUp = 7, HighFive = 8, Pat = 9, Hug = 10, Give = 11, Patted = 12;

    public static bool Known(byte emote) => emote <= Patted || ModEmotes.Play(emote) != null;

    public static bool Loops(byte emote) => emote is Dance or Sit or Sad || ModEmotes.Play(emote) is { Emote.Loop: true };

    /// <summary>How long an emote that plays once lasts, in seconds.</summary>
    public static float Seconds(byte emote) => emote switch
    {
        Wave => 2f, Clap => 1.9f, Laugh => 2.2f, ThumbsUp => 1.8f, HighFive => 1.3f, Give => 1.8f, _ => ModEmotes.Play(emote)?.Emote.Seconds ?? 2.4f,
    };

    /// <summary>Which eyes to show: 0 open, 1 shut with joy, 2 shut with sorrow.</summary>
    public static int Eyes(byte emote) => emote switch { 0 or Wave or Sit or Give or Pat => 0, Sad => 2, _ => ModEmotes.Play(emote)?.Moves.Eyes ?? 1 };

    /// <summary>0 before a, 1 after b, smooth between.</summary>
    private static float Ease(float t, float a, float b)
    {
        t = Math.Clamp((t - a) / (b - a), 0f, 1f);
        return t * t * (3 - 2 * t);
    }

    private static float Mix(float a, float b, float k) => a + (b - a) * k;

    /// <summary>1 between b and c, 0 before a and after d, smooth between.</summary>
    private static float During(float t, float a, float b, float c, float d) => Ease(t, a, b) * (1 - Ease(t, c, d));

    /// <summary>0 before `from`, then 1, which it first swings past.</summary>
    private static float Spring(float t, float from, float speed = 17f) => t <= from ? 0 : 1 - MathF.Exp(-0.5f * speed * (t - from)) * MathF.Cos(speed * (t - from));

    /// <summary>
    /// Leans and turns the body from the hips, moves them by that much, and stands the legs so that the feet stay where they
    /// are, or go to where stepL and stepR say from there (y: up).
    /// </summary>
    private void Lean(Vec3 body, Vec3 hips, Vec3 stepL = default, Vec3 stepR = default)
    {
        Body = body;
        var turn = Unity.Euler(body.X, body.Y, body.Z);
        var hip = Turn(turn, new Vec3(0, Hip.Y, 0));
        At = new Vec3(hips.X - hip.X, hips.Y + Hip.Y - hip.Y, hips.Z - hip.Z);
        Vec3 Leg(float side, Vec3 step)
        {
            var from = Turn(turn, new Vec3(Hip.X * side, 0, 0)); // the hip joint goes around with the body
            float x = Hip.X * side + step.X - from.X - hips.X, z = step.Z - from.Z - hips.Z;
            return AvatarArm.Euler(AvatarArm.Times(AvatarArm.Back(turn), Unity.Euler(-MathF.Atan2(z, Hip.Y) * Deg, 3f * side, MathF.Atan2(x, Hip.Y) * Deg)));
        }
        (LegL, LegR, FootL, FootR) = (Leg(-1, stepL), Leg(1, stepR), stepL.Y, stepR.Y);
    }

    /// <summary>The same pose in the middle of an emote, t seconds in. crown: AvatarData.Look.Crown.</summary>
    /// <remarks>High five, pat and hug are made for two avatars 1.2 m apart, facing each other.</remarks>
    public AvatarPose With(byte emote, float t, float crown, bool figure)
    {
        var p = this;
        float side, k, breath = Body.X; // it goes on breathing
        switch (emote)
        {
            case Wave:
                k = During(t, 0.05f, 0.38f, 1.62f, 1.95f);
                float wag = Sin(t * 2.1f) * During(t, 0.2f, 0.45f, 1.5f, 1.8f);
                p.Lean(new Vec3(breath - 2f * k, -7f * k, 5f * k + 1.2f * wag), new Vec3(-0.022f * k, 0, 0));
                p.Head = new Vec3(p.Head.X - 3f * k, 16f * k, 7f * k + 2.5f * wag);
                p.Tail.Y += Sin(t * 1.5f) * 14f;
                p.EarL.Z = p.EarR.Z = Sin(t * 2.1f - 0.12f) * 6f * k;
                p.Reach(false, new Vec3(0.455f + 0.10f * wag, 1.10f - 0.10f * wag * wag, 0.10f), k, new Vec3(0.75f, -0.65f, -0.1f));
                p.Reach(true, new Vec3(-0.275f, 0.50f, 0.10f), k); // the other one on the hip
                break;

            case Dance: // two beats a second: steps from side to side with a paw up; then a twist, the paws rolling
                side = Sin(t);
                float beat = 0.5f - 0.5f * MathF.Cos(t * 4 * MathF.PI), twist = Ease(0.5f - 0.5f * MathF.Cos(t * MathF.PI / 4), 0.42f, 0.58f), steps = 1 - twist; // beat: 0 on each, 1 between
                float spin = Sin(t * 1f), roll = t * MathF.Tau * 2;
                p.Lean(new Vec3(3f + 5f * twist, 15f * side * steps + 26f * spin * twist, -8f * side * steps + 3f * Sin(t * 0.5f) * twist),
                    new Vec3(0.085f * side * steps + 0.02f * Sin(t * 0.5f) * twist, (-0.045f + 0.045f * beat) * steps + (-0.055f - 0.02f * beat) * twist, 0),
                    new Vec3(0.05f * MathF.Max(0, side) * steps, 0.11f * MathF.Max(0, side) * steps, 0), new Vec3(0.05f * MathF.Min(0, side) * steps, 0.11f * MathF.Max(0, -side) * steps, 0));
                p.Head = new Vec3(5f - 9f * beat, -8f * side * steps - 18f * spin * twist, 8f * Sin(t - 0.08f) * steps + 6f * Sin(t * 0.5f) * twist);
                p.Tail = new Vec3(8f, -28f * Sin(t - 0.1f), 0);
                p.EarL.X = p.EarR.X = 9f * Sin(t * 2f - 0.15f);
                foreach (int s in (ReadOnlySpan<int>)[-1, 1])
                {
                    var pump = Vec3.Lerp(new Vec3(0.27f * s, 0.64f, 0.27f), new Vec3(0.44f * s, 1.05f, 0.24f), 0.5f + 0.5f * Sin(t - 0.04f) * s);
                    var rolling = new Vec3(0.085f * s, 0.74f + 0.065f * MathF.Sin(roll + (s > 0 ? 0 : MathF.PI)), 0.355f + 0.045f * MathF.Cos(roll + (s > 0 ? 0 : MathF.PI)));
                    p.Reach(s < 0, Vec3.Lerp(pump, rolling, twist), 1, Vec3.Lerp(new Vec3(0.75f, -0.65f, -0.1f), new Vec3(1f, -0.5f, -0.2f), twist));
                }
                break;

            case Clap:
                k = During(t, 0, 0.22f, 1.65f, 1.9f);
                float open = MathF.Pow(0.5f + 0.5f * MathF.Cos(t * 3.2f * MathF.Tau), 0.75f), sway = Sin(t * 0.8f);
                p.Lean(new Vec3(breath + (3f - 5f * open) * k, 5f * sway * k, 2.5f * sway * k), new Vec3(-0.02f * sway * k, (-0.022f + 0.03f * open) * k, 0));
                p.Head = new Vec3(p.Head.X + (4f - 8f * open) * k, -4f * sway * k, 5f * sway * k);
                p.Tail.Y += Sin(t * 1.6f) * 14f;
                p.EarL.X = p.EarR.X = (4f - 8f * open) * k;
                p.Reach(false, new Vec3(0.058f + 0.17f * open, 0.80f + 0.03f * open, 0.375f - 0.03f * open), k, new Vec3(1f, -0.6f, -0.2f));
                p.Reach(true, new Vec3(-0.058f - 0.17f * open, 0.80f + 0.03f * open, 0.375f - 0.03f * open), k, new Vec3(1f, -0.6f, -0.2f));
                break;

            case Laugh: // throws its head back, then doubles up over its belly
                k = During(t, 0, 0.25f, 1.85f, 2.2f);
                float shake = Sin(t * 5f) * k, over = During(t, 0.85f, 1.15f, 1.55f, 1.9f);
                p.Lean(new Vec3(breath + (-9f + 27f * over) * k + 2.5f * shake, 0, 3f * Sin(t * 0.9f) * k), new Vec3(0, (-0.01f - 0.045f * over) * k + 0.012f * MathF.Abs(shake), (0.02f - 0.05f * over) * k));
                p.Head = new Vec3(p.Head.X + (-10f + 22f * over) * k + 3f * shake, 6f * Sin(t * 0.7f) * k, 5f * Sin(t * 0.9f) * k);
                p.Tail.Y += Sin(t * 2.5f) * 12f;
                p.EarL.X = p.EarR.X = (-8f + 14f * over) * k + 4f * shake;
                p.Reach(false, new Vec3(0.10f, 0.67f + 0.012f * shake, 0.31f), k);
                p.Reach(true, new Vec3(-0.10f, 0.61f + 0.012f * shake, 0.315f), k);
                break;

            case Sit:
                p.At = new Vec3(0, -0.315f, 0);
                p.Stand = 0;
                p.Skirt = 0.80f;
                p.Body = new Vec3(-3f + 0.8f * Sin(t * 0.3f), 0, 1.2f * Sin(t * 0.17f));
                p.LegL = new Vec3(-84f + 3f * Sin(t * 0.8f), -11f + 4f * Sin(t * 0.4f), 0); // the feet wag
                p.LegR = new Vec3(-84f - 3f * Sin(t * 0.8f), 11f + 4f * Sin(t * 0.4f), 0);
                p.Head = new Vec3(p.Head.X + 2f * Sin(t * 0.3f), 7f * Sin(t * 0.11f), 5f * Sin(t * 0.17f));
                p.Tail = new Vec3(6f, 16f * Sin(t * 0.35f), 0);
                p.EarL.Z = p.EarR.Z = 3f * Sin(t * 0.35f);
                p.Reach(false, new Vec3(0.185f, 0.545f, 0.27f));
                p.Reach(true, new Vec3(-0.185f, 0.545f, 0.27f));
                break;

            case Sad:
                float sob = MathF.Max(0, Sin(t * 0.45f)) * Sin(t * 2.6f), sigh = Sin(t * 0.225f);
                p.Lean(new Vec3(11f + 1.5f * sigh + 1.5f * sob, 0, 1.5f * sigh), new Vec3(0, -0.035f + 0.010f * sob, -0.02f), new Vec3(0.015f, 0, 0), new Vec3(-0.015f, 0, 0));
                p.Head = new Vec3(22f + 2.5f * sob, 7f * Sin(t * 0.25f), 3f * sigh);
                p.Tail = new Vec3(-32f, 4f * Sin(t * 0.25f), 0);
                p.EarL = new Vec3(-14f, 0, 48f + 3f * sob);
                p.EarR = new Vec3(-14f, 0, -48f - 3f * sob);
                p.Reach(false, new Vec3(0.20f, 0.455f + 0.01f * sob, 0.13f)); // hanging limp
                p.Reach(true, new Vec3(-0.20f, 0.455f + 0.01f * sob, 0.13f));
                break;

            case ThumbsUp: // draws back, then out with it
                k = During(t, 0, 0.2f, 1.5f, 1.8f);
                float push = Spring(t, 0.24f, 10f) * (1 - Ease(t, 1.5f, 1.8f)), nod = During(t, 0.45f, 0.6f, 0.62f, 0.8f);
                p.Lean(new Vec3(breath + 3f * push, 9f * (k - push) - 13f * push, 3f * push), new Vec3(-0.02f * k, -0.025f * k + 0.03f * push, 0.02f * push));
                p.Head = new Vec3(p.Head.X + 6f * nod, 13f * push, 7f * push);
                p.Tail.Y += Sin(t * 1.5f) * 14f;
                p.EarL.X = p.EarR.X = -8f * (1 - push) * k;
                p.Reach(false, Vec3.Lerp(new Vec3(0.27f, 0.62f, 0.18f), new Vec3(0.235f, 0.85f, 0.375f), push), k);
                p.Reach(true, new Vec3(-0.275f, 0.50f, 0.10f), k);
                p.Thumb = During(t, 0.16f, 0.40f, 1.45f, 1.75f);
                break;

            case HighFive: // the paws meet at 0.45 s
                float swing = Ease(t, 0.17f, 0.45f), back = Ease(t, 0.8f, 1.15f);
                float near = swing * (1 - back), wind = Ease(t, 0, 0.17f) * (1 - swing);
                p.Body = new Vec3(p.Body.X - 5f * wind, Mix(16f, -28f, swing) * (1 - back) * Ease(t, 0, 0.2f), 0);
                float aside = Ease(t, 0, 0.25f) * (1 - back); // before the arm comes past
                p.At = default;
                p.Lean(p.Body, new Vec3(0, -0.03f * wind + 0.04f * near, 0.090f * near));
                (p.FootL, p.FootR) = (0.012f * near, 0.012f * near);
                p.Head.X -= 5f * near;
                p.Head.Y += 24f * aside;
                p.Head.Z += 12f * aside;
                p.Tail.Y += Sin(t * 2f) * 14f;
                var hand = Vec3.Lerp(new Vec3(0.42f, 1.08f, -0.03f), new Vec3(0, 1.13f, 0.487f), swing);
                hand = Vec3.Lerp(hand, new Vec3(0.34f, 0.72f, 0.30f), back); // down and out, not past the chin
                float round = 0.13f * MathF.Sin(MathF.PI * swing); // around the cheek
                p.ReachFrom(false, new Vec3(hand.X + round, hand.Y, hand.Z + round), During(t, 0, 0.2f, 1.05f, 1.3f));
                break;

            case Pat: // on tiptoe, the right paw strokes the other's bowed head
                float up = During(t, 0.05f, 0.40f, 2.05f, 2.35f);
                p.Lean(new Vec3(breath + 2f * up, -36f * up, 0), new Vec3(-0.08f * up, 0.12f * up, 0.205f * up * Ease(t, 0.10f, 0.55f)),
                    new Vec3(-0.06f * up, 0, 0.13f * up), new Vec3(-0.06f * up, 0, 0.13f * up));
                p.Head = new Vec3(0, 34f * up, 15f * up);
                p.Tail.Y += Sin(t * 1.4f) * 12f;
                p.Reach(true, new Vec3(-0.30f, 0.52f, -0.02f), up); // for balance
                p.ReachFrom(false, new Vec3(0.13f + 0.05f * Sin(t * 1.7f), 1.46f - 0.165f * Ease(t, 0.35f, 0.65f), 0.62f), up); // from above, once the other has bowed
                break;

            case Patted: // bows into it; the taller the hat, the deeper, so the paw always finds the top
                float bow = During(t, 0f, 0.35f, 2.05f, 2.35f);
                float sink = (0.195f + 0.85f * (crown - 0.54f)) * bow;
                p.At = new Vec3(p.At.X, p.At.Y - sink, 0);
                p.Skirt = MathF.Min(p.Skirt, 1 - 0.2f * bow);
                p.Body = new Vec3(10f * bow, 0, 0);
                p.Head = new Vec3(13f * bow, 0, 5f * Sin(t * 1.7f - 0.1f) * bow);
                p.LegL.X = p.LegR.X = -10f * bow;
                p.Tail = new Vec3(14f, 26f * Sin(t * 2.6f), 0);
                p.EarL = new Vec3(-12f * bow, 0, 24f * bow);
                p.EarR = new Vec3(-12f * bow, 0, -24f * bow);
                p.Reach(false, new Vec3(0.09f, 0.65f, 0.32f), bow); // held together, shyly
                p.Reach(true, new Vec3(-0.09f, 0.65f, 0.32f), bow);
                break;

            case Hug: // a step to the left and in: chests a hand apart, heads side by side, the right arm over, the left arm under
                float close = During(t, 0.05f, 0.50f, 1.95f, 2.35f);
                float squeeze = During(t, 0.55f, 0.8f, 1.6f, 1.9f);
                // The left foot goes first on the way in, the right one on the way back, or they'd meet.
                float walkL = MathF.Sin(MathF.PI * Ease(t, 0.05f, 0.30f)) + MathF.Sin(MathF.PI * Ease(t, 2.13f, 2.38f)), walkR = MathF.Sin(MathF.PI * Ease(t, 0.29f, 0.55f)) + MathF.Sin(MathF.PI * Ease(t, 1.92f, 2.14f));
                var there = new Vec3(-0.175f, 0, 0.203f);
                p.Lean(new Vec3(5f * close, 0, 2.5f * Sin(t * 0.8f) * squeeze), new Vec3(-0.175f * close, -0.01f * squeeze, 0.225f * close),
                    Add(Vec3.Lerp(default, there, During(t, 0.05f, 0.30f, 2.13f, 2.38f)), new Vec3(0, 0.05f * walkL, 0)), Add(Vec3.Lerp(default, there, During(t, 0.29f, 0.55f, 1.92f, 2.14f)), new Vec3(0, 0.05f * walkR, 0)));
                p.Head = new Vec3(4f * close, -30f * close, 8f * close);
                p.Tail.Y += Sin(t * 1.8f) * 18f;
                p.EarL.X = p.EarR.X = -10f * close;
                p.Reach(false, Vec3.Lerp(new Vec3(0.47f, 0.95f, 0.26f), new Vec3(0.40f, 0.90f, 0.38f), squeeze), close);
                p.Reach(true, Vec3.Lerp(new Vec3(-0.42f, 0.66f, 0.26f), new Vec3(-0.17f, 0.61f, 0.36f), squeeze), close);
                break;

            case Give:
                float offer = During(t, 0.05f, 0.45f, 1.35f, 1.75f);
                p.Lean(new Vec3(breath + 11f * offer, 0, 0), new Vec3(0, -0.02f * offer, -0.01f * offer));
                p.Head = new Vec3(-5f * offer, 0, -7f * offer);
                p.Tail.Y += Sin(t * 1.5f) * 12f;
                p.Reach(false, Vec3.Lerp(new Vec3(0.085f, 0.60f, 0.31f), new Vec3(0.085f, 0.80f, 0.42f), offer), During(t, 0, 0.2f, 1.55f, 1.8f));
                p.Reach(true, Vec3.Lerp(new Vec3(-0.085f, 0.60f, 0.31f), new Vec3(-0.085f, 0.80f, 0.42f), offer), During(t, 0, 0.2f, 1.55f, 1.8f));
                break;

            default:
                if (ModEmotes.Play(emote) is var (mod, moves)) p.Put(moves, mod.Repeat > 1 ? MathF.Min(t, mod.Seconds - 0.001f) % mod.Length : mod.Loop ? t % mod.Length : t, mod.Loop || mod.Repeat > 1 ? mod.Length : 0);
                break;
        }
        if (figure)
        {
            // Its long legs don't fit these: it gestures standing.
            (p.At, p.LegL, p.LegR) = (At, LegL, LegR);
        }
        return p;
    }

    /// <summary>A mod's emote: the parts it has keys for go where they say, the others stay as they are. The body leans
    /// from the hips; the legs undo that, so that the feet stay, or go with it (feet: free).</summary>
    private void Put(ModEmote.Moves m, float t, float loop)
    {
        var (was, wasL, wasR) = (Body, LegL, LegR);
        void Part(ModEmote.Part part, ref Vec3 joint) { if (m.Get(part, t, loop) is var (x, y, z)) joint = new Vec3(x, y, z); }
        Part(ModEmote.Part.Move, ref At);
        Part(ModEmote.Part.Body, ref Body);
        Part(ModEmote.Part.Head, ref Head);
        Part(ModEmote.Part.Tail, ref Tail);
        Part(ModEmote.Part.LeftLeg, ref LegL);
        Part(ModEmote.Part.RightLeg, ref LegR);
        if (m.Get(ModEmote.Part.LeftArm, t, loop) is var (ax, ay, az)) (ArmL, ElbowL) = (Unity.Euler(ax, ay, az), 8);
        if (m.Get(ModEmote.Part.RightArm, t, loop) is var (bx, by, bz)) (ArmR, ElbowR) = (Unity.Euler(bx, by, bz), 8);
        Part(ModEmote.Part.LeftEar, ref EarL);
        Part(ModEmote.Part.RightEar, ref EarR);
        if (m.Get(ModEmote.Part.LeftFoot, t, loop) is var (left, _, _)) FootL = left;
        if (m.Get(ModEmote.Part.RightFoot, t, loop) is var (right, _, _)) FootR = right;
        if (m.Get(ModEmote.Part.LeftPaw, t, loop) is var (lx, ly, lz)) Reach(true, new Vec3(lx, ly, lz));
        if (m.Get(ModEmote.Part.RightPaw, t, loop) is var (rx, ry, rz)) Reach(false, new Vec3(rx, ry, rz));
        if (m.Tracks[(int)ModEmote.Part.Body] != null)
        {
            var body = Body;
            var hip = Turn(Unity.Euler(Body.X, Body.Y, Body.Z), new Vec3(0, Hip.Y, 0));
            At = m.Tracks[(int)ModEmote.Part.Move] == null ? new Vec3(0, 0, 0) : At;
            At = new Vec3(At.X - hip.X, At.Y + Hip.Y - hip.Y, At.Z - hip.Z);
            Vec3 Leg(ModEmote.Part part, Vec3 leg, Vec3 before)
            {
                if (m.Tracks[(int)part] == null) leg = new Vec3(before.X + was.X, before.Y + was.Y, before.Z + was.Z); // as they hang
                return m.FeetFree ? leg : new Vec3(leg.X - body.X, leg.Y - body.Y, leg.Z - body.Z);
            }
            LegL = Leg(ModEmote.Part.LeftLeg, LegL, wasL);
            LegR = Leg(ModEmote.Part.RightLeg, LegR, wasR);
        }
        if (m.FeetFree) Stand = 0;
        Skirt = MathF.Min(Skirt, m.Skirt);
    }

    public static AvatarPose Blend(in AvatarPose a, in AvatarPose b, float k) => new()
    {
        At = Vec3.Lerp(a.At, b.At, k), Body = Vec3.Lerp(a.Body, b.Body, k), LegL = Vec3.Lerp(a.LegL, b.LegL, k), LegR = Vec3.Lerp(a.LegR, b.LegR, k),
        ArmL = AvatarArm.Mix(a.ArmL, b.ArmL, k), ArmR = AvatarArm.Mix(a.ArmR, b.ArmR, k), ElbowL = Mix(a.ElbowL, b.ElbowL, k), ElbowR = Mix(a.ElbowR, b.ElbowR, k), Thumb = Mix(a.Thumb, b.Thumb, k), Head = Vec3.Lerp(a.Head, b.Head, k), View = Vec3.Lerp(a.View, b.View, k),
        Hold = Vec3.Lerp(a.Hold, b.Hold, k), Tail = Vec3.Lerp(a.Tail, b.Tail, k), EarL = Vec3.Lerp(a.EarL, b.EarL, k), EarR = Vec3.Lerp(a.EarR, b.EarR, k),
        TuckL = Mix(a.TuckL, b.TuckL, k), TuckR = Mix(a.TuckR, b.TuckR, k), FootL = Mix(a.FootL, b.FootL, k), FootR = Mix(a.FootR, b.FootR, k), Stand = Mix(a.Stand, b.Stand, k), Skirt = Mix(a.Skirt, b.Skirt, k),
    };

    // ---------------------------------------------------------------- arms

    // The right side, from build_avatars.py: hip, shoulder, and the paw from there with the arm hanging. The left mirrors it.
    public static readonly Vec3 Hip = new(0.115f, 0.44f, 0), Shoulder = new(0.185f, 0.835f, 0), Paw = new(0.14f, -0.395f, 0.03f);

    /// <summary>Bends an arm so that its paw is at a point, given in the body's space, or as far towards it as it reaches.
    /// k: 0 leaves the arm as it is. pole: which way the elbow goes, for the right arm.</summary>
    private void Reach(bool left, Vec3 to, float k = 1, Vec3? pole = null)
    {
        var (arm, elbow) = AvatarArm.Reach(new Vec3(to.X - (left ? -Shoulder.X : Shoulder.X), to.Y - Shoulder.Y, to.Z - Shoulder.Z), left, pole ?? new Vec3(0.55f, -0.8f, -0.5f));
        if (left) (ArmL, ElbowL) = (AvatarArm.Mix(ArmL, arm, k), Mix(ElbowL, elbow, k));
        else (ArmR, ElbowR) = (AvatarArm.Mix(ArmR, arm, k), Mix(ElbowR, elbow, k));
    }

    /// <summary>Reach for a point given from where the player stands, however the body leans and turns (set those first).</summary>
    private void ReachFrom(bool left, Vec3 to, float k = 1) =>
        Reach(left, Turn(AvatarArm.Back(Unity.Euler(Body.X, Body.Y, Body.Z)), new Vec3(to.X - At.X, to.Y - At.Y, to.Z - At.Z)), k);

    // How far the head goes back, degrees: any further, and long hair sinks into a hood.
    private const float HeadBack = 7f;

    // Along the arm (1 = the middle of the paw): how thick it is there, and how much further in the fingers are.
    internal static readonly (float At, float Radius, float Inwards)[] Limb = [(0.5f, 0.095f, 0), (0.68f, 0.080f, 0), (0.85f, 0.062f, 0), (1f, 0.072f, 0.012f), (1.14f, 0.045f, 0.030f)];

    /// <summary>How far KeepClear has moved the arms: turned at the shoulder, and more bent.</summary>
    public struct Kept { public Vec3 L, R; public float BendL, BendR; }

    /// <summary>
    /// The last step of every pose: stands it on its feet, then moves the arms out of the body, the head and the legs, as
    /// they are now, by the shortest way. The poses above needn't know what the animal wears. `turned`: how far they are moved, kept from one frame to the
    /// next, because the shortest way may change sides from one moment to another; dt since the last one, in seconds.
    /// </summary>
    public void KeepClear(AvatarShape shape, ref Kept turned, float dt)
    {
        (RiseL, RiseR) = (Plant(shape, true) + TuckL, Plant(shape, false) + TuckR);
        float nod = Head.X;
        Head.X = Math.Clamp(Head.X, -HeadBack, shape.HeadDown);
        View.X += nod - Head.X; // what is in hand still goes where the player looks
        Tail.X = Math.Clamp(Tail.X, -shape.TailDown, shape.TailUp);
        Tail.Y = Math.Clamp(Tail.Y, -shape.TailAside, shape.TailAside);
        Tail.Z = Math.Clamp(Tail.Z, -shape.TailRoll, shape.TailRoll);
        float follow = 1 - MathF.Exp(-13f * dt);
        Span<(float Depth, Vec3 Away)> hits = stackalloc (float, Vec3)[4];
        Span<float> touches = stackalloc float[Limb.Length];
        for (int side = 0; side < 2; side++)
        {
            bool left = side == 0;
            float s = left ? -1 : 1, elbow = left ? ElbowL : ElbowR;
            Quat was = left ? ArmL : ArmR, arm = was;
            for (int round = 0; round < 12; round++)
            {
                float most = 0.002f;
                Vec3 push = default, on = default;
                bool low = false;
                for (int k = 0; k < Limb.Length; k++)
                {
                    var (at, radius, inwards) = Limb[k];
                    var (body, head, leg) = shape.Touch[k];
                    var hanging = new Vec3((Paw.X * at - inwards) * s, Paw.Y * at, Paw.Z * at);
                    var bent = AvatarArm.Bent(new Vec3(hanging.X * s, hanging.Y, hanging.Z), elbow);
                    var from = Turn(arm, new Vec3(bent.X * s, bent.Y, bent.Z));
                    if (round == 0)
                    {
                        // Hanging, the arms may touch the clothes as much as they were made to; less and less the higher the pose has them.
                        float size = MathF.Sqrt((from.X * from.X + from.Y * from.Y + from.Z * from.Z) * (hanging.X * hanging.X + hanging.Y * hanging.Y + hanging.Z * hanging.Z));
                        touches[k] = 1 - Ease(MathF.Acos(Math.Clamp((from.X * hanging.X + from.Y * hanging.Y + from.Z * hanging.Z) / size, -1f, 1f)) * Deg, 12f, 40f);
                    }
                    float touch = touches[k];
                    var p = new Vec3(from.X + Shoulder.X * s, from.Y + Shoulder.Y, from.Z + Shoulder.Z);
                    (hits[0], hits[1], hits[2], hits[3]) = (InBody(shape, p, radius - body * touch), InHead(shape, p, radius - head * touch), InLeg(shape, p, radius - leg * touch, true), InLeg(shape, p, radius - leg * touch, false));
                    foreach (var (depth, away) in hits)
                        if (depth / at > most) (most, push, on, low) = (depth / at, new Vec3(away.X * depth, away.Y * depth, away.Z * depth), from, k > 1);
                }
                if (most <= 0.002f) break;
                if (elbow > 1 && low)
                {
                    // The forearm: the paw goes that way, and the elbow gives.
                    var paw = Turn(arm, AvatarArm.Paw(elbow, left));
                    var joint = Turn(arm, new Vec3(Paw.X * AvatarArm.Elbow * s, Paw.Y * AvatarArm.Elbow, Paw.Z * AvatarArm.Elbow));
                    (arm, elbow) = AvatarArm.Reach(Add(paw, push), left, new Vec3(joint.X * s, joint.Y, joint.Z));
                    continue;
                }
                // Turned at the shoulder by as much as brings that point out.
                float far = on.X * on.X + on.Y * on.Y + on.Z * on.Z;
                arm = AvatarArm.Times(AvatarArm.By(new Vec3((on.Y * push.Z - on.Z * push.Y) / far * Deg, (on.Z * push.X - on.X * push.Z) / far * Deg, (on.X * push.Y - on.Y * push.X) / far * Deg)), arm);
            }
            var by = Vec3.Lerp(left ? turned.L : turned.R, AvatarArm.Turned(AvatarArm.Times(arm, AvatarArm.Back(was))), follow);
            float more = Mix(left ? turned.BendL : turned.BendR, elbow - (left ? ElbowL : ElbowR), follow);
            (arm, elbow) = AvatarArm.Settled(AvatarArm.Times(AvatarArm.By(by), was), Math.Clamp((left ? ElbowL : ElbowR) + more, 0, 140), left, false);
            if (left) (ArmL, ElbowL, turned.L, turned.BendL) = (arm, elbow, by, more);
            else (ArmR, ElbowR, turned.R, turned.BendR) = (arm, elbow, by, more);
        }
    }

    /// <summary>For the plain figure, whose arms are stiff.</summary>
    public void Stiffen() => ((ArmL, ElbowL), (ArmR, ElbowR)) = (AvatarArm.Settled(ArmL, ElbowL, true, true), AvatarArm.Settled(ArmR, ElbowR, false, true));

    /// <summary>How the grip is turned against the right arm, for the tool to be turned as Hold says.</summary>
    public readonly Quat Grip() => AvatarArm.Times(AvatarArm.Back(ArmR), Unity.Euler(Hold.X, Hold.Y, Hold.Z));

    /// <summary>How far a leg has to slide for the lowest edge of its sole to be as high as it is meant to.</summary>
    private readonly float Plant(AvatarShape shape, bool left)
    {
        var body = Unity.Euler(Body.X, Body.Y, Body.Z);
        var turn = left ? LegL : LegR;
        var leg = Unity.Euler(turn.X, turn.Y, turn.Z);
        float low = float.MaxValue;
        foreach (float x in (ReadOnlySpan<float>)[-shape.SoleSide, shape.SoleSide])
            foreach (float z in (ReadOnlySpan<float>)[-shape.SoleBack, shape.SoleFront])
            {
                var p = Turn(leg, new Vec3(x, -Hip.Y, z));
                low = MathF.Min(low, Turn(body, new Vec3(p.X + (left ? -Hip.X : Hip.X), p.Y + Hip.Y, p.Z)).Y);
            }
        return Stand * Math.Clamp(((left ? FootL : FootR) - low - At.Y) / Turn(body, new Vec3(0, 1, 0)).Y, -0.13f, 0.4f);
    }

    /// <summary>How deep a ball at p is in an upright oval, and the way out.</summary>
    internal readonly (float Depth, Vec3 Away) InBody(AvatarShape shape, Vec3 p, float radius)
    {
        // The skirt shortens towards the waist, which is where the slices are then to be looked for.
        float y = p.Y < 0.62f && Skirt < 1 ? 0.62f - (0.62f - p.Y) / Skirt : p.Y;
        float k = (y - AvatarShape.Lowest) / AvatarShape.Slice - 0.5f;
        if (k < 0 || k >= AvatarShape.Slices - 1) return default;
        int i = (int)k;
        float Between(float[] of) => Mix(of[i], of[i + 1], k - i);
        float a = Between(shape.Side), b = Between(p.Z > 0 ? shape.Front : shape.Back);
        if (a < 0.05f || b < 0.05f) return default;
        return Oval(p.X, 0, p.Z, a + radius, 1, b + radius);
    }

    /// <summary>The skull is an oval; hair and hats are points on them.</summary>
    internal readonly (float Depth, Vec3 Away) InHead(AvatarShape shape, Vec3 p, float radius)
    {
        var q = Unity.Euler(Head.X, Head.Y, Head.Z);
        var back = new Quat(-q.X, -q.Y, -q.Z, q.W);
        var v = Turn(back, new Vec3(p.X, p.Y - 0.93f, p.Z));
        var (depth, away) = Oval(v.X, v.Y - 0.26f, v.Z - 0.01f, 0.345f + radius, 0.265f + radius, 0.315f + radius);
        if (v.DistanceTo(default) < shape.HeadSize + radius)
        {
            float near = radius;
            // Every frame, for every avatar: only the points at this height, which are few next to an arm that hangs.
            for (int i = shape.HeadFrom(v.Y - radius); i < shape.Head.Length && shape.Head[i].Y <= v.Y + radius; i++) near = MathF.Min(near, v.DistanceTo(shape.Head[i]));
            // Always away from the middle of the head: the shortest way out of a lock would change sides.
            if (radius - near > depth)
            {
                float far = v.DistanceTo(new Vec3(0, 0.26f, 0));
                (depth, away) = (radius - near, new Vec3(v.X / far, (v.Y - 0.26f) / far, v.Z / far));
            }
        }
        return (depth, Turn(q, away));
    }

    internal readonly (float Depth, Vec3 Away) InLeg(AvatarShape shape, Vec3 p, float radius, bool left)
    {
        var leg = left ? LegL : LegR;
        var q = Unity.Euler(leg.X, leg.Y, leg.Z);
        var v = Turn(new Quat(-q.X, -q.Y, -q.Z, q.W), new Vec3(p.X - (left ? -Hip.X : Hip.X), p.Y - Hip.Y - (left ? RiseL : RiseR), p.Z));
        if (v.Y is > 0 or < -0.44f) return default;
        var (depth, away) = Oval(v.X, 0, v.Z, shape.Leg + radius, 1, shape.Leg + radius);
        return (depth, Turn(q, away));
    }

    /// <summary>How deep a point is in an ellipsoid around 0 with these radii, about, and the way out.</summary>
    private static (float, Vec3) Oval(float x, float y, float z, float a, float b, float c)
    {
        float k = MathF.Sqrt(x * x / (a * a) + y * y / (b * b) + z * z / (c * c));
        if (k is >= 1 or < 0.05f) return default;
        var (u, v, w) = (x / (a * a), y / (b * b), z / (c * c));
        float n = MathF.Sqrt(u * u + v * v + w * w);
        return ((1 - k) * k / n, new Vec3(u / n, v / n, w / n));
    }

    private static Vec3 Add(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    /// <summary>The vector turned by a rotation.</summary>
    public static Vec3 Turn(Quat q, Vec3 v)
    {
        float tx = 2 * (q.Y * v.Z - q.Z * v.Y), ty = 2 * (q.Z * v.X - q.X * v.Z), tz = 2 * (q.X * v.Y - q.Y * v.X);
        return new(v.X + q.W * tx + q.Y * tz - q.Z * ty, v.Y + q.W * ty + q.Z * tx - q.X * tz, v.Z + q.W * tz + q.X * ty - q.Y * tx);
    }

    /// <summary>Where a paw is, from where the player stands.</summary>
    public readonly Vec3 PawAt(bool left)
    {
        float s = left ? -1 : 1;
        var p = Turn(left ? ArmL : ArmR, AvatarArm.Paw(left ? ElbowL : ElbowR, left));
        p = Turn(Unity.Euler(Body.X, Body.Y, Body.Z), new Vec3(p.X + Shoulder.X * s, p.Y + Shoulder.Y, p.Z + Shoulder.Z));
        return new Vec3(p.X + At.X, p.Y + At.Y, p.Z + At.Z);
    }
}
