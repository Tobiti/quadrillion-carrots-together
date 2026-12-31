using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The objectives at the top of the screen, and the things in the world that are there once for everyone and have no file
/// of their own: collectables, tools lying around, zones, the giant carrot.
/// The game counts an objective for what its own player does, so a key one player took stayed to be taken for the others.
/// Whoever gets a step further tells the others how much it adds to which step: the sum is the same in any order.
/// The game's names here are the scrambled ones of build 27552034: these classes are newer than the readable build.
/// </summary>
internal static unsafe partial class Sync
{
    private const Ev EvObjective = (Ev)26, EvPickedUp = (Ev)27, EvZoneUnlocked = (Ev)28, EvPropPulled = (Ev)29;

    // TutorialCondition
    private const int CarrotsPicked = 0, CarrotsSold = 1, UpgradeBought = 2, FieldKeyTaken = 4, PlaceKeyTaken = 6, GateOpened = 7, StoodUp = 11;

    private static nint _report, _reportOrig, _currentStep, _keyReport, _gateReport, _collect, _collectOrig, _collectableClass, _toolTake, _toolTakeOrig,
        _toolHide, _toolPickupClass, _zoneClass, _zoneUnlock, _zoneUnlockOrig, _propClass, _propPull, _propPullOrig, _propRestore, _propStay, _propPlace, _propSaveClass,
        _leverOrig, _tutorialRunClass;
    private static int _worldTutorialOff, _tutorialRunOff, _runConfigOff, _runProgressOff, _configStepsOff, _stepIdOff, _stepConditionOff, _stepTargetOff, _countsOff,
        _gateIdsOff, _collectedOff, _toolTakenOff, _propHarvestedOff, _propHealthOff, _propWaitOff, _propDelayOff, _propSaveHarvestedOff;
    private static float _nextObjectiveCheck, _nextPropSend, _propDamage;
    private static nint _prop; // a handle: the giant carrot pulled at here, _propDamage of it not sent yet

    private static void InitObjectives()
    {
        const string asm = "Assembly-CSharp", ns = "QuadrillionCarrots";
        var service = Il2Cpp.Class(asm, ns, "TutorialService");
        _tutorialRunClass = Il2Cpp.Class(asm, ns, "TutorialRun");
        var progress = Il2Cpp.Class(asm, ns, "TutorialProgress");
        var step = Il2Cpp.Class(asm, ns, "TutorialStepConfig");
        _worldTutorialOff = Il2Cpp.FieldOffset(_worldServiceClass, "<Tutorial>k__BackingField");
        _tutorialRunOff = Il2Cpp.FieldOffset(service, "_run");
        _runConfigOff = Il2Cpp.FieldOffset(_tutorialRunClass, "_config");
        _runProgressOff = Il2Cpp.FieldOffset(_tutorialRunClass, "_progress");
        _configStepsOff = Il2Cpp.FieldOffset(Il2Cpp.Class(asm, ns, "TutorialConfig"), "Steps");
        _stepIdOff = Il2Cpp.FieldOffset(step, "Id");
        _stepConditionOff = Il2Cpp.FieldOffset(step, "Condition");
        _stepTargetOff = Il2Cpp.FieldOffset(step, "TargetCount");
        _countsOff = Il2Cpp.FieldOffset(progress, "Counts");
        _gateIdsOff = Il2Cpp.FieldOffset(progress, "UnlockedGateIds");
        _currentStep = Il2Cpp.Method(_tutorialRunClass, "get_CurrentStep", 0);
        _keyReport = Il2Cpp.Method(service, "ckp", 1);  // a key was taken from this pillar
        _gateReport = Il2Cpp.Method(service, "ckq", 1); // this gate was opened
        _report = Il2Cpp.Method(_tutorialRunClass, "cju", 4);
        _reportOrig = Hooks.Install(_report, (nint)(delegate* unmanaged<nint, int, int, nint, nint, nint, void>)&ReportHook, "TutorialRun report");

        _collectableClass = Il2Cpp.Class(asm, ns, "Collectable");
        _collectedOff = Il2Cpp.FieldOffset(_collectableClass, "<IsCollected>k__BackingField");
        _collect = Il2Cpp.Method(_collectableClass, "bdz", 0);
        _collectOrig = Hooks.Install(_collect, (nint)(delegate* unmanaged<nint, nint, void>)&CollectHook, "Collectable collected");
        _toolPickupClass = Il2Cpp.Class(asm, ns, "ToolPickup");
        _toolTakenOff = Il2Cpp.FieldOffset(_toolPickupClass, "_isCollected");
        _toolHide = Il2Cpp.Method(_toolPickupClass, "cjd", 0);
        _toolTake = Il2Cpp.Method(_toolPickupClass, "cjc", 0);
        _toolTakeOrig = Hooks.Install(_toolTake, (nint)(delegate* unmanaged<nint, nint, void>)&ToolTakeHook, "ToolPickup taken");
        _zoneClass = Il2Cpp.Class(asm, ns, "Zone");
        _zoneUnlock = Il2Cpp.Method(_zoneClass, "Unlock", 1);
        _zoneUnlockOrig = Hooks.Install(_zoneUnlock, (nint)(delegate* unmanaged<nint, float, nint, void>)&ZoneUnlockHook, "Zone.Unlock");
        _propClass = Il2Cpp.Class(asm, ns, "PullableProp");
        _propHarvestedOff = Il2Cpp.FieldOffset(_propClass, "<IsHarvested>k__BackingField");
        _propHealthOff = Il2Cpp.FieldOffset(_propClass, "_remainingHealth");
        _propWaitOff = Il2Cpp.FieldOffset(_propClass, "_returnWait");
        _propDelayOff = Il2Cpp.FieldOffset(_propClass, "_returnDelay");
        _propSaveClass = Il2Cpp.Class(asm, ns, "PullablePropSave");
        _propSaveHarvestedOff = Il2Cpp.FieldOffset(_propSaveClass, "Harvested");
        _propRestore = Il2Cpp.Method(_propClass, "bhw", 1);
        _propStay = Il2Cpp.Method(_propClass, "bho", 0);  // it stops sinking back
        _propPlace = Il2Cpp.Method(_propClass, "bhj", 1); // as high as its health says; true: at once
        _propPull = Il2Cpp.Method(_propClass, "bhh", 2);
        _propPullOrig = Hooks.Install(_propPull, (nint)(delegate* unmanaged<nint, float, nint, nint, float>)&PropPullHook, "PullableProp pulled");
        _leverOrig = Hooks.Install(Il2Cpp.Method(Il2Cpp.Class(asm, ns, "ReplantLever"), "Interact", 1),
            (nint)(delegate* unmanaged<nint, nint, nint, void>)&LeverHook, "ReplantLever.Interact");
    }

    // ---------------------------------------------------------------- objectives

    private static nint Tutorial()
    {
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        return world == 0 ? 0 : *(nint*)(world + _worldTutorialOff);
    }

    /// <summary>How far each step is, as the game keeps it: a Dictionary&lt;string, int&gt; whose entries are only ever added,
    /// laid out as in DictEntries.</summary>
    private static ReadOnlySpan<StepCount> StepCounts(nint run)
    {
        var progress = *(nint*)(run + _runProgressOff);
        var dict = progress == 0 ? 0 : *(nint*)(progress + _countsOff);
        var entries = dict == 0 ? 0 : *(nint*)(dict + 0x18);
        return entries == 0 ? default : new((void*)(entries + 0x20), *(int*)(dict + 0x20));
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct StepCount { private readonly int _hash, _next; private readonly nint _id; public readonly int Count; public string Id => Il2Cpp.ReadString(_id) ?? ""; }

    /// <summary>Adds what another player did, never past what the step asks for.</summary>
    private static void AddToSteps(nint run, List<(string Id, int Add)> added, string gate)
    {
        nint progress = *(nint*)(run + _runProgressOff), config = *(nint*)(run + _runConfigOff);
        if (progress == 0 || config == 0) return;
        var counts = new Dictionary<string, int>();
        foreach (var c in StepCounts(run)) counts[c.Id] = c.Count;
        nint dict = *(nint*)(progress + _countsOff), gates = *(nint*)(progress + _gateIdsOff);
        foreach (var step in Il2Cpp.ArrayItems(*(nint*)(config + _configStepsOff)))
        {
            var id = step == 0 ? null : Il2Cpp.ReadString(*(nint*)(step + _stepIdOff));
            int add = added.FirstOrDefault(a => a.Id == id).Add, now = counts.GetValueOrDefault(id ?? "");
            int to = (int)Math.Min((long)now + add, *(int*)(step + _stepTargetOff));
            if (id == null || add <= 0 || to <= now || dict == 0) continue;
            Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(dict), "set_Item", 2), dict, *(nint*)(step + _stepIdOff), (nint)(&to));
        }
        if (gate != "" && gates != 0) Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(gates), "Add", 1), gates, Il2Cpp.NewString(gate));
    }

    [UnmanagedCallersOnly]
    private static void ReportHook(nint self, int condition, int amount, nint location, nint gate, nint method)
    {
        // Another player's carrots, sales and upgrades are counted in their game, and the count comes on its own. The other
        // steps ask for one thing: it doesn't matter who counts it, and what only a replay sets off still counts.
        bool replayed = _applyingRemote;
        if (replayed && condition is CarrotsPicked or CarrotsSold or UpgradeBought) return;
        Span<int> before = stackalloc int[32];
        var steps = _net == null || condition == StoodUp ? default : StepCounts(self);
        int known = Math.Min(steps.Length, before.Length);
        for (int i = 0; i < known; i++) before[i] = steps[i].Count;
        ((delegate* unmanaged<nint, int, int, nint, nint, nint, void>)_reportOrig)(self, condition, amount, location, gate, method);
        if (_net == null || condition == StoodUp) return;
        try
        {
            // Many reports a frame change nothing: no strings are read for those.
            List<(string Id, int Add)>? added = null;
            steps = StepCounts(self);
            for (int i = 0; i < Math.Min(steps.Length, before.Length); i++)
                if (steps[i].Count - (i < known ? before[i] : 0) is > 0 and var more) (added ??= []).Add((steps[i].Id, more));
            if (added == null) return;
            _applyingRemote = false;
            SendWorld(EvObjective, w =>
            {
                w.Write(condition == GateOpened ? Il2Cpp.ReadString(gate) ?? "" : "");
                w.Write((byte)added.Count);
                foreach (var (id, add) in added) { w.Write(id); w.Write(add); }
            });
        }
        catch (Exception e) { Log.Error("objective hook", e); }
        finally { _applyingRemote = replayed; }
    }

    /// <summary>Every second: an objective whose key was taken or whose gate was opened before (in a world saved with version
    /// 1.0.0, or by a player whose message got lost) is done. Neither can be done a second time.</summary>
    private static void ObjectivesTick(float now)
    {
        if (_propDamage > 0 && now >= _nextPropSend) SendPropDamage(false, now);
        if (_net == null || now < _nextObjectiveCheck) return;
        _nextObjectiveCheck = now + 1;
        var service = Tutorial();
        var run = service == 0 ? 0 : *(nint*)(service + _tutorialRunOff);
        var step = run == 0 ? 0 : Il2Cpp.Invoke(_currentStep, run);
        if (step == 0) return;
        int condition = *(int*)(step + _stepConditionOff);
        if (condition is FieldKeyTaken or PlaceKeyTaken)
            foreach (var pillar in ObjectiveObjects(step, _pillarClass)) { if (Flag(_pillarIsCollected, pillar)) Il2Cpp.Invoke(_keyReport, service, pillar); }
        else if (condition == GateOpened)
            foreach (var gate in ObjectiveObjects(step, _gateClass))
            {
                if (Flag(_gateIsUnlocked, gate)) Il2Cpp.Invoke(_gateReport, service, gate);
                if (Il2Cpp.Invoke(_currentStep, run) != step) break; // one gate for one objective
            }
    }

    private static readonly List<nint> _objectiveObjects = new(); // handles
    private static nint _objectiveObjectsFor;

    /// <summary>The world's key pillars or gates. A world keeps those it has, so the scene is searched once for each objective
    /// and not every second.</summary>
    private static List<nint> ObjectiveObjects(nint step, nint klass)
    {
        var known = _objectiveObjects.ConvertAll(Il2Cpp.Target);
        if (step == _objectiveObjectsFor && known.Count > 0 && known.TrueForAll(Unity.Alive)) return known;
        _objectiveObjects.ForEach(Il2Cpp.Free);
        _objectiveObjects.Clear();
        _objectiveObjectsFor = step;
        var found = FindAll(klass);
        foreach (var o in found) _objectiveObjects.Add(Il2Cpp.Pin(o));
        return found;
    }

    // ---------------------------------------------------------------- things there once for everyone

    /// <summary>These are few and each has a name of its own in the world. Most have no WorldSaveId: asking for it throws.</summary>
    private static string ObjectName(nint component) => Il2Cpp.ReadString(Il2Cpp.Invoke(_objectGetName, component)) ?? "";

    private static nint FindNamed(nint klass, string name, string what)
    {
        var o = FindAll(klass).FirstOrDefault(x => ObjectName(x) == name);
        if (o == 0) Log.Warn($"{what} '{name}' not found");
        return o;
    }

    [UnmanagedCallersOnly]
    private static void CollectHook(nint self, nint method) => TakeOnce(self, _collectedOff, _collectOrig, method, false);

    [UnmanagedCallersOnly]
    private static void ToolTakeHook(nint self, nint method) => TakeOnce(self, _toolTakenOff, _toolTakeOrig, method, true);

    private static void TakeOnce(nint self, int takenOff, nint orig, nint method, bool tool)
    {
        bool before = *(byte*)(self + takenOff) != 0;
        ((delegate* unmanaged<nint, nint, void>)orig)(self, method);
        try { if (!before && *(byte*)(self + takenOff) != 0) SendWorld(EvPickedUp, w => { w.Write(tool); w.Write(ObjectName(self)); }); }
        catch (Exception e) { Log.Error("pickup hook", e); }
    }

    [UnmanagedCallersOnly]
    private static void ZoneUnlockHook(nint self, float delay, nint method)
    {
        bool before = *(byte*)(self + _zoneUnlockedOff) != 0;
        ((delegate* unmanaged<nint, float, nint, void>)_zoneUnlockOrig)(self, delay, method);
        try { if (!before && *(byte*)(self + _zoneUnlockedOff) != 0) SendWorld(EvZoneUnlocked, w => { w.Write(ObjectName(self)); w.Write(delay); }); }
        catch (Exception e) { Log.Error("Zone hook", e); }
    }

    /// <summary>Returns how much it took from the carrot. Its coins go through Inventory.EarnCoins, which shares them.</summary>
    [UnmanagedCallersOnly]
    private static float PropPullHook(nint self, float damage, nint inventory, nint method)
    {
        float took = ((delegate* unmanaged<nint, float, nint, nint, float>)_propPullOrig)(self, damage, inventory, method);
        try
        {
            if (took <= 0 || _net == null || _applyingRemote) return took;
            if (_prop == 0 || Il2Cpp.Target(_prop) != self)
            {
                if (_prop != 0) Il2Cpp.Free(_prop);
                (_prop, _propDamage) = (Il2Cpp.Pin(self), 0);
            }
            _propDamage += took;
            if (*(byte*)(self + _propHarvestedOff) != 0) SendPropDamage(true, Unity.RealTime);
        }
        catch (Exception e) { Log.Error("PullableProp hook", e); }
        return took;
    }

    private static void SendPropDamage(bool harvested, float now)
    {
        var prop = _prop == 0 ? 0 : Il2Cpp.Target(_prop);
        float damage = _propDamage;
        (_propDamage, _nextPropSend) = (0, now + 0.2f);
        if (Unity.Alive(prop)) SendWorld(EvPropPulled, w => { w.Write(ObjectName(prop)); w.Write(damage); w.Write(harvested); });
    }

    /// <summary>The lever puts back the carrots that nobody has. A game only knows what its own player carries, and the others'
    /// carrots would grow again: only while nobody else is here. Who joins later gets the world as the lever left it.</summary>
    [UnmanagedCallersOnly]
    private static void LeverHook(nint self, nint data, nint method)
    {
        try
        {
            if (_net is { } net && (net.IsHost ? net.Peers.Values.Any(p => p.EndPoint != null) : net.Connected))
            {
                Chat.Notice(Tr("This lever only works while the host plays alone."));
                return;
            }
        }
        catch (Exception e) { Log.Error("ReplantLever hook", e); }
        ((delegate* unmanaged<nint, nint, nint, void>)_leverOrig)(self, data, method);
    }

    // ---------------------------------------------------------------- the others'

    private static bool ApplyObjectiveEvent(Ev kind, BinaryReader r)
    {
        switch (kind)
        {
            case EvObjective:
            {
                var gate = r.ReadString();
                var added = new List<(string, int)>();
                for (int n = r.ReadByte(); n > 0; n--) added.Add((r.ReadString(), r.ReadInt32()));
                var service = Tutorial();
                if (service != 0 && *(nint*)(service + _tutorialRunOff) is not 0 and var run) AddToSteps(run, added, gate);
                return true;
            }
            case EvPickedUp:
            {
                bool tool = r.ReadBoolean(); // the tool itself comes as ToolUnlocked
                var it = FindNamed(tool ? _toolPickupClass : _collectableClass, r.ReadString(), tool ? "tool to pick up" : "collectable");
                if (it != 0 && *(byte*)(it + (tool ? _toolTakenOff : _collectedOff)) == 0) Il2Cpp.Invoke(tool ? _toolHide : _collect, it);
                return true;
            }
            case EvZoneUnlocked:
            {
                var zone = FindNamed(_zoneClass, r.ReadString(), "zone");
                float delay = r.ReadSingle();
                if (zone != 0 && *(byte*)(zone + _zoneUnlockedOff) == 0) Il2Cpp.Invoke(_zoneUnlock, zone, (nint)(&delay));
                return true;
            }
            case EvPropPulled:
            {
                var prop = FindNamed(_propClass, r.ReadString(), "giant carrot");
                float damage = r.ReadSingle();
                bool harvested = r.ReadBoolean();
                if (prop == 0 || !(damage >= 0) || *(byte*)(prop + _propHarvestedOff) != 0) return true;
                if (harvested)
                {
                    var save = Il2Cpp.New(_propSaveClass);
                    *(byte*)(save + _propSaveHarvestedOff) = 1;
                    Il2Cpp.Invoke(_propRestore, prop, save);
                    return true;
                }
                byte atOnce = 0;
                Il2Cpp.Invoke(_propStay, prop);
                // The one whose pull takes the last of it gets it out.
                *(float*)(prop + _propHealthOff) = MathF.Max(MathF.Min(0.01f, *(float*)(prop + _propHealthOff)), *(float*)(prop + _propHealthOff) - damage);
                *(float*)(prop + _propWaitOff) = MathF.Max(0, *(float*)(prop + _propDelayOff));
                Il2Cpp.Invoke(_propPlace, prop, (nint)(&atOnce));
                return true;
            }
        }
        return false;
    }

    // ---------------------------------------------------------------- tests

    private static readonly (string Kind, Func<nint> Klass)[] OnceKinds =
        [("collectable", () => _collectableClass), ("toolpickup", () => _toolPickupClass), ("zone", () => _zoneClass), ("prop", () => _propClass)];

    private static bool? HandleObjectiveCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        switch (cmd)
        {
            case "objectives": // how far the steps are, and everything there once for everyone
            {
                var service = Tutorial();
                var run = service == 0 ? 0 : *(nint*)(service + _tutorialRunOff);
                var step = run == 0 ? 0 : Il2Cpp.Invoke(_currentStep, run);
                w.WriteString("current", step == 0 ? "" : Il2Cpp.ReadString(*(nint*)(step + _stepIdOff)));
                w.WriteStartObject("steps");
                if (run != 0) foreach (var c in StepCounts(run)) w.WriteNumber(c.Id, c.Count);
                w.WriteEndObject();
                foreach (var (kind, klass) in OnceKinds)
                {
                    w.WriteStartObject(kind);
                    foreach (var o in FindAll(klass()))
                        w.WriteNumber(ObjectName(o), kind == "prop" ? *(byte*)(o + _propHarvestedOff) != 0 ? 0 : MathF.Round(*(float*)(o + _propHealthOff), 1)
                            : *(byte*)(o + (kind == "zone" ? _zoneUnlockedOff : kind == "toolpickup" ? _toolTakenOff : _collectedOff)));
                    w.WriteEndObject();
                }
                return true;
            }
            case "objective_report": // {"condition":0,"amount":2}: as when this player picks carrots
            {
                var service = Tutorial();
                var run = service == 0 ? 0 : *(nint*)(service + _tutorialRunOff);
                if (run == 0) { w.WriteString("error", "no objectives"); return false; }
                int condition = req.GetProperty("condition").GetInt32(), amount = req.GetProperty("amount").GetInt32();
                Il2Cpp.Invoke(_report, run, (nint)(&condition), (nint)(&amount), 0, 0);
                return true;
            }
            case "once_use": // {"kind":"collectable|toolpickup|zone|prop","id":"...","damage":100}: what a player does to it
            {
                var kind = req.GetProperty("kind").GetString();
                var id = req.GetProperty("id").GetString() ?? "";
                var o = FindNamed(OnceKinds.First(k => k.Kind == kind).Klass(), id, kind ?? "");
                if (o == 0) { w.WriteString("error", $"no {kind} '{id}'"); return false; }
                float number = req.TryGetProperty("damage", out var d) ? d.GetSingle() : 0;
                if (kind == "zone") Il2Cpp.Invoke(_zoneUnlock, o, (nint)(&number));
                else if (kind == "prop") Il2Cpp.Invoke(_propPull, o, (nint)(&number), Inventory());
                else Il2Cpp.Invoke(kind == "toolpickup" ? _toolTake : _collect, o);
                return true;
            }
        }
        return null;
    }
}
