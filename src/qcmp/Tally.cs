using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>What each player did in this session.</summary>
internal static class Tally
{
    /// <summary>The carrots the player of this PC got out of the ground since the game started, with any tool. It only ever grows.</summary>
    public static long Harvested => Sync.CarrotsHarvested;

    /// <summary>The player of this PC plays an emote.</summary>
    public static void Emoted() => Sync.TallyEmote();
}

/// <summary>The page "This evening" of the Play tab. TallyUi.cs draws it, and TallyBook.cs writes its text.</summary>
internal static unsafe partial class Menu
{
    private static string _eveningAlert = "";

    private static void EveningRow(List<(string label, Action action)> items)
    {
        if (Sync.Evening != null) items.Add((Tr("This evening"), () => (_view, _eveningAlert) = (View.Evening, _alert)));
    }

    /// <summary>null: another page is open. That is so, too, when there is something the player must see.</summary>
    private static string? EveningPage(Net? net)
    {
        if (_view != View.Evening) return null;
        if (Sync.Evening is not { } table || _alert != _eveningAlert) { Back(); return null; }
        AddButton(Tr("Back"), Back);
        if (!_plain) _drawn = EveningDrawing(table);
        return TallyPage.Text(table, over: net == null, Plain);
    }
}

/// <summary>
/// What everyone did in this session. Each game counts what its own player does, and tells the host the sums so far; the host keeps them
/// by player id and tells everyone the names and numbers (TallyBook.cs).
/// The game counts too (StatisticsSave), but it also counts what the mod does here for other players: fields they finished, chests they opened,
/// carrots that a tool stands in for them to drop. So what is counted here are the calls it counts by, when nobody else's deed is applied.
/// </summary>
internal static unsafe partial class Sync
{
    private static nint _playerPullOrig, _playerPickupOrig, _robotPullOrig, _robotPickupOrig, _beginSaleOrig, _robotSellLoadOrig, _robotSellBoxOrig;
    private static int _tallyToolOff;
    private static int _robotSells; // how deep we are in a sale by a robot

    public static long CarrotsHarvested;

    private static double[] _ownTally = new double[TallyBook.All];
    private static ulong _tallyRun; // another number each time this game joins or hosts
    private static long _catchesBefore; // mandragoras caught before that
    private static Vec3? _walkedFrom;
    private static float _nextWalk, _nextTally, _nextTallyAnyway;
    private static long[] _tallyTold = []; // client: what the host knows
    private static byte[] _tableTold = []; // host: what the others know
    private static TallyBook _book = new(); // host
    private static readonly List<string> TallyPlayers = []; // host: whose rows those of _tally are
    private static TallyTable? _tally;

    /// <summary>What everyone did, once there are others; also after the session, until the next one.</summary>
    internal static TallyTable? Evening => _tally is { Rows.Count: > 1 } ? _tally : null;

    private static void InitTally()
    {
        const string asm = "Assembly-CSharp", ns = "QuadrillionCarrots";
        _tallyToolOff = Il2Cpp.FieldOffset(Il2Cpp.Class(asm, ns, "Tool"), "_type");
        _playerPullOrig = Hooks.Install(Il2Cpp.Method(_worldServiceClass, "RecordPlayerPull", 2),
            (nint)(delegate* unmanaged<nint, Vec3*, nint, nint, void>)&PlayerPullHook, "WorldService.RecordPlayerPull");
        _playerPickupOrig = Hooks.Install(Il2Cpp.Method(_worldServiceClass, "RecordPickup", "QuadrillionCarrots.ToolType"),
            (nint)(delegate* unmanaged<nint, int, nint, void>)&PlayerPickupHook, "WorldService.RecordPickup(ToolType)");
        _robotPullOrig = Hooks.Install(Il2Cpp.Method(_worldServiceClass, "RecordPull", 1),
            (nint)(delegate* unmanaged<nint, long, nint, void>)&RobotPullHook, "WorldService.RecordPull");
        _robotPickupOrig = Hooks.Install(Il2Cpp.Method(_worldServiceClass, "RecordPickup", "QuadrillionCarrots.AI.RobotType"),
            (nint)(delegate* unmanaged<nint, int, nint, void>)&RobotPickupHook, "WorldService.RecordPickup(RobotType)");
        _beginSaleOrig = Hooks.Install(Il2Cpp.Method(_worldServiceClass, "BeginSale", 3),
            (nint)(delegate* unmanaged<nint, int, int, nint, nint, nint>)&BeginSaleHook, "WorldService.BeginSale");
        _robotSellLoadOrig = Hooks.Install(Il2Cpp.Method(_robotClass, "TrySellCollectedCarrots", 2),
            (nint)(delegate* unmanaged<nint, nint, byte, nint, byte>)&RobotSellLoadHook, "Robot.TrySellCollectedCarrots");
        _robotSellBoxOrig = Hooks.Install(Il2Cpp.Method(_robotClass, "SellBox", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&RobotSellBoxHook, "Robot.SellBox");
    }

    private static void ForgetTally()
    {
        (_ownTally, _tallyRun, _catchesBefore, _walkedFrom) = (new double[TallyBook.All], (ulong)Random.Shared.NextInt64(), CatchesAnnounced - CatchesGivenBack, null);
        (_tallyTold, _tableTold, _book, _tally) = ([], [], new(), null);
        TallyPlayers.Clear();
    }

    // ---------------------------------------------------------------- counting

    /// <summary>Only together with others: what this player does here while a friend's world is still on its way is no part of it.</summary>
    private static void CountOwn(Counted what, double n = 1)
    {
        if (Counting) _ownTally[(int)what] += n;
    }

    private static bool Counting => _net != null && !_applyingRemote && _loadingDepth == 0 && InHostsWorld;

    public static void TallyEmote() => CountOwn(Counted.Emotes);

    /// <summary>Each carrot that a player gets out of the ground. Without a tool it is one that goes off: nobody knows who set it off.</summary>
    [UnmanagedCallersOnly]
    private static void PlayerPullHook(nint self, Vec3* at, nint tool, nint method)
    {
        if (tool != 0 && !_applyingRemote)
        {
            CarrotsHarvested++;
            CountOwn(Counted.Pulled);
            if (*(int*)(tool + _tallyToolOff) is ToolGrenadeLauncher or ToolAirStrike) CountOwn(Counted.Blasted);
        }
        ((delegate* unmanaged<nint, Vec3*, nint, nint, void>)_playerPullOrig)(self, at, tool, method);
    }

    private const int ToolGrenadeLauncher = 3, ToolAirStrike = 4; // of ToolType

    /// <summary>Each carrot that goes into the player's bag, also by a drone.</summary>
    [UnmanagedCallersOnly]
    private static void PlayerPickupHook(nint self, int tool, nint method)
    {
        CountOwn(Counted.Collected);
        ((delegate* unmanaged<nint, int, nint, void>)_playerPickupOrig)(self, tool, method);
    }

    /// <summary>robot is a RobotType? : its first byte says if it is one. A sell point that was just bought has none.</summary>
    [UnmanagedCallersOnly]
    private static void RobotPullHook(nint self, long robot, nint method)
    {
        if ((byte)robot != 0) CountOwn(Counted.RobotsPulled);
        ((delegate* unmanaged<nint, long, nint, void>)_robotPullOrig)(self, robot, method);
    }

    [UnmanagedCallersOnly]
    private static void RobotPickupHook(nint self, int robot, nint method)
    {
        CountOwn(Counted.RobotsCollected);
        ((delegate* unmanaged<nint, int, nint, void>)_robotPickupOrig)(self, robot, method);
    }

    /// <summary>Everything that is sold begins here, in the game of whoever sells it. What was on its way when a world was saved is paid
    /// without this when it is loaded.</summary>
    [UnmanagedCallersOnly]
    private static nint BeginSaleHook(nint self, int amount, int field, nint fields, nint method)
    {
        try { if (amount > 0 && Counting) CountOwn(_robotSells > 0 ? Counted.RobotsCoins : Counted.Coins, (double)amount * CarrotPrice()); }
        catch (Exception e) { LogOnceSync("BeginSale hook", e); }
        return ((delegate* unmanaged<nint, int, int, nint, nint, nint>)_beginSaleOrig)(self, amount, field, fields, method);
    }

    [UnmanagedCallersOnly]
    private static byte RobotSellLoadHook(nint self, nint sellPoint, byte how, nint method)
    {
        _robotSells++;
        try { return ((delegate* unmanaged<nint, nint, byte, nint, byte>)_robotSellLoadOrig)(self, sellPoint, how, method); }
        finally { _robotSells--; }
    }

    [UnmanagedCallersOnly]
    private static void RobotSellBoxHook(nint self, nint method)
    {
        _robotSells++;
        try { ((delegate* unmanaged<nint, nint, void>)_robotSellBoxOrig)(self, method); }
        finally { _robotSells--; }
    }

    /// <summary>Over the ground: an elevator doesn't count, nor does a jump from one teleport stone to another.</summary>
    private static void Walk()
    {
        var at = InHostsWorld ? Mod.LocalLook()?.pos : null;
        if (at is { } to && _walkedFrom is { } from)
        {
            float dx = to.X - from.X, dz = to.Z - from.Z, metres = MathF.Sqrt(dx * dx + dz * dz);
            if (metres < 10) CountOwn(Counted.Walked, metres);
        }
        _walkedFrom = at;
    }

    private static long[] OwnTally()
    {
        _ownTally[(int)Counted.Mandragoras] = Math.Max(0, CatchesAnnounced - CatchesGivenBack - _catchesBefore);
        return [.. _ownTally.Select(n => (long)Math.Clamp(n, 0, TallyBook.Most))];
    }

    // ---------------------------------------------------------------- telling each other

    /// <summary>Every frame of a session, also at the main menu.</summary>
    internal static void TallyTick()
    {
        if (Groups.Tally.Off || _net is not { } net) return;
        float now = Unity.RealTime;
        if (now < _nextWalk) return;
        _nextWalk = now + 0.25f;
        Walk();
        if (now < _nextTally) return;
        _nextTally = now + Math.Max(2f, net.Peers.Count / 2f); // with many players there is more to say to more of them
        if (net.IsHost) ShareTally(net, now);
        else if (net.InTouch && InHostsWorld) TellTally(now);
    }

    /// <summary>Client: the sums, not what was added: one that comes late or twice does no harm.</summary>
    private static void TellTally(float now)
    {
        var own = OwnTally();
        if (now < _nextTallyAnyway && own.AsSpan().SequenceEqual(_tallyTold)) return;
        (_tallyTold, _nextTallyAnyway) = (own, now + 20);
        Send(Ev.Tally, w => TallyBook.WriteReport(w, _tallyRun, own));
    }

    private const string Hosts = ""; // in place of a player id. Nobody else's is empty.

    private static void ShareTally(Net net, float now)
    {
        _book.Report(Hosts, net.MyName, _tallyRun, OwnTally());
        if (_book.Count < 2) return;
        var others = net.Peers.Values.Where(p => p.PlayerId is { Length: > 0 }).ToList();
        _tally = _book.Table([Hosts, .. others.Select(p => p.PlayerId!)], TallyPlayers);
        _tally.Me = TallyPlayers.IndexOf(Hosts);
        var all = TablePacket(-1);
        if (now < _nextTallyAnyway && all.AsSpan().SequenceEqual(_tableTold)) return;
        (_tableTold, _nextTallyAnyway) = (all, now + 20);
        foreach (var p in others)
            if (!p.Away) net.SendEventTo(p.Id, TablePacket(TallyPlayers.IndexOf(p.PlayerId!))); // whoever is away gets the next one
    }

    private static byte[] TablePacket(int me) => Packet(Ev.TallyShare, w => _tally!.Write(w, me));

    private static void ApplyTally(byte origin, Ev kind, BinaryReader r)
    {
        if (kind == Ev.TallyShare)
        {
            if (TallyTable.Read(r, Net.CleanName) is { } table) _tally = table;
        }
        else if (kind == Ev.Tally && TallyBook.ReadReport(r) is { } told && _net!.Peers.TryGetValue(origin, out var peer) && peer.PlayerId is { Length: > 0 } id)
            _book.Report(id, peer.Name, told.Run, told.Counts, origin);
    }

    // ---------------------------------------------------------------- control port

    /// <summary>{"cmd":"tally"}: what was counted here, and what the page shows. "fill":17: for a picture, a page with so many players.</summary>
    private static void TallyCommand(JsonElement req, Utf8JsonWriter w)
    {
        if (req.TryGetProperty("fill", out var fill))
        {
            var (book, here) = (new TallyBook(), new HashSet<string>());
            for (int i = 0; i < fill.GetInt32(); i++)
            {
                long n = 3 + i * 7919L % 97;
                book.Report($"{i}", $"Player Number {i}", 1, [n * 31, n * 29, n * n * n * n * 997, n * 97 % 800, n % 5, n % 41, n * 263, n, n, n * n], (byte)i);
                if (i % 6 != 5) here.Add($"{i}");
            }
            _tally = book.Table(here, []);
            _tally.Me = _tally.Rows.Count / 3;
        }
        w.WriteNumber("harvested", CarrotsHarvested);
        void Counts(string name, IEnumerable<long> counts)
        {
            w.WriteStartObject(name);
            foreach (var (n, i) in counts.Select((n, i) => (n, i))) w.WriteNumber($"{(Counted)i}", n);
            w.WriteEndObject();
        }
        Counts("own", OwnTally());
        w.WriteBoolean("shown", Evening != null);
        w.WriteStartArray("rows");
        foreach (var row in _tally?.Rows ?? [])
        {
            w.WriteStartObject();
            w.WriteString("name", row.Name);
            w.WriteNumber("player", row.Player);
            w.WriteBoolean("here", row.Here);
            w.WriteString("title", row.Title?.ToString() ?? "");
            Counts("counts", row.Counts);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("robots");
        foreach (long n in _tally?.Robots ?? []) w.WriteNumberValue(n);
        w.WriteEndArray();
        w.WriteNumber("me", _tally?.Me ?? -1);
        w.WriteNumber("more", _tally?.More ?? 0);
    }
}
