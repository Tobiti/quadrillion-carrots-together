using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The grenades of the others on their way. All that a launcher fires, also the three that one splits into, starts through
/// GrenadeProjectile.Launch: the game it starts in tells from where and how fast, once, and the others work out its way (ShotPath.cs). They see
/// a copy of the game's grenade that is only its looks. Without its script, body and colliders it can't go off, dig up, push or be told of.
///
/// The real one goes off in its own game as ever, and the explosion told of that (Flight.cs) takes the copy away. If none comes, the copy ends where
/// its way meets the ground or water: a grenade that falls into water only splashes, and nobody is told. When it is hit it
/// stays there for a moment, since its explosion may still be under way.
///
/// The bombs of an air strike start in the same way, but out of a plane that the others don't see. So they aren't told.
/// </summary>
internal static unsafe partial class Sync
{
    /// <summary>So many copies fly at once, then the oldest goes. One player with every upgrade has less than ten in the air.</summary>
    private const int MostShots = 48;

    private static nint _launcherClass, _grenadeClass, _launchOrig, _projectileOff, _fireSoundOff, _muzzleParticleOff, _grenadeStateOff, _waterMaskOff,
        _gameGetAudio, _playSoundAt, _sound3dOff, _soundNearOff, _soundFarOff, _splash, _clone, _cloneInto, _destroyNow, _setObjectName, _getLocalPosition, _getParent,
        _getLayer, _layersIgnore, _getGravity, _trailClass, _trailClear, _trailEmits, _particleClass, _playParticles;
    private static delegate* unmanaged<Vec3*, Vec3*, void*, float, int, int, nint, byte> _ray;
    private static nint[] _notForShow = []; // kept: classes of the game

    private static nint _shotPrefab, _shotsRoot, _shotsWorkshop; // gchandles
    private static nint _shotSound; // kept: a gchandle; the game's sound service keeps it, too, once it was played
    private static readonly List<(nint Object, nint Transform, nint Trail)> _shotBodies = new(); // gchandles
    private static readonly Stack<int> _idleBodies = new();
    private static readonly List<ShotPath> _flying = new(); // the oldest first
    private static Vec3 _shotGravity; // kept: as the rest of the line below, looked up anew with the first grenade in each world
    private static int _shotSolid, _shotWater; // layers. kept: see above
    private static int _shotsThisFrame;
    private static bool _shotsBroken; // kept: it would fail again
    public static long ShotsSent, ShotsShown, ShotsSplashed;

    private static void InitShots()
    {
        const string asm = "Assembly-CSharp", ns = "QuadrillionCarrots", core = "UnityEngine.CoreModule", physics = "UnityEngine.PhysicsModule", ue = "UnityEngine";
        _launcherClass = Il2Cpp.Class(asm, ns, "GrenadeLauncher");
        _grenadeClass = Il2Cpp.Class(asm, ns, "GrenadeProjectile");
        _projectileOff = Il2Cpp.FieldOffset(_launcherClass, "_projectilePrefab");
        _fireSoundOff = Il2Cpp.FieldOffset(_launcherClass, "_fireSound");
        _muzzleParticleOff = Il2Cpp.FieldOffset(_launcherClass, "_muzzleParticle");
        _grenadeStateOff = Il2Cpp.FieldOffset(_grenadeClass, "_state");
        _waterMaskOff = Il2Cpp.FieldOffset(_worldServiceClass, "<ProjectileWaterMask>k__BackingField");
        _splash = Il2Cpp.Method(_worldServiceClass, "PlayProjectileWaterSplash", 3);
        _gameGetAudio = Il2Cpp.Method(Il2Cpp.Class(asm, ns, "Game"), "get_Audio", 0);
        _playSoundAt = Il2Cpp.Method(Il2Cpp.Class(asm, ns, "AudioService"), "PlayAt", "QuadrillionCarrots.SoundEffect", "UnityEngine.Vector3", "System.Boolean", "System.Single");
        var sound = Il2Cpp.Class(asm, ns, "SoundEffect");
        _sound3dOff = Il2Cpp.FieldOffset(sound, "Is3D");
        _soundNearOff = Il2Cpp.FieldOffset(sound, "MinDistance");
        _soundFarOff = Il2Cpp.FieldOffset(sound, "MaxDistance");
        var obj = Il2Cpp.Class(core, ue, "Object");
        _clone = Il2Cpp.Method(obj, "Instantiate", "UnityEngine.Object");
        _cloneInto = Il2Cpp.Method(obj, "Instantiate", "UnityEngine.Object", "UnityEngine.Transform", "System.Boolean");
        _destroyNow = Il2Cpp.Method(obj, "DestroyImmediate", "UnityEngine.Object");
        _setObjectName = Il2Cpp.Method(obj, "set_name", 1);
        _getLocalPosition = Il2Cpp.Method(Il2Cpp.Class(core, ue, "Transform"), "get_localPosition", 0);
        _getParent = Il2Cpp.Method(Il2Cpp.Class(core, ue, "Transform"), "get_parent", 0);
        _getLayer = Il2Cpp.Method(Il2Cpp.Class(core, ue, "GameObject"), "get_layer", 0);
        var world = Il2Cpp.Class(physics, ue, "Physics");
        _layersIgnore = Il2Cpp.Method(world, "GetIgnoreLayerCollision", 2);
        _getGravity = Il2Cpp.Method(world, "get_gravity", 0);
        // Straight through its pointer, as in Unity.cs: for each copy twice a frame, and it never throws.
        _ray = (delegate* unmanaged<Vec3*, Vec3*, void*, float, int, int, nint, byte>)Il2Cpp.MethodPointer(Il2Cpp.Method(world, "Raycast",
            "UnityEngine.Vector3", "UnityEngine.Vector3", "UnityEngine.RaycastHit&", "System.Single", "System.Int32", "UnityEngine.QueryTriggerInteraction"));
        _trailClass = Il2Cpp.Class(core, ue, "TrailRenderer");
        _trailClear = Il2Cpp.Method(_trailClass, "Clear", 0);
        _trailEmits = Il2Cpp.Method(_trailClass, "set_emitting", 1);
        _particleClass = Il2Cpp.Class("UnityEngine.ParticleSystemModule", ue, "ParticleSystem");
        _playParticles = Il2Cpp.Method(_particleClass, "Play", 0);
        // The scripts first: they can need the others.
        _notForShow = [Il2Cpp.Class(core, ue, "MonoBehaviour"), Il2Cpp.Class(physics, ue, "Collider"), Il2Cpp.Class(physics, ue, "Rigidbody")];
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
            if (_net == null || _applyingRemote || _loadingDepth > 0 || tool == 0 || Il2Cpp.ObjectClass(tool) != _launcherClass) return;
            var from = Pos(self);
            Send(Ev.Shot, w => { w.WriteVec(from); w.WriteVec(speed); w.Write(cluster); });
            ShotsSent++;
        }
        catch (Exception e) { LogOnceSync("GrenadeProjectile.Launch hook", e); }
    }

    // ---------------------------------------------------------------- the others'

    private static bool ApplyShotEvent(BinaryReader r)
    {
        var (from, speed, split) = (r.ReadVec(), r.ReadVec(), r.ReadByte() != 0); // split: out of one that went off, not out of the launcher
        if (_shotsBroken || ++_shotsThisFrame > MostShots) return true; // more than can be seen at all
        try
        {
            if (!ShotsReady()) return true;
            float now = Unity.RealTime;
            var aside = split ? default : Fired(_remoteBy, from);
            if (_flying.Count >= MostShots) EndShot(0);
            if (!_idleBodies.TryPop(out int body)) body = NewShotBody();
            var s = new ShotPath(_remoteBy, from, speed, aside, now, body);
            _flying.Add(s);
            var (go, place, trail) = _shotBodies[body];
            Unity.SetPosition(Il2Cpp.Target(place), s.Shown(now));
            const float degrees = 180 / MathF.PI;
            Unity.SetRotation(Il2Cpp.Target(place), Unity.Euler(-MathF.Atan2(speed.Y, MathF.Sqrt(speed.X * speed.X + speed.Z * speed.Z)) * degrees, MathF.Atan2(speed.X, speed.Z) * degrees, 0));
            Unity.SetActive(Il2Cpp.Target(go), true);
            if (trail != 0) Il2Cpp.Invoke(_trailClear, Il2Cpp.Target(trail)); // or it comes from where this one was before
            ShotsShown++;
        }
        catch (Exception e) { ShotsFail(e); }
        return true;
    }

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
        var audio = Il2Cpp.Invoke(_gameGetAudio, 0);
        byte rumble = 0;
        float volume = 1;
        if (audio != 0 && Il2Cpp.Target(_shotSound) is var bang && Unity.Alive(bang)) Il2Cpp.Invoke(_playSoundAt, audio, bang, (nint)(&from), (nint)(&rumble), (nint)(&volume));
        return aside;
    }

    /// <summary>For a launcher that is copied into a figure's hands (Avatar.cs): its flash, moved with the rest of the copy.</summary>
    public static void CopyMuzzle(nint tool, nint copy, Vec3 moved)
    {
        if (Groups.Shots.Off || _shotsBroken) return;
        try
        {
            var launcher = Unity.GetComponent(tool, _launcherClass);
            if (launcher == 0 || *(nint*)(launcher + _muzzleParticleOff) is var flash && !Unity.Alive(flash)) return;
            byte keepWorld = 0;
            var go = Il2Cpp.Invoke(_cloneInto, 0, Unity.ComponentGameObject(flash), Il2Cpp.Invoke(_getParent, Unity.ComponentTransform(flash)), (nint)(&keepWorld));
            Il2Cpp.Invoke(_setObjectName, go, Il2Cpp.NewString("Muzzle"));
            var t = Unity.GameObjectTransform(go);
            Unity.SetParent(t, copy, true);
            var at = Il2Cpp.UnboxValue<Vec3>(Il2Cpp.Invoke(_getLocalPosition, t));
            Unity.SetLocalPosition(t, new(at.X + moved.X, at.Y + moved.Y, at.Z + moved.Z));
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
        int body = _flying[i].Body;
        _flying.RemoveAt(i);
        _idleBodies.Push(body);
        if (Il2Cpp.Target(_shotBodies[body].Object) is var go && Unity.Alive(go)) Unity.SetActive(go, false);
    }

    /// <summary>Once per frame.</summary>
    private static void ShotsTick()
    {
        _shotsThisFrame = 0;
        if (_flying.Count == 0) return;
        try
        {
            if (!Unity.Alive(Il2Cpp.Target(_shotsRoot))) { ForgetShots(); return; } // gone with its scene
            float now = Unity.RealTime;
            for (int i = _flying.Count - 1; i >= 0; i--)
            {
                var s = _flying[i];
                if (now >= s.Ends) { EndShot(i); continue; }
                if (!s.Stopped)
                {
                    var next = s.Where(now, _shotGravity);
                    bool ground = Meets(s.At, next, _shotSolid, 1, out var hit); // not at triggers
                    if (Meets(s.At, next, _shotWater, 2, out var wet) && (!ground || wet.DistanceTo(s.At) < hit.DistanceTo(s.At)))
                    {
                        Splash(wet);
                        EndShot(i);
                        continue;
                    }
                    s.At = ground ? hit : next;
                    if (ground) (s.Stopped, s.Ends) = (true, now + 0.5f);
                }
                Unity.SetPosition(Il2Cpp.Target(_shotBodies[s.Body].Transform), s.Shown(now));
            }
        }
        catch (Exception e) { ShotsFail(e); }
    }

    private static bool Meets(Vec3 a, Vec3 b, int layers, int triggers, out Vec3 at)
    {
        var way = new Vec3(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
        byte* hit = stackalloc byte[128]; // a RaycastHit, which starts with the point
        float far = a.DistanceTo(b);
        bool any = far > 0 && _ray(&a, &way, hit, far, layers, triggers, 0) != 0;
        at = any ? *(Vec3*)hit : default;
        return any;
    }

    private static void Splash(Vec3 at)
    {
        ShotsSplashed++;
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        var radius = stackalloc float[2]; // a float? : a byte that says it is there, and the number. About what a grenade reaches: it is for the size
        *(int*)radius = 1;
        radius[1] = 3;
        if (world != 0) Il2Cpp.Invoke(_splash, world, 0, (nint)(&at), (nint)radius); // no collider: then it is where we say
    }

    // ---------------------------------------------------------------- copies

    /// <summary>What the copies are made of is there. This player's launcher has it, also if it isn't bought yet.</summary>
    private static bool ShotsReady()
    {
        if (Unity.Alive(Il2Cpp.Target(_shotsRoot))) return true;
        ForgetShots();
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        var launcher = world == 0 ? 0 : FindAll(_launcherClass).FirstOrDefault();
        if (launcher == 0) { _shotsThisFrame = MostShots; return false; } // don't look again for each of them
        var prefab = Unity.ComponentGameObject(*(nint*)(launcher + _projectileOff));
        _shotPrefab = Il2Cpp.Pin(prefab);
        // What the game's own can touch.
        int layer = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_getLayer, prefab));
        (_shotSolid, _shotWater) = (0, *(int*)(world + _waterMaskOff));
        for (int other = 0; other < 32; other++)
            if (!Il2Cpp.Flag(_layersIgnore, 0, (nint)(&layer), (nint)(&other))) _shotSolid |= 1 << other;
        _shotSolid &= ~_shotWater;
        _shotGravity = Il2Cpp.UnboxValue<Vec3>(Il2Cpp.Invoke(_getGravity, 0));
        if (!Unity.Alive(Il2Cpp.Target(_shotSound)) && *(nint*)(launcher + _fireSoundOff) is var own && Unity.Alive(own))
        {
            // The game plays it just as loud wherever it comes from, since it is always the player's own. This one is heard as far as the explosion.
            var sound = Il2Cpp.Invoke(_clone, 0, own);
            *(byte*)(sound + _sound3dOff) = 1;
            *(float*)(sound + _soundNearOff) = 7;
            *(float*)(sound + _soundFarOff) = 100;
            Il2Cpp.Free(_shotSound);
            _shotSound = Il2Cpp.Pin(sound);
        }
        var root = Unity.NewGameObject("QCMP_Shots");
        var workshop = Unity.NewGameObject("Workshop"); // nothing awakes in here
        Unity.SetActive(workshop, false);
        Unity.SetParent(Unity.GameObjectTransform(workshop), Unity.GameObjectTransform(root), false);
        (_shotsRoot, _shotsWorkshop) = (Il2Cpp.Pin(root), Il2Cpp.Pin(workshop));
        return true;
    }

    private static int NewShotBody()
    {
        byte keepWorld = 0;
        var go = Il2Cpp.Invoke(_cloneInto, 0, Il2Cpp.Target(_shotPrefab), Unity.GameObjectTransform(Il2Cpp.Target(_shotsWorkshop)), (nint)(&keepWorld));
        foreach (var klass in _notForShow)
            foreach (var part in PartsOf(go, klass)) Il2Cpp.Invoke(_destroyNow, 0, part);
        if (!OnlyLooks(go)) throw new InvalidOperationException("the copy of a grenade kept more than its looks");
        var trail = PartsOf(go, _trailClass).FirstOrDefault();
        byte on = 1;
        if (trail != 0) Il2Cpp.Invoke(_trailEmits, trail, (nint)(&on)); // its script does that otherwise
        Unity.SetActive(go, false);
        var t = Unity.GameObjectTransform(go);
        Unity.SetParent(t, Unity.GameObjectTransform(Il2Cpp.Target(_shotsRoot)), false);
        _shotBodies.Add((Il2Cpp.Pin(go), Il2Cpp.Pin(t), trail == 0 ? 0 : Il2Cpp.Pin(trail)));
        return _shotBodies.Count - 1;
    }

    private static IEnumerable<nint> PartsOf(nint go, nint klass) => Il2Cpp.HeldItems(Qcmp.Probe.GetComponents(go, Il2Cpp.TypeObject(klass), recursive: true));

    private static bool OnlyLooks(nint go) => !_notForShow.Any(klass => PartsOf(go, klass).Any());

    private static void ShotsFail(Exception e)
    {
        _shotsBroken = true;
        Log.Error("grenades of the others (not shown any more)", e);
        ForgetShots();
    }

    private static void ForgetShots()
    {
        if (Il2Cpp.Target(_shotsRoot) is var root && Unity.Alive(root)) Unity.Destroy(root);
        foreach (var (go, place, trail) in _shotBodies) { Il2Cpp.Free(go); Il2Cpp.Free(place); Il2Cpp.Free(trail); }
        foreach (var handle in new[] { _shotPrefab, _shotsRoot, _shotsWorkshop }) Il2Cpp.Free(handle);
        (_shotPrefab, _shotsRoot, _shotsWorkshop) = (0, 0, 0);
        _shotBodies.Clear();
        _idleBodies.Clear();
        _flying.Clear();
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
        w.WriteNumber("bodies", _shotBodies.Count);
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
            var (go, place, _) = _shotBodies[s.Body];
            w.WriteStartObject();
            w.WriteNumber("player", s.By);
            w.WriteVec("pos", Unity.GetPosition(Il2Cpp.Target(place)));
            w.WriteVec("at", s.At);
            w.WriteBoolean("stopped", s.Stopped);
            w.WriteBoolean("only_looks", OnlyLooks(Il2Cpp.Target(go)));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        return true;
    }
}
