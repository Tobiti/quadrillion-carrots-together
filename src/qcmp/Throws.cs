using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The boomerangs of the others in the air, and the planes of their air strikes. As with grenades (Shots.cs) the others see copies that are only
/// looks (Copies.cs), and work out the way by themselves (ThrowPath.cs).
///
/// A boomerang is told when it is thrown, when it hits something and flies back from there, and when it is over. Everything after the first
/// arrives about as late as that did, and the copy flies just as late: so it is at the wall when it is told that the real one was. What
/// it digs up and hits is told by other files, as ever. Meanwhile the hand of the player's figure is empty, if that was the last one in it.
///
/// A plane is told once, and its bombs are told as shots when they fall.
/// </summary>
internal static unsafe partial class Sync
{
    /// <summary>So many copies at once, then the oldest goes. A player has up to three boomerangs, and an air strike every 30 s at most.</summary>
    private const int MostThrows = 48, MostPlanes = 8;
    /// <summary>s between two hits of one boomerang that are told. In a corner it can be one each frame.</summary>
    private const float BetweenHits = 0.1f;
    /// <summary>Its ToolType.</summary>
    public const int ToolBoomerang = 7;
    /// <summary>What an Ev.Boomerang says. The first one is a number of flags.</summary>
    private const byte Thrown = 1, ToTheLeft = 2, LeftNone = 4, HitSomething = 8;

    /// <summary>One of this player's in the air, and what it was like a frame ago.</summary>
    private sealed class OwnThrow
    {
        public required nint Handle; // a gchandle
        public required byte Number;
        public Vec3 Way;
        public float Homed, ToldAt;
        public bool Returning, Hit;
    }

    private static nint _boomerangClass, _boomerangModelOff, _boomerangsInHand, _throwOrig, _strikeOrig, _airStrikeClass, _bombPrefabOff, _planePrefabOff, _planeTurnOff,
        _planeFadeOff, _planeSoundOff, _runClass;
    private static (int Flying, int Returning, int Way, int Back, int Homed, int Straight, int Along, int From, int Out, int Speed, int Reach, int Height, int Radius, int Longest,
        int Ground, int Spin, int Sound) _throwOff; // kept: offsets
    private static (int From, int Ahead, int Height, int Speed, int Exit, int Length, int Far, int Wait, int There) _runOff; // kept: offsets
    private static readonly Copies _boomerangs = new("boomerang", "Spin"), _planes = new("plane", "TFP_Plane_01A_Propeller");

    private static readonly List<OwnThrow> _ownThrows = new();
    private static readonly List<ThrowPath> _throws = new(); // the oldest first
    private static readonly List<PlanePath> _strikes = new(); // the same
    private static byte _throwNumber; // kept: goes round
    private static nint _hitSound, _strikeSound; // kept: gchandles. The first one is the game's own, for the other see Copies.InWorld
    private static ThrowPath.Settings _throwSettings; // kept: as the line below, looked up anew with the first boomerang in each world
    private static (int Ground, float Spin) _throwLooks; // kept: see above
    private static Quat _planeTurn; // kept: as the line below, looked up anew with the first plane in each world
    private static float _planeFade; // kept: see above
    private static float _throwsAt; // kept: only the time since the last frame counts
    private static int _throwsThisFrame;
    private static bool _throwsBroken; // kept: it would fail again
    public static long ThrowsSent, ThrowsShown, HitsSent, PlanesSent, PlanesShown;

    private static void InitThrows()
    {
        const string asm = "Assembly-CSharp", ns = "QuadrillionCarrots";
        Copies.Init();
        _boomerangClass = Il2Cpp.Class(asm, ns, "Boomerang");
        _boomerangModelOff = Il2Cpp.FieldOffset(_boomerangClass, "_projectilePrefab");
        _boomerangsInHand = Il2Cpp.Method(_boomerangClass, "CountInHand", 0);
        var flying = Il2Cpp.Class(asm, ns, "BoomerangProjectile");
        int At(string field) => Il2Cpp.FieldOffset(flying, field);
        _throwOff = (At("_flying"), At("_returning"), At("_direction"), At("_returnSpeed"), At("_homingDistance"), At("_ricochetDistance"), At("_pathProgress"), At("_launchOrigin"),
            At("_launchDirection"), At("_flightSpeed"), At("_throwDistance"), At("_height"), At("_collisionRadius"), At("_maxFlightTime"), At("_environmentMask"), At("_spinSpeed"),
            At("_ricochetSound"));
        _airStrikeClass = Il2Cpp.Class(asm, ns, "AirStrike");
        _bombPrefabOff = Il2Cpp.FieldOffset(_airStrikeClass, "_bombPrefab");
        _planePrefabOff = Il2Cpp.FieldOffset(_airStrikeClass, "_planePrefab");
        _planeTurnOff = Il2Cpp.FieldOffset(_airStrikeClass, "_modelRotation");
        _planeFadeOff = Il2Cpp.FieldOffset(_airStrikeClass, "_engineFadeInDuration");
        _planeSoundOff = Il2Cpp.FieldOffset(_airStrikeClass, "_activationSound");
        _runClass = Il2Cpp.Class(asm, ns, "AirStrikeRun");
        int Run(string field) => Il2Cpp.FieldOffset(_runClass, field);
        _runOff = (Run("_origin"), Run("_forward"), Run("_altitude"), Run("_speed"), Run("_exitDistance"), Run("_length"), Run("_distance"), Run("_activationDelay"), Run("_planeSpawned"));
        _throwOrig = Hooks.Install(Il2Cpp.Method(flying, "Launch", 6),
            (nint)(delegate* unmanaged<nint, nint, nint, Vec3*, Vec3*, nint, byte, nint, void>)&ThrowHook, "BoomerangProjectile.Launch");
        _strikeOrig = Hooks.Install(Il2Cpp.Method(_runClass, "Initialize", 15),
            (nint)(delegate* unmanaged<nint, nint, nint, nint, Vec3*, Vec3*, float, float, float, Vec3*, float, float, float, float, float, nint, nint, void>)&StrikeHook,
            "AirStrikeRun.Initialize");
    }

    // ---------------------------------------------------------------- this player's

    [UnmanagedCallersOnly]
    private static void ThrowHook(nint self, nint owner, nint target, Vec3* at, Vec3* way, nint pool, byte left, nint method)
    {
        ((delegate* unmanaged<nint, nint, nint, Vec3*, Vec3*, nint, byte, nint, void>)_throwOrig)(self, owner, target, at, way, pool, left, method);
        try
        {
            if (_net == null || _applyingRemote || _loadingDepth > 0 || owner == 0) return;
            if (_ownThrows.Find(t => Il2Cpp.Target(t.Handle) == self) is { } caught) Caught(caught); // in the same frame: the game uses it again
            var (from, out_, speed, reach) = (*(Vec3*)(self + _throwOff.From), *(Vec3*)(self + _throwOff.Out), *(float*)(self + _throwOff.Speed), *(float*)(self + _throwOff.Reach));
            bool last = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_boomerangsInHand, owner)) == 0;
            var t = new OwnThrow { Handle = Il2Cpp.Pin(self), Number = ++_throwNumber };
            _ownThrows.Add(t);
            TellThrow(t, (byte)(Thrown | (left != 0 ? ToTheLeft : 0) | (last ? LeftNone : 0)), from, out_, speed, Math.Min(reach, 100));
            ThrowsSent++;
        }
        catch (Exception e) { LogOnceSync("BoomerangProjectile.Launch hook", e); }
    }

    private static void TellThrow(OwnThrow t, byte what, Vec3 at, Vec3 way, float speed, float reach) => Send(Ev.Boomerang, w =>
    {
        w.Write(t.Number);
        w.Write(what);
        w.WriteVec(at);
        w.WriteVec(new(way.X * speed, way.Y * speed, way.Z * speed));
        w.Write(reach);
    });

    /// <summary>It is back, or gone with its tool.</summary>
    private static void Caught(OwnThrow t)
    {
        TellThrow(t, 0, default, default, 0, 0);
        Il2Cpp.Free(t.Handle);
        _ownThrows.Remove(t);
    }

    /// <summary>Once per frame: what became of this player's. There is no method of the game that is only called when one hits something.</summary>
    private static void OwnThrowsTick()
    {
        float now = Unity.RealTime;
        for (int i = _ownThrows.Count - 1; i >= 0; i--)
        {
            var t = _ownThrows[i];
            var p = Il2Cpp.Target(t.Handle);
            if (!Unity.Alive(p) || *(byte*)(p + _throwOff.Flying) == 0) { Caught(t); continue; }
            if (*(byte*)(p + _throwOff.Returning) == 0) continue;
            var way = *(Vec3*)(p + _throwOff.Way);
            float homed = *(float*)(p + _throwOff.Homed);
            // It flies straight on for a little after each, and then turns to its player from the beginning. One that comes back by itself does so later on its curve.
            t.Hit |= homed < t.Homed || *(float*)(p + _throwOff.Straight) > 0 && way.DistanceTo(t.Way) > 1e-4f || !t.Returning && *(float*)(p + _throwOff.Along) < 1.72f;
            (t.Returning, t.Way, t.Homed) = (true, way, homed);
            if (!t.Hit || now < t.ToldAt + BetweenHits) continue;
            (t.Hit, t.ToldAt) = (false, now);
            TellThrow(t, HitSomething, Pos(p), way, *(float*)(p + _throwOff.Back), 0);
            HitsSent++;
        }
    }

    [UnmanagedCallersOnly]
    private static void StrikeHook(nint self, nint tool, nint plane, nint bomb, Vec3* origin, Vec3* forward, float altitude, float speed, float approach, Vec3* turn, float stagger,
        float scatter, float ahead, float fade, float delay, nint sound, nint method)
    {
        ((delegate* unmanaged<nint, nint, nint, nint, Vec3*, Vec3*, float, float, float, Vec3*, float, float, float, float, float, nint, nint, void>)_strikeOrig)(
            self, tool, plane, bomb, origin, forward, altitude, speed, approach, turn, stagger, scatter, ahead, fade, delay, sound, method);
        try
        {
            if (_net == null || _applyingRemote || _loadingDepth > 0) return;
            // It works out the height and where the bombs go in there.
            float Number(int offset) => *(float*)(self + offset);
            var (from, way, far, fast) = (RunPlace(self), *(Vec3*)(self + _runOff.Ahead), Number(_runOff.Far), Number(_runOff.Speed));
            Send(Ev.Plane, w =>
            {
                w.WriteVec(from);
                w.WriteVec(new(way.X * fast, way.Y * fast, way.Z * fast));
                w.Write(Math.Max(0, Number(_runOff.Length) - far));
                w.Write(Math.Max(1, Number(_runOff.Exit)));
                w.Write(Math.Max(0, Number(_runOff.Wait)));
            });
            PlanesSent++;
        }
        catch (Exception e) { LogOnceSync("AirStrikeRun.Initialize hook", e); }
    }

    private static Vec3 RunPlace(nint run)
    {
        var (from, way, far) = (*(Vec3*)(run + _runOff.From), *(Vec3*)(run + _runOff.Ahead), *(float*)(run + _runOff.Far));
        return new(from.X + way.X * far, from.Y + way.Y * far + *(float*)(run + _runOff.Height), from.Z + way.Z * far);
    }

    /// <summary>For Shots.cs: its bombs are told, as the others see the plane that they fall out of.</summary>
    private static bool IsAirStrike(nint tool) => !Groups.Throws.Off && Il2Cpp.ObjectClass(tool) == _airStrikeClass;

    /// <summary>For Shots.cs: a component of it. 0: there is none.</summary>
    private static nint BombPrefab() => !Groups.Throws.Off && FindAll(_airStrikeClass).FirstOrDefault() is not 0 and var tool ? *(nint*)(tool + _bombPrefabOff) : 0;

    // ---------------------------------------------------------------- the others'

    private static bool ApplyThrowEvent(Ev kind, BinaryReader r)
    {
        if (_throwsBroken || ++_throwsThisFrame > 2 * MostThrows) return true;
        try
        {
            switch (kind)
            {
                case Ev.Boomerang: ApplyBoomerang(r.ReadByte(), r.ReadByte(), r.ReadVec(), r.ReadVec(), r.ReadSingle()); break;
                case Ev.Plane: PlaneComes(r.ReadVec(), r.ReadVec(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); break;
            }
        }
        catch (Exception e) { ThrowsFail(e); }
        return true;
    }

    private static void ApplyBoomerang(byte number, byte what, Vec3 at, Vec3 speed, float reach)
    {
        int i = _throws.FindIndex(t => t.By == _remoteBy && t.Number == number);
        if (what == HitSomething)
        {
            if (i < 0) return;
            _throws[i].Turn(at, speed);
            Copies.Play(_hitSound, at);
            return;
        }
        if (i >= 0) EndThrow(i);
        if ((what & Thrown) == 0 || !BoomerangsReady()) return;
        if (_throws.Count >= MostThrows) EndThrow(0);
        // It leaves the hand of the figure, which stands where its player was a moment ago, and the real one starts in front of their eyes.
        var hand = Mod.ToolObject(_remoteBy) is not 0 and var tool ? Unity.GetPosition(Unity.GameObjectTransform(tool)) : at;
        var aside = hand.DistanceTo(at) < 4 ? new Vec3(hand.X - at.X, hand.Y - at.Y, hand.Z - at.Z) : default;
        int body = _boomerangs.Take(ShotPath.Beside(at, aside, 0), Heading(speed));
        _throws.Add(new(_remoteBy, number, at, speed, reach, (what & ToTheLeft) != 0, aside, body, _throwSettings) { LeftNone = (what & LeftNone) != 0 });
        ThrowsShown++;
    }

    /// <summary>Looking along that way.</summary>
    private static Quat Heading(Vec3 way)
    {
        const float degrees = 180 / MathF.PI;
        return Unity.Euler(-MathF.Atan2(way.Y, MathF.Sqrt(way.X * way.X + way.Z * way.Z)) * degrees, MathF.Atan2(way.X, way.Z) * degrees, 0);
    }

    private static void PlaneComes(Vec3 from, Vec3 speed, float run, float exit, float wait)
    {
        if (!PlanesReady()) return;
        if (_strikes.Count >= MostPlanes) EndPlane(0);
        _strikes.Add(new(_remoteBy, from, speed, run, exit, Unity.RealTime + Math.Min(wait, 5), _planeFade));
        PlanesShown++;
    }

    /// <summary>For the figure of a player (Avatar.cs): all that they have are in the air.</summary>
    public static bool HasThrownAll(byte player)
    {
        foreach (var t in _throws)
            if (t.LeftNone && t.By == player) return true;
        return false;
    }

    private static void EndThrow(int i)
    {
        var t = _throws[i];
        _throws.RemoveAt(i);
        _boomerangs.Put(t.Body);
        foreach (var other in _throws)
            if (other.By == t.By) other.LeftNone = false; // this one is in the hand again
    }

    private static void EndPlane(int i)
    {
        int body = _strikes[i].Body;
        _strikes.RemoveAt(i);
        if (body >= 0) _planes.Put(body);
    }

    /// <summary>Once per frame.</summary>
    private static void ThrowsTick()
    {
        _throwsThisFrame = 0;
        try { if (_ownThrows.Count > 0) OwnThrowsTick(); }
        catch (Exception e) { LogOnceSync("this player's boomerangs", e); }
        float now = Unity.RealTime, dt = Math.Clamp(now - _throwsAt, 0, 1);
        _throwsAt = now;
        if (_throws.Count == 0 && _strikes.Count == 0) return;
        try
        {
            if (_throws.Count > 0 && !_boomerangs.Ready || _strikes.Count > 0 && !_planes.Ready) { ForgetThrows(); return; } // gone with the scene
            for (int i = _throws.Count - 1; i >= 0; i--)
            {
                var t = _throws[i];
                var was = t.At;
                if (Emotes.Position(t.By) is not { } home || !t.Fly(dt, new(home.X, home.Y + _throwSettings.Height, home.Z), ThrowGround)) { EndThrow(i); continue; }
                if (t.At.Y < was.Y && Copies.Meets(was, t.At, Copies.Water, true, out var wet) && wet.Faces.Y > 0.5f) Copies.Splash(wet.At, 0);
                Unity.SetPosition(_boomerangs.Transform(t.Body), t.Shown);
                Unity.SetRotation(_boomerangs.Transform(t.Body), Heading(t.Ahead));
                Unity.SetLocalRotation(_boomerangs.Part(t.Body), Unity.Euler(0, now * _throwLooks.Spin % 360, 0));
            }
            for (int i = _strikes.Count - 1; i >= 0; i--) PlaneTick(i, now);
        }
        catch (Exception e) { ThrowsFail(e); }
    }

    private static readonly Func<Vec3, float, float?> ThrowGround = (from, far) => // kept: code
        Copies.Meets(from, new(from.X, from.Y - far, from.Z), _throwLooks.Ground, false, out var hit) && hit.Faces.Y >= 0.5f ? hit.At.Y : null;

    private static void PlaneTick(int i, float now)
    {
        var s = _strikes[i];
        if (!s.Comes(now)) return;
        var p = s.Where(now);
        if (p.Gone) { EndPlane(i); return; }
        var turn = AvatarArm.Times(Unity.Euler(p.Pitch, p.Heading, p.Roll), _planeTurn);
        if (s.Body < 0)
        {
            s.Body = _planes.Take(p.At, turn);
            _planes.StartSound(s.Body);
            if (Emotes.Position(s.By) is { } at) Copies.Play(_strikeSound, at);
        }
        var place = _planes.Transform(s.Body);
        Unity.SetPosition(place, p.At);
        Unity.SetRotation(place, turn);
        Unity.SetLocalScale(place, new(p.Size, p.Size, p.Size));
        Unity.SetLocalRotation(_planes.Part(s.Body), Unity.Euler(now * 1800 % 360, 0, 0));
        _planes.SetVolume(s.Body, p.Loud);
    }

    // ---------------------------------------------------------------- copies

    /// <summary>What the copies are made of is there. This player's tools have it, also if they aren't bought yet.</summary>
    private static bool BoomerangsReady()
    {
        if (_boomerangs.Ready) return true;
        var tool = FindAll(_boomerangClass).FirstOrDefault();
        var model = tool == 0 ? 0 : *(nint*)(tool + _boomerangModelOff);
        if (model == 0) { _throwsThisFrame = 2 * MostThrows; return false; } // don't look again for each of them
        _boomerangs.Start(Unity.ComponentGameObject(model));
        _throwSettings = new(*(float*)(model + _throwOff.Height), *(float*)(model + _throwOff.Radius), *(float*)(model + _throwOff.Longest));
        _throwLooks = (*(int*)(model + _throwOff.Ground), *(float*)(model + _throwOff.Spin));
        Il2Cpp.Free(_hitSound);
        _hitSound = *(nint*)(model + _throwOff.Sound) is not 0 and var sound ? Il2Cpp.Pin(sound) : 0;
        return true;
    }

    private static bool PlanesReady()
    {
        if (_planes.Ready) return true;
        var tool = FindAll(_airStrikeClass).FirstOrDefault();
        if (tool == 0) { _throwsThisFrame = 2 * MostThrows; return false; }
        _planes.Start(*(nint*)(tool + _planePrefabOff));
        var turn = *(Vec3*)(tool + _planeTurnOff);
        (_planeTurn, _planeFade) = (Unity.Euler(turn.X, turn.Y, turn.Z), *(float*)(tool + _planeFadeOff));
        if (!Unity.Alive(Il2Cpp.Target(_strikeSound)))
        {
            Il2Cpp.Free(_strikeSound);
            _strikeSound = Copies.InWorld(*(nint*)(tool + _planeSoundOff), 2, 30); // the radio in the player's hand
        }
        return true;
    }

    private static void ThrowsFail(Exception e)
    {
        _throwsBroken = true;
        Log.Error("boomerangs and air strikes of the others (not shown any more)", e);
        ForgetThrows();
    }

    private static void ForgetThrows()
    {
        foreach (var t in _ownThrows) Il2Cpp.Free(t.Handle);
        _ownThrows.Clear();
        _throws.Clear();
        _strikes.Clear();
        _boomerangs.Forget();
        _planes.Forget();
    }

    // ---------------------------------------------------------------- tests

    private static bool? HandleThrowCommand(string cmd, Utf8JsonWriter w)
    {
        if (cmd != "throws") return null;
        // {"cmd":"throws"}: this game's own boomerangs and planes in the air, the copies of the others', and when that was ("shots" has the same clock, and the bombs).
        w.WriteNumber("ms", Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        foreach (var (name, n) in new[] { ("sent", ThrowsSent), ("shown", ThrowsShown), ("hits_sent", HitsSent), ("planes_sent", PlanesSent), ("planes_shown", PlanesShown) }) w.WriteNumber(name, n);
        w.WriteNumber("bodies", _boomerangs.Made + _planes.Made);
        w.WriteBoolean("broken", _throwsBroken);
        void All(string name, IEnumerable<Action> each)
        {
            w.WriteStartArray(name);
            foreach (var write in each) { w.WriteStartObject(); write(); w.WriteEndObject(); }
            w.WriteEndArray();
        }
        void Copy(Copies copies, byte by, int body)
        {
            w.WriteNumber("player", by);
            w.WriteVec("pos", Unity.GetPosition(copies.Transform(body)));
            w.WriteBoolean("only_looks", copies.OnlyLooks(body));
        }
        All("own", _ownThrows.Select(t => Il2Cpp.Target(t.Handle)).Where(Unity.Alive).Select(p => (Action)(() =>
        {
            w.WriteVec("pos", Pos(p));
            w.WriteBoolean("returning", *(byte*)(p + _throwOff.Returning) != 0);
        })));
        All("copies", _throws.Select(t => (Action)(() => { Copy(_boomerangs, t.By, t.Body); w.WriteNumber("number", t.Number); })));
        All("own_planes", FindAll(_runClass).Where(r => *(byte*)(r + _runOff.There) != 0).Select(r => (Action)(() => w.WriteVec("pos", Pos(r)))));
        All("planes", _strikes.Where(s => s.Body >= 0).Select(s => (Action)(() => Copy(_planes, s.By, s.Body))));
        w.WriteStartArray("empty_hands");
        foreach (var id in _net?.Peers.Keys.ToArray() ?? []) if (Mod.HandEmpty(id)) w.WriteNumberValue(id);
        w.WriteEndArray();
        return true;
    }
}
