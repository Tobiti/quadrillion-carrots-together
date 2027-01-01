using static Qcmp.Way;
using static Qcmp.Joining;
using static Qcmp.Twice;

namespace Qcmp;

/// <summary>The events: what has to arrive, once and in order. The number is the first byte of each. A new one takes any number that is
/// free, a line in Messages and a rule in Guard.cs.</summary>
internal enum Ev : byte
{
    CoinsDelta = 1, FieldCollect = 2, CarrotDug = 4,
    WorldRequest = 10, WorldSnapshot = 11, WorldChunk = 12, WorldDone = 13, WorldPad = 14,
    GateUnlocked = 20, ChestOpened = 21, FieldKeyClaimed = 22, LooseKeyTaken = 23, ToolUnlocked = 24, UpgradeUnlocked = 25,
    Objective = 26, PickedUp = 27, ZoneUnlocked = 28, PropPulled = 29,
    InvReport = 30, InvAssign = 31, Chat = 32, BossField = 34,
    DoorState = 40, HingeDoorState = 41, CoinPileTaken = 42, SellPointUnlocked = 43, TeleportStoneActivated = 44,
    ChainStoneActivated = 45, RabbitHoleFed = 46, GreatGateOpened = 47, SafeOpened = 48,
    RaftReleased = 50, BridgePopped = 51, TargetShattered = 52, WildCarrotGone = 53,
    BossHit = 54, BossWave = 55, BossEffect = 56, BossCarrotOut = 57, BossCarrotEnded = 58,
    CarrotBlast = 60, CarrotTaken = 61, BoxSpawn = 62, BoxDespawn = 63, BoxOwner = 64, BoxTable = 65,
    RobotPurchased = 66, MandraDamage = 67, MandraCaught = 68, RobotCarry = 69, RobotRelease = 70, ElevatorCall = 71, HatchOpened = 72,
    Explosion = 73, PropTakeAsk = 74, PropTaken = 75, PropPlaced = 76, PropInstallAsk = 77, PropInstalled = 78, PropRefused = 79,
    BeaconPlaced = 80, CarrotMoved = 81, CarrotAsk = 82, CarrotBlock = 83, CarrotWant = 84, CarrotRestore = 85, WildCarrotWoke = 86,
    LootShare = 87, LootAsk = 88, LootTaken = 89, Tweaks = 90, Emotes = 91, Mods = 92, LootMoved = 93,
    CarrotLate = 94, CarrotUnsold = 95, CarrotNews = 96,
}

/// <summary>The streams: what goes on all the time, where the newest counts and one that gets lost doesn't matter.</summary>
internal enum StreamKind : byte { Boxes = 1, Robots = 2, Creatures = 3, Wallet = 4, Elevators = 5, Carrots = 6, Boss = 7 }

/// <summary>Who says it, and who hears it.</summary>
internal enum Way : byte
{
    /// <summary>Only the host says it. From anyone else it is refused.</summary>
    FromHost,
    /// <summary>Only the others say it, and only to the host.</summary>
    ToHost,
    /// <summary>Anyone says it to everyone: the host passes on what it gets.</summary>
    Everyone,
    /// <summary>Anyone says it, but what comes from one of the others is only for the host: it tells the rest itself what they need.</summary>
    ViaHost,
}

/// <summary>What happens to it while this game is still loading the host's world.</summary>
internal enum Joining : byte
{
    /// <summary>It isn't about the world: as ever.</summary>
    Now,
    /// <summary>It is newer than the world that is loaded: it waits, and is done after that.</summary>
    Hold,
    /// <summary>It is over by then.</summary>
    Drop,
}

/// <summary>What is done about two players who did it at the same moment, each before they heard of the other.</summary>
internal enum Twice : byte
{
    /// <summary>Nothing. For most nothing has to be: both count, or the second changes nothing any more.</summary>
    No,
    /// <summary>The file that applies it sees to it.</summary>
    Own,
    /// <summary>These can be done only once. Whoever was second takes back what it cost or gave them (Twice.cs).</summary>
    PaysKey, GetsKey, PaysCoins, GetsCoins,
    /// <summary>It gives an ultimate point for the mandragora.</summary>
    PaysMandragora,
    /// <summary>An upgrade: ultimate points or coins.</summary>
    PaysUltimate,
}

/// <summary>A line of the tables below. No column has a default, so that a new message can't forget one.</summary>
internal sealed record Message(byte Number, Way Way, Joining Joining, Twice Twice)
{
    public Message(Ev kind, Way way, Joining joining, Twice twice) : this((byte)kind, way, joining, twice) { }
    /// <summary>A stream waits for nobody, the next one is on its way.</summary>
    public Message(StreamKind kind, Way way) : this((byte)kind, way, Drop, No) { }
}

/// <summary>
/// All that the games say to each other, and everything that has to be known about each of them. A new message needs its line here;
/// harness/guardcheck finds the one that has none. No game calls in here.
/// Should a connection that broke ever go on in the same world, one more column has to say what becomes of each that was said in between:
/// made up for, or left out.
/// </summary>
internal static class Messages
{
    public static readonly Message[] Events =
    [
        // the wallet, fields and carrots
        new(Ev.CoinsDelta, Everyone, Hold, No),
        new(Ev.FieldCollect, Everyone, Hold, No),
        new(Ev.CarrotDug, Everyone, Hold, No),
        new(Ev.CarrotBlast, Everyone, Hold, No),
        new(Ev.Explosion, Everyone, Hold, No),
        new(Ev.CarrotMoved, Everyone, Hold, No),
        new(Ev.CarrotTaken, Everyone, Hold, Own),
        new(Ev.CarrotLate, FromHost, Hold, No),
        new(Ev.CarrotUnsold, Everyone, Hold, No),

        // the carrot check: what was asked about another world needs no answer
        new(Ev.CarrotAsk, ToHost, Drop, No),
        new(Ev.CarrotNews, FromHost, Drop, No),
        new(Ev.CarrotBlock, FromHost, Drop, No),
        new(Ev.CarrotWant, ToHost, Drop, No),
        new(Ev.CarrotRestore, FromHost, Drop, No),

        // joining, and what each player has
        new(Ev.WorldRequest, ToHost, Now, No),
        new(Ev.WorldSnapshot, FromHost, Now, No),
        new(Ev.WorldPad, FromHost, Now, No),
        new(Ev.WorldChunk, FromHost, Now, No),
        new(Ev.WorldDone, FromHost, Now, No),
        new(Ev.InvReport, ToHost, Now, No),
        new(Ev.InvAssign, FromHost, Now, No),

        // things of the world, each by the id it has in the save
        new(Ev.GateUnlocked, Everyone, Hold, PaysKey),
        new(Ev.ChestOpened, Everyone, Hold, GetsCoins),
        new(Ev.FieldKeyClaimed, Everyone, Hold, GetsKey),
        new(Ev.LooseKeyTaken, Everyone, Hold, No),
        new(Ev.ToolUnlocked, Everyone, Hold, PaysCoins),
        new(Ev.UpgradeUnlocked, Everyone, Hold, PaysUltimate),
        new(Ev.DoorState, Everyone, Hold, No),
        new(Ev.HingeDoorState, Everyone, Hold, No),
        new(Ev.CoinPileTaken, Everyone, Hold, GetsCoins),
        new(Ev.SellPointUnlocked, Everyone, Hold, PaysCoins),
        new(Ev.TeleportStoneActivated, Everyone, Hold, PaysMandragora),
        new(Ev.ChainStoneActivated, Everyone, Hold, PaysMandragora),
        new(Ev.RabbitHoleFed, Everyone, Hold, PaysMandragora),
        new(Ev.GreatGateOpened, Everyone, Hold, No),
        new(Ev.SafeOpened, Everyone, Hold, No),
        new(Ev.Objective, Everyone, Hold, No),
        new(Ev.PickedUp, Everyone, Hold, No),
        new(Ev.ZoneUnlocked, Everyone, Hold, No),
        new(Ev.PropPulled, Everyone, Hold, No),
        new(Ev.RaftReleased, Everyone, Hold, No),
        new(Ev.BridgePopped, Everyone, Hold, No),
        new(Ev.TargetShattered, Everyone, Hold, No),
        new(Ev.WildCarrotWoke, Everyone, Hold, No),
        new(Ev.WildCarrotGone, Everyone, Hold, No),
        new(Ev.ElevatorCall, ToHost, Hold, No),
        new(Ev.HatchOpened, Everyone, Hold, No),
        new(Ev.BeaconPlaced, Everyone, Hold, Own),

        // the boss: the host runs it. Blows and noises of a fight are over after loading; the next stream shows where it is.
        new(Ev.BossField, FromHost, Hold, No),
        new(Ev.BossHit, ToHost, Hold, No),
        new(Ev.BossWave, FromHost, Drop, No),
        new(Ev.BossEffect, FromHost, Drop, No),
        new(Ev.BossCarrotOut, FromHost, Drop, No),
        new(Ev.BossCarrotEnded, Everyone, Drop, No),

        // its carrots for everyone: players say what they picked up or moved, the host decides
        new(Ev.LootShare, FromHost, Hold, No),
        new(Ev.LootAsk, ToHost, Hold, No),
        new(Ev.LootTaken, ViaHost, Hold, Own),
        new(Ev.LootMoved, ViaHost, Hold, Own),

        // boxes: everyone claims them for themselves only
        new(Ev.BoxSpawn, Everyone, Hold, No),
        new(Ev.BoxDespawn, Everyone, Hold, Own),
        new(Ev.BoxOwner, Everyone, Hold, Own),
        new(Ev.BoxTable, FromHost, Hold, No),

        // creatures and robots; the host also says who carries what to someone who joins
        new(Ev.MandraDamage, Everyone, Hold, No),
        new(Ev.MandraCaught, Everyone, Hold, Own),
        new(Ev.RobotPurchased, Everyone, Hold, PaysCoins),
        new(Ev.RobotCarry, Everyone, Hold, Own),
        new(Ev.RobotRelease, Everyone, Hold, No),

        // propellers: players ask, the host answers, and everyone puts down their own
        new(Ev.PropTakeAsk, ToHost, Hold, Own),
        new(Ev.PropTaken, FromHost, Hold, No),
        new(Ev.PropPlaced, Everyone, Hold, No),
        new(Ev.PropInstallAsk, ToHost, Hold, Own),
        new(Ev.PropInstalled, FromHost, Hold, No),
        new(Ev.PropRefused, FromHost, Hold, No),

        // between the players, and the mods
        new(Ev.Chat, Everyone, Now, No),
        new(Ev.Tweaks, ViaHost, Now, No),
        new(Ev.Emotes, ViaHost, Now, No),
        new(Ev.Mods, ViaHost, Now, No),
    ];

    public static readonly Message[] Streams =
    [
        // only boxes and robots can be in someone else's hands
        new(StreamKind.Boxes, Everyone),
        new(StreamKind.Robots, Everyone),
        new(StreamKind.Creatures, FromHost),
        new(StreamKind.Wallet, FromHost),
        new(StreamKind.Elevators, FromHost),
        new(StreamKind.Carrots, FromHost),
        new(StreamKind.Boss, FromHost),
    ];

    private static readonly Message?[] EventsByNumber = ByNumber(Events), StreamsByNumber = ByNumber(Streams);

    public static Message? Event(byte number) => EventsByNumber[number];
    public static Message? Stream(byte number) => StreamsByNumber[number];
    public static Message Of(Ev kind) => EventsByNumber[(byte)kind]!;

    private static Message?[] ByNumber(Message[] all)
    {
        var table = new Message?[256];
        foreach (var m in all) table[m.Number] = m;
        return table;
    }
}
