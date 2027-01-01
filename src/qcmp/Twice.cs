namespace Qcmp;

/// <summary>
/// Two players who buy, open or feed the same thing at the same moment. Every game acts at once and tells the others
/// afterwards, so until the message is there both were first: both pay, but the thing is there only once (or both get
/// what is in it). Each then receives the very event it sent itself. The player with the lower number was first (the host
/// is 0); the other one takes back what it paid or got.
/// </summary>
internal static unsafe partial class Sync
{
    /// <summary>Longer than a message can be on its way, also if the connection of whoever says it was away meanwhile, and then that of
    /// whoever hears it (Net.HoldMs: also the host's counts, which needn't be ours).</summary>
    private static long TwiceMs => 20_000 + 2 * Math.Max(Net.HoldMs, 120_000);

    /// <summary>Something this player did that can only be done once, and what it changed for them.</summary>
    private sealed class Deed
    {
        public required byte[] Event;
        public required long At;
        public Twice Kind => Messages.Of((Ev)Event[0]).Twice;
        public int Keys, Mandragoras, Ultimate; // got (paid: less than zero)
        public float? Coins;                    // known once the frame is over
        public bool Lost;
    }

    private static readonly List<Deed> Deeds = new();
    private static float _frameCoinsPaid, _frameCoinsGot;
    private static int _ultimatePaid;
    /// <summary>What this player has too many of, until they have one again: some of it may be spent by now, and the game hands out an
    /// ultimate point only a moment after it was earned. By where the number is in the inventory.</summary>
    private static readonly Dictionary<int, int> Owed = new();
    public static long PaymentsReturned;

    /// <summary>What was sent to the others just now. The host never has to take anything back.</summary>
    private static void NoteDeed(Ev kind, byte[] payload)
    {
        if (_net is not { IsHost: false }) return;
        if (kind == Ev.CoinsDelta)
        {
            float coins = BitConverter.ToSingle(payload, 1);
            if (coins < 0) _frameCoinsPaid += coins; else _frameCoinsGot += coins;
            return;
        }
        if (kind == Ev.PropPulled && payload[^1] == 0) return; // the giant carrot isn't out yet: no coins
        var d = new Deed { Event = payload, At = NowMs };
        switch (d.Kind)
        {
            case Twice.PaysKey: d.Keys = -1; break;
            case Twice.GetsKey: d.Keys = 1; break;
            case Twice.PaysMandragora: d.Mandragoras = -1; d.Ultimate = 1; break;
            case Twice.PaysUltimate: d.Ultimate = -_ultimatePaid; break;
            case Twice.PaysCoins or Twice.GetsCoins: break; // known once the frame is over
            default: return;
        }
        Deeds.Add(d);
    }

    /// <summary>An event of another player, before it is applied: did this player do the same?</summary>
    private static void CheckTwice(byte origin, byte[] payload)
    {
        if (Deeds.Count == 0 || _net == null || origin >= _net.MyId || Messages.Of((Ev)payload[0]).Twice is Twice.No or Twice.Own) return;
        foreach (var d in Deeds)
            if (!d.Lost && d.Event.AsSpan().SequenceEqual(payload)) { d.Lost = true; return; }
    }

    /// <summary>Once per frame in gameplay.</summary>
    private static void TwiceTick()
    {
        if (_net is not { IsHost: false }) return;
        // The game takes or gives the coins in the same frame, some before and some after what they are for.
        foreach (var d in Deeds)
            d.Coins ??= d.Kind is Twice.GetsCoins ? _frameCoinsGot : d.Kind is Twice.PaysCoins or Twice.PaysUltimate ? _frameCoinsPaid : 0;
        if (Deeds.Count > 0)
        {
            var inv = Inventory();
            if (inv != 0) foreach (var d in Deeds) if (d.Lost) TakeBack(inv, d);
            Deeds.RemoveAll(d => (d.Lost && inv != 0) || NowMs - d.At > TwiceMs);
        }
        if (Owed.Count > 0) PayOwed();
        _frameCoinsPaid = _frameCoinsGot = 0;
    }

    private static void TakeBack(nint inv, Deed d)
    {
        foreach (var (off, got) in new[] { (_invKeysOff, d.Keys), (_invMandragorasOff, d.Mandragoras), (_invUltimateOff, d.Ultimate) })
            if (got > 0) Owe(off, got);
            else if (got < 0 && *(nint*)(inv + off) is var stat) SetStatInt(stat, StatInt(stat) - got);
        float back = -(d.Coins ?? 0);
        if (back != 0) CorrectWallet(inv, back);
        PaymentsReturned++;
        Log.Info($"{(Ev)d.Event[0]}: another player was first; taken back: coins {back:+0.##;-0.##;0}, keys {-d.Keys:+0;-0;0}, "
            + $"mandragoras {-d.Mandragoras:+0;-0;0}, ultimate points {-d.Ultimate:+0;-0;0}");
    }

    /// <summary>Coins that this player paid (or got, below zero) for nothing: back into the wallet, in every game. Not with Send:
    /// nobody bought or sold anything (NoteDeed).</summary>
    private static void CorrectWallet(nint inv, float back)
    {
        var stat = *(nint*)(inv + _invCoinsOff);
        double v = Math.Max(0, StatFloat(stat) + back - CoveredShortfall(back));
        Il2Cpp.Invoke(_statFloatSetExact, stat, (nint)(&v));
        if (_net != null && InHostsWorld) _net.SendEvent(Packet(Ev.CoinsDelta, w => w.Write(back)));
    }

    private static void Owe(int off, int n) => Owed[off] = Owed.GetValueOrDefault(off) + n;

    private static void PayOwed()
    {
        var inv = Inventory();
        if (inv == 0) return;
        foreach (var (off, owed) in Owed.ToList())
        {
            var stat = *(nint*)(inv + off);
            int has = StatInt(stat), n = Math.Min(has, owed);
            if (n <= 0) continue;
            SetStatInt(stat, has - n);
            if (n == owed) Owed.Remove(off); else Owed[off] = owed - n;
        }
    }

    // ---------------------------------------------------------------- the wallet at zero

    // Paid twice, the coins may not have been enough, and the wallet stops at zero. When the second payment comes back, what
    // was missing then must not come back with it: that would be new money.
    private static readonly List<(byte From, float Amount, long At)> Payments = new();
    private static double _shortfall;
    private static long _shortfallUntil;

    /// <summary>The wallet after another player's coins came or went.</summary>
    private static double WalletAfter(byte origin, double had, float delta)
    {
        double v = had + delta;
        Payments.RemoveAll(p => NowMs - p.At > TwiceMs);
        if (delta < 0) Payments.Add((origin, -delta, NowMs));
        else if (Payments.FindIndex(p => p.From == origin && p.Amount == delta) is >= 0 and var i)
        {
            Payments.RemoveAt(i); // exactly what they paid a moment ago: they take it back
            v -= CoveredShortfall(delta);
        }
        if (v >= 0) return v;
        if (NowMs > _shortfallUntil) _shortfall = 0;
        _shortfall -= v;
        _shortfallUntil = NowMs + TwiceMs;
        return 0;
    }

    private static double CoveredShortfall(float back)
    {
        if (NowMs > _shortfallUntil) return 0;
        double n = Math.Clamp(back, 0, _shortfall);
        _shortfall -= n;
        return n;
    }

    /// <summary>Another world, or the session ended.</summary>
    private static void ForgetDeeds()
    {
        Deeds.Clear();
        Payments.Clear();
        _frameCoinsPaid = _frameCoinsGot = 0;
        Owed.Clear();
        ForgetCaught();
        _ultimatePaid = 0;
        _shortfall = 0;
    }
}
