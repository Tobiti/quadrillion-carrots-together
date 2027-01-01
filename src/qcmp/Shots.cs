using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The grenades of the others on their way. All that a launcher fires, also the three that one splits into, starts through
/// GrenadeProjectile.Launch: the game it starts in tells from where and how fast, once, and the others work out its way (ShotPath.cs). They see
/// a copy of the game's grenade that is only its looks (Copies.cs).
///
/// The real one goes off in its own game as ever, and the explosion told of that (Flight.cs) takes the copy away. If none comes, the copy ends where
/// its way meets the ground or water: a grenade that falls into water only splashes, and nobody is told. When it is hit it
/// stays there for a moment, since its explosion may still be under way.
///
/// The bombs of an air strike start in the same way, out of a plane that the others see as well (Throws.cs). If that is off, they aren't told.
/// </summary>
internal static unsafe partial class Sync
{
    /// <summary>So many copies fly at once, then the oldest goes. One player with every upgrade has less than ten in the air, and up to 18 bombs.</summary>
    private const int MostShots = 64;
    /// <summary>Where an Ev.Shot comes from: a launcher, a grenade that went off and splits, a plane.</summary>
    private const byte FiredShot = 0, SplitShot = 1, BombShot = 2;

    private static nint _launcherClass, _grenadeClass, _launchOrig, _projectileOff, _fireSoundOff, _muzzleParticleOff, _grenadeStateOff, _getGravity, _particleClass,
        _playParticles;
    private static readonly Copies _grenades = new("grenade"), _bombs = new("bomb"); // kept: as the list below, ForgetShots
    private static nint _shotSound; // kept: a gchandle (Copies.InWorld)
    private static readonly List<ShotPath> _flying = new(); // the oldest first
    private static Vec3 _shotGravity; // kept: as the line below, looked up anew with the first grenade in each world
    private static int _shotWater; // layers. kept: see above
    private static int _shotsThisFrame;
    private static bool _shotsBroken; // kept: it would fail again
    public static long ShotsSent, ShotsShown, ShotsSplashed;

    private static void InitShots()
    {
        const string asm = "Assembly-CSharp", ns = "QuadrillionCarrots";
        Copies.Init();
        _launcherClass = Il2Cpp.Class(asm, ns, "GrenadeLauncher");
        _grenadeClass = Il2Cpp.Class(asm, ns, "GrenadeProjectile");
        _projectileOff = Il2Cpp.FieldOffset(_launcherClass, "_projectilePrefab");
        _fireSoundOff = Il2Cpp.FieldOffset(_launcherClass, "_fireSound");
        _muzzleParticleOff = Il2Cpp.FieldOffset(_launcherClass, "_muzzleParticle");
        _grenadeStateOff = Il2Cpp.FieldOffset(_grenadeClass, "_state");
        _getGravity = Il2Cpp.Method(Il2Cpp.Class("UnityEngine.PhysicsModule", "UnityEngine", "Physics"), "get_gravity", 0);
        _particleClass = Il2Cpp.Class("UnityEngine.ParticleSystemModule", "UnityEngine", "ParticleSystem");
        _playParticles = Il2Cpp.Method(_particleClass, "Play", 0);
        _launchOrig = Hooks.Install(Il2Cpp.Method(_grenadeClass, "Launch", 6),
            (nint)(delegate* unmanaged<nint, Vec3*, nint, float, byte, float, nint, nint, void>)&LaunchHook, "GrenadeProjectile.Launch");
    }

    // ---------------------------------------------------------------- this player's

    [UnmanagedCallersOnly]
    private static void LaunchHook(nint self, Vec3* velocity, nint tool, float radius, byte cluster, float life, nint exploded, nint method)
    {
        var speed = *velocity;
        ((delegate* unmanaged<nint, Vec3*, nint, float, byte, float, nint, nint, void>)_launchOrig)(self, velocity, tool, radius, cluster, life, exploded, method);
        try
        {
            if (_net == null || _applyingRemote || _loadingDepth > 0 || tool == 0) return;
            bool bomb = IsAirStrike(tool);
            if (!bomb && Il2Cpp.ObjectClass(tool) != _launcherClass) return;
            var from = Pos(self);
            Send(Ev.Shot, w => { w.WriteVec(from); w.WriteVec(speed); w.Write(bomb ? BombShot : cluster != 0 ? SplitShot : FiredShot); });
            ShotsSent++;
        }
        catch (Exception e) { LogOnceSync("GrenadeProjectile.Launch hook", e); }
    }

    // ---------------------------------------------------------------- the others'

    private static bool ApplyShotEvent(BinaryReader r)
    {
        var (from, speed, source) = (r.ReadVec(), r.ReadVec(), r.ReadByte());
        if (_shotsBroken || ++_shotsThisFrame > MostShots) return true; // more than can be seen at all
        try
        {
            bool bomb = source == BombShot;
            if (!ShotsReady(bomb)) return true;
            var aside = source == FiredShot ? Fired(_remoteBy, from) : default;
            if (_flying.Count >= MostShots) EndShot(0);
            int body = CopiesOf(bomb).Take(ShotPath.Beside(from, aside, 0), Heading(speed));
            _flying.Add(new(_remoteBy, from, speed, aside, Unity.RealTime, body, bomb));
            ShotsShown++;
        }
        catch (Exception e) { ShotsFail(e); }
        return true;
    }

    private static Copies CopiesOf(bool bomb) => bomb ? _bombs : _grenades;

    /// <summary>The bang and the flash of a launcher in another player's hands. Returns how far it is from where the shot starts: the figure stands
    /// where its player was a moment ago, and holds it lower.</summary>
    private static Vec3 Fired(byte player, Vec3 from)
    {
        var tool = Mod.ToolObject(player);
        var muzzle = tool == 0 ? 0 : Unity.Find(Unity.GameObjectTransform(tool), "Muzzle");
        var aside = default(Vec3);
        if (muzzle != 0)
        {
            Il2Cpp.Invoke(_playParticles, Unity.GetComponent(Unity.ComponentGameObject(muzzle), _particleClass));
            var at = Unity.GetPosition(muzzle);
            if (at.DistanceTo(from) < 4) aside = new(at.X - from.X, at.Y - from.Y, at.Z - from.Z);
        }
        Copies.Play(_shotSound, from);
        return aside;
    }

    /// <summary>For a launcher that is copied into a figure's hands (Avatar.cs): its flash, moved with the rest of the copy.</summary>
    public static void CopyMuzzle(nint tool, nint copy, Vec3 moved)
    {
        if (Groups.Shots.Off || _shotsBroken) return;
        try
        {
            var launcher = Unity.GetComponent(tool, _launcherClass);
            if (launcher != 0 && *(nint*)(launcher + _muzzleParticleOff) is var flash && Unity.Alive(flash)) Copies.AddPart(flash, "Muzzle", copy, moved);
        }
        catch (Exception e) { LogOnceSync("the flash of another player's launcher", e); }
    }

    /// <summary>Another player's explosion: if it was a grenade that flies here, it is over.</summary>
    private static void ShotWentOff(byte player, Vec3 at)
    {
        if (ShotPath.WentOff(_flying, player, at) is >= 0 and var i) EndShot(i);
    }

    private static void EndShot(int i)
    {
        var s = _flying[i];
        _flying.RemoveAt(i);
        CopiesOf(s.Bomb).Put(s.Body);
    }

    /// <summary>Once per frame.</summary>
    private static void ShotsTick()
    {
        _shotsThisFrame = 0;
        if (_flying.Count == 0) return;
        try
        {
            float now = Unity.RealTime;
            for (int i = _flying.Count - 1; i >= 0; i--)
            {
                var s = _flying[i];
                var copies = CopiesOf(s.Bomb);
                if (!copies.Ready) { ForgetShots(); return; } // gone with its scene
                if (now >= s.Ends) { EndShot(i); continue; }
                if (!s.Stopped)
                {
                    var next = s.Where(now, _shotGravity);
                    bool ground = Copies.Meets(s.At, next, copies.Solid & ~_shotWater, false, out var hit);
                    if (Copies.Meets(s.At, next, _shotWater, true, out var wet) && (!ground || wet.At.DistanceTo(s.At) < hit.At.DistanceTo(s.At)))
                    {
                        Copies.Splash(wet.At, 3); // about what a grenade reaches
                        ShotsSplashed++;
                        EndShot(i);
                        continue;
                    }
                    s.At = ground ? hit.At : next;
                    if (ground) (s.Stopped, s.Ends) = (true, now + 0.5f);
                }
                Unity.SetPosition(copies.Transform(s.Body), s.Shown(now));
            }
        }
        catch (Exception e) { ShotsFail(e); }
    }

    /// <summary>What the copies are made of is there. This player's tools have it, also if they aren't bought yet.</summary>
    private static bool ShotsReady(bool bomb)
    {
        if (CopiesOf(bomb).Ready) return true;
        var launcher = FindAll(_launcherClass).FirstOrDefault();
        var prefab = bomb ? BombPrefab() : launcher == 0 ? 0 : *(nint*)(launcher + _projectileOff);
        int water = prefab == 0 ? 0 : Copies.Water;
        if (water == 0) { _shotsThisFrame = MostShots; return false; } // don't look again for each of them
        CopiesOf(bomb).Start(Unity.ComponentGameObject(prefab));
        (_shotWater, _shotGravity) = (water, Il2Cpp.UnboxValue<Vec3>(Il2Cpp.Invoke(_getGravity, 0)));
        if (launcher != 0 && !Unity.Alive(Il2Cpp.Target(_shotSound)))
        {
            Il2Cpp.Free(_shotSound);
            _shotSound = Copies.InWorld(*(nint*)(launcher + _fireSoundOff), 7, 100); // as far as the explosion
        }
        return true;
    }

    private static void ShotsFail(Exception e)
    {
        _shotsBroken = true;
        Log.Error("grenades of the others (not shown any more)", e);
        ForgetShots();
    }

    private static void ForgetShots()
    {
        _flying.Clear();
        _grenades.Forget();
        _bombs.Forget();
    }

    // ---------------------------------------------------------------- tests

    private static bool? HandleShotCommand(string cmd, Utf8JsonWriter w)
    {
        if (cmd != "shots") return null;
        // {"cmd":"shots"}: this game's own grenades in the air (bombs of an air strike, too), the copies of the others', and on the clock that all games on
        // this PC share, when that was.
        w.WriteNumber("ms", Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        w.WriteNumber("sent", ShotsSent);
        w.WriteNumber("shown", ShotsShown);
        w.WriteNumber("splashed", ShotsSplashed);
        w.WriteNumber("bodies", _grenades.Made + _bombs.Made);
        w.WriteBoolean("broken", _shotsBroken);
        w.WriteStartArray("own");
        foreach (var g in FindAll(_grenadeClass).Where(g => *(int*)(g + _grenadeStateOff) == 1)) // Flying
        {
            w.WriteStartObject();
            w.WriteVec("pos", Pos(g));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("copies");
        foreach (var s in _flying)
        {
            var copies = CopiesOf(s.Bomb);
            w.WriteStartObject();
            w.WriteNumber("player", s.By);
            w.WriteBoolean("bomb", s.Bomb);
            w.WriteVec("pos", Unity.GetPosition(copies.Transform(s.Body)));
            w.WriteVec("at", s.At);
            w.WriteBoolean("stopped", s.Stopped);
            w.WriteBoolean("only_looks", copies.OnlyLooks(s.Body));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        return true;
    }
}
