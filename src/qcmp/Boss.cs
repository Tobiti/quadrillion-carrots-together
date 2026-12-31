using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The December 2026 expansion's boss. The host runs it, against all of us: it goes for one of the players in its arena
/// after the other, and the game's code sees that one as "the player" (PlayerPlace.cs). The others follow what the host
/// streams: where it is, its phase, its animation, its health. What it does to a player happens in that player's own game:
/// the host tells when a shock wave goes off and when an exploding carrot is thrown or summoned, and each game works out
/// whether its player is hit. Hits on the boss go to the host.
/// Every player in the world beyond the first multiplies its health by 1.5 (the host's boss_players can end that earlier):
/// the game's own numbers stay as they are (they are also the carrots of its field, and end up in the save), each hit is
/// divided instead, and the health bar shows the product.
/// The carrots a hit knocks out of it have no id to share them by. They fall in the game of whoever hit it, or, with the
/// host's boss_carrots, in the host's game, which gives them one (Loot.cs).
/// The game's names here are the scrambled ones of build 27552034.
/// shortcut: one boss per world, all this build has; give the stream the boss's save id if a second one appears.
/// </summary>
internal static unsafe partial class Sync
{
    private const Ev EvBossHit = (Ev)54, EvBossWave = (Ev)55, EvBossEffect = (Ev)56, EvBossCarrotOut = (Ev)57, EvBossCarrotEnded = (Ev)58,
        EvBossLoot = (Ev)59, EvBossField = (Ev)34;
    private const byte StreamBoss = 7;
    private const float BossTargetSeconds = 8f, HealthPerPlayer = 1.5f;

    private enum BossPhase { Restrained, Waiting, Fighting, Healing, Defeated, ReturningHome, Stunned, RecoveringFromStun, Awakening, Roaring }
    private enum BossEffect : byte { Impact, Summon, Throw, StompRing, LandingRing, Voice }
    private enum CarrotEnd : byte { Killed, Exploded, Gone }

    private static nint _bossClass, _bossHandle, _bossUpdateOrig, _bossLookOrig, _bossInArena, _bossInArenaOrig, _bossDamageOrig, _bossRaftHitOrig,
        _bossRewardOrig, _bossAnimate, _bossAnimateOrig, _bossFightOrig, _bossRecoverOrig, _bossHealWalkOrig, _bossJumpDownOrig,
        _bossImpact, _bossImpactOrig, _bossSummonFx, _bossSummonFxOrig, _bossThrowFx, _bossThrowFxOrig, _bossVoice, _bossVoiceOrig, _bossIdleVoice,
        _bossWave, _bossWaveOrig, _bossRing, _bossRingOrig, _bossMusic, _bossStop, _bossRoarStep, _bossBeginPhase, _bossBeginRoar, _bossStun, _bossDefeat,
        _bossChains, _bossHide, _bossPoofSound, _bossPushOut, _bossBlocker, _bossCanBeHit, _bossSimpleHit, _playVfx, _robotBlastOrig, _hudBossOrig,
        _throwCarrotOrig, _throwCarrot, _summonCarrotOrig, _summonCarrot, _chaseOrig, _spillFrom, _spillFromOrig, _spillAt, _spillAtOrig, _fieldRemovePulled, _fieldBegun,
        _removePulledOrig, _setFloatOrig, _setFloatDampOrig, _setFloat, _instantiateAt, _particlesPlay, _particlesStop,
        _bossCanWalk, _bossEndFight, _bossLand;
    private static int _bossPhaseOff, _bossHealthOff, _bossMaxHealthOff, _bossDefenseOff, _bossMaxHitOff, _bossHomeOff, _bossRadiusOff, _bossFieldOff,
        _bossAnimatorOff, _bossAgentOff, _bossAudioOff, _bossStompOff, _bossJumpOff, _bossThrowOff, _bossHealingOff, _bossSummonOff, _bossStepOff,
        _bossChainsOff, _bossRewardedOff, _bossDefeatPosOff, _bossPoofOff, _bossHealFxOff, _stompRingOff, _jumpRingOff, _jumpFlyingOff, _throwPrefabOff,
        _summonPrefabOff, _healPullOff, _healPointOff, _wildRobotOff, _toolBossDamageOff, _wsActiveBossOff, _wsCarrotsOff, _wsRespawnOff, _bossFightOff;
    private static int[] _bossVoiceOffs = [];

    // Host: who the boss is after. Client: what the host last said about it.
    private static byte _bossTarget;
    private static float _bossTargetUntil, _nextBossStream, _nextBossLook, _nextBossHit;
    private static int _bossAnim;
    private static readonly Dictionary<int, float> BossParams = [], BossParamsShown = [];
    private static bool _bossFollowed, _bossAirborne;
    private static Vec3 _bossPos, _bossGround; // of the host's; and where it last stood on the ground
    private static Quat _bossRot;
    private static Vec3? _bossLook;
    private static int _bossPlayers = 1;
    private static byte? _bossHitBy; // host: whose hit it is, if what it knocks out falls in that player's game

    private static double _hitSum;
    private static Vec3? _hitPoint;
    private static Vec3 _hitDir;

    private sealed class BossCarrot { public nint Ptr, Handle; public byte Target; }
    private static readonly Dictionary<int, BossCarrot> BossCarrots = [];
    private static int _nextBossCarrot;
    public static long BossHitsSent, BossHitsTaken, BossWavesSent, BossWavesFelt, BossCarrotsOut, BossLootReceived;

    private static void InitBoss()
    {
        const string asm = "Assembly-CSharp", ns = "QuadrillionCarrots", ai = "QuadrillionCarrots.AI";
        var k = _bossClass = Il2Cpp.Class(asm, ai, "BossEncounter");
        _bossPhaseOff = Il2Cpp.FieldOffset(k, "<CurrentPhase>k__BackingField");
        _bossHealthOff = Il2Cpp.FieldOffset(k, "<Health>k__BackingField");
        _bossMaxHealthOff = Il2Cpp.FieldOffset(k, "_maxHealth");
        _bossDefenseOff = Il2Cpp.FieldOffset(k, "_defense");
        _bossMaxHitOff = Il2Cpp.FieldOffset(k, "_maxDamagePerHit");
        _bossHomeOff = Il2Cpp.FieldOffset(k, "_home");
        _bossRadiusOff = Il2Cpp.FieldOffset(k, "_engagementRadius");
        _bossFieldOff = Il2Cpp.FieldOffset(k, "_arenaField");
        _bossAnimatorOff = Il2Cpp.FieldOffset(k, "_animator");
        _bossAgentOff = Il2Cpp.FieldOffset(k, "_agent");
        _bossAudioOff = Il2Cpp.FieldOffset(k, "_bossAudio");
        _bossStompOff = Il2Cpp.FieldOffset(k, "_stomp");
        _bossJumpOff = Il2Cpp.FieldOffset(k, "_jump");
        _bossThrowOff = Il2Cpp.FieldOffset(k, "_throw");
        _bossHealingOff = Il2Cpp.FieldOffset(k, "_healing");
        _bossSummonOff = Il2Cpp.FieldOffset(k, "_summon");
        _bossStepOff = Il2Cpp.FieldOffset(k, "_stepSpeedSquared");
        _bossChainsOff = Il2Cpp.FieldOffset(k, "_restraintsReleased");
        _bossRewardedOff = Il2Cpp.FieldOffset(k, "_rewardReleased");
        _bossDefeatPosOff = Il2Cpp.FieldOffset(k, "_defeatPosition");
        _bossPoofOff = Il2Cpp.FieldOffset(k, "_defeatPoofVfx");
        _bossHealFxOff = Il2Cpp.FieldOffset(k, "_healConfirmedVfx");
        _stompRingOff = Il2Cpp.FieldOffset(Il2Cpp.Class(asm, ai, "BossStompAttack"), "_impactVfx");
        var jump = Il2Cpp.Class(asm, ai, "BossShockwaveAttack");
        _jumpRingOff = Il2Cpp.FieldOffset(jump, "_landingVfx");
        _jumpFlyingOff = Il2Cpp.FieldOffset(jump, "_inFlight");
        _throwPrefabOff = Il2Cpp.FieldOffset(Il2Cpp.Class(asm, ai, "BossExplosiveCarrotAttack"), "_prefab");
        _summonPrefabOff = Il2Cpp.FieldOffset(Il2Cpp.Class(asm, ai, "BossSummonAttack"), "_prefab");
        var healing = Il2Cpp.Class(asm, ai, "BossCarrotHealing");
        _healPullOff = Il2Cpp.FieldOffset(healing, "_pullVfx");
        _healPointOff = Il2Cpp.FieldOffset(healing, "_absorbPoint");
        _wildRobotOff = Il2Cpp.FieldOffset(_wildClass, "_targetRobot");
        _toolBossDamageOff = Il2Cpp.FieldOffset(Il2Cpp.Class(asm, ns, "ToolStats"), "BossDamage");
        _wsActiveBossOff = Il2Cpp.FieldOffset(_worldServiceClass, "<ActiveBoss>k__BackingField");
        _wsCarrotsOff = Il2Cpp.FieldOffset(_worldServiceClass, "<Carrots>k__BackingField");
        _wsRespawnOff = Il2Cpp.FieldOffset(_worldServiceClass, "_respawnCancellation");

        _bossMusic = Il2Cpp.Method(k, "drh", 1);
        _bossRoarStep = Il2Cpp.Method(k, "dpy", 1);
        _bossBeginPhase = Il2Cpp.Method(k, "dpt", 1);
        _bossBeginRoar = Il2Cpp.Method(k, "dpx", 0);
        _bossStun = Il2Cpp.Method(k, "dps", 0);
        _bossDefeat = Il2Cpp.Method(k, "dpp", 0);
        _bossChains = Il2Cpp.Method(k, "doh", 0);
        _bossHide = Il2Cpp.Method(k, "dqm", 0);
        _bossPushOut = Il2Cpp.Method(k, "doa", 1);
        _bossBlocker = Il2Cpp.Method(k, "dnx", 1);
        _bossStop = Il2Cpp.Method(k, "dri", 1); // ends its attacks and the fight's coroutine
        _bossCanWalk = Il2Cpp.Method(k, "dnm", 0); // its agent is on, and on the navmesh
        _bossFightOff = Il2Cpp.FieldOffset(k, "_fight");
        _bossEndFight = Il2Cpp.Method(k, "drg", 1); // stops it, then the boss goes home, or waits where it is
        _bossLand = Il2Cpp.Method(jump, "dth", 2);
        _bossCanBeHit = Il2Cpp.Method(k, "get_CanTakeDamage", 0);
        _bossSimpleHit = Il2Cpp.Method(k, "wa", 1);
        _playVfx = Il2Cpp.Method(_worldServiceClass, "bwi", 3);
        var obj = Il2Cpp.Class("UnityEngine.CoreModule", "UnityEngine", "Object");
        _instantiateAt = Il2Cpp.Method(obj, "Instantiate", "UnityEngine.Object", "UnityEngine.Vector3", "UnityEngine.Quaternion", "UnityEngine.Transform");
        var particles = Il2Cpp.Class("UnityEngine.ParticleSystemModule", "UnityEngine", "ParticleSystem");
        _particlesPlay = Il2Cpp.Method(particles, "Play", 0);
        _particlesStop = Il2Cpp.Method(particles, "Stop", 0);

        _bossUpdateOrig = Hooks.Install(Il2Cpp.Method(k, "Update", 0), (nint)(delegate* unmanaged<nint, nint, void>)&BossUpdateHook, "BossEncounter.Update");
        _bossFightOrig = Hooks.Install(Il2Cpp.Method(Il2Cpp.Nested(k, "<Fight>d__227"), "MoveNext", 0),
            (nint)(delegate* unmanaged<nint, nint, byte>)&BossFightHook, "BossEncounter.Fight");
        _bossRecoverOrig = Hooks.Install(Il2Cpp.Method(Il2Cpp.Nested(k, "<Recover>d__244"), "MoveNext", 0),
            (nint)(delegate* unmanaged<nint, nint, byte>)&BossRecoverHook, "BossEncounter.Recover");
        _bossHealWalkOrig = Hooks.Install(Il2Cpp.Method(Il2Cpp.Nested(k, "<MoveAndHeal>d__243"), "MoveNext", 0),
            (nint)(delegate* unmanaged<nint, nint, byte>)&BossHealWalkHook, "BossEncounter.MoveAndHeal");
        _bossJumpDownOrig = Hooks.Install(Il2Cpp.Method(Il2Cpp.Nested(k, "<JumpDownAndResume>d__254"), "MoveNext", 0),
            (nint)(delegate* unmanaged<nint, nint, byte>)&BossJumpDownHook, "BossEncounter.JumpDownAndResume");
        _bossLookOrig = Hooks.Install(Il2Cpp.Method(k, "dno", 0), (nint)(delegate* unmanaged<MaybeVec3*, nint, nint, MaybeVec3*>)&BossLookHook, "BossEncounter look target");
        _bossInArena = Il2Cpp.Method(k, "dqp", 1);
        _bossInArenaOrig = Hooks.Install(_bossInArena, (nint)(delegate* unmanaged<nint, nint, nint, byte>)&BossInArenaHook, "BossEncounter player in arena");
        _bossDamageOrig = Hooks.Install(Il2Cpp.Method(k, "dpn", 6),
            (nint)(delegate* unmanaged<nint, float, MaybeVec3*, Vec3*, byte, nint, float, nint, float>)&BossDamageHook, "BossEncounter damage");
        _bossRaftHitOrig = Hooks.Install(Il2Cpp.Method(k, "dpl", 3),
            (nint)(delegate* unmanaged<nint, float, nint, Vec3*, nint, float>)&BossRaftHitHook, "BossEncounter raft hit");
        _bossRewardOrig = Hooks.Install(Il2Cpp.Method(k, "dqj", 1), (nint)(delegate* unmanaged<nint, nint, nint, void>)&BossRewardHook, "BossEncounter reward");
        _bossAnimate = Il2Cpp.Method(k, "drd", 2);
        _bossAnimateOrig = Hooks.Install(_bossAnimate, (nint)(delegate* unmanaged<nint, int, float, nint, byte>)&BossAnimateHook, "BossEncounter animation");
        _bossImpact = Il2Cpp.Method(k, "dqr", 3);
        _bossImpactOrig = Hooks.Install(_bossImpact, (nint)(delegate* unmanaged<nint, Vec3*, float, float, nint, void>)&BossImpactHook, "BossEncounter impact");
        _bossSummonFx = Il2Cpp.Method(k, "dqs", 2);
        _bossSummonFxOrig = Hooks.Install(_bossSummonFx, (nint)(delegate* unmanaged<nint, Vec3*, float, nint, void>)&BossSummonFxHook, "BossEncounter summon effect");
        _bossThrowFx = Il2Cpp.Method(k, "dqt", 1);
        _bossThrowFxOrig = Hooks.Install(_bossThrowFx, (nint)(delegate* unmanaged<nint, Vec3*, nint, void>)&BossThrowFxHook, "BossEncounter throw effect");
        var audio = Il2Cpp.Class(asm, ai, "BossEncounterAudio");
        _bossVoiceOffs = [Il2Cpp.FieldOffset(audio, "_throw"), Il2Cpp.FieldOffset(audio, "_summon"), Il2Cpp.FieldOffset(audio, "_heal")];
        _bossIdleVoice = Il2Cpp.Method(audio, "drp", 0);
        _bossPoofSound = Il2Cpp.Method(audio, "dru", 1);
        _bossVoice = Il2Cpp.Method(audio, "Play", 3);
        _bossVoiceOrig = Hooks.Install(_bossVoice, (nint)(delegate* unmanaged<nint, nint, float, byte, nint, void>)&BossVoiceHook, "BossEncounterAudio.Play");
        var waves = Il2Cpp.Class(asm, ai, "cw");
        _bossWave = Il2Cpp.Method(waves, "dsk", 9);
        _bossWaveOrig = Hooks.Install(_bossWave,
            (nint)(delegate* unmanaged<nint, Vec3*, Vec3*, float, float, int, float, float, float, nint, void>)&BossWaveHook, "boss shock wave");
        _bossRing = Il2Cpp.Method(waves, "dsj", 3);
        _bossRingOrig = Hooks.Install(_bossRing, (nint)(delegate* unmanaged<nint, Vec3*, float, nint, void>)&BossRingHook, "boss shock wave ring");
        _throwCarrot = Il2Cpp.Method(_wildClass, "wd", 5);
        _throwCarrotOrig = Hooks.Install(_throwCarrot,
            (nint)(delegate* unmanaged<nint, Vec3*, Vec3*, float, float, int, nint, void>)&ThrowCarrotHook, "ExplosiveCarrot thrown");
        _summonCarrot = Il2Cpp.Method(_wildClass, "wf", 2);
        _summonCarrotOrig = Hooks.Install(_summonCarrot, (nint)(delegate* unmanaged<nint, float, nint, nint, void>)&SummonCarrotHook, "ExplosiveCarrot summoned");
        _chaseOrig = Hooks.Install(Il2Cpp.Method(_wildClass, "wn", 0), (nint)(delegate* unmanaged<MaybeVec3*, nint, nint, MaybeVec3*>)&ChaseHook, "ExplosiveCarrot chase target");
        var carrots = Il2Cpp.Class(asm, ns, "o"); // CarrotManagerCollection
        _spillFrom = Il2Cpp.Method(carrots, "mr", 9);
        _spillFromOrig = Hooks.Install(_spillFrom,
            (nint)(delegate* unmanaged<nint, nint, Vec3*, int, float, float, float, float, float, nint, nint, void>)&SpillFromHook, "carrots spilled from something");
        _spillAt = Il2Cpp.Method(carrots, "uw", 7);
        _spillAtOrig = Hooks.Install(_spillAt,
            (nint)(delegate* unmanaged<nint, Vec3*, Vec3*, int, float, float, float, nint, nint, void>)&SpillAtHook, "carrots spilled at a place");
        _fieldRemovePulled = Il2Cpp.Method(_fieldClass, "RemovePulled", 1);
        _removePulledOrig = Hooks.Install(_fieldRemovePulled, (nint)(delegate* unmanaged<nint, int, nint, void>)&RemovePulledHook, "Field.RemovePulled");
        _fieldBegun = Il2Cpp.Method(_fieldClass, "xg", 0); // RecordDamage: its carrots have started to come out
        _robotBlastOrig = Hooks.Install(Il2Cpp.Method(_robotClass, "ebg", 1), (nint)(delegate* unmanaged<nint, Vec3*, nint, void>)&RobotBlastHook, "Robot knocked away");
        _hudBossOrig = Hooks.Install(Il2Cpp.Method(Il2Cpp.Class(asm, "QuadrillionCarrots.UI", "HUDScreen"), "dej", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&HudBossHook, "HUDScreen boss health");
        var animator = Il2Cpp.Class("UnityEngine.AnimationModule", "UnityEngine", "Animator");
        _setFloat = Il2Cpp.Method(animator, "SetFloat", "System.Int32", "System.Single");
        _setFloatOrig = Hooks.Install(_setFloat, (nint)(delegate* unmanaged<nint, int, float, nint, void>)&SetFloatHook, "Animator.SetFloat");
        _setFloatDampOrig = Hooks.Install(Il2Cpp.Method(animator, "SetFloat", "System.Int32", "System.Single", "System.Single", "System.Single"),
            (nint)(delegate* unmanaged<nint, int, float, float, float, nint, void>)&SetFloatDampHook, "Animator.SetFloat (damped)");
    }

    /// <summary>System.Nullable&lt;Vector3&gt; as the game lays it out.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MaybeVec3
    {
        public int Has; // a bool, padded
        public Vec3 Value;
        public static MaybeVec3 Of(Vec3? v) => new() { Has = v == null ? 0 : 1, Value = v ?? default };
        public readonly Vec3? Get() => (Has & 0xFF) == 0 ? null : Value;
    }

    // ---------------------------------------------------------------- lookups

    private static nint Boss()
    {
        var b = Il2Cpp.Target(_bossHandle);
        if (b != 0 && Unity.Alive(b)) return b;
        if (_bossHandle != 0) { Il2Cpp.Free(_bossHandle); _bossHandle = 0; }
        if (Unity.RealTime < _nextBossLook) return 0;
        _nextBossLook = Unity.RealTime + 5f;
        b = FindAll(_bossClass).FirstOrDefault();
        if (b != 0) _bossHandle = Il2Cpp.Pin(b);
        return b;
    }

    private static BossPhase PhaseOf(nint boss) => (BossPhase)(*(int*)(boss + _bossPhaseOff));

    /// <summary>The host runs the boss; we follow.</summary>
    private static bool BossIsRemote => _net is { IsHost: false, Connected: true } && InHostsWorld;

    /// <summary>1.5 for each player after the first, one after the other: 1, 1.5, 2.25, 3.375, 5.06...</summary>
    internal static double BossScale(int players)
    {
        double scale = 1;
        for (int i = 1; i < players; i++) scale *= HealthPerPlayer;
        return scale;
    }

    /// <summary>Host: how many players its health counts, with this many others in the world. They go by the number the host
    /// sends, so all have the same health.</summary>
    private static int BossPlayers(int others) => Math.Min(1 + others, Tweaks.BossPlayers);

    private static double BossScaleNow() => BossScale(_net == null ? 1 : _net.IsHost ? BossPlayers(OtherPlayers().Count) : _net.Connected ? _bossPlayers : 1);

    /// <summary>Alone again: the boss is this game's own.</summary>
    private static void ReleaseBoss()
    {
        foreach (var c in BossCarrots.Values) Il2Cpp.Free(c.Handle);
        BossCarrots.Clear();
        if (_bossFollowed && Boss() is not 0 and var boss)
        {
            LandBoss(boss);
            SetBossAgent(boss, true);
            // The fight ran in the host's game. Without one of its own the game would let the boss stand there until its player
            // comes to the arena; on its way home it goes on by itself, or fights the player who is there.
            byte home = 1;
            if (PhaseOf(boss) is BossPhase.Fighting or BossPhase.Healing) Il2Cpp.Invoke(_bossEndFight, boss, (nint)(&home));
        }
        _bossFollowed = _bossAirborne = false;
    }

    /// <summary>Client: out of the air to where the host's boss last stood, as the game does with a jump it breaks off.</summary>
    private static void LandBoss(nint boss)
    {
        var at = _bossGround;
        Il2Cpp.Invoke(_bossLand, *(nint*)(boss + _bossJumpOff), boss, (nint)(&at));
    }

    private static void ForgetBoss()
    {
        Il2Cpp.Free(_bossHandle);
        _bossHandle = 0;
        foreach (var c in BossCarrots.Values) Il2Cpp.Free(c.Handle);
        BossCarrots.Clear();
        BossParams.Clear();
        BossParamsShown.Clear();
        _bossAnim = 0;
        _bossFollowed = _bossAirborne = false;
        _bossLook = null;
        _hitSum = 0;
        _nextBossLook = 0;
    }

    // ---------------------------------------------------------------- the host's boss and its target

    private static int _bossTargetFrame = -1;
    private static Vec3? _bossTargetPos;

    /// <summary>The players in the boss's arena: the host's own (unless on their way back from a fall) and the others.</summary>
    private static List<(byte id, Vec3 pos)> InBossArena(nint boss)
    {
        var home = *(Vec3*)(boss + _bossHomeOff);
        float radius = *(float*)(boss + _bossRadiusOff);
        var res = OtherPlayers().Where(o => o.pos.DistanceTo(home) < radius).ToList();
        if (Mod.LivePlayer() is not 0 and var me && !Respawning() && PlayerPosition(me) is var at && at.DistanceTo(home) < radius) res.Add((_net!.MyId, at));
        return res;
    }

    private static bool Respawning() => Il2Cpp.Invoke(_gameGetWorld, 0) is not 0 and var world && *(nint*)(world + _wsRespawnOff) != 0;

    /// <summary>Host: where the player the boss is after stands, null for the host's own. It takes one of those in its
    /// arena after the other.</summary>
    private static Vec3? BossTarget()
    {
        if (_net is not { IsHost: true } || OtherPlayers().Count == 0) return null;
        int frame = Unity.FrameCount;
        if (frame == _bossTargetFrame) return _bossTargetPos;
        _bossTargetFrame = frame;
        _bossTargetPos = null;
        var boss = Boss();
        if (boss == 0) return null;
        var was = PlayerSeemsAt;
        PlayerSeemsAt = null;
        var there = InBossArena(boss);
        PlayerSeemsAt = was;
        if (there.Count == 0) return null;
        float now = Unity.RealTime;
        if (now >= _bossTargetUntil || !there.Any(p => p.id == _bossTarget))
        {
            var next = there.Where(p => p.id > _bossTarget).ToList();
            _bossTarget = (next.Count > 0 ? next : there).Min(p => p.id);
            _bossTargetUntil = now + BossTargetSeconds;
        }
        if (_bossTarget != _net.MyId) _bossTargetPos = there.First(p => p.id == _bossTarget).pos;
        return _bossTargetPos;
    }

    private static Vec3? BossTargetSafe()
    {
        try { return BossTarget(); }
        catch (Exception e) { LogOnceSync("boss target", e); return null; }
    }

    [UnmanagedCallersOnly]
    private static void BossUpdateHook(nint self, nint method)
    {
        // Ours only waits for its chains to break and plays out its defeat; everything between comes from the host.
        if (BossIsRemote && PhaseOf(self) is not (BossPhase.Restrained or BossPhase.Defeated)) return;
        var was = PlayerSeemsAt;
        PlayerSeemsAt = BossTargetSafe();
        // The host's player being fished out of the water would send it home, also with others still fighting it.
        var world = PlayerSeemsAt == null ? 0 : Il2Cpp.Invoke(_gameGetWorld, 0);
        nint respawn = 0;
        if (world != 0) (respawn, *(nint*)(world + _wsRespawnOff)) = (*(nint*)(world + _wsRespawnOff), 0);
        try { ((delegate* unmanaged<nint, nint, void>)_bossUpdateOrig)(self, method); }
        finally
        {
            PlayerSeemsAt = was;
            if (respawn != 0) Il2Cpp.SetRef(world, _wsRespawnOff, respawn);
        }
    }

    /// <summary>One step of the boss's fight, with its target as the game's player.</summary>
    private static byte StepAtTarget(nint orig, nint self, nint method)
    {
        var was = PlayerSeemsAt;
        PlayerSeemsAt = BossTargetSafe();
        try { return ((delegate* unmanaged<nint, nint, byte>)orig)(self, method); }
        finally { PlayerSeemsAt = was; }
    }

    [UnmanagedCallersOnly] private static byte BossFightHook(nint self, nint method) => StepAtTarget(_bossFightOrig, self, method);
    [UnmanagedCallersOnly] private static byte BossRecoverHook(nint self, nint method) => StepAtTarget(_bossRecoverOrig, self, method);
    [UnmanagedCallersOnly] private static byte BossHealWalkHook(nint self, nint method) => StepAtTarget(_bossHealWalkOrig, self, method);
    [UnmanagedCallersOnly] private static byte BossJumpDownHook(nint self, nint method) => StepAtTarget(_bossJumpDownOrig, self, method);

    [UnmanagedCallersOnly]
    private static MaybeVec3* BossLookHook(MaybeVec3* ret, nint self, nint method)
    {
        if (BossIsRemote && _bossFollowed) { *ret = MaybeVec3.Of(_bossLook); return ret; }
        var was = PlayerSeemsAt;
        PlayerSeemsAt = BossTargetSafe();
        try { return ((delegate* unmanaged<MaybeVec3*, nint, nint, MaybeVec3*>)_bossLookOrig)(ret, self, method); }
        finally { PlayerSeemsAt = was; }
    }

    /// <summary>Decides the music and the health bar on this screen: about the player who really is here.</summary>
    [UnmanagedCallersOnly]
    private static byte BossInArenaHook(nint self, nint player, nint method)
    {
        var was = PlayerSeemsAt;
        PlayerSeemsAt = null;
        try { return ((delegate* unmanaged<nint, nint, nint, byte>)_bossInArenaOrig)(self, player, method); }
        finally { PlayerSeemsAt = was; }
    }

    // ---------------------------------------------------------------- hits

    /// <summary>What a hit takes from the boss, by the game's own rules (BossEncounter.dpn).</summary>
    private static double BossHitSize(nint boss, float damage, bool ignoreDefense, nint tool, float mult)
    {
        float special = tool == 0 ? -1f : *(float*)(tool + _toolBossDamageOff);
        double d = (double)(special >= 0 ? special : damage) * mult;
        if (special < 0 && !ignoreDefense)
            d = Math.Min(d * Math.Clamp(*(float*)(boss + _bossDefenseOff), 0.01f, 1f), Math.Max(0.1f, *(float*)(boss + _bossMaxHitOff)));
        return !ignoreDefense && PhaseOf(boss) == BossPhase.Stunned ? d * 2 : d;
    }

    [UnmanagedCallersOnly]
    private static float BossDamageHook(nint self, float damage, MaybeVec3* point, Vec3* dir, byte ignoreDefense, nint tool, float mult, nint method)
    {
        var orig = (delegate* unmanaged<nint, float, MaybeVec3*, Vec3*, byte, nint, float, nint, float>)_bossDamageOrig;
        double scale = 1, size = 0;
        try
        {
            scale = BossScaleNow();
            if (scale != 1 || BossIsRemote) size = BossHitSize(self, damage, ignoreDefense != 0, tool, mult);
            if (BossIsRemote)
            {
                if (!(size > 0) || Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_bossCanBeHit, self)) == 0) return 0;
                (_hitSum, _hitPoint, _hitDir) = (_hitSum + size, point->Get(), *dir); // sent with the next BossTick
                return (float)Math.Min(size, *(int*)(self + _bossHealthOff) * scale);
            }
        }
        catch (Exception e) { LogOnceSync("BossEncounter damage hook", e); }
        if (scale == 1 || !(size > 0)) return orig(self, damage, point, dir, ignoreDefense, tool, mult, method);
        return (float)(orig(self, (float)(size / scale), point, dir, 1, 0, 1f, method) * scale);
    }

    /// <summary>Host: carrots knocked out of the boss (or eaten by it, below zero) count for its field in every game.
    /// Carrots pulled from the ground there go another way (CarrotDug).</summary>
    private static void BossFieldCount(nint field, int amount)
    {
        if (_net is not { IsHost: true } || _applyingRemote || Boss() is not (not 0 and var boss) || *(nint*)(boss + _bossFieldOff) != field) return;
        int id = *(int*)(field + _fieldIdOff);
        SendWorld(EvBossField, w => { w.Write(id); w.Write(amount); });
    }

    private static void SendBossHits(float now)
    {
        if (_hitSum <= 0 || now < _nextBossHit) return;
        _nextBossHit = now + 0.1f;
        var (sum, p, d) = ((float)_hitSum, _hitPoint, _hitDir);
        _hitSum = 0;
        Send(EvBossHit, w => { w.Write(sum); w.Write(p != null); WriteVec(w, p ?? default); WriteVec(w, d); });
        BossHitsSent++;
    }

    /// <summary>Host: a hit by another player, counted from where they stand; the carrots it knocks out are theirs.</summary>
    private static void BossHitFrom(byte origin, float size, Vec3? point, Vec3 dir)
    {
        var boss = Boss();
        if (boss == 0 || !(size > 0) || !float.IsFinite(size) || OtherPlayers().FirstOrDefault(o => o.id == origin) is not { id: > 0 } hitter) return;
        var (wasAt, wasRemote) = (PlayerSeemsAt, _applyingRemote);
        var p = MaybeVec3.Of(point);
        PlayerSeemsAt = hitter.pos;
        _bossHitBy = SeesLoot(origin) ? null : origin;
        _applyingRemote = false; // what comes of it (the field's count) is the host's news, for everyone
        try
        {
            ((delegate* unmanaged<nint, float, MaybeVec3*, Vec3*, byte, nint, float, nint, float>)_bossDamageOrig)
                (boss, (float)(size / BossScaleNow()), &p, &dir, 1, 0, 1f, 0);
            BossHitsTaken++;
        }
        finally { (PlayerSeemsAt, _applyingRemote, _bossHitBy) = (wasAt, wasRemote, null); }
    }

    /// <summary>A falling raft lands on it in every game; only the host's counts.</summary>
    [UnmanagedCallersOnly]
    private static float BossRaftHitHook(nint self, float damage, nint collider, Vec3* dir, nint method) => BossIsRemote ? 0
        : ((delegate* unmanaged<nint, float, nint, Vec3*, nint, float>)_bossRaftHitOrig)(self, damage, collider, dir, method);

    /// <summary>The boxes it leaves are the host's, and shared as any box.</summary>
    [UnmanagedCallersOnly]
    private static void BossRewardHook(nint self, nint world, nint method)
    {
        if (!BossIsRemote) ((delegate* unmanaged<nint, nint, nint, void>)_bossRewardOrig)(self, world, method);
    }

    [UnmanagedCallersOnly]
    private static void SpillFromHook(nint self, nint from, Vec3* dir, int count, float a, float b, float c, float d, float e, nint fields, nint method)
    {
        if (_bossHitBy is { } to) SendLoot(to, null, *dir, count, [a, b, c, d, e], fields);
        else ((delegate* unmanaged<nint, nint, Vec3*, int, float, float, float, float, float, nint, nint, void>)_spillFromOrig)(self, from, dir, count, a, b, c, d, e, fields, method);
    }

    [UnmanagedCallersOnly]
    private static void SpillAtHook(nint self, Vec3* at, Vec3* dir, int count, float a, float b, float c, nint fields, nint method)
    {
        if (_bossHitBy is { } to) SendLoot(to, *at, *dir, count, [a, b, c], fields);
        else ((delegate* unmanaged<nint, Vec3*, Vec3*, int, float, float, float, nint, nint, void>)_spillAtOrig)(self, at, dir, count, a, b, c, fields, method);
    }

    /// <summary>What this player's hits knock out falls in the host's game, for everyone.</summary>
    private static bool SeesLoot(byte player) => Tweaks.BossCarrots && _net!.Peers.TryGetValue(player, out var p) && p.SharesLoot;

    private static void SendLoot(byte to, Vec3? at, Vec3 dir, int count, float[] how, nint fields)
    {
        try
        {
            var ids = Il2Cpp.IntArray(fields);
            _net!.SendEventTo(to, Packet(EvBossLoot, w =>
            {
                w.Write(at != null); WriteVec(w, at ?? default); WriteVec(w, dir); w.Write(count);
                foreach (var f in how) w.Write(f);
                w.Write((byte)Math.Min(ids?.Length ?? 0, 255));
                foreach (var id in (ids ?? []).Take(255)) w.Write(id);
            }));
        }
        catch (Exception e) { Log.Error("boss loot", e); }
    }

    [UnmanagedCallersOnly]
    private static void RemovePulledHook(nint self, int amount, nint method)
    {
        ((delegate* unmanaged<nint, int, nint, void>)_removePulledOrig)(self, amount, method);
        try
        {
            BossFieldCount(self, -amount);
        }
        catch (Exception e) { Log.Error("Field.RemovePulled hook", e); }
    }

    /// <summary>The health bar shows the health of a boss for this many players.</summary>
    [UnmanagedCallersOnly]
    private static void HudBossHook(nint self, nint method)
    {
        nint boss = 0;
        int health = 0, max = 0;
        try
        {
            double scale = BossScaleNow();
            if (scale != 1 && Il2Cpp.Invoke(_gameGetWorld, 0) is not 0 and var world && (boss = *(nint*)(world + _wsActiveBossOff)) != 0)
            {
                (health, max) = (*(int*)(boss + _bossHealthOff), *(int*)(boss + _bossMaxHealthOff));
                *(int*)(boss + _bossHealthOff) = (int)Math.Ceiling(health * scale);
                *(int*)(boss + _bossMaxHealthOff) = (int)Math.Ceiling(max * scale);
            }
        }
        catch (Exception e) { LogOnceSync("HUDScreen boss hook", e); }
        try { ((delegate* unmanaged<nint, nint, void>)_hudBossOrig)(self, method); }
        finally { if (boss != 0) (*(int*)(boss + _bossHealthOff), *(int*)(boss + _bossMaxHealthOff)) = (health, max); }
    }

    // ---------------------------------------------------------------- what the others see and feel of it

    private static bool TellsBoss => _net is { IsHost: true } && !_applyingRemote;

    private static void SendEffect(BossEffect kind, Vec3 at, float a, float b)
    {
        try { if (TellsBoss) Send(EvBossEffect, w => { w.Write((byte)kind); WriteVec(w, at); w.Write(a); w.Write(b); }); }
        catch (Exception e) { LogOnceSync("boss effect", e); }
    }

    [UnmanagedCallersOnly]
    private static void BossImpactHook(nint self, Vec3* at, float size, float shake, nint method)
    {
        ((delegate* unmanaged<nint, Vec3*, float, float, nint, void>)_bossImpactOrig)(self, at, size, shake, method);
        SendEffect(BossEffect.Impact, *at, size, shake);
    }

    [UnmanagedCallersOnly]
    private static void BossSummonFxHook(nint self, Vec3* at, float size, nint method)
    {
        ((delegate* unmanaged<nint, Vec3*, float, nint, void>)_bossSummonFxOrig)(self, at, size, method);
        SendEffect(BossEffect.Summon, *at, size, 0);
    }

    [UnmanagedCallersOnly]
    private static void BossThrowFxHook(nint self, Vec3* at, nint method)
    {
        ((delegate* unmanaged<nint, Vec3*, nint, void>)_bossThrowFxOrig)(self, at, method);
        SendEffect(BossEffect.Throw, *at, 0, 0);
    }

    [UnmanagedCallersOnly]
    private static void BossRingHook(nint particles, Vec3* at, float size, nint method)
    {
        ((delegate* unmanaged<nint, Vec3*, float, nint, void>)_bossRingOrig)(particles, at, size, method);
        if (!TellsBoss || Boss() is not (not 0 and var boss)) return;
        SendEffect(particles == *(nint*)(*(nint*)(boss + _bossStompOff) + _stompRingOff) ? BossEffect.StompRing : BossEffect.LandingRing, *at, size, 0);
    }

    [UnmanagedCallersOnly]
    private static void BossVoiceHook(nint self, nint clip, float volume, byte flag, nint method)
    {
        ((delegate* unmanaged<nint, nint, float, byte, nint, void>)_bossVoiceOrig)(self, clip, volume, flag, method);
        int which = clip == 0 ? -1 : Array.FindIndex(_bossVoiceOffs, off => *(nint*)(self + off) == clip);
        if (which >= 0) SendEffect(BossEffect.Voice, default, volume, which * 2 + flag); // the others: idle sounds, everyone's own
    }

    [UnmanagedCallersOnly]
    private static void BossWaveHook(nint player, Vec3* center, Vec3* forward, float radius, float height, int mask, float push, float up, float loss, nint method)
    {
        ((delegate* unmanaged<nint, Vec3*, Vec3*, float, float, int, float, float, float, nint, void>)_bossWaveOrig)
            (player, center, forward, radius, height, mask, push, up, loss, method);
        try
        {
            if (!TellsBoss) return;
            var (c, f) = (*center, *forward);
            Send(EvBossWave, w => { WriteVec(w, c); WriteVec(w, f); w.Write(radius); w.Write(height); w.Write(mask); w.Write(push); w.Write(up); w.Write(loss); });
            BossWavesSent++;
        }
        catch (Exception e) { LogOnceSync("boss shock wave", e); }
    }

    /// <summary>A robot the host runs goes where the host says, whatever hits it here.</summary>
    [UnmanagedCallersOnly]
    private static void RobotBlastHook(nint self, Vec3* force, nint method)
    {
        if (!IsPuppet(self)) ((delegate* unmanaged<nint, Vec3*, nint, void>)_robotBlastOrig)(self, force, method);
    }

    [UnmanagedCallersOnly]
    private static byte BossAnimateHook(nint self, int state, float fade, nint method)
    {
        _bossAnim = state;
        return ((delegate* unmanaged<nint, int, float, nint, byte>)_bossAnimateOrig)(self, state, fade, method);
    }

    /// <summary>The numbers that drive the boss's animation, noted as the game sets them: this build can't read them back.</summary>
    private static void NoteBossParam(nint animator, int id, float value)
    {
        if (_net is { IsHost: true } && _bossHandle != 0 && Il2Cpp.Target(_bossHandle) is not 0 and var boss && *(nint*)(boss + _bossAnimatorOff) == animator)
            BossParams[id] = value;
    }

    [UnmanagedCallersOnly]
    private static void SetFloatHook(nint self, int id, float value, nint method)
    {
        ((delegate* unmanaged<nint, int, float, nint, void>)_setFloatOrig)(self, id, value, method);
        NoteBossParam(self, id, value);
    }

    [UnmanagedCallersOnly]
    private static void SetFloatDampHook(nint self, int id, float value, float damp, float dt, nint method)
    {
        ((delegate* unmanaged<nint, int, float, float, float, nint, void>)_setFloatDampOrig)(self, id, value, damp, dt, method);
        NoteBossParam(self, id, value);
    }

    // ---------------------------------------------------------------- its exploding carrots

    [UnmanagedCallersOnly]
    private static void ThrowCarrotHook(nint self, Vec3* from, Vec3* to, float seconds, float radius, int mask, nint method)
    {
        var (a, b) = (*from, *to);
        ((delegate* unmanaged<nint, Vec3*, Vec3*, float, float, int, nint, void>)_throwCarrotOrig)(self, from, to, seconds, radius, mask, method);
        try
        {
            if (!TellsBoss) return;
            int id = TrackBossCarrot(++_nextBossCarrot, self, _net!.MyId);
            Send(EvBossCarrotOut, w => { w.Write(id); w.Write(true); WriteVec(w, a); WriteVec(w, b); w.Write(radius); w.Write(seconds); w.Write(mask); });
        }
        catch (Exception e) { LogOnceSync("boss throws", e); }
    }

    [UnmanagedCallersOnly]
    private static void SummonCarrotHook(nint self, float radius, nint boss, nint method)
    {
        ((delegate* unmanaged<nint, float, nint, nint, void>)_summonCarrotOrig)(self, radius, boss, method);
        try
        {
            if (!TellsBoss || boss == 0) return;
            // They run at the players in turn, each at the same one in every game.
            var there = InBossArena(boss);
            byte target = there.Count == 0 ? _net!.MyId : there[_nextBossCarrot % there.Count].id;
            int id = TrackBossCarrot(++_nextBossCarrot, self, target);
            var robot = *(nint*)(self + _wildRobotOff);
            Vec3 at = Pos(self);
            Send(EvBossCarrotOut, w => { w.Write(id); w.Write(false); WriteVec(w, at); WriteVec(w, default); w.Write(radius); w.Write(target); w.Write(robot == 0 ? "" : RobotId(robot)); });
        }
        catch (Exception e) { LogOnceSync("boss summons", e); }
    }

    private static int TrackBossCarrot(int id, nint carrot, byte target)
    {
        BossCarrots[id] = new BossCarrot { Ptr = carrot, Handle = Il2Cpp.Pin(carrot), Target = target };
        BossCarrotsOut++;
        return id;
    }

    [UnmanagedCallersOnly]
    private static MaybeVec3* ChaseHook(MaybeVec3* ret, nint self, nint method)
    {
        if (BossCarrots.Count > 0 && _net != null && *(nint*)(self + _wildRobotOff) == 0)
            foreach (var c in BossCarrots.Values)
            {
                if (c.Ptr != self || c.Target == _net.MyId) continue;
                foreach (var (id, at) in OtherPlayers())
                    if (id == c.Target) { *ret = MaybeVec3.Of(at); return ret; }
            }
        if (*(nint*)(self + _wildRobotOff) == 0 && WildRunsAt(self) is { } there) { *ret = MaybeVec3.Of(there); return ret; }
        return ((delegate* unmanaged<MaybeVec3*, nint, nint, MaybeVec3*>)_chaseOrig)(ret, self, method);
    }

    /// <summary>One of the boss's carrots was killed or went off here: it does for everyone (the first to say so wins).</summary>
    private static void BossCarrotEnds(nint carrot, bool explodes)
    {
        int id = BossCarrots.FirstOrDefault(c => c.Value.Ptr == carrot).Key;
        if (id != 0) EndBossCarrot(id, explodes ? CarrotEnd.Exploded : CarrotEnd.Killed);
    }

    private static void EndBossCarrot(int id, CarrotEnd how)
    {
        if (!BossCarrots.Remove(id, out var c)) return;
        Il2Cpp.Free(c.Handle);
        Send(EvBossCarrotEnded, w => { w.Write(id); w.Write((byte)how); });
    }

    private static void BossCarrotOut(BinaryReader r)
    {
        int id = r.ReadInt32();
        bool thrown = r.ReadBoolean();
        Vec3 at = ReadVec(r), to = ReadVec(r);
        float radius = r.ReadSingle();
        var boss = Boss();
        if (boss == 0) return;
        var prefab = *(nint*)(*(nint*)(boss + (thrown ? _bossThrowOff : _bossSummonOff)) + (thrown ? _throwPrefabOff : _summonPrefabOff));
        var rot = new Quat(0, 0, 0, 1);
        var carrot = Il2Cpp.Invoke(_instantiateAt, 0, prefab, (nint)(&at), (nint)(&rot), 0);
        if (thrown)
        {
            float seconds = r.ReadSingle();
            int mask = r.ReadInt32();
            TrackBossCarrot(id, carrot, 0);
            Il2Cpp.Invoke(_throwCarrot, carrot, (nint)(&at), (nint)(&to), (nint)(&seconds), (nint)(&radius), (nint)(&mask));
            return;
        }
        TrackBossCarrot(id, carrot, r.ReadByte());
        var robotId = r.ReadString();
        Il2Cpp.Invoke(_summonCarrot, carrot, (nint)(&radius), boss);
        var robot = robotId == "" ? 0 : FindAll(_robotClass).FirstOrDefault(b => RobotId(b) == robotId);
        Il2Cpp.SetRef(carrot, _wildRobotOff, robot);
    }

    private static void BossCarrotEnded(int id, CarrotEnd how)
    {
        if (!BossCarrots.Remove(id, out var c)) return;
        Il2Cpp.Free(c.Handle);
        if (!Unity.Alive(c.Ptr)) return;
        if (how == CarrotEnd.Exploded) Il2Cpp.Invoke(_wildExplode, c.Ptr);
        else if (how == CarrotEnd.Killed) { *(int*)(c.Ptr + _wildHealthOff) = 0; Il2Cpp.Invoke(_wildDie, c.Ptr); }
        else Unity.Destroy(Il2Cpp.Invoke(_componentGameObject, c.Ptr));
    }

    // ---------------------------------------------------------------- once a frame

    private static void WriteVec(BinaryWriter w, Vec3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    private static Vec3 ReadVec(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    private static void BossTick(float dt)
    {
        if (_net == null) return;
        float now = Unity.RealTime;
        // The boss drops its carrots when it is stunned, beaten or alone again.
        foreach (var (id, c) in BossCarrots.Where(c => !Unity.Alive(c.Value.Ptr)).ToList())
        {
            if (_net.IsHost) EndBossCarrot(id, CarrotEnd.Gone);
            else { BossCarrots.Remove(id); Il2Cpp.Free(c.Handle); }
        }
        var boss = Boss();
        if (boss == 0) return;
        if (_net.IsHost)
        {
            if (OtherPlayers().Count == 0) return;
            BossMusic(boss);
            if (now < _nextBossStream) return;
            _nextBossStream = now + (PhaseOf(boss) is BossPhase.Restrained or BossPhase.Waiting or BossPhase.Defeated ? 0.5f : 1f / 15);
            StreamBossOut(boss);
            return;
        }
        SendBossHits(now);
        if (!_bossFollowed) return;
        if (!_net.Connected) // alone again: our own game takes it back
        {
            ReleaseBoss();
            return;
        }
        var phase = PhaseOf(boss);
        if (phase is BossPhase.Restrained or BossPhase.Defeated) return;
        BossMusic(boss);
        if (phase == BossPhase.Roaring) { byte skip = 0; Il2Cpp.Invoke(_bossRoarStep, boss, (nint)(&skip)); }
        else if (phase is BossPhase.Waiting or BossPhase.Fighting or BossPhase.ReturningHome) Il2Cpp.Invoke(_bossIdleVoice, *(nint*)(boss + _bossAudioOff));
        var t = Unity.ComponentTransform(boss);
        var cur = Unity.GetPosition(t);
        float k = Math.Min(1f, dt * 12f);
        Unity.SetPosition(t, cur.DistanceTo(_bossPos) > 12f ? _bossPos : Vec3.Lerp(cur, _bossPos, k));
        Unity.SetRotation(t, Nlerp(Unity.GetRotation(t), _bossRot, k));
        var animator = *(nint*)(boss + _bossAnimatorOff);
        foreach (var (id, value) in BossParams)
        {
            float shown = BossParamsShown.GetValueOrDefault(id, value);
            // Progress of an attack starting over: jump back instead of playing it backwards.
            shown = MathF.Abs(value - shown) > 0.5f ? value : shown + (value - shown) * k;
            BossParamsShown[id] = shown;
            Il2Cpp.Invoke(_setFloat, animator, (nint)(&id), (nint)(&shown));
        }
    }

    /// <summary>Music and health bar for the player here while they are in its arena.</summary>
    private static void BossMusic(nint boss)
    {
        var player = Mod.LivePlayer();
        byte on = (byte)(player != 0 && PhaseOf(boss) is BossPhase.Fighting or BossPhase.Healing or BossPhase.Stunned or BossPhase.RecoveringFromStun
            or BossPhase.Awakening or BossPhase.Roaring && Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_bossInArena, boss, player)) != 0 ? 1 : 0);
        Il2Cpp.Invoke(_bossMusic, boss, (nint)(&on));
    }

    private static void SetBossAgent(nint boss, bool on)
    {
        var agent = *(nint*)(boss + _bossAgentOff);
        byte value = on ? (byte)1 : (byte)0;
        if (agent != 0 && Unity.Alive(agent)) Il2Cpp.Invoke(_behaviourSetEnabled, agent, (nint)(&value));
    }

    private static void StreamBossOut(nint boss)
    {
        var t = Unity.ComponentTransform(boss);
        var q = Unity.GetRotation(t);
        MaybeVec3 look;
        var was = PlayerSeemsAt;
        PlayerSeemsAt = BossTargetSafe();
        try { ((delegate* unmanaged<MaybeVec3*, nint, nint, MaybeVec3*>)_bossLookOrig)(&look, boss, 0); }
        finally { PlayerSeemsAt = was; }
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            w.Write(StreamBoss);
            w.Write((byte)PhaseOf(boss));
            w.Write((byte)BossPlayers(OtherPlayers().Count));
            w.Write(*(int*)(boss + _bossHealthOff));
            w.Write((byte)((*(byte*)(*(nint*)(boss + _bossJumpOff) + _jumpFlyingOff) != 0 ? 1 : 0) | (*(byte*)(boss + _bossRewardedOff) != 0 ? 2 : 0) | (look.Get() != null ? 4 : 0)));
            WriteVec(w, Unity.GetPosition(t));
            w.Write(q.X); w.Write(q.Y); w.Write(q.Z); w.Write(q.W);
            WriteVec(w, look.Value);
            w.Write(*(float*)(boss + _bossStepOff));
            w.Write(_bossAnim);
            w.Write((byte)Math.Min(BossParams.Count, 32));
            foreach (var (id, value) in BossParams.Take(32)) { w.Write(id); w.Write(value); }
        }
        _net!.SendStream(ms.ToArray());
    }

    private static void OnBossStream(byte origin, BinaryReader r)
    {
        if (origin != 0 || !BossIsRemote || WorldBusy() || Boss() is not (not 0 and var boss)) return;
        var phase = (BossPhase)r.ReadByte();
        _bossPlayers = r.ReadByte();
        int health = r.ReadInt32();
        byte flags = r.ReadByte();
        _bossPos = ReadVec(r);
        _bossRot = new Quat(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        var look = ReadVec(r);
        _bossLook = (flags & 4) != 0 ? look : null;
        float step = r.ReadSingle();
        int anim = r.ReadInt32();
        for (int n = r.ReadByte(); n > 0; n--) { int id = r.ReadInt32(); BossParams[id] = r.ReadSingle(); }

        var mine = PhaseOf(boss);
        if (mine == BossPhase.Defeated)
        {
            if ((flags & 2) != 0 && *(byte*)(boss + _bossRewardedOff) == 0) BossVanishes(boss);
            return;
        }
        if (phase == BossPhase.Restrained) return; // its chains break in every game, as the sell points are bought
        if (!_bossFollowed)
        {
            _bossFollowed = true;
            byte no = 0;
            Il2Cpp.Invoke(_bossStop, boss, (nint)(&no)); // a fight of our own, if it was in one
            SetBossAgent(boss, false);
            _bossGround = Pos(boss);
        }
        bool flying = (flags & 1) != 0;
        if (!flying) _bossGround = _bossPos;
        if (phase != mine) BossEnters(boss, phase);
        if (phase == BossPhase.Defeated) return;
        if (phase == BossPhase.Healing && health > *(int*)(boss + _bossHealthOff)) BossHealed(boss);
        *(int*)(boss + _bossHealthOff) = health;
        *(float*)(boss + _bossStepOff) = step;
        if (anim != 0 && anim != _bossAnim)
        {
            float fade = 0.15f;
            Il2Cpp.Invoke(_bossAnimate, boss, (nint)(&anim), (nint)(&fade)); // its hook notes _bossAnim
        }
        if (flying == _bossAirborne) return;
        _bossAirborne = flying;
        if (!flying && Mod.LivePlayer() is not 0 and var player) Il2Cpp.Invoke(_bossPushOut, boss, player); // landed on top of us
        byte ghost = flying ? (byte)1 : (byte)0;
        Il2Cpp.Invoke(_bossBlocker, boss, (nint)(&ghost));
    }

    /// <summary>Client: the host's boss is in another phase; the game's own start of that phase, for its looks and sounds.</summary>
    private static void BossEnters(nint boss, BossPhase phase)
    {
        Log.Info($"boss: {PhaseOf(boss)} -> {phase}");
        if (*(byte*)(boss + _bossChainsOff) == 0) { Il2Cpp.Invoke(_bossChains, boss); *(byte*)(boss + _bossChainsOff) = 1; }
        var pull = *(nint*)(*(nint*)(boss + _bossHealingOff) + _healPullOff);
        bool pulled = PhaseOf(boss) == BossPhase.Healing;
        if (pull != 0 && Unity.Alive(pull) && pulled != (phase == BossPhase.Healing)) Il2Cpp.Invoke(pulled ? _particlesStop : _particlesPlay, pull);
        int p = (int)phase;
        switch (phase)
        {
            case BossPhase.Awakening or BossPhase.RecoveringFromStun: Il2Cpp.Invoke(_bossBeginPhase, boss, (nint)(&p)); break;
            case BossPhase.Roaring: *(int*)(boss + _bossPhaseOff) = p; Il2Cpp.Invoke(_bossBeginRoar, boss); break;
            case BossPhase.Stunned: Il2Cpp.Invoke(_bossStun, boss); break;
            case BossPhase.Defeated: LandBoss(boss); Il2Cpp.Invoke(_bossDefeat, boss); break; // it stays where it falls
            default: *(int*)(boss + _bossPhaseOff) = p; break;
        }
    }

    private static void PlayBossVfx(nint particles, Vec3 at, float size)
    {
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        if (world != 0 && particles != 0 && Unity.Alive(particles)) Il2Cpp.Invoke(_playVfx, world, particles, (nint)(&at), (nint)(&size));
    }

    private static void BossHealed(nint boss) =>
        PlayBossVfx(*(nint*)(boss + _bossHealFxOff), Unity.GetPosition(*(nint*)(*(nint*)(boss + _bossHealingOff) + _healPointOff)), 0.7f);

    /// <summary>Client: the host's boss left its boxes; what's left of ours goes up in smoke.</summary>
    private static void BossVanishes(nint boss)
    {
        *(byte*)(boss + _bossRewardedOff) = 1;
        Il2Cpp.Invoke(_bossHide, boss);
        var at = *(Vec3*)(boss + _bossDefeatPosOff);
        PlayBossVfx(*(nint*)(boss + _bossPoofOff), at, 1f);
        Il2Cpp.Invoke(_bossPoofSound, *(nint*)(boss + _bossAudioOff), (nint)(&at));
    }

    private static bool ApplyBossEvent(byte origin, Ev kind, BinaryReader r)
    {
        if (kind == EvBossHit)
        {
            float size = r.ReadSingle();
            bool has = r.ReadBoolean();
            Vec3 p = ReadVec(r), d = ReadVec(r);
            if (_net is { IsHost: true }) BossHitFrom(origin, size, has ? p : null, d);
            return true;
        }
        if (kind == EvBossCarrotEnded) { BossCarrotEnded(r.ReadInt32(), (CarrotEnd)r.ReadByte()); return true; }
        if (kind is not (EvBossWave or EvBossEffect or EvBossCarrotOut or EvBossLoot or EvBossField)) return false;
        if (origin != 0) return true; // the host's to say
        var boss = Boss();
        switch (kind)
        {
            case EvBossWave:
            {
                Vec3 c = ReadVec(r), f = ReadVec(r);
                float radius = r.ReadSingle(), height = r.ReadSingle();
                int mask = r.ReadInt32();
                float push = r.ReadSingle(), up = r.ReadSingle(), loss = r.ReadSingle();
                var player = Mod.LivePlayer();
                if (player == 0) break;
                Il2Cpp.Invoke(_bossWave, 0, player, (nint)(&c), (nint)(&f), (nint)(&radius), (nint)(&height), (nint)(&mask), (nint)(&push), (nint)(&up), (nint)(&loss));
                BossWavesFelt++;
                break;
            }
            case EvBossEffect:
            {
                var fx = (BossEffect)r.ReadByte();
                var at = ReadVec(r);
                float a = r.ReadSingle(), b = r.ReadSingle();
                if (boss == 0) break;
                switch (fx)
                {
                    case BossEffect.Impact: Il2Cpp.Invoke(_bossImpact, boss, (nint)(&at), (nint)(&a), (nint)(&b)); break;
                    case BossEffect.Summon: Il2Cpp.Invoke(_bossSummonFx, boss, (nint)(&at), (nint)(&a)); break;
                    case BossEffect.Throw: Il2Cpp.Invoke(_bossThrowFx, boss, (nint)(&at)); break;
                    case BossEffect.StompRing: Il2Cpp.Invoke(_bossRing, 0, *(nint*)(*(nint*)(boss + _bossStompOff) + _stompRingOff), (nint)(&at), (nint)(&a)); break;
                    case BossEffect.LandingRing: Il2Cpp.Invoke(_bossRing, 0, *(nint*)(*(nint*)(boss + _bossJumpOff) + _jumpRingOff), (nint)(&at), (nint)(&a)); break;
                    case BossEffect.Voice:
                    {
                        int which = (int)b / 2;
                        byte flag = (byte)((int)b % 2);
                        var audio = *(nint*)(boss + _bossAudioOff);
                        if (which >= 0 && which < _bossVoiceOffs.Length) Il2Cpp.Invoke(_bossVoice, audio, *(nint*)(audio + _bossVoiceOffs[which]), (nint)(&a), (nint)(&flag));
                        break;
                    }
                }
                break;
            }
            case EvBossCarrotOut: BossCarrotOut(r); break;
            case EvBossLoot:
            {
                bool atPlace = r.ReadBoolean();
                Vec3 at = ReadVec(r), dir = ReadVec(r);
                int count = r.ReadInt32();
                var how = stackalloc float[5];
                for (int i = 0; i < (atPlace ? 3 : 5); i++) how[i] = r.ReadSingle();
                var ids = new int[r.ReadByte()];
                for (int i = 0; i < ids.Length; i++) ids[i] = r.ReadInt32();
                var world = Il2Cpp.Invoke(_gameGetWorld, 0);
                var carrots = world == 0 ? 0 : *(nint*)(world + _wsCarrotsOff);
                if (carrots == 0 || boss == 0) break;
                var fields = Il2Cpp.NewIntArray(ids);
                if (atPlace) Il2Cpp.Invoke(_spillAt, carrots, (nint)(&at), (nint)(&dir), (nint)(&count), (nint)how, (nint)(how + 1), (nint)(how + 2), fields);
                else Il2Cpp.Invoke(_spillFrom, carrots, Unity.ComponentTransform(boss), (nint)(&dir), (nint)(&count), (nint)how, (nint)(how + 1), (nint)(how + 2),
                    (nint)(how + 3), (nint)(how + 4), fields);
                BossLootReceived += count;
                break;
            }
            case EvBossField:
            {
                int id = r.ReadInt32(), amount = r.ReadInt32();
                if (FindField(id) is not (not 0 and var field)) break;
                int count = Math.Abs(amount);
                if (amount > 0) Il2Cpp.Invoke(_fieldBegun, field);
                Il2Cpp.Invoke(amount > 0 ? _fieldAddPulled : _fieldRemovePulled, field, (nint)(&count));
                break;
            }
        }
        return true;
    }

    // ---------------------------------------------------------------- tests

    private static bool? HandleBossCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        if (cmd is not ("boss" or "boss_wake" or "boss_hit" or "boss_health" or "boss_stun")) return null;
        var boss = Boss();
        if (boss == 0) { w.WriteString("error", "no boss in this world"); return false; }
        if (cmd == "boss_wake") // as when the last sell point holding it is bought
        {
            int p = (int)BossPhase.Awakening;
            *(byte*)(boss + _bossChainsOff) = 1;
            Il2Cpp.Invoke(_bossBeginPhase, boss, (nint)(&p));
        }
        if (cmd == "boss_hit")
        {
            float damage = req.GetProperty("damage").GetSingle();
            w.WriteNumber("dealt", Il2Cpp.UnboxValue<float>(Il2Cpp.Invoke(_bossSimpleHit, boss, (nint)(&damage))));
        }
        if (cmd == "boss_stun") Il2Cpp.Invoke(_bossStun, boss); // as a raft falling on it
        if (cmd == "boss_health") *(int*)(boss + _bossHealthOff) = req.GetProperty("health").GetInt32();
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        w.WriteString("phase", PhaseOf(boss).ToString());
        w.WriteNumber("health", *(int*)(boss + _bossHealthOff));
        w.WriteNumber("max_health", *(int*)(boss + _bossMaxHealthOff));
        w.WriteNumber("scale", BossScaleNow());
        w.WriteStartArray("scales"); // for 1 to 7 players
        for (int n = 1; n <= 7; n++) w.WriteNumberValue(BossScale(BossPlayers(n - 1)));
        w.WriteEndArray();
        w.WriteVec("pos", Pos(boss));
        w.WriteVec("home", *(Vec3*)(boss + _bossHomeOff));
        w.WriteNumber("radius", *(float*)(boss + _bossRadiusOff));
        w.WriteNumber("target", _bossTarget);
        w.WriteNumber("anim", _bossAnim);
        w.WriteBoolean("flying", _bossAirborne); // on a client
        w.WriteBoolean("on_ground", Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_bossCanWalk, boss)) != 0);
        w.WriteBoolean("fighting", *(nint*)(boss + _bossFightOff) != 0);
        w.WriteBoolean("bar", world != 0 && *(nint*)(world + _wsActiveBossOff) == boss);
        w.WriteBoolean("rewarded", *(byte*)(boss + _bossRewardedOff) != 0);
        w.WriteBoolean("agent", Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_agentGetEnabled, *(nint*)(boss + _bossAgentOff))) != 0);
        w.WriteNumber("carrots", BossCarrots.Count);
        w.WriteNumber("hits_sent", BossHitsSent);
        w.WriteNumber("hits_taken", BossHitsTaken);
        w.WriteNumber("waves_sent", BossWavesSent);
        w.WriteNumber("waves_felt", BossWavesFelt);
        w.WriteNumber("carrots_out", BossCarrotsOut);
        w.WriteNumber("loot", BossLootReceived);
        if (*(nint*)(boss + _bossFieldOff) is not 0 and var field)
            w.WriteNumber("field_pulled", Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_fieldGetPulled, field)));
        return true;
    }
}
