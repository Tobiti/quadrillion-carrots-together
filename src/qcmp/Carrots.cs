using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Carrot field sync. Every carrot has a persistent id per CarrotManagerBurst; when a player digs one up the game
/// calls SaveDugUpCarrot(id, field). We replicate that call: the other side removes the planted carrot with that id
/// from its chunk (no flight, no pickup, no inventory credit) and runs SaveDugUpCarrot itself, which marks it
/// collected for saving and advances the field's pulled counter.
/// A carrot knocked out without being picked up (a tool that can't pick up, or a full inventory) lands and lies on the
/// ground, where anyone and any robot can collect it. Such a dig is sent as "dropped", and the other side knocks the
/// same carrot out too, so it lies there for everyone (picking it up is synced in Flight.cs).
/// </summary>
internal static unsafe partial class Sync
{
    private static nint _cmbClass, _chunkClass, _saveDugUpCarrot, _bitsetContains, _bitsetCount, _removeAt, _digUpInRadius, _objectGetName;
    private static int _cmbChunkListOff, _cmbCollectedOff, _chunkPersistentIdOff, _chunkRenderDirtyOff, _chunkSaveDirtyOff, _chunkLooseOnlyOff, _chunkLooseOff, _chunkBoundsOff, _chunkQueryPosOff;
    private static nint _saveDugUpOrig;
    public static long CarrotsRemovedRemotely, CarrotsNotFound;

    private static void InitCarrots()
    {
        _cmbClass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "CarrotManagerBurst");
        _chunkClass = Il2Cpp.Nested(_cmbClass, "Chunk");
        var bitset = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "CarrotBitSet");
        _cmbChunkListOff = Il2Cpp.FieldOffset(_cmbClass, "_chunkList");
        _cmbCollectedOff = Il2Cpp.FieldOffset(_cmbClass, "_collectedCarrots");
        _chunkPersistentIdOff = Il2Cpp.FieldOffset(_chunkClass, "PersistentId");
        _chunkRenderDirtyOff = Il2Cpp.FieldOffset(_chunkClass, "RenderCacheDirty");
        _chunkSaveDirtyOff = Il2Cpp.FieldOffset(_chunkClass, "SaveDirty");
        _chunkLooseOnlyOff = Il2Cpp.FieldOffset(_chunkClass, "LooseOnly");
        _chunkLooseOff = Il2Cpp.FieldOffset(_chunkClass, "<LooseCount>k__BackingField");
        _chunkQueryPosOff = Il2Cpp.FieldOffset(_chunkClass, "QueryPositions"); // NativeList<float3>
        _chunkBoundsOff = Il2Cpp.FieldOffset(_chunkClass, "Bounds"); // Bounds { Vector3 center; Vector3 extents; }
        _removeAt = Il2Cpp.Method(_chunkClass, "RemoveAt", 1);
        _bitsetContains = Il2Cpp.Method(bitset, "Contains", 1);
        _bitsetCount = Il2Cpp.Method(bitset, "get_Count", 0);
        _saveDugUpCarrot = Il2Cpp.Method(_cmbClass, "SaveDugUpCarrot", 2);
        _digUpInRadius = Il2Cpp.Method(_cmbClass, "DigUpInRadius", 7);
        _objectGetName = Il2Cpp.Method(Il2Cpp.Class("UnityEngine.CoreModule", "UnityEngine", "Object"), "get_name", 0);
        _saveDugUpOrig = Hooks.Install(_saveDugUpCarrot,
            (nint)(delegate* unmanaged<nint, int, int, nint, void>)&SaveDugUpHook, "CarrotManagerBurst.SaveDugUpCarrot");
    }

    private static bool IsCollected(nint manager, int pid)
    {
        var bits = *(nint*)(manager + _cmbCollectedOff);
        return bits != 0 && pid >= 0 && Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_bitsetContains, bits, (nint)(&pid))) != 0;
    }

    private static string ManagerName(nint manager) => Il2Cpp.ReadString(Il2Cpp.Invoke(_objectGetName, manager)) ?? "";

    private static int _digging; // within SaveDugUpCarrot

    [UnmanagedCallersOnly]
    private static void SaveDugUpHook(nint self, int pid, int fieldId, nint method)
    {
        bool before = false;
        try { before = pid < 0 || IsCollected(self, pid); } catch (Exception e) { Log.Error("SaveDugUp pre", e); }
        _digging++;
        try { ((delegate* unmanaged<nint, int, int, nint, void>)_saveDugUpOrig)(self, pid, fieldId, method); }
        finally { _digging--; }
        if (Probe) try { P($"SaveDugUpCarrot pid={pid} field={fieldId} new={!before}"); } catch { }
        try
        {
            if (pid >= 0 && _net != null) { if (_applyingRemote) FlungElsewhere.Add((self, pid)); else FlungElsewhere.Remove((self, pid)); }
            // Already dug up: this game takes it off the ground (picks it up, rakes it, sells it...).
            if (before && pid >= 0 && _net != null && !_applyingRemote && _loadingDepth == 0)
                FollowCarrot(ManagerName(self), pid, _blasting ? Follow.Blast : Follow.Moved, fieldId);
            if (!before && _replaying) DugInReplay[(ManagerName(self), pid)] = (fieldId, Unity.RealTime + TellReplay + TellReplayNext * _net!.MyId);
            if (!before && _net != null && !_applyingRemote && _loadingDepth == 0)
            {
                var name = ManagerName(self);
                if (_blasting) _blastDug.Add((name, pid, fieldId)); // the blast sends it once it knows which it picked up
                else if (_pulling) _pulled.Add((name, pid, fieldId)); // RemoveCarrotAt sends it once it knows where the carrot went
                else FollowCarrot(name, pid, Follow.Dug, fieldId); // a robot: sent once it's clear whether it left it lying
            }
        }
        catch (Exception e) { Log.Error("SaveDugUp hook", e); }
    }

    // The carrot managers, looked up once and kept: FindObjectsByType searches the whole scene, and every carrot
    // event used to run it (two or three times for a knocked-out carrot). Hundreds of carrot events arriving in one
    // frame then froze the game for seconds (1.0.12, friends of a host digging with big tools).
    private static readonly List<(nint handle, string name)> _managerCache = new();
    private static float _managerCacheUntil = -1;
    private static int _managerCheckedFrame = -1;
    private const float ManagerCacheSeconds = 5f;

    /// <summary>Forget the kept managers (a world is being made: they may be replaced).</summary>
    private static void ForgetManagers()
    {
        foreach (var (h, _) in _managerCache) Il2Cpp.Free(h);
        _managerCache.Clear();
        _managerCacheUntil = -1;
        _managerCheckedFrame = -1;
    }

    private static void RefreshManagers(bool fresh = false)
    {
        float now = Unity.RealTime;
        bool stale = fresh || now >= _managerCacheUntil;
        if (!stale)
        {
            int frame = Unity.FrameCount;
            if (frame != _managerCheckedFrame)
            {
                _managerCheckedFrame = frame;
                foreach (var (h, _) in _managerCache)
                    if (!Unity.Alive(Il2Cpp.Target(h))) { stale = true; break; }
            }
        }
        if (stale)
        {
            ForgetManagers();
            int includeInactive = 1;
            foreach (var m in Il2Cpp.ArrayItems(Il2Cpp.Invoke(_findObjectsByType, 0, Il2Cpp.TypeObject(_cmbClass), (nint)(&includeInactive))))
                _managerCache.Add((Il2Cpp.Pin(m), ManagerName(m)));
            _managerCacheUntil = now + ManagerCacheSeconds;
            _managerCheckedFrame = Unity.FrameCount;
        }
    }

    private static List<(nint m, string name)> ManagerEntries()
    {
        RefreshManagers();
        var res = new List<(nint, string)>(_managerCache.Count);
        foreach (var (h, name) in _managerCache)
        {
            var m = Il2Cpp.Target(h);
            if (m != 0) res.Add((m, name));
        }
        return res;
    }

    private static List<nint> Managers() => ManagerEntries().Select(e => e.m).ToList();

    private static nint ManagerByName(string name)
    {
        RefreshManagers();
        if (Kept(name) is not 0 and var m) return m;
        // Not there: maybe a manager came since the last look. Look again, but not more than once a second.
        if (Unity.RealTime < _managerCacheUntil - ManagerCacheSeconds + 1f) return 0;
        RefreshManagers(fresh: true);
        return Kept(name);

        static nint Kept(string name)
        {
            foreach (var (h, n) in _managerCache)
                if (n == name && Il2Cpp.Target(h) is not 0 and var m) return m;
            return 0;
        }
    }

    /// <summary>The chunks in which carrots lie around: the game counts them. One in twenty after a lot of digging, so whoever
    /// looks for lying carrots needs no walk over the half a million that are planted. everywhere: all chunks after all.</summary>
    private static List<nint> LooseChunks(nint manager, bool everywhere = false)
    {
        var res = new List<nint>();
        foreach (var chunk in Il2Cpp.ListSpan(*(nint*)(manager + _cmbChunkListOff)))
            if (everywhere || *(int*)(chunk + _chunkLooseOff) > 0) res.Add(chunk);
        return res;
    }

    private static int _lastChunkFound;

    /// <summary>The chunk holding a carrot and its place in it (0 = in none). Every carrot event looks, so it starts at
    /// the chunk of the last one found: carrots dug one after another mostly come from the same place.</summary>
    private static (nint chunk, int index) FindCarrot(nint manager, int pid)
    {
        var chunks = Il2Cpp.ListSpan(*(nint*)(manager + _cmbChunkListOff));
        for (int n = 0; n < chunks.Length; n++)
        {
            int c = (_lastChunkFound + n) % chunks.Length;
            var chunk = chunks[c];
            var (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff);
            int index = new ReadOnlySpan<int>((void*)ptr, len).IndexOf(pid);
            if (index < 0) continue;
            _lastChunkFound = c;
            return (chunk, index);
        }
        return (0, -1);
    }

    /// <summary>Takes a carrot off the ground, as if it had never been there. The last one of the chunk moves to its place.</summary>
    private static void RemoveFromChunk(nint chunk, int index)
    {
        Il2Cpp.Invoke(_removeAt, chunk, (nint)(&index));
        *(byte*)(chunk + _chunkRenderDirtyOff) = 1;
        *(byte*)(chunk + _chunkSaveDirtyOff) = 1;
    }

    /// <summary>NativeList&lt;int&gt; field: pointer to UnsafeList&lt;int&gt; { int* Ptr; int Length; ... }.</summary>
    private static (nint ptr, int len) NativeIntList(nint chunk, int offset)
    {
        var listData = *(nint*)(chunk + offset);
        if (listData == 0) return (0, 0);
        return (*(nint*)listData, *(int*)(listData + 8));
    }

    // Inside the game's RemoveCarrotAt on this side: the carrots it digs up, sent when it returns.
    private static bool _pulling;
    private static readonly List<(string name, int pid, int field)> _pulled = new();
    public static long CarrotsDroppedSent, CarrotsDroppedApplied;

    private static int LocalCarrotCount()
    {
        var inv = Inventory();
        return inv == 0 ? -1 : StatInt(*(nint*)(inv + _invCarrotsOff));
    }

    /// <summary>A planted carrot is about to be knocked out here: tell the others once we know whether it went
    /// into the inventory (picked up) or fell on the ground (dropped).</summary>
    private static int BeginPull()
    {
        _pulling = true;
        _pulled.Clear();
        return LocalCarrotCount();
    }

    private static void EndPull(int carrotsBefore)
    {
        _pulling = false;
        if (_pulled.Count == 0) return;
        int after = LocalCarrotCount();
        bool dropped = carrotsBefore < 0 || after <= carrotsBefore;
        foreach (var (name, pid, field) in _pulled)
        {
            if (!dropped) { Took(ManagerByName(name), name, pid, field); continue; }
            SendDug(name, pid, field, DugDropped);
            CarrotsDroppedSent++;
            FollowCarrot(name, pid, Follow.Moved, field);
        }
        _pulled.Clear();
    }

    /// <summary>A tool to knock carrots out with that doesn't pick them up: the fork (ToolType 1), else any.</summary>
    private static nint DropTool()
    {
        // Kept like the managers: a scene search for every knocked-out carrot was too slow.
        var kept = Il2Cpp.Target(_dropToolHandle);
        int frame = Unity.FrameCount;
        if (kept != 0 && (frame == _dropToolCheckedFrame || Unity.Alive(kept))) { _dropToolCheckedFrame = frame; return kept; }
        Il2Cpp.Free(_dropToolHandle);
        _dropToolHandle = 0;
        nint any = 0, found = 0;
        foreach (var t in FindAll(_toolClass))
        {
            if (Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_toolGetType, t)) == 1) { found = t; break; }
            if (any == 0) any = t;
        }
        if (found == 0) found = any;
        if (found != 0) { _dropToolHandle = Il2Cpp.Pin(found); _dropToolCheckedFrame = frame; }
        return found;
    }
    private static nint _dropToolHandle;
    private static int _dropToolCheckedFrame = -1;

    /// <summary>Test helper: a tool that picks up what it knocks out.</summary>
    private static nint PickupTool()
    {
        int canPickup = Il2Cpp.FieldOffset(Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "ToolStats"), "CanPickup"), stats = Il2Cpp.FieldOffset(_toolClass, "_stats");
        return FindAll(_toolClass).FirstOrDefault(t => *(nint*)(t + stats) is not 0 and var s && *(byte*)(s + canPickup) != 0);
    }

    /// <summary>How a CarrotDug carrot left the ground: knocked out to lie there (the others knock it out too), launched by a
    /// blast (the others' replay of the blast launched it already), or plain: it is only known to be gone (the check). One that
    /// someone has now is a CarrotTaken instead (Taken.cs).</summary>
    private const byte DugDropped = 1, DugLaunched = 2, DugPlain = 3;

    private static void ApplyCarrotDug(string managerName, int pid, int fieldId, byte how = DugPlain, byte origin = byte.MaxValue)
    {
        // Launched by a blast, and the replay of it here left it in the ground (it had taken less damage here): knock
        // it out now. If the blast picked it up, a CarrotTaken follows.
        bool dropped = how is DugDropped or DugLaunched;
        DugInReplay.Remove((managerName, pid));
        var manager = ManagerByName(managerName);
        if (manager == 0) { Log.Warn($"carrot {pid}: no manager '{managerName}'"); return; }
        if (IsCollected(manager, pid))
        {
            // Already out of the ground here: we dug it too, or our replay of the sender's blast launched it.
            if (origin < MyId) FlungElsewhere.Add((manager, pid)); // both dug it up at once: theirs is the one to be sold
            return;
        }
        var (chunk, index) = FindCarrot(manager, pid);
        if (chunk != 0)
        {
            if (fieldId < 0) fieldId = ((int*)NativeIntList(chunk, _chunkFieldIdOff).ptr)[index];
            if (dropped)
            {
                // The game's own knock-out: the carrot flies, lands and lies here too. RemoveCarrotAt needs a
                // tool (null throws, so before this every dropped carrot was lost here): the fork, which knocks
                // carrots out without picking them up. If this one did pick it up, give it back.
                byte addForce = 0;
                int before = LocalCarrotCount();
                Il2Cpp.Invoke(_removeCarrotAt, manager, chunk, (nint)(&index), (nint)(&addForce), DropTool(), 0);
                var inv = Inventory();
                if (before >= 0 && inv != 0 && LocalCarrotCount() > before)
                    SetStatInt(*(nint*)(inv + _invCarrotsOff), before);
                CarrotsDroppedApplied++;
                if (IsCollected(manager, pid)) return; // RemoveCarrotAt ran SaveDugUpCarrot itself
                // Now and then the game doesn't dig it up. For the one who did it is out of the ground, so here too.
                (chunk, index) = FindCarrot(manager, pid);
                Log.Info($"carrot {pid}: not knocked out here, {(chunk != 0 ? "still in the ground" : "in no chunk any more")}");
            }
            if (chunk != 0) RemoveFromChunk(chunk, index);
            CarrotsRemovedRemotely++;
        }
        else CarrotsNotFound++;
        if (how == DugDropped) NotLaunched[(managerName, pid)] = Unity.RealTime + NotLaunchedSeconds;
        Il2Cpp.Invoke(_saveDugUpCarrot, manager, (nint)(&pid), (nint)(&fieldId));
    }

    /// <summary>Dug up and gone in this game only: nobody is told.</summary>
    private static void DigHereOnly(string manager, int pid)
    {
        bool was = _applyingRemote;
        _applyingRemote = true;
        try { ApplyCarrotDug(manager, pid, -1); }
        finally { _applyingRemote = was; }
    }

    /// <summary>Test helper: the game's own dig-up (as an explosion would), so the normal hooks fire.</summary>
    private static void Dig(Vec3 pos, float radius, nint tool = 0, float impulse = 2f)
    {
        float up = 2f, torque = 1f, damage = 1000f;
        foreach (var m in Managers())
            Il2Cpp.Invoke(_digUpInRadius, m, (nint)(&pos), (nint)(&radius), (nint)(&impulse), (nint)(&up), (nint)(&torque), tool, (nint)(&damage));
    }

    /// <summary>Test helper: the planted carrot nearest to a point (index -1: none within reach).</summary>
    private static (nint manager, nint chunk, int index) NearestPlanted(Vec3 at, float reach)
    {
        (nint, nint, int) best = (0, 0, -1);
        foreach (var m in Managers())
            foreach (var chunk in Il2Cpp.ListItems(*(nint*)(m + _cmbChunkListOff)))
            {
                if (*(byte*)(chunk + _chunkLooseOnlyOff) != 0) continue;
                var (ids, len) = NativeIntList(chunk, _chunkPersistentIdOff);
                var qp = *(nint*)(chunk + _chunkQueryPosOff);
                if (qp == 0) continue;
                var pts = (float*)*(nint*)qp;
                for (int i = 0; i < len; i++)
                {
                    float dx = pts[i * 3] - at.X, dz = pts[i * 3 + 2] - at.Z;
                    float d = MathF.Sqrt(dx * dx + dz * dz);
                    // Distance first: IsCollected is a managed call, too slow for every carrot in the world.
                    if (d < reach && !IsCollected(m, ((int*)ids)[i])) { reach = d; best = (m, chunk, i); }
                }
            }
        return best;
    }

    /// <summary>
    /// Carrots still in the ground near a point: ids in planted chunks that aren't marked collected. Dug-up carrots
    /// that landed and settled stay in planted chunks on the digger's side, so "planted" alone isn't comparable.
    /// </summary>
    private static (int count, long hash) InGroundNear(nint manager, Vec3 pos, float radius)
    {
        int count = 0; long hash = 0;
        foreach (var chunk in Il2Cpp.ListItems(*(nint*)(manager + _cmbChunkListOff)))
        {
            if (*(byte*)(chunk + _chunkLooseOnlyOff) != 0) continue;
            var center = *(Vec3*)(chunk + _chunkBoundsOff);
            var ext = *(Vec3*)(chunk + _chunkBoundsOff + 12);
            if (MathF.Abs(center.X - pos.X) > radius + ext.X || MathF.Abs(center.Z - pos.Z) > radius + ext.Z) continue;
            var (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff);
            for (int i = 0; i < len; i++)
            {
                int id = ((int*)ptr)[i];
                if (IsCollected(manager, id)) continue;
                count++;
                hash += (long)id * 2654435761L % 1000000007L;
            }
        }
        return (count, hash);
    }

    public static void WriteCarrots(Utf8JsonWriter w, Vec3? near = null, float radius = 0)
    {
        w.WriteStartArray("managers");
        foreach (var m in Managers())
        {
            long planted = 0, loose = 0, idSum = 0, idMix = 0;
            foreach (var chunk in Il2Cpp.ListItems(*(nint*)(m + _cmbChunkListOff)))
            {
                var (ptr, len) = NativeIntList(chunk, _chunkPersistentIdOff);
                if (*(byte*)(chunk + _chunkLooseOnlyOff) != 0) { loose += len; continue; }
                planted += len;
                for (int i = 0; i < len; i++) { int id = ((int*)ptr)[i]; idSum += id; idMix ^= (long)id * 2654435761L; }
            }
            var bits = *(nint*)(m + _cmbCollectedOff);
            w.WriteStartObject();
            w.WriteString("name", ManagerName(m));
            w.WriteNumber("collected", bits == 0 ? -1 : Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_bitsetCount, bits)));
            w.WriteNumber("planted", planted);
            w.WriteNumber("loose", loose);
            if (near is Vec3 p)
            {
                var (n, h) = InGroundNear(m, p, radius);
                w.WriteNumber("in_ground_near", n);
                w.WriteNumber("in_ground_hash", h);
                var (ln, lh) = LyingNear(m, p, radius);
                w.WriteNumber("lying_near", ln);
                w.WriteNumber("lying_hash", lh);
            }
            w.WriteNumber("flying", FlyingCount(m));
            w.WriteNumber("id_sum", idSum);
            w.WriteNumber("id_mix", idMix);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteNumber("removed_remotely", CarrotsRemovedRemotely);
        w.WriteNumber("not_found", CarrotsNotFound);
        w.WriteNumber("dropped_sent", CarrotsDroppedSent);
        w.WriteNumber("dropped_applied", CarrotsDroppedApplied);
        w.WriteNumber("blasts_replayed", BlastsReplayed);
        w.WriteNumber("lying_taken_remotely", LyingTakenRemotely);
        w.WriteNumber("lying_taken_missed", LyingTakenMissed);
        w.WriteNumber("lying_taken_pending", _told.Count);
        w.WriteNumber("too_late", CarrotsTooLate);
        w.WriteNumber("given_back", CarrotsGivenBack);
        w.WriteNumber("unsold", CarrotsUnsold);
        w.WriteNumber("late_open", Late.Count);
        w.WriteNumber("unreported", Unreported.Count);
        w.WriteNumber("blast_pickups_sent", BlastPickupsSent);
        w.WriteNumber("robot_collects", RobotCollects);
        w.WriteNumber("harvests_sent", HarvestsSent);
        // Told the others that it's gone, and here it still is: must never be.
        w.WriteNumber("gone_but_here", ManagerEntries().Sum(e =>
        {
            var gone = GoneForAll.Keys.Where(g => g.manager == e.m).Select(g => g.pid).ToHashSet();
            return FindInChunks(e.m, gone, everywhere: true).Keys.Count(pid => IsCollected(e.m, pid)) + LooseMoving(e.m).Count(gone.Contains);
        }));
        w.WriteNumber("followed", Followed.Count);
        w.WriteNumber("moved_sent", CarrotsMovedSent);
        w.WriteNumber("moved_applied", CarrotsMovedApplied);
        WriteCheck(w);
    }
}
