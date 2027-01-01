namespace Qcmp;

/// <summary>
/// Whose is a carrot that several players take at the same moment? One is taken when it leaves the world: into a bag, a robot,
/// a sell point, out of the ground or off it. Every game does that at once and then tells the others (EvCarrotTaken), who take it
/// out of their world. Until then another game can have taken the same one.
/// The host decides: the first it hears of has it, and its own player at once. Nobody waits for that. Whoever was too late has one
/// carrot of that field too many, and as all carrots of a field are worth the same, any of them will do:
/// 1. They sold it while it moved: the host takes back the coins and what the field counted for it, in every game.
/// 2. Else their game hears of it (EvCarrotLate) and takes one out of their bag.
/// 3. None left there: it was sold since, or is in a box or with a friend, and will be sold there. Then one is paid back as in 1.
/// What the host stores of their inventory goes without that carrot from the start, so it doesn't come back when they leave before
/// they have heard of it.
/// </summary>
internal static unsafe partial class Sync
{
    private const Ev EvCarrotTaken = (Ev)61, EvCarrotLate = (Ev)94, EvCarrotUnsold = (Ev)95;

    /// <summary>The carrots that left this world for good, and who took them (Nobody: not known).</summary>
    private static readonly Dictionary<(nint manager, int pid), byte> GoneForAll = new();
    /// <summary>What the others say they took, until it is out of this world as well. All that came in together goes with one walk over
    /// the carrots: one for each froze the game while friends were harvesting (1.1.0).</summary>
    private static List<(byte by, string manager, int pid, int field, float coins)> _told = new();
    public static long CarrotsTooLate, CarrotsGivenBack, CarrotsUnsold;

    private static nint _carrotCost;
    private static int _fieldCollectedOff, _fieldSmoothOff;

    private static void InitTaken()
    {
        _carrotCost = Il2Cpp.Method(_inventoryClass, "GetCarrotCost", 1);
        _fieldCollectedOff = Il2Cpp.FieldOffset(_fieldClass, "<Collected>k__BackingField");
        _fieldSmoothOff = Il2Cpp.FieldOffset(_fieldClass, "_collectedSmooth");
    }

    /// <summary>Another world (the same carrot ids are in the ground there), or the same one loaded again.</summary>
    private static void ForgetTaken()
    {
        GoneForAll.Clear();
        _told.Clear();
        Late.Clear();
        ToGiveBack.Clear();
        SoldOver.Clear();
        _coinsOwed = _lateSeen = 0;
    }

    // ---------------------------------------------------------------- telling

    /// <summary>A carrot left the world in this game, sold for so many coins if it was sold right away. True if the others had to be told.</summary>
    private static bool Took(nint manager, string name, int pid, int field, float coins = 0)
    {
        if (pid < 0 || _net == null) return false;
        if (GoneForAll.TryGetValue((manager, pid), out byte by) && by != Nobody)
        {
            if (by == MyId) return false;
            // Another player's, and a blast here had it before it could be taken out of this world.
            if (coins > 0) Unsell(field, coins);
            else GiveBack([field]);
            return false;
        }
        GoneForAll[(manager, pid)] = MyId;
        Send(EvCarrotTaken, w => { w.Write(name); w.Write(pid); w.Write(field); w.Write(coins); });
        return true;
    }

    /// <summary>Tells now, and not at the next look, what this game took until now.</summary>
    private static void TellTakenNow()
    {
        AirTick();
        _nextFollow = 0;
        FollowTick(Unity.RealTime);
    }

    // ---------------------------------------------------------------- hearing

    private static bool ApplyTakenEvent(byte origin, Ev kind, BinaryReader r)
    {
        if (kind == EvCarrotTaken) _told.Add((origin, r.ReadString(), r.ReadInt32(), r.ReadInt32(), r.ReadSingle()));
        else if (kind == EvCarrotLate) ToGiveBack.Add((r.ReadInt32(), r.ReadInt32()));
        else if (kind == EvCarrotUnsold) CountUnsold(r.ReadInt32());
        else return false;
        return true;
    }

    /// <summary>Takes what the others took out of this world, in the ground, lying or flying. Once per frame, and on the host before
    /// anything that goes by whose they are: a bag that is reported, a world that is saved.</summary>
    private static void TakeTold()
    {
        if (_told.Count == 0 || WorldBusy()) return;
        // What was taken here until now was taken before this.
        if (_airTaken || _told.Any(t => Followed.ContainsKey((t.manager, t.pid)))) TellTakenNow();
        var told = _told;
        _told = new();
        List<(byte by, int field, float coins)> late = [];
        bool was = _applyingRemote;
        _applyingRemote = true;
        try
        {
            foreach (var group in told.GroupBy(t => t.manager))
            {
                var m = ManagerByName(group.Key);
                if (m == 0) { Log.Warn($"{group.Count()} carrot(s) taken: no manager '{group.Key}'"); continue; }
                var waiting = WaitingToLaunch(m).ToHashSet();
                var loose = new HashSet<int>();
                foreach (var t in group)
                {
                    if (!GoneForAll.TryAdd((m, t.pid), t.by) && GoneForAll[(m, t.pid)] is var first && first != t.by)
                    {
                        if (first != Nobody) { late.Add((t.by, t.field, t.coins)); continue; }
                        GoneForAll[(m, t.pid)] = t.by;
                    }
                    var key = (t.manager, t.pid);
                    // Nobody lays it down here any more.
                    NotLaunched.Remove(key);
                    PendingMoves.Remove(key);
                    DugInReplay.Remove(key);
                    if (waiting.Contains(t.pid)) { _told.Add(t); continue; } // a blast is about to launch it: once it is in the air
                    Followed.Remove(key);
                    if (IsCollected(m, t.pid)) loose.Add(t.pid);
                    else ApplyCarrotDug(t.manager, t.pid, t.field);
                }
                int there = loose.Count;
                int taken = RemoveFlying(m, loose) + RemoveFromChunks(m, loose).Count;
                LyingTakenRemotely += taken;
                LyingTakenMissed += there - taken;
            }
        }
        finally { _applyingRemote = was; }
        if (_net is { IsHost: true }) foreach (var (by, field, coins) in late) TooLate(by, field, coins);
    }

    /// <summary>Takes those of the wanted carrots that are in the air away, and off the list. Returns how many.</summary>
    private static int RemoveFlying(nint manager, HashSet<int> wanted)
    {
        int n = 0, noField = -1;
        var moving = MovingCarrots(manager);
        for (int i = moving.Length - 1; i >= 0 && wanted.Count > 0; i--) // from the end: whatever moves when one goes has been looked at
        {
            var c = moving[i];
            if (!Moves(c)) continue;
            int pid = *(int*)(c + _dynPidOff);
            if (!wanted.Remove(pid)) continue;
            // As the game does when a player catches one. Something that still holds it (a rake) lets go by this mark.
            *(byte*)(c + _dynCollectedOff) = 1;
            Il2Cpp.Invoke(_saveDugUpCarrot, manager, (nint)(&pid), (nint)(&noField)); // off the list for the next save (TakeLying)
            Il2Cpp.Invoke(_removeDynamic, manager, c);
            n++;
        }
        return n;
    }

    // ---------------------------------------------------------------- too late

    /// <summary>Host: a carrot a player was too late for, until their bag goes without it.</summary>
    private sealed class LateCarrot
    {
        public required int No, Field;
        public required string Player;
        /// <summary>Their last report had none of this field any more.</summary>
        public bool Spent;
    }

    private static readonly List<LateCarrot> Late = [];
    private static int _lateNo; // host: of the last one

    /// <summary>Client: what the host said this player was too late for, until the next SettleTick.</summary>
    private static readonly List<(int no, int field)> ToGiveBack = [];
    private static int _lateSeen; // client: the last one that is settled

    /// <summary>Host: this player took a carrot that someone else had first.</summary>
    private static void TooLate(byte player, int field, float coins)
    {
        if (++CarrotsTooLate <= 20 || CarrotsTooLate % 100 == 0) Log.Info($"player {player} took a carrot of field {field} that someone else had first (#{CarrotsTooLate})");
        if (coins > 0) { Unsell(field, coins); return; }
        if (!_net!.Peers.TryGetValue(player, out var peer)) return;
        int no = ++_lateNo;
        // Their reports come after what they took (StoreInventory), so the next one has it in the bag, and the last one hadn't.
        if (peer.PlayerId is { } id) Late.Add(new LateCarrot { No = no, Field = field, Player = id });
        _net.SendEventTo(player, Packet(EvCarrotLate, w => { w.Write(no); w.Write(field); }));
    }

    /// <summary>This player has a carrot too many of each of these fields.</summary>
    private static void GiveBack(List<int> fields)
    {
        if (CaptureInv() is not { } inv) return;
        int had = inv.Carrots;
        var spent = fields.Where(f => !inv.TakeOut(f)).ToList();
        if (inv.Carrots < had) ApplyInv(inv);
        foreach (int f in spent) Unsell(f, CarrotPrice());
        CarrotsGivenBack += fields.Count;
        Log.Info($"{fields.Count} carrot(s) were someone else's: {had - inv.Carrots} out of the bag, {spent.Count} sold since or in a box and paid back");
    }

    /// <summary>Host: a bag as its player reports it, without what they were too late for and don't know yet.</summary>
    private static void TakeOutLate(string player, PlayerInv inv)
    {
        Late.RemoveAll(l => l.Player == player && l.No <= inv.LateSeen);
        foreach (var l in Late) if (l.Player == player) l.Spent = !inv.TakeOut(l.Field);
    }

    /// <summary>Host: this player has left, or gets a new world with the inventory that is stored here. That one is right already, but
    /// what they spent before they heard that it was too late still has to be paid back.</summary>
    private static void SettleLate(string player)
    {
        foreach (var l in Late.Where(l => l.Player == player && l.Spent).ToList()) Unsell(l.Field, CarrotPrice());
        Late.RemoveAll(l => l.Player == player);
    }

    // ---------------------------------------------------------------- paying back

    /// <summary>What the field counted beyond its total: the game cuts that off. Taken back first, or a field would miss a carrot
    /// in one game and not in another, depending on what came first.</summary>
    private static readonly Dictionary<int, int> SoldOver = new();
    private static float _coinsOwed;

    private static float CarrotPrice()
    {
        int one = 1;
        return Inventory() is not 0 and var inv ? Il2Cpp.UnboxValue<float>(Il2Cpp.Invoke(_carrotCost, inv, (nint)(&one))) * Tweaks.Active(Option.Coins) : 0;
    }

    /// <summary>A carrot was sold once too often: its coins go, and the field counts one less, in every game.</summary>
    private static void Unsell(int field, float coins)
    {
        CarrotsUnsold++;
        Send(EvCarrotUnsold, w => w.Write(field));
        CountUnsold(field);
        _coinsOwed += coins;
    }

    private static void CountUnsold(int id)
    {
        var field = id < 0 ? 0 : FindField(id);
        if (field == 0) return;
        if (SoldOver.GetValueOrDefault(id) is > 0 and var over) { SoldOver[id] = over - 1; return; }
        // Below zero if the one that counts twice isn't sold yet (it is in a box): the game adds to that as to any number.
        int sold = --*(int*)(field + _fieldTargetOff);
        ref int shown = ref *(int*)(field + _fieldCollectedOff);
        // The number on the sign runs after it, but only upwards. A field that is finished stays so: its rewards are out.
        if (shown <= sold || shown <= 0 || Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_fieldGetIsComplete, field)) != 0) return;
        shown = Math.Max(0, sold);
        *(float*)(field + _fieldSmoothOff) = shown;
    }

    /// <summary>Once per frame in gameplay.</summary>
    private static void SettleTick()
    {
        // On the way out of this world it is left to the host (SettleLate).
        if (ToGiveBack.Count > 0 && CanCheck() && Inventory() != 0)
        {
            GiveBack(ToGiveBack.Select(l => l.field).ToList());
            _lateSeen = ToGiveBack[^1].no;
            ToGiveBack.Clear();
            if (_invApplied) StoreInventory(); // together with what was paid back: the host must not do so again
        }
        if (Late.Count > 0)
            foreach (var player in Late.Select(l => l.Player).Distinct().ToList())
                if (_net is not { IsHost: true } net || net.Peers.Values.All(p => p.PlayerId != player)) SettleLate(player);
        if (_coinsOwed <= 0 || Inventory() is not (not 0 and var inv)) return;
        double has = Coins(inv);
        if (has < _coinsOwed) return; // spent already: as soon as there is enough again
        float back = -_coinsOwed;
        _coinsOwed = 0;
        has += back;
        Il2Cpp.Invoke(_statFloatSetExact, *(nint*)(inv + _invCoinsOff), (nint)(&has));
        if (_net != null && InHostsWorld) _net.SendEvent(Packet(Ev.CoinsDelta, w => w.Write(back))); // not Send: nobody bought anything (NoteDeed)
    }
}
