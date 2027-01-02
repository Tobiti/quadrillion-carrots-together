using System.Numerics;

namespace Qcmp;

/// <summary>
/// The way of another player's boomerang (Throws.cs), worked out as the game does it for its own (BoomerangProjectile, where the numbers below
/// are from): along a curve out and back, a metre above the ground where that is near, and at the end towards the player until they have it.
/// What can't be worked out here is where it hit something, as the walls are never met at quite the same moment: that is told (Turn).
/// No game calls in here: harness/linkcheck lets it fly.
/// </summary>
internal sealed class ThrowPath
{
    /// <summary>What the game's boomerang is set to: how far above the ground it flies, how thick it is, and for how many seconds it flies before
    /// it comes straight back through everything.</summary>
    public readonly record struct Settings(float Height, float Radius, float Longest);

    /// <summary>s after which it is gone in any case: it has to come back from as far as it flies.</summary>
    private const float Return = 5;
    private const float Stride = 0.25f, Catch = 0.35f;
    /// <summary>More than the game's upgrades give (20 m/s, 8 to 30 m). What else comes in must not cost time here, as it flies in strides.</summary>
    private const float Fastest = 40, Nearest = 5, Farthest = 60;
    /// <summary>How far along the curve it turns to the player: 1 is its tip, 2 would be back where it started.</summary>
    private const float Homing = 1.72f;
    private static readonly Vector2 OutStart = new(0, 0.42f), OutTip = new(-0.055f, 1), Tip = new(0.105f, 1), BackTip = new(0.265f, 1), BackEnd = new(0.29f, 0.42f);

    /// <summary>Whose it is, and which of theirs.</summary>
    public readonly byte By, Number;
    /// <summary>The number of what is seen of it.</summary>
    public readonly int Body;
    /// <summary>It was the last one in the player's hand. Until one of theirs is back, the hand is empty.</summary>
    public bool LeftNone;
    /// <summary>Where the real one is. Seen it can be a little beside that (Shown).</summary>
    public Vec3 At => To(_at);
    /// <summary>Where it flies to.</summary>
    public Vec3 Ahead => To(_ahead);

    private readonly Settings _own;
    private readonly Vector3 _from, _out, _side;
    private readonly float _speed, _reach;
    private Vector3 _at, _way, _ahead, _offset, _aside;
    private float _back, _along, _fall, _rise, _straight, _homed, _age, _asideAge;
    private bool _returning;

    /// <param name="speed">Its direction and how fast it is, m/s.</param>
    /// <param name="reach">m. How far it goes.</param>
    /// <param name="left">It flies out on the left, not on the right.</param>
    /// <param name="aside">How far beside that it is seen at first.</param>
    public ThrowPath(byte by, byte number, Vec3 from, Vec3 speed, float reach, bool left, Vec3 aside, int body, in Settings own)
    {
        (By, Number, Body, _own) = (by, number, body, own);
        var v = Of(speed);
        _out = Unit(v, Vector3.UnitZ);
        _back = _speed = Math.Clamp(v.Length(), 0.1f, Fastest);
        _reach = Math.Clamp(reach, Nearest, Farthest);
        _side = Unit(new(_out.Z, 0, -_out.X), Vector3.UnitX) * (left ? -1 : 1);
        (_at, _way, _ahead, _aside) = (_from = Of(from), _out, _out, Of(aside));
        _rise = _out.Y * _speed;
    }

    public Vec3 Shown => ShotPath.Beside(At, To(_aside), _asideAge);

    /// <summary>It hit something there, and flies on with that speed.</summary>
    public void Turn(Vec3 at, Vec3 speed)
    {
        var (seen, v) = (Of(Shown), Of(speed));
        (_at, _way) = (Of(at), Unit(v, _way));
        (_returning, _straight, _homed, _back) = (true, _own.Radius, 0, Math.Clamp(v.Length(), 0.1f, Fastest));
        (_ahead, _rise) = (_way, _way.Y * _back);
        // It was a little before or after that, and goes there quickly rather than at once.
        (_aside, _asideAge) = (seen - _at, 0);
        if (_aside.Length() > 4) _aside = default;
    }

    /// <summary>It flies on for so long. home: where its player has it again. ground: how high the ground is below a point, if it is that near and
    /// not too steep. False: it is there, or has been on its way for too long.</summary>
    public bool Fly(float seconds, Vec3 home, Func<Vec3, float, float?> ground)
    {
        float free = Math.Clamp(_own.Longest - _age, 0, seconds);
        _age += seconds;
        _asideAge += seconds;
        if (_age > _own.Longest + Return) return false;
        for (float left = free * _speed; left > 1e-4f;)
            if (!Step(ref left, Of(home), ground)) return false;
        return Recalled((seconds - free) * _speed, Of(home));
    }

    /// <summary>A stride of its own flight.</summary>
    private bool Step(ref float left, Vector3 home, Func<Vec3, float, float?> ground)
    {
        float step = Math.Min(Stride, left), pace; // pace: how fast it is now, 1 is its speed
        bool straight = _straight > 0;
        Vector3 was = _at, next, curve = default;
        if (!_returning)
        {
            curve = Curve(ref step, out pace);
            next = curve + _offset;
        }
        else
        {
            pace = _back / _speed;
            var (way, old) = (home - was, _way);
            float far = way.Length();
            if (far <= Catch) return false;
            if (straight)
            {
                float move = Math.Min(step * pace, _straight);
                _straight -= move;
                step = move / pace;
            }
            else
            {
                float move = step * pace, soon = 0.28f * _reach;
                _way = Towards(_way, way / far, Smooth((_homed + move / 2) / soon) * move / Math.Max(0.1f, Math.Min(Catch * far, soon)));
                _homed += move;
            }
            next = was + Between(old, _way) * (step * pace);
        }

        float time = Math.Max(1e-6f, step / _speed), rise = (next.Y - was.Y) / time, curveRise = rise, before = next.Y;
        if (!_returning)
        {
            float pull = 6 * (1 - Smooth((Math.Abs(_way.Y) - 0.9f) / 0.1f)) * time; // not if it was thrown straight up or down
            next.Y -= (_fall + pull / 2) * time;
            _fall += pull;
            rise -= _fall;
        }
        if (!straight && ground(To(next), _own.Height + 4) is { } floor)
        {
            floor += Math.Max(_own.Height, _own.Radius + 0.05f);
            if (Math.Abs(next.Y - floor) <= 0.5f && _way.Y >= -0.95f && (_way.Y <= 0.1f || next.Y <= floor))
            {
                rise = _rise;
                next.Y = Damp(was.Y, floor, ref rise, 0.09f, pace * _speed, time);
                if (!_returning) _fall = curveRise - rise;
            }
        }
        _at = was + Unit(next - was, _ahead) * (step * pace);
        _ahead = Unit(new(_way.X * pace * _speed, rise, _way.Z * pace * _speed), _ahead);
        _rise = _ahead.Y * pace * _speed;
        left -= step;
        if (_returning) return true;
        next.Y = before;
        _offset += _at - next;
        if (_along >= Homing) (_returning, _way) = (true, _ahead);
        return true;
    }

    /// <summary>After its longest time it comes home through everything.</summary>
    private bool Recalled(float left, Vector3 home)
    {
        for (; left > 1e-4f; left -= Stride)
        {
            var way = home - _at;
            float far = way.Length(), step = Math.Min(Stride, left);
            if (far <= Catch) return false;
            var old = _ahead;
            _ahead = Towards(old, way / far, step / Math.Clamp(Catch * far, 0.001f, 2));
            _at += Between(old, _ahead) * step;
        }
        return true;
    }

    /// <summary>So much further along its curve, or less: then step says how much. Returns where that is.</summary>
    private Vector3 Curve(ref float step, out float pace)
    {
        float Rate(float along, out float pace) => (pace = Pace(along)) / (Math.Max(1e-4f, Slope(along).Length()) * _reach);
        step = Math.Min(step, _reach * 0.02f);
        float half = Math.Min(Homing, _along + Rate(_along, out _) * step / 2), rate = Rate(half, out pace);
        step = Math.Min(step, (Homing - _along) / rate);
        _along = Math.Min(Homing, _along + step * rate);
        var (at, slope) = (Point(_along), Slope(_along));
        _way = Unit(_side * slope.X + _out * slope.Y, _way);
        return _from + (_side * at.X + _out * at.Y) * _reach;
    }

    /// <summary>It is slowest at the tip.</summary>
    private static float Pace(float along) => 0.43f + 0.57f * Smooth(Math.Abs(along - 1) / 0.42f);

    private static (Vector2 A, Vector2 B, Vector2 C, Vector2 D, float T) Half(float along) => along < 1 ? (default, OutStart, OutTip, Tip, along) : (Tip, BackTip, BackEnd, default, along - 1);

    private static Vector2 Point(float along)
    {
        var (a, b, c, d, t) = Half(along);
        float u = 1 - t;
        return a * (u * u * u) + b * (3 * u * u * t) + c * (3 * u * t * t) + d * (t * t * t);
    }

    private static Vector2 Slope(float along)
    {
        var (a, b, c, d, t) = Half(along);
        float u = 1 - t;
        return (b - a) * (3 * u * u) + (c - b) * (6 * u * t) + (d - c) * (3 * t * t);
    }

    private static float Smooth(float k) => (k = Math.Clamp(k, 0, 1)) * k * (3 - 2 * k);

    /// <summary>Mathf.SmoothDamp.</summary>
    private static float Damp(float from, float to, ref float speed, float time, float fastest, float dt)
    {
        float omega = 2 / time, x = omega * dt, slows = 1 / (1 + x + 0.48f * x * x + 0.235f * x * x * x);
        float change = Math.Clamp(from - to, -fastest * time, fastest * time), pull = (speed + omega * change) * dt;
        speed = (speed - omega * pull) * slows;
        float result = from - change + (change + pull) * slows;
        if (to > from != result > to) return result;
        speed = 0;
        return to;
    }

    /// <summary>A direction turned to another one by so many radians at most.</summary>
    private static Vector3 Towards(Vector3 a, Vector3 b, float most)
    {
        float angle = MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1));
        if (angle <= most || angle < 1e-4f) return b;
        if (most <= 0) return a;
        // Around what both stand on; if they are opposite, around anything that the first one does.
        var axis = Vector3.Cross(a, b);
        if (axis.Length() < 1e-4f) axis = Vector3.Cross(a, Math.Abs(a.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        return Unit(Vector3.Transform(a, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), most)), b);
    }

    /// <summary>The direction halfway.</summary>
    private static Vector3 Between(Vector3 a, Vector3 b) => Unit(a + b, b);

    private static Vector3 Unit(Vector3 v, Vector3 otherwise) => v.Length() is > 1e-5f and var size ? v / size : otherwise;

    private static Vector3 Of(Vec3 v) => new(v.X, v.Y, v.Z);
    private static Vec3 To(Vector3 v) => new(v.X, v.Y, v.Z);
}

/// <summary>The way of the plane of another player's air strike: straight on, and after the last bomb up, to one side and out of sight.</summary>
/// <param name="run">m. How far it flies before it leaves.</param>
/// <param name="exit">m. Within these it is gone.</param>
/// <param name="fade">s. Until its engine is at its loudest.</param>
internal sealed class PlanePath(byte by, Vec3 from, Vec3 speed, float run, float exit, float since, float fade)
{
    /// <summary>s. The game's own take less than 10.</summary>
    private const float Longest = 20;

    public readonly byte By = by;
    /// <summary>The number of what is seen of it, -1 before it comes.</summary>
    public int Body = -1;
    public bool Comes(float now) => now >= since;

    private readonly float _speed = MathF.Sqrt(speed.X * speed.X + speed.Y * speed.Y + speed.Z * speed.Z);

    /// <summary>Degrees: Pitch and Roll as in Unity.Euler. Size: 1 is all of it. Loud: 0 to 1. Gone: that was all.</summary>
    public (Vec3 At, float Pitch, float Heading, float Roll, float Size, float Loud, bool Gone) Where(float now)
    {
        float t = Math.Max(0, now - since), far = _speed * t, leaves = Math.Clamp((far - run) / exit, 0, 1), size = 1 - Smooth((leaves - 0.5f) * 2);
        return (new(from.X + speed.X * t, from.Y + speed.Y * t + 12 * leaves * leaves, from.Z + speed.Z * t),
            -12 * leaves, MathF.Atan2(speed.X, speed.Z) * (180 / MathF.PI), -18 * leaves, size, size * (fade > 0 ? Smooth(t / fade) : 1), leaves >= 1 || t > Longest);
    }

    private static float Smooth(float k) => (k = Math.Clamp(k, 0, 1)) * k * (3 - 2 * k);
}
