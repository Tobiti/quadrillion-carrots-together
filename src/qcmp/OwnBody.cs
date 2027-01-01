using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The player's own animal, seen in first person: the game shows only the held tool. It is placed right after the game
/// has placed the camera and moved the tools (CinemachineBrain.LateUpdate), so it never lags behind them. The arms go where
/// AvatarView says. The head only casts its shadow, since the camera is inside it. Cutscenes stay as the game made them, without it: the intro, waking
/// up on the chair after it, and any that films from elsewhere.
/// </summary>
internal static unsafe class OwnBody
{
    public const float StandingEye = 1.7f; // metres above the ground, measured in the game

    private static nint _lateUpdateOrig, _cameraMain, _getName, _activeInHierarchy, _currentChair, _forceRenderingOff;
    private static int _chairCameraOff, _chairRestOff, _toolsHiddenOff, _toolRenderersOff;
    private static RemoteAvatar? _body;
    private static byte _id;
    private static AvatarView.Shown _arms;
    private static bool _toolAway; // for an emote
    private static float _sit, _last;
    private static Vec3 _seat;   // the direction the chair faces
    private static int _frame;
    private static bool _broken;
    private static float _eyeGap, _pawGap = -1; // for the tests

    public static void Init()
    {
        const string core = "UnityEngine.CoreModule", game = "Assembly-CSharp";
        _cameraMain = Il2Cpp.Method(Il2Cpp.Class(core, "UnityEngine", "Camera"), "get_main", 0);
        _getName = Il2Cpp.Method(Il2Cpp.Class(core, "UnityEngine", "Object"), "get_name", 0);
        var go = Il2Cpp.Class(core, "UnityEngine", "GameObject");
        _activeInHierarchy = Il2Cpp.Method(go, "get_activeInHierarchy", 0);
        var chair = Il2Cpp.Class(game, "QuadrillionCarrots", "Chair");
        _chairCameraOff = Il2Cpp.FieldOffset(chair, "_camera");
        _chairRestOff = Il2Cpp.FieldOffset(chair, "_cameraRestRotation");
        _currentChair = Il2Cpp.Method(Il2Cpp.Class(game, "QuadrillionCarrots", "PlayerCharacter"), "get_CurrentChair", 0);
        var selector = Il2Cpp.Class(game, "QuadrillionCarrots", "ToolSelector");
        _toolsHiddenOff = Il2Cpp.FieldOffset(selector, "_toolsHidden");
        _toolRenderersOff = Il2Cpp.FieldOffset(selector, "_toolRenderers");
        _forceRenderingOff = Il2Cpp.Method(Il2Cpp.Class(core, "UnityEngine", "Renderer"), "set_forceRenderingOff", 1);
        _lateUpdateOrig = Hooks.Install(Il2Cpp.Method(Il2Cpp.Class("Unity.Cinemachine", "Unity.Cinemachine", "CinemachineBrain"), "LateUpdate", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&LateUpdateHook, "CinemachineBrain.LateUpdate");
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly]
    private static void LateUpdateHook(nint self, nint method)
    {
        ((delegate* unmanaged<nint, nint, void>)_lateUpdateOrig)(self, method);
        Pings.AfterCamera();
        if (_broken) return;
        try { Tick(); }
        catch (Exception e)
        {
            _broken = true;
            Log.Error("own body (left out)", e);
            try { Remove(); } catch (Exception again) { Log.Error("own body", again); }
        }
    }

    public static void PlayEmote(byte emote) => _body?.PlayEmote(emote);

    private static void Remove()
    {
        PutToolAway(false);
        _body?.Destroy();
        _body = null;
        _pawGap = -1;
    }

    private static void Tick()
    {
        int frame = Unity.FrameCount;
        if (frame == _frame) return;
        _frame = frame;
        float now = Unity.RealTime, dt = Math.Clamp(now - _last, 0f, 0.1f);
        _last = now;

        nint player = Mod.LivePlayer(), main;
        if (player == 0 || !Tweaks.OwnBody || Mod.Scene != "World" || (main = Il2Cpp.Invoke(_cameraMain, 0)) == 0)
        {
            Remove();
            return;
        }
        var view = Unity.ComponentTransform(main);
        Vec3 camera = Unity.GetPosition(view);
        var (flags, tool) = Mod.LocalFlags(player);
        var chair = Il2Cpp.Invoke(_currentChair, player);
        bool sitting = chair != 0;
        nint head = Unity.Find(Unity.ComponentTransform(player), "Body/PlayerCamera");
        if (sitting)
        {
            _seat = Level(*(Quat*)(chair + _chairRestOff));
            head = Unity.ComponentTransform(*(nint*)(chair + _chairCameraOff));
        }
        var own = Unity.GetPosition(head);
        // Coming back takes a camera that has arrived. The chair the player wakes up on is "Chair", the others are benches.
        if (own.DistanceTo(camera) > (_body == null ? 0.3f : 1.5f) || (sitting && Il2Cpp.ReadString(Il2Cpp.Invoke(_getName, chair)) == "Chair"))
        {
            Remove();
            return;
        }
        var eye = !sitting && _sit < 0.01f ? own : camera; // standing, not the camera itself: explosions shake it
        float yaw = Mod.Yaw(player) * (MathF.PI / 180f), floor = Unity.GetPosition(Unity.ComponentTransform(player)).Y;

        byte id = Session.Net?.MyId ?? 0;
        if (_body is { Alive: false } || _id != id) Remove();
        bool made = _body == null;
        if (made) (_sit, _arms) = (sitting ? 1 : 0, default);
        _body ??= RemoteAvatar.Make(_id = id, Wardrobe.Own, 0);
        var was = _body.Look;
        _body.SetLook(Wardrobe.Own);
        if (made || was != _body.Look) _body.ShadowOnlyHead();

        _sit = Math.Clamp(_sit + (sitting ? dt : -dt) * 2.5f, 0, 1);
        float sit = _sit * _sit * (3 - 2 * _sit);
        var facing = Vec3.Lerp(new Vec3(MathF.Sin(yaw), 0, MathF.Cos(yaw)), _seat, sit);
        float turn = MathF.Atan2(facing.X, facing.Z) * (180f / MathF.PI);
        _body.UpdateOwn(eye, floor, turn, StandingEye, sit, flags, dt);
        _eyeGap = _body.EyeAt().DistanceTo(eye);

        // The arms: on the tool, out in front to pull carrots by hand and to carry a propeller, or as the emote has them.
        var look = Unity.GetRotation(view);
        bool usingTool = (flags & (byte)Mod.StateFlags.UsingTool) != 0, emoting = _body.Emote != 0 && !usingTool;
        PutToolAway(emoting && sit < 0.5f);
        int what = 0; // the body's own arms, as they hang
        AvatarView.Arms arms = default;
        if (sit > 0.5f) { }
        else if (emoting)
        {
            if (AvatarView.Emote(_body.Emote, _body.EmoteTime) is { } shown) (what, arms) = (1000 + _body.Emote, shown);
        }
        else if (tool == Sync.ToolPropeller) (what, arms) = (1, AvatarView.Carrying);
        else if (tool == 0 && usingTool) (what, arms) = (2, AvatarView.Pulling(now));
        else if (tool != 255 && Held(camera, look) is { } held) (what, arms) = (10 + tool, held);
        arms = _arms.Step(what, arms, dt);
        if (arms.Level) look = Unity.Euler(0, Mod.Yaw(player), 0);
        _body.PutArm(true, arms.L, camera, look);
        _body.PutArm(false, arms.R, camera, look);
        _pawGap = what < 10 ? -1 : _body.RightPaw().DistanceTo(Add(camera, AvatarPose.Turn(look, arms.R.Paw)));
    }

    /// <summary>The game's tools are not drawn while the paws are busy with an emote; it hides them the same way for a box.</summary>
    private static void PutToolAway(bool away)
    {
        if (away == _toolAway) return;
        _toolAway = away;
        var (selector, _) = Mod.SelectedTool();
        if (selector == 0) return;
        byte off = away ? (byte)1 : *(byte*)(selector + _toolsHiddenOff);
        foreach (var r in Il2Cpp.ArrayItems(*(nint*)(selector + _toolRenderersOff)))
            if (r != 0 && Unity.Alive(r)) Il2Cpp.Invoke(_forceRenderingOff, r, (nint)(&off));
    }

    /// <summary>The arms that hold the selected tool where it is now, if it is in view.</summary>
    private static AvatarView.Arms? Held(Vec3 camera, Quat look)
    {
        var (selector, tool) = Mod.SelectedTool();
        if (tool == 0 || *(byte*)(selector + _toolsHiddenOff) != 0) return null;
        var t = Unity.ComponentTransform(tool);
        var back = AvatarArm.Back(look);
        foreach (var (right, left) in AvatarView.Grips)
        {
            var part = Unity.Find(t, right.Part);
            if (part == 0) continue;
            if (Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_activeInHierarchy, Unity.ComponentGameObject(part))) == 0) return null; // thrown
            Vec3 at = Unity.GetPosition(part);
            at = AvatarPose.Turn(back, new Vec3(at.X - camera.X, at.Y - camera.Y, at.Z - camera.Z));
            var turn = AvatarArm.Times(back, Unity.GetRotation(part));
            AvatarView.Arm Hold(in AvatarView.Grip g) => AvatarView.Hold(g, Add(at, AvatarPose.Turn(turn, g.At)), AvatarPose.Turn(turn, g.Along));
            return new(left is { } l ? Hold(l) : default, Hold(right));
        }
        return null;
    }

    private static Vec3 Add(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    /// <summary>The way someone faces who looks along q, even straight up or down.</summary>
    private static Vec3 Level(Quat q)
    {
        Vec3 f = AvatarPose.Turn(q, new Vec3(0, 0, 1)), u = AvatarPose.Turn(q, new Vec3(0, 1, 0));
        return new Vec3(f.X - f.Y * u.X, 0, f.Z - f.Y * u.Z);
    }

    public static void WriteState(Utf8JsonWriter w)
    {
        if (_body is not { Alive: true } body) { w.WriteNull("own_body"); return; }
        w.WriteStartObject("own_body");
        w.WriteVec("pos", body.Pos);
        w.WriteNumber("sit", _sit);
        w.WriteNumber("eye_gap", _eyeGap);
        w.WriteNumber("paw_gap", _pawGap);
        w.WriteNumber("emote", body.Emote);
        w.WriteString("look", Wardrobe.Text(body.Look));
        w.WriteEndObject();
    }
}

internal sealed unsafe partial class RemoteAvatar
{
    private const float EyeHeight = 1.22f, SitDrop = 0.315f; // build_avatars.py's View; AvatarPose's Sit
    private const float SitScale = 0.72f; // brings its lap onto the cushion, with the eyes at the chair's camera
    private const float Back = 0.27f, SitBack = -0.08f; // how far the neck is behind the eyes, to see the belly rather than the neck; on a chair, the lap
    private float _scale = 1, _back; // the players' animals are as big as it takes for their eyes to be where the camera is

    /// <summary>
    /// Every frame, for the player's own body: puts its eyes at eye and its feet on the floor. standing: how high the eyes
    /// are when it stands, which it is scaled to; the game's chairs are made for someone smaller. sit: 0 to 1.
    /// </summary>
    public void UpdateOwn(Vec3 eye, float floor, float yaw, float standing, float sit, byte flags, float dt)
    {
        _scale = standing / EyeHeight + (SitScale - standing / EyeHeight) * sit;
        var (sin, cos) = MathF.SinCos(yaw * (MathF.PI / 180f));
        _back = Back + (SitBack - Back) * sit;
        float feet = floor + (eye.Y - (EyeHeight - SitDrop) * _scale - floor) * sit;
        var at = new Vec3(eye.X - sin * _back, feet, eye.Z - cos * _back);
        Placed = true;
        Pos = at;
        Unity.SetPosition(_root, at);
        Unity.SetRotation(_root, Unity.Euler(0, yaw, 0));
        Unity.SetLocalScale(_root, new Vec3(_scale, _scale, _scale));

        var f = (Mod.StateFlags)flags;
        // From the middle of the player: the body goes around the eyes, which is no walking.
        var motion = _mover.Step(new Vec3(eye.X, floor, eye.Z), yaw, (f & Mod.StateFlags.Airborne) != 0, false, false, sit > 0 || _emote != 0, _scale, dt);
        Speed = motion.Speed *= 1 - sit;
        (motion.Land, motion.Tool, motion.Figure) = (0, 255, _figure);
        var pose = AvatarPose.Moving(motion);
        // The eyes stay where the camera is, so what lowers it (a crouch, a landing) bends the knees.
        float drop = EyeHeight - (eye.Y - feet) / _scale;
        pose.At = new Vec3(0, -drop, 0);
        // Upright, for the camera; the legs go on as they were.
        var lean = Unity.Euler(pose.Body.X, pose.Body.Y, pose.Body.Z);
        (pose.LegL, pose.LegR) = (Legs(pose.LegL), Legs(pose.LegR));
        Vec3 Legs(Vec3 leg) => AvatarArm.Euler(AvatarArm.Times(lean, Unity.Euler(leg.X, leg.Y, leg.Z)));
        (pose.Body, pose.Head) = (default, default);
        if (sit > 0) pose = AvatarPose.Blend(pose, pose.With(AvatarPose.Sit, _mover.Time, _model?.Crown ?? 0.55f, _figure), sit);
        bool emoting = Emoting(ref pose, f, dt);
        if (!_figure && _model != null)
        {
            _sway.Step(ref pose, _model.Shape, at, yaw, _scale, dt);
            pose.KeepClear(_model.Shape, ref _turned, dt);
        }
        else pose.Stiffen();
        _pose = pose;
        Apply(pose, emoting);
        if (_figure) return;
        foreach (int side in (int[])[-1, 1]) // where PutArm may have moved them from
            Unity.SetLocalPosition(side < 0 ? _armL : _armR, new Vec3(AvatarPose.Shoulder.X * side, AvatarPose.Shoulder.Y, AvatarPose.Shoulder.Z));
    }

    /// <summary>Where its eyes are when it doesn't lean.</summary>
    public Vec3 EyeAt()
    {
        var p = Unity.GetPosition(_view);
        var ahead = AvatarPose.Turn(Unity.GetRotation(_root), new Vec3(0, 0, _back));
        return new Vec3(p.X + ahead.X, p.Y, p.Z + ahead.Z);
    }

    public Vec3 RightPaw() => Unity.GetPosition(_grip);

    public float EmoteTime => _emoteTime;

    /// <summary>After UpdateOwn: brings an arm in front of the camera, from where it hangs, as far as it is shown.</summary>
    public void PutArm(bool left, in AvatarView.Arm to, Vec3 camera, Quat look)
    {
        if (_figure || to.Shown <= 0) return;
        var arm = left ? _armL : _armR;
        var (shoulder, turn, elbow) = AvatarView.Place(to, left, _scale);
        float k = to.Shown, hanging = left ? _pose.ElbowL : _pose.ElbowR;
        shoulder = AvatarPose.Turn(look, shoulder);
        BendElbow(left, AvatarArm.Step(hanging + (elbow - hanging) * k) * AvatarArm.Degrees);
        Unity.SetRotation(arm, AvatarArm.Mix(Unity.GetRotation(arm), AvatarArm.Times(look, turn), k));
        Unity.SetPosition(arm, Vec3.Lerp(Unity.GetPosition(arm), new Vec3(camera.X + shoulder.X, camera.Y + shoulder.Y, camera.Z + shoulder.Z), k));
    }

    /// <summary>Shows only the shadow of the head and what it wears.</summary>
    public void ShadowOnlyHead()
    {
        InitTools();
        int shadowsOnly = 3; // ShadowCastingMode
        var set = Il2Cpp.Method(_rendererClass, "set_shadowCastingMode", 1);
        foreach (var r in ComponentsInChildren(Unity.ComponentGameObject(_head), _meshRendererClass)) Il2Cpp.Invoke(set, r, (nint)(&shadowsOnly));
    }
}
