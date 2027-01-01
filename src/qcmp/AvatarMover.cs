namespace Qcmp;

/// <summary>
/// Turns what is known of a player each frame (where they are, which way they look, whether they crouch, fly or use a tool)
/// into what an avatar's pose is made from (AvatarMotion): how fast and which way it walks, where its feet point, how it
/// leans into a start or a bend, rises, falls and lands. No game calls here: harness/avatarcheck compiles this file.
/// </summary>
internal sealed class AvatarMover
{
    public float Speed;  // smoothed, horizontal, metres a second
    public float Crouch, Air, Use, Time, Phase;
    private float _useTime, _up, _flown, _landed = 9, _hit, _still, _way = 1, _step = 1, _fromL, _fromR, _feetL, _feetR; // feet: where they point, in the world
    private Vec3 _last, _pace, _pull; // metres a second and how that changes, smoothed
    private bool _placed;

    private const float StepSeconds = 0.34f, Twist = 38f; // turning on the spot: both feet, one after the other; how far the body turns before they do

    /// <summary>scale: how many times bigger than made. attentive: it has to face where it looks, as in an emote. swing: how much of
    /// the time from one blow of the tool to the next has passed, below 0 if that isn't known.</summary>
    public AvatarMotion Step(Vec3 at, float yaw, bool airborne, bool crouched, bool working, bool attentive, float scale, float dt, float swing = -1)
    {
        Time += dt;
        if (!_placed || at.DistanceTo(_last) > 5) (_last, _pace, _pull, _feetL, _feetR, _placed) = (at, default, default, yaw, yaw, true); // new here, or moved by the game
        if (dt > 0)
        {
            var now = new Vec3((at.X - _last.X) / dt, (at.Y - _last.Y) / dt, (at.Z - _last.Z) / dt);
            float most = MathF.Max(1, MathF.Sqrt(now.X * now.X + now.Z * now.Z) / 15);
            var pace = Vec3.Lerp(_pace, new Vec3(now.X / most, 0, now.Z / most), Follow(10, dt));
            _pull = Vec3.Lerp(_pull, new Vec3((pace.X - _pace.X) / dt, 0, (pace.Z - _pace.Z) / dt), Follow(9, dt));
            _pace = pace;
            _up += (Math.Clamp(now.Y, -20, 20) - _up) * Follow(14, dt);
        }
        _last = at;
        Speed = MathF.Sqrt(_pace.X * _pace.X + _pace.Z * _pace.Z);
        Crouch += ((crouched ? 1 : 0) - Crouch) * Follow(11, dt);
        Air += ((airborne ? 1 : 0) - Air) * Follow(airborne ? 16 : 22, dt);
        Use += ((working ? 1 : 0) - Use) * Follow(12, dt);
        if (working) _useTime = swing < 0 ? _useTime + dt : (swing + AvatarPose.Blow) * MathF.Tau / AvatarPose.StrokePace;
        // The knees give after a jump, the more the longer it was, and come up again a little too far.
        if (airborne) (_flown, _landed) = (_landed > 0 ? dt : _flown + dt, 0);
        else
        {
            if (_landed == 0) _hit = MathF.Min(1, _flown / 0.6f);
            _landed += dt;
        }
        float land = airborne ? 0 : _hit * MathF.Exp(-6.5f * _landed) * MathF.Sin(11.5f * _landed) * 1.75f;

        // Which way it goes, seen from where it looks. Backwards, the feet point the other way and the steps go back.
        var (sin, cos) = MathF.SinCos(yaw * (MathF.PI / 180f));
        float ahead = _pace.X * sin + _pace.Z * cos, aside = _pace.X * cos - _pace.Z * sin;
        bool walking = Speed > 0.6f;
        float heading = walking ? MathF.Atan2(aside, ahead) * (180f / MathF.PI) : 0;
        bool back = MathF.Abs(heading) > (_way < 0 ? 85 : 100);
        if (back) heading -= MathF.CopySign(180, heading);
        if (walking) _way += ((back ? -1 : 1) - _way) * Follow(12, dt);
        Feet(yaw, heading, walking || airborne, attentive, dt);
        Phase = (Phase + dt * AvatarPose.Pace(Speed / scale)) % (MathF.PI * 200);

        return new AvatarMotion
        {
            Time = Time, Phase = Phase, Speed = Speed, Way = _way, Crouch = Crouch, Air = Air, Rise = Math.Clamp(_up / 5, -1, 1), Land = land, Use = Use, UseTime = _useTime,
            FeetL = Turn(_feetL - yaw), FeetR = Turn(_feetR - yaw), StepL = Lift(_step * 2), StepR = Lift(_step * 2 - 1),
            LeanAhead = Math.Clamp((_pull.X * sin + _pull.Z * cos) * 0.45f, -7, 9) * (1 - Air), LeanAside = Math.Clamp((_pull.X * cos - _pull.Z * sin) * 0.4f, -8, 8) * (1 - Air),
        };
    }

    /// <summary>Where the feet point: the way it goes; standing, they stay where they are until the body has turned too far.</summary>
    private void Feet(float yaw, float heading, bool walking, bool attentive, float dt)
    {
        if (walking)
        {
            (_step, _still) = (1, 0);
            float k = Follow(11, dt);
            // By way of straight ahead rather than of behind.
            _feetL = yaw + Turn(_feetL - yaw) + (heading - Turn(_feetL - yaw)) * k;
            _feetR = yaw + Turn(_feetR - yaw) + (heading - Turn(_feetR - yaw)) * k;
            return;
        }
        _still += dt;
        float off = MathF.Max(MathF.Abs(Turn(yaw - _feetL)), MathF.Abs(Turn(yaw - _feetR)));
        if (_step >= 1 && off > (attentive ? 2 : _still > 1.2f ? 9 : Twist)) (_step, _fromL, _fromR) = (0, _feetL, _feetR);
        if (_step < 1)
        {
            _step = MathF.Min(1, _step + dt / StepSeconds);
            _feetL = _fromL + Turn(yaw - _fromL) * Smooth(_step * 2);
            _feetR = _fromR + Turn(yaw - _fromR) * Smooth(_step * 2 - 1);
        }
        // Whirling around: no more than the hips allow.
        _feetL = yaw + Math.Clamp(Turn(_feetL - yaw), -70, 70);
        _feetR = yaw + Math.Clamp(Turn(_feetR - yaw), -70, 70);
    }

    private static float Follow(float rate, float dt) => 1 - MathF.Exp(-rate * dt); // the same at any frame rate
    private static float Smooth(float t) => (t = Math.Clamp(t, 0f, 1f)) * t * (3 - 2 * t);
    private static float Lift(float t) => t is > 0 and < 1 ? MathF.Sin(t * MathF.PI) : 0;
    private static float Turn(float a) => a - 360 * MathF.Round(a / 360);
}
