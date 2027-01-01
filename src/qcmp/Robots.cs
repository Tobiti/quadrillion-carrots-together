using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Robots. The host runs every robot's AI; what they do to the world (digging, picking up and selling boxes, coins)
/// already syncs through the carrot, box and sale events. The host streams each working robot's pose, animator
/// states and which carried-box props are showing; clients turn that robot's own AI and navigation off and follow.
/// Buying a robot is an event, so anyone can buy one. The game's E-key purchase doesn't go through a call to
/// Robot.Purchase we can hook (it's compiled into Robot.Interact), so that one is hooked too: the others must hear of it
/// in the frame it is paid in (Twice.cs). Any other way is found by watching every robot's purchased flag.
/// Anyone can carry a robot. A client that picks one up runs it itself while carrying it and streams its pose; the host
/// (and everyone else) follows that player until the robot is put down, then the host takes over again from there.
/// Whether a robot with a propeller flies comes with its pose; its blades, hovering and sound are each game's own.
/// </summary>
internal static unsafe partial class Sync
{
    private const byte Nobody = 255;

    private sealed class Puppet
    {
        public nint Handle;
        public bool Puppeted;
        public Vec3 Target; public Quat TargetRot; public bool HasTarget; public float TargetAt;
        public int[] AnimHash = new int[2];
        public uint Props;
        public byte CarriedBy = Nobody;   // a client carrying it (it drives the robot meanwhile)
        public float ReleaseAt;           // carrier: when to hand the put-down robot back to the host
        // Whoever drives it: what it looked like in the last packet, and when that went out and last was something new.
        public Vec3 SentPos; public Quat SentRot; public RobotLook SentLook;
        public float SentAt = -10f, ChangedAt = -10f, SentLookAt = -10f, LookChangedAt = -10f;
    }

    private static readonly Dictionary<uint, Puppet> RobotsByKey = new(); // kept: RobotTable makes it anew once the robots are others
    private static readonly Dictionary<nint, Puppet> PuppetByPtr = new(); // kept: with RobotsByKey
    private static nint _robotTryCarryOrig, _agentGetEnabled;
    private static int _robotAngryOff;
    public static int PuppetCarriesAllowed, PuppetCarriesRefused;
    private static nint _robotUpdateOrig, _robotLateUpdateOrig, _robotPurchaseOrig, _robotInteractOrig, _robotBlastOrig, _robotPurchase, _animGetState, _animPlay,
        _behaviourSetEnabled, _goActiveSelf;
    private static int _robotAnimatorOff, _robotAgentOff, _robotFakeBoxesOff, _robotFakeInHandsOff, _robotCarriedOff;
    public static int RobotCarriesSent, RobotReleasesSent;
    private static float _nextRobotStream, _nextRobotIndex;
    public static long RobotPosesApplied, RobotPosesSent;
    /// <summary>A robot that stands still is sent at the full rate for this long, as a packet may get lost or be overtaken by
    /// an older one, and then once a second. The same goes for what one that moves looks like.</summary>
    private const float RobotSettles = 0.5f;

    private const uint Flying = 1u << 31; // in the props a robot shows
    private static nint _robotStartFlight, _robotStopFlight, _robotSpringWeights, _robotPresent, _robotAudio;
    private static int _robotFlyingOff, _robotTakingOffOff, _robotHasPropOff;
    private static float _frame; // kept: the length of this frame

    private static void InitRobots()
    {
        _robotStartFlight = Il2Cpp.Method(_robotClass, "StartPropellerFlight", 1);
        _robotStopFlight = Il2Cpp.Method(_robotClass, "StopPropellerFlight", 0);
        _robotSpringWeights = Il2Cpp.Method(_robotClass, "SetFlightSpringWeights", 1);
        _robotPresent = Il2Cpp.Method(_robotClass, "UpdateCollectorPresentation", 1);
        _robotAudio = Il2Cpp.Method(_robotClass, "UpdateRobotAudio", 1);
        _robotFlyingOff = Il2Cpp.FieldOffset(_robotClass, "_propellerFlying");
        _robotTakingOffOff = Il2Cpp.FieldOffset(_robotClass, "_takingOff");
        _robotHasPropOff = Il2Cpp.FieldOffset(_robotClass, "_hasPropeller");
        _robotAnimatorOff = Il2Cpp.FieldOffset(_robotClass, "Animator");
        _robotAgentOff = Il2Cpp.FieldOffset(_robotClass, "Agent");
        _robotFakeBoxesOff = Il2Cpp.FieldOffset(_robotClass, "FakeBoxes");
        _robotFakeInHandsOff = Il2Cpp.FieldOffset(_robotClass, "FakeInHandsBox");
        _robotCarriedOff = Il2Cpp.FieldOffset(_robotClass, "<IsCarried>k__BackingField");
        var animator = Il2Cpp.Class("UnityEngine.AnimationModule", "UnityEngine", "Animator");
        _animGetState = Il2Cpp.Method(animator, "GetCurrentAnimatorStateInfo", 1);
        _animLayerCount = Il2Cpp.Method(animator, "get_layerCount", 0);
        _animPlay = Il2Cpp.Method(animator, "Play", "System.Int32", "System.Int32", "System.Single");
        _behaviourSetEnabled = Il2Cpp.Method(Il2Cpp.Class("UnityEngine.CoreModule", "UnityEngine", "Behaviour"), "set_enabled", 1);
        _goActiveSelf = Il2Cpp.Method(Il2Cpp.Class("UnityEngine.CoreModule", "UnityEngine", "GameObject"), "get_activeSelf", 0);
        _robotPurchase = Il2Cpp.Method(_robotClass, "Purchase", 0);
        _robotUpdateOrig = Hooks.Install(Il2Cpp.Method(_robotClass, "Update", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&RobotUpdateHook, "Robot.Update");
        _robotLateUpdateOrig = Hooks.Install(Il2Cpp.Method(_robotClass, "LateUpdate", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&RobotLateUpdateHook, "Robot.LateUpdate");
        _robotAngryOff = Il2Cpp.FieldOffset(_robotClass, "<IsAngry>k__BackingField");
        _agentGetEnabled = Il2Cpp.Method(Il2Cpp.Class("UnityEngine.CoreModule", "UnityEngine", "Behaviour"), "get_enabled", 0);
        // The game's on-screen messages (why a robot can't be put down, etc.), kept for the logs and tests.
        var smart = Il2Cpp.Class("TryMyGames.Common", "TryMyGames.Common", "SmartString");
        _smartToString = Il2Cpp.Method(smart, "op_Implicit", "TryMyGames.Common.SmartString");
        _showMessageOrig = Hooks.Install(Il2Cpp.Method(Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots.UI", "UIService"), "ShowMessage", 3),
            (nint)(delegate* unmanaged<nint, nint, int, int, nint, void>)&ShowMessageHook, "UIService.ShowMessage");
        _robotTryCarryOrig = Hooks.Install(Il2Cpp.Method(_robotClass, "TryCarry", 1),
            (nint)(delegate* unmanaged<nint, nint, nint, byte>)&RobotTryCarryHook, "Robot.TryCarry");
        _robotPurchaseOrig = Hooks.Install(_robotPurchase,
            (nint)(delegate* unmanaged<nint, nint, void>)&RobotPurchaseHook, "Robot.Purchase");
        _robotInteractOrig = Hooks.Install(Il2Cpp.Method(_robotClass, "Interact", 1),
            (nint)(delegate* unmanaged<nint, nint, nint, void>)&RobotInteractHook, "Robot.Interact");
        _robotBlastOrig = Hooks.Install(Il2Cpp.Method(_robotClass, "KnockAway", 1), (nint)(delegate* unmanaged<nint, Vec3*, nint, void>)&RobotBlastHook, "Robot knocked away");
    }

    private static bool IsPuppet(nint robot) => PuppetByPtr.TryGetValue(robot, out var p) && p.Puppeted;

    [UnmanagedCallersOnly]
    private static void RobotUpdateHook(nint self, nint method)
    {
        if (IsPuppet(self)) return; // the host drives this robot
        ((delegate* unmanaged<nint, nint, void>)_robotUpdateOrig)(self, method);
    }

    /// <summary>A robot the host runs goes where the host says, whatever hits it here.</summary>
    [UnmanagedCallersOnly]
    private static void RobotBlastHook(nint self, Vec3* force, nint method)
    {
        if (!IsPuppet(self)) ((delegate* unmanaged<nint, Vec3*, nint, void>)_robotBlastOrig)(self, force, method);
    }

    [UnmanagedCallersOnly]
    private static void RobotLateUpdateHook(nint self, nint method)
    {
        if (!IsPuppet(self)) { ((delegate* unmanaged<nint, nint, void>)_robotLateUpdateOrig)(self, method); return; }
        if (*(byte*)(self + _robotFlyingOff) == 0) return;
        try
        {
            *(byte*)(self + _robotTakingOffOff) = 0; // it rises with the pose we get; while this is set the blades wait for a take-off
            float dt = _frame, speed = 0;
            Il2Cpp.Invoke(_robotPresent, self, (nint)(&dt));
            Il2Cpp.Invoke(_robotAudio, self, (nint)(&speed));
        }
        catch (Exception e) { LogOnceSync("robot flight", e); }
    }

    /// <summary>A robot we only follow flies, or doesn't, as it does where it is run.</summary>
    private static void FollowFlight(nint robot, bool flying)
    {
        if (*(byte*)(robot + _robotHasPropOff) == 0 || *(byte*)(robot + _robotFlyingOff) != 0 == flying) return;
        if (flying)
        {
            byte on = 1;
            Il2Cpp.Invoke(_robotSpringWeights, robot, (nint)(&on));
            *(byte*)(robot + _robotFlyingOff) = 1;
        }
        else Il2Cpp.Invoke(_robotStopFlight, robot);
    }

    /// <summary>Runs a robot again that another player did, from where it is. One with a propeller takes off anew, as
    /// the game has it do.</summary>
    private static void RunAgain(nint robot)
    {
        if (*(byte*)(robot + _robotHasPropOff) != 0)
        {
            byte no = 0; // not already up there
            Il2Cpp.Invoke(_robotStopFlight, robot);
            Il2Cpp.Invoke(_robotStartFlight, robot, (nint)(&no));
            if (*(byte*)(robot + _robotFlyingOff) != 0) return;
        }
        SetAgent(robot, true);
    }

    /// <summary>
    /// A robot this game only follows (the host runs it) has its navigation off and its own AI frozen in whatever it
    /// was doing when it became a puppet, and Robot.TryCarry refuses a robot that can't navigate, is asleep or angry,
    /// or is picking up or selling a box. So a client could never lift one. For the attempt, the puppet looks like
    /// an idle, awake robot on the navmesh; if the pickup works this player runs it from now on (CarryTick tells the
    /// others), and if it doesn't, everything goes back as it was.
    /// </summary>
    private static nint _showMessageOrig, _smartToString;
    public static string LastUiMessage = ""; // kept: for the tests

    [UnmanagedCallersOnly]
    private static void ShowMessageHook(nint self, nint message, int type, int audio, nint method)
    {
        try
        {
            var text = Il2Cpp.ReadString(Il2Cpp.Invoke(_smartToString, 0, message)) ?? "";
            LastUiMessage = text;
            Log.Info($"game message: {text}");
        }
        catch (Exception e) { LogOnceSync("ShowMessage", e); }
        ((delegate* unmanaged<nint, nint, int, int, nint, void>)_showMessageOrig)(self, message, type, audio, method);
    }

    [UnmanagedCallersOnly]
    private static byte RobotTryCarryHook(nint self, nint carryPoint, nint method)
    {
        if (!IsPuppet(self)) return ((delegate* unmanaged<nint, nint, nint, byte>)_robotTryCarryOrig)(self, carryPoint, method);
        if (PuppetByPtr.TryGetValue(self, out var held) && held.CarriedBy != Nobody && held.CarriedBy != MyId) return 0; // someone else has it
        nint machine = 0, state = 0;
        byte sleeping = 0, angry = 0;
        bool agentWasOn = true;
        try
        {
            machine = *(nint*)(self + _robotMachineOff);
            if (machine != 0) { state = *(nint*)(machine + _machineCurrentOff); *(nint*)(machine + _machineCurrentOff) = 0; }
            sleeping = *(byte*)(self + _robotSleepingOff); *(byte*)(self + _robotSleepingOff) = 0;
            angry = *(byte*)(self + _robotAngryOff); *(byte*)(self + _robotAngryOff) = 0;
            var agent = *(nint*)(self + _robotAgentOff);
            agentWasOn = agent == 0 || !Unity.Alive(agent) || Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_agentGetEnabled, agent)) != 0;
            if (!agentWasOn) SetAgent(self, true);
        }
        catch (Exception e) { Log.Error("Robot.TryCarry pre", e); }
        byte ok = ((delegate* unmanaged<nint, nint, nint, byte>)_robotTryCarryOrig)(self, carryPoint, method);
        try
        {
            if (ok != 0)
            {
                PuppetCarriesAllowed++;
                Log.Info($"robot {RobotId(self)}: picked up here while the host runs it");
            }
            else
            {
                if (machine != 0 && *(nint*)(machine + _machineCurrentOff) == 0) Il2Cpp.SetRef(machine, _machineCurrentOff, state);
                *(byte*)(self + _robotSleepingOff) = sleeping;
                *(byte*)(self + _robotAngryOff) = angry;
                if (!agentWasOn) SetAgent(self, false);
                PuppetCarriesRefused++;
                Log.Info($"robot {RobotId(self)}: the game still refused the pickup");
            }
        }
        catch (Exception e) { Log.Error("Robot.TryCarry post", e); }
        return ok;
    }

    [UnmanagedCallersOnly]
    private static void RobotPurchaseHook(nint self, nint method)
    {
        bool before = true;
        try { before = *(byte*)(self + _robotPurchasedOff) != 0; } catch (Exception e) { Log.Error("Robot.Purchase pre", e); }
        ((delegate* unmanaged<nint, nint, void>)_robotPurchaseOrig)(self, method);
        try
        {
            if (!before && *(byte*)(self + _robotPurchasedOff) != 0) AnnouncePurchase(self, "Robot.Purchase");
        }
        catch (Exception e) { Log.Error("Robot.Purchase hook", e); }
    }

    [UnmanagedCallersOnly]
    private static void RobotInteractHook(nint self, nint data, nint method) =>
        AroundInteract("Robot.Interact", _robotInteractOrig, self, data, method, s => *(byte*)(s + _robotPurchasedOff), (s, _, bought) =>
        {
            if (bought != 0) AnnouncePurchase(s, "Robot.Interact");
        });

    // Robots known to be bought (by key), so each purchase is sent once, and never back to where it came from.
    private static readonly HashSet<uint> _robotsBought = new(); // kept: with RobotsByKey
    private static bool _robotsSeeded; // kept: with RobotsByKey
    private static float _nextPurchaseScan;
    public static int RobotPurchasesSent;

    private static void AnnouncePurchase(nint robot, string how)
    {
        var id = RobotId(robot);
        if (id.Length == 0 || !_robotsBought.Add(Fnv32(id)) || _applyingRemote) return;
        SendWorld(Ev.RobotPurchased, w => w.Write(id));
        RobotPurchasesSent++;
        Log.Info($"robot {id} bought here ({how}): telling the others");
    }

    /// <summary>Twice a second: any robot that turned purchased since the last look was bought here.</summary>
    private static void ScanPurchases(Dictionary<uint, Puppet> table)
    {
        foreach (var (key, p) in table)
        {
            var r = Il2Cpp.Target(p.Handle);
            if (!Unity.Alive(r) || *(byte*)(r + _robotPurchasedOff) == 0 || _robotsBought.Contains(key)) continue;
            if (_robotsSeeded) AnnouncePurchase(r, "purchased flag");
            else _robotsBought.Add(key); // bought before we looked (the saved world): nothing to tell
        }
        _robotsSeeded = true;
    }

    private static uint Fnv32(ReadOnlySpan<char> s)
    {
        uint h = 2166136261;
        foreach (var ch in s) { h ^= ch; h *= 16777619; }
        return h;
    }

    /// <summary>Robots by a hash of their save id, rebuilt when a robot was destroyed (scene change). Not before the world is
    /// loaded: robots that come with the save, not with the scene, would be missing for good.</summary>
    private static Dictionary<uint, Puppet> RobotTable()
    {
        bool stale = RobotsByKey.Count == 0 || RobotsByKey.Values.Any(p => !Unity.Alive(Il2Cpp.Target(p.Handle)));
        if (stale && Unity.RealTime >= _nextRobotIndex && !WorldBusy())
        {
            _nextRobotIndex = Unity.RealTime + 2f;
            foreach (var p in RobotsByKey.Values) Il2Cpp.Free(p.Handle);
            RobotsByKey.Clear();
            PuppetByPtr.Clear();
            _robotsBought.Clear();
            _robotsSeeded = false; // another world: its bought robots came from the save
            foreach (var r in FindAll(_robotClass))
            {
                var id = RobotId(r);
                if (id.Length == 0) continue;
                var p = new Puppet { Handle = Il2Cpp.Pin(r) };
                RobotsByKey[Fnv32(id)] = p;
                PuppetByPtr[r] = p;
            }
        }
        return RobotsByKey;
    }

    private static (int hash, float time) AnimState(nint animator, int layer)
    {
        var info = Il2Cpp.Invoke(_animGetState, animator, (nint)(&layer));
        var p = (byte*)Il2Cpp.Unbox(info);
        return (*(int*)(p + 8), *(float*)(p + 12));
    }

    private static nint _animLayerCount;
    private static int LayerCount(nint animator) =>
        Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_animLayerCount, animator));

    private static uint PropMask(nint robot)
    {
        uint mask = 0;
        var inHands = *(nint*)(robot + _robotFakeInHandsOff);
        if (inHands != 0 && Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_goActiveSelf, inHands)) != 0) mask |= 1;
        int bit = 1;
        foreach (var go in Il2Cpp.ArraySpan<nint>(*(nint*)(robot + _robotFakeBoxesOff)))
        {
            if (bit >= 31) break;
            if (go != 0 && Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_goActiveSelf, go)) != 0) mask |= 1u << bit;
            bit++;
        }
        if (*(byte*)(robot + _robotFlyingOff) != 0) mask |= Flying;
        return mask;
    }

    private static void ApplyProps(nint robot, uint mask)
    {
        var inHands = *(nint*)(robot + _robotFakeInHandsOff);
        if (inHands != 0) Unity.SetActive(inHands, (mask & 1) != 0);
        int bit = 1;
        foreach (var go in Il2Cpp.ArraySpan<nint>(*(nint*)(robot + _robotFakeBoxesOff)))
        {
            if (bit >= 31) break;
            if (go != 0) Unity.SetActive(go, (mask & (1u << bit)) != 0);
            bit++;
        }
    }

    /// <summary>Everyone: move the robots that someone else runs or carries toward the poses they send. The host, and whoever
    /// carries a robot: stream their own.</summary>
    public static void RobotTick(float dt)
    {
        if (_net == null) return;
        _frame = dt;
        float now = Unity.RealTime;
        var table = RobotTable();
        if (now >= _nextPurchaseScan)
        {
            _nextPurchaseScan = now + 0.5f;
            ScanPurchases(table);
        }
        CarryTick(table, now);
        MovePuppets(table, dt); // every frame, also for those who send: robots that someone else moves go on meanwhile
        if (_net.IsHost || table.Values.Any(p => p.CarriedBy == MyId))
        {
            if (now < _nextRobotStream) return;
            _nextRobotStream = now + 0.1f;
            List<RobotPose>? outgoing = null;
            foreach (var (key, p) in table)
            {
                var r = Il2Cpp.Target(p.Handle);
                if (!Unity.Alive(r) || *(byte*)(r + _robotPurchasedOff) == 0) continue;
                // The host streams the robots nobody else carries; a carrier streams the ones it carries.
                if (_net.IsHost ? p.CarriedBy != Nobody : p.CarriedBy != MyId) continue;
                var t = Unity.ComponentTransform(r);
                var pos = Unity.GetPosition(t); var q = Unity.GetRotation(t);
                var anim = *(nint*)(r + _robotAnimatorOff);
                int layers = anim != 0 ? LayerCount(anim) : 0;
                var (h0, t0) = layers > 0 ? AnimState(anim, 0) : (0, 0f);
                var (h1, t1) = layers > 1 ? AnimState(anim, 1) : (0, 0f);
                uint props = PropMask(r);
                bool newLook = h0 != p.SentLook.Anim0 || h1 != p.SentLook.Anim1 || props != p.SentLook.Props;
                if (newLook) p.LookChangedAt = now;
                if (newLook || Moved(pos, q, p.SentPos, p.SentRot)) p.ChangedAt = now;
                // A newcomer's robots run by themselves until a packet says where they are.
                else if (now - p.ChangedAt > RobotSettles && now - p.SentAt < 1f && now >= _newcomerUntil) continue;
                bool tellLook = now - p.LookChangedAt <= RobotSettles || now - p.SentLookAt >= 1f || now < _newcomerUntil;
                (p.SentPos, p.SentRot, p.SentLook, p.SentAt) = (pos, q, new(h0, t0, h1, t1, props), now);
                if (tellLook) p.SentLookAt = now;
                RobotPosesSent++;
                (outgoing ??= new()).Add(new(key, pos, q, tellLook ? p.SentLook : null));
            }
            if (outgoing == null) return;
            foreach (var packet in Poses.Packets((byte)StreamKind.Robots, outgoing, 20, static (p, w) => p.Write(w))) _net.SendStream(packet);
        }
    }

    private static void MovePuppets(Dictionary<uint, Puppet> table, float dt)
    {
        foreach (var p in table.Values)
        {
            if (!p.Puppeted || !p.HasTarget) continue;
            var r = Il2Cpp.Target(p.Handle);
            if (!Unity.Alive(r)) continue;
            var t = Unity.ComponentTransform(r);
            var cur = Unity.GetPosition(t);
            float k = Math.Min(1f, dt * 12f);
            Unity.SetPosition(t, cur.DistanceTo(p.Target) > 8f ? p.Target : Vec3.Lerp(cur, p.Target, k));
            Unity.SetRotation(t, Nlerp(Unity.GetRotation(t), p.TargetRot, k));
        }
    }

    private static void OnRobotStream(byte origin, BinaryReader r)
    {
        if (_net == null) return;
        int n = r.ReadUInt16();
        var table = RobotTable();
        for (int i = 0; i < n; i++)
        {
            var (key, pos, q, told) = RobotPose.Read(r);
            if (!table.TryGetValue(key, out var p)) continue;
            // Whoever drives the robot right now: the player carrying it, else the host.
            if (origin != (p.CarriedBy != Nobody ? p.CarriedBy : 0) || p.CarriedBy == MyId) continue;
            var robot = Il2Cpp.Target(p.Handle);
            if (!Unity.Alive(robot)) continue;
            if (!p.Puppeted) BecomePuppet(robot, p);
            else if (AgentOn(robot)) SetAgent(robot, false); // fitting a propeller turns it on, and it would hold the robot down
            p.Target = pos; p.TargetRot = q; p.HasTarget = true;
            if (told is { } look) ShowLook(robot, p, look);
            RobotPosesApplied++;
        }
    }

    private static void ShowLook(nint robot, Puppet p, RobotLook look)
    {
        FollowFlight(robot, (look.Props & Flying) != 0);
        var animator = *(nint*)(robot + _robotAnimatorOff);
        if (animator != 0 && Unity.Alive(animator))
            for (int l = 0; l < 2; l++)
            {
                var (h, nt) = l == 0 ? (look.Anim0, look.Time0) : (look.Anim1, look.Time1);
                if (h == 0 || h == p.AnimHash[l] || l >= LayerCount(animator)) continue;
                int layer = l;
                try { Il2Cpp.Invoke(_animPlay, animator, (nint)(&h), (nint)(&layer), (nint)(&nt)); p.AnimHash[l] = h; }
                catch (Exception e) { LogOnceSync("robot anim", e); p.AnimHash[l] = h; }
            }
        if (look.Props != p.Props) { ApplyProps(robot, look.Props); p.Props = look.Props; }
    }

    private static void BecomePuppet(nint robot, Puppet p)
    {
        p.Puppeted = true;
        SetAgent(robot, false);
        _robotsBought.Add(Fnv32(RobotId(robot)));
        if (*(byte*)(robot + _robotPurchasedOff) == 0)
        {
            _applyingRemote = true;
            try { Il2Cpp.Invoke(_robotPurchase, robot); } finally { _applyingRemote = false; }
        }
        Log.Info($"robot {RobotId(robot)} now follows {(p.CarriedBy != Nobody ? $"player {p.CarriedBy}, who carries it" : "the host")}");
    }

    private static bool AgentOn(nint robot) =>
        *(nint*)(robot + _robotAgentOff) is var agent && agent != 0 && Unity.Alive(agent) && Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_agentGetEnabled, agent)) != 0;

    private static void SetAgent(nint robot, bool on)
    {
        var agent = *(nint*)(robot + _robotAgentOff);
        if (agent != 0 && Unity.Alive(agent)) SetEnabled(agent, on);
    }

    /// <summary>Turns a component of the game on or off (UnityEngine.Behaviour.enabled).</summary>
    private static void SetEnabled(nint behaviour, bool on)
    {
        byte b = on ? (byte)1 : (byte)0;
        Il2Cpp.Invoke(_behaviourSetEnabled, behaviour, (nint)(&b));
    }

    /// <summary>Client: notices this player picking a robot up or putting it down (the game's carry code is inlined
    /// into the interaction, so we watch the robot's carried flag).</summary>
    private static void CarryTick(Dictionary<uint, Puppet> table, float now)
    {
        if (_net!.IsHost) return;
        foreach (var (key, p) in table)
        {
            var r = Il2Cpp.Target(p.Handle);
            if (!Unity.Alive(r)) continue;
            bool carried = *(byte*)(r + _robotCarriedOff) != 0;
            if (carried && p.CarriedBy == Nobody)
            {
                p.CarriedBy = MyId;
                p.Puppeted = false;   // our own game moves it while we carry it
                p.HasTarget = false;
                p.ReleaseAt = 0;
                var id = RobotId(r);
                Send(Ev.RobotCarry, w => { w.Write(id); w.Write(MyId); });
                RobotCarriesSent++;
                Log.Info($"robot {id}: picked up here");
            }
            else if (!carried && p.CarriedBy == MyId)
            {
                if (p.ReleaseAt == 0) { p.ReleaseAt = now + 1.5f; continue; } // let the put-down animation finish
                if (now < p.ReleaseAt) continue;
                var id = RobotId(r);
                var t = Unity.ComponentTransform(r);
                var pos = Unity.GetPosition(t); var q = Unity.GetRotation(t);
                SendRobotRelease(r);
                RobotReleasesSent++;
                p.CarriedBy = Nobody;
                p.ReleaseAt = 0;
                p.Target = pos; p.TargetRot = q; p.HasTarget = true;
                BecomePuppet(r, p); // the host drives it again
                Log.Info($"robot {id}: put down here, back to the host");
            }
        }
    }

    private static void SendRobotRelease(nint robot)
    {
        var id = RobotId(robot);
        var t = Unity.ComponentTransform(robot);
        var pos = Unity.GetPosition(t); var q = Unity.GetRotation(t);
        Send(Ev.RobotRelease, w => { w.Write(id); w.WriteVec(pos); w.WriteQuat(q); });
    }

    /// <summary>Another player had this robot first: out of our hands.</summary>
    private static void LoseRobot(nint robot)
    {
        var inv = Inventory();
        int held = Il2Cpp.FieldOffset(_inventoryClass, "<CarriedRobot>k__BackingField");
        if (inv != 0 && *(nint*)(inv + held) == robot) *(nint*)(inv + held) = 0;
        *(byte*)(robot + _robotCarriedOff) = 0;
        Unity.SetParent(Unity.ComponentTransform(robot), 0, true);
        // If the other one has put it down again before the host hears that we lifted it, the host thinks that we still hold it. In any other
        // case this changes nothing there.
        if (_net is { IsHost: false }) SendNews(() => SendRobotRelease(robot));
        Chat.Notice(Tr("Someone else picked up that robot first."));
    }

    private static readonly HashSet<string> _syncLogged = new(); // kept: each error once is enough
    private static void LogOnceSync(string where, Exception e) { if (_syncLogged.Add(where + e.Message)) Log.Error(where, e); }

    private static bool ApplyRobotEvent(byte origin, Ev kind, BinaryReader r)
    {
        if (kind == Ev.RobotCarry || kind == Ev.RobotRelease)
        {
            var rid = r.ReadString();
            var table = RobotTable();
            if (!table.TryGetValue(Fnv32(rid), out var p) || !Unity.Alive(Il2Cpp.Target(p.Handle)))
            {
                Log.Warn($"robot '{rid}' not found");
                return true;
            }
            var bot = Il2Cpp.Target(p.Handle);
            if (kind == Ev.RobotCarry)
            {
                byte by = r.ReadByte();
                bool ours = *(byte*)(bot + _robotCarriedOff) != 0;
                // Lifted by two at once: the lower player id keeps it, in every game. A client that lifts one the host
                // holds hears it from the host.
                if (ours && MyId < by)
                {
                    if (_net!.IsHost) SendFromHost(Ev.RobotCarry, w => { w.Write(rid); w.Write(MyId); });
                    return true;
                }
                if (ours) LoseRobot(bot);
                else if (p.CarriedBy < by) return true;
                p.CarriedBy = by == 0 ? Nobody : by; // the host's own are driven like all the others it runs
                p.HasTarget = false;
                if (!p.Puppeted) BecomePuppet(bot, p); // the host stops running it while someone carries it
                Log.Info($"robot {rid}: carried by player {p.CarriedBy}");
                return true;
            }
            var pos = r.ReadVec();
            var q = r.ReadQuat();
            // Put down by someone who was away, after the host let go of it for them: it has been at work since then, or others carry it.
            if (origin != 0 && p.CarriedBy != origin) return true;
            p.CarriedBy = Nobody;
            var t = Unity.ComponentTransform(bot);
            Unity.SetPosition(t, pos);
            Unity.SetRotation(t, q);
            p.Target = pos; p.TargetRot = q; p.HasTarget = true;
            if (_net!.IsHost)
            {
                p.Puppeted = false; // ours to run again, from where it was put down
                RunAgain(bot);
            }
            Log.Info($"robot {rid}: put down at {pos.X:0.0},{pos.Y:0.0},{pos.Z:0.0}");
            return true;
        }
        if (kind != Ev.RobotPurchased) return false;
        var id = r.ReadString();
        var robot = FindRobot(id);
        if (robot == 0) { Log.Warn($"robot '{id}' not found"); return true; }
        _robotsBought.Add(Fnv32(id));
        if (*(byte*)(robot + _robotPurchasedOff) == 0)
        {
            _applyingRemote = true;
            try { Il2Cpp.Invoke(_robotPurchase, robot); } finally { _applyingRemote = false; }
            Log.Info($"robot {id} bought by another player");
        }
        return true;
    }

    private static void WriteRobotNet(Utf8JsonWriter w)
    {
        w.WriteNumber("robots_puppeted", RobotsByKey.Values.Count(p => p.Puppeted));
        w.WriteNumber("robot_poses_applied", RobotPosesApplied);
        w.WriteNumber("robot_poses_sent", RobotPosesSent);
        w.WriteNumber("robot_purchases_sent", RobotPurchasesSent);
        w.WriteNumber("robot_carries_sent", RobotCarriesSent);
        w.WriteNumber("robot_releases_sent", RobotReleasesSent);
        w.WriteNumber("puppet_carries_allowed", PuppetCarriesAllowed);
        w.WriteNumber("puppet_carries_refused", PuppetCarriesRefused);
        w.WriteNumber("carrot_sales", CarrotSales);
        w.WriteNumber("carrot_sales_blocked", CarrotSalesBlocked);
        w.WriteNumber("explosions_sent", ExplosionsSent);
        w.WriteNumber("explosions_shown", ExplosionsShown);
        w.WriteNumber("explosions_played", ExplosionsPlayed);
        WritePropellers(w);
    }
}
