using static Qcmp.Way;
using static Qcmp.Joining;
using static Qcmp.Gap;
using static Qcmp.Twice;
using static Qcmp.Part;

namespace Qcmp;

/// <summary>The events: what has to arrive, once and in order. The number is the first byte of each. A new one takes any number that is
/// free, and a line in Messages.</summary>
internal enum Ev : byte
{
    CoinsDelta = 1, FieldCollect = 2, CarrotDug = 4,
    WorldRequest = 10, WorldSnapshot = 11, WorldChunk = 12, WorldDone = 13, WorldPad = 14,
    GateUnlocked = 20, ChestOpened = 21, FieldKeyClaimed = 22, LooseKeyTaken = 23, ToolUnlocked = 24, UpgradeUnlocked = 25,
    Objective = 26, PickedUp = 27, ZoneUnlocked = 28, PropPulled = 29,
    InvReport = 30, InvAssign = 31, Chat = 32, Ping = 33, BossField = 34,
    DoorState = 40, HingeDoorState = 41, CoinPileTaken = 42, SellPointUnlocked = 43, TeleportStoneActivated = 44,
    ChainStoneActivated = 45, RabbitHoleFed = 46, GreatGateOpened = 47, SafeOpened = 48,
    RaftReleased = 50, BridgePopped = 51, TargetShattered = 52, WildCarrotGone = 53,
    BossHit = 54, BossWave = 55, BossEffect = 56, BossCarrotOut = 57, BossCarrotEnded = 58,
    CarrotBlast = 60, CarrotTaken = 61, BoxSpawn = 62, BoxDespawn = 63, BoxOwner = 64, BoxTable = 65,
    RobotPurchased = 66, MandraDamage = 67, MandraCaught = 68, RobotCarry = 69, RobotRelease = 70, ElevatorCall = 71, HatchOpened = 72,
    Explosion = 73, PropTakeAsk = 74, PropTaken = 75, PropPlaced = 76, PropInstallAsk = 77, PropInstalled = 78, PropRefused = 79,
    BeaconPlaced = 80, CarrotMoved = 81, CarrotAsk = 82, CarrotBlock = 83, CarrotWant = 84, CarrotRestore = 85, WildCarrotWoke = 86,
    LootShare = 87, LootAsk = 88, LootTaken = 89, Tweaks = 90, Emotes = 91, Mods = 92, LootMoved = 93,
    CarrotLate = 94, CarrotUnsold = 95, CarrotNews = 96, InvShare = 97, Tally = 98, TallyShare = 99,
    Contest = 100, ContestCount = 101, Shot = 102, Boomerang = 104, Plane = 105, Lobby = 107,
}

/// <summary>The streams: what goes on all the time, where the newest counts and one that gets lost doesn't matter.</summary>
internal enum StreamKind : byte { Boxes = 1, Robots = 2, Creatures = 3, Wallet = 4, Elevators = 5, Carrots = 6, Boss = 7, Drones = 8 }

/// <summary>Who says it, and who hears it.</summary>
internal enum Way : byte
{
    /// <summary>Only the host says it. From anyone else it is refused.</summary>
    FromHost,
    /// <summary>Only the others say it, and only the host does anything about it.</summary>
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

/// <summary>What becomes of it when the connection of whoever says or hears it is away for longer than Net.TimeoutMs, and then goes on
/// in the same world (Net.HoldMs). It comes up to two minutes late then, after all that the same player said before, and the others have
/// played on meanwhile: they may have done the same, or the opposite.</summary>
internal enum Gap : byte
{
    /// <summary>It is right whenever it comes: it adds up, or doing it again changes nothing, or whoever applies it sees to it that
    /// only one of two counts (the column Twice, the host's list of who took what).</summary>
    CatchUp,
    /// <summary>The last one counts. The host says it back, so that it is the last one for whoever was away as well.</summary>
    SayBack,
    /// <summary>It was good for that moment only, like a noise, or is about something that only moves in the host's world and stood
    /// still here. It isn't kept for someone who is away, and doesn't count if it comes late.</summary>
    Skip,
    /// <summary>It can't be made up for: then the connection is given up, and the world is loaded again.</summary>
    Reload,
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

/// <summary>Who applies it: the file of that name, and no other.</summary>
internal enum By : byte
{
    Sync, Session, Join, Players, Chat, Pings, Tweaks, EmoteNode, ModsTalk, CarrotCheck, Contest, Tally,
    World, Interactables, Creatures, Boss, Taken, Flight, Shots, Throws, Loot, Boxes, Robots, Elevators, Propellers, Beacons, Expansion, Objectives, Wallet, Drones,
}

/// <summary>What a message is made of. Guard.In reads each of them, and refuses what the game can't live with.</summary>
internal enum Part : byte
{
    U8, I32, F32, F64, Text,
    /// <summary>A number the game itself lets be infinite.</summary>
    AnyF32,
    /// <summary>A place in the world; any three numbers; a rotation; one as the streams have it (Poses.cs).</summary>
    Place, Triple, Rotation, Turn,
    /// <summary>The number of a field (-1: none), of a carrot, of one of the boss's carrots.</summary>
    Field, Carrot, Loot,
    /// <summary>Where a carrot lies: place, rotation, size and field.</summary>
    Pose,
    /// <summary>So many carrots or the like; at least one of them; more or less of them; a list of Amount.</summary>
    Amount, Some, Change, Amounts,
    /// <summary>Of the carrot check: the number of a block, a list of blocks with their hashes, which 8 carrots and a hash for each.</summary>
    Block, Hashes, Bits,
    /// <summary>The level of an upgrade.</summary>
    Level,
    /// <summary>The metres a blast reaches; what it does to a creature or a carrot.</summary>
    Blast, Damage,
    /// <summary>How fast something starts to fly: metres per second, along each axis.</summary>
    Speed,
    /// <summary>F32: not below zero; above zero.</summary>
    NotNegative, Positive,
    /// <summary>I32, not below zero.</summary>
    Size,
    /// <summary>U8, up to 3.</summary>
    UpTo3,
    /// <summary>The player who says it: nobody speaks for another one, or only the host does.</summary>
    Self, SelfOrHost,
    /// <summary>The number of a box that whoever says it made.</summary>
    OwnBox,
    /// <summary>A byte, and only if it says so what comes with it.</summary>
    Flight, Animation, Caught,
    /// <summary>A carrot the boss threw or called up: from the byte that says which, to the end.</summary>
    BossCarrot,
    /// <summary>A number, and then so many times what stands behind this, to the end of the message.</summary>
    TimesU8, TimesU16,
    /// <summary>Whatever else there is: who applies it checks it.</summary>
    Rest,
}

/// <summary>A line of the tables below. No column has a default, so that a new message can't forget one.</summary>
internal sealed record Message(byte Number, Way Way, Joining Joining, Gap Gap, Twice Twice, By By, Part[] Layout)
{
    public Message(Ev kind, Way way, Joining joining, Gap gap, Twice twice, By by, Part[] layout) : this((byte)kind, way, joining, gap, twice, by, layout) { }
    /// <summary>A stream waits for nobody, the next one is on its way.</summary>
    public Message(StreamKind kind, Way way, By by, Part[] layout) : this((byte)kind, way, Drop, Skip, No, by, layout) { }
}

/// <summary>
/// All that the games say to each other, and everything that has to be known about each of them. A new message needs its line here and
/// a case in the file that applies it; harness/guardcheck finds what is missing. No game calls in here.
/// </summary>
internal static class Messages
{
    /// <summary>An event as it goes to the others.</summary>
    public static byte[] Packet(Ev kind, Action<BinaryWriter> body)
    {
        var ms = new MemoryStream(16);
        using (var w = new BinaryWriter(ms)) { w.Write((byte)kind); body(w); }
        return ms.ToArray();
    }

    public static readonly Message[] Events =
    [
        // the wallet, fields and carrots
        new(Ev.CoinsDelta, Everyone, Hold, CatchUp, No, By.Sync, [F32]),
        new(Ev.FieldCollect, Everyone, Hold, CatchUp, No, By.Sync, [Field, Some]),
        new(Ev.CarrotDug, Everyone, Hold, CatchUp, No, By.Sync, [Text, Carrot, Field, UpTo3]),
        new(Ev.CarrotBlast, Everyone, Hold, CatchUp, No, By.Flight, [Text, Place, Blast, Triple, Damage]),
        new(Ev.Explosion, Everyone, Drop, Skip, No, By.Flight, [Place, Triple, Blast, U8]), // only its flash and bang: what it digs up is a CarrotBlast
        new(Ev.Shot, Everyone, Drop, Skip, No, By.Shots, [Place, Speed, U8]), // a grenade in the air, only to look at: its Explosion ends it
        new(Ev.Boomerang, Everyone, Drop, Skip, No, By.Throws, [U8, U8, Place, Speed, Blast]), // in the air, only to look at: which, what happened, how far it goes
        new(Ev.Plane, Everyone, Drop, Skip, No, By.Throws, [Place, Speed, NotNegative, Positive, NotNegative]), // of an air strike, as well
        new(Ev.CarrotMoved, Everyone, Hold, SayBack, No, By.Flight, [Text, Carrot, Pose]),
        new(Ev.CarrotTaken, Everyone, Hold, CatchUp, Own, By.Taken, [Text, Carrot, Field, NotNegative]),
        new(Ev.CarrotLate, FromHost, Hold, CatchUp, No, By.Taken, [I32, Field]),
        new(Ev.CarrotUnsold, Everyone, Hold, CatchUp, No, By.Taken, [Field, Some]),

        // the carrot check: what was asked about another world needs no answer
        new(Ev.CarrotAsk, ToHost, Drop, CatchUp, No, By.CarrotCheck, [Text, I32, I32, Hashes]),
        new(Ev.CarrotNews, FromHost, Drop, CatchUp, No, By.CarrotCheck, [Text, Hashes]),
        new(Ev.CarrotBlock, FromHost, Drop, CatchUp, No, By.CarrotCheck, [Text, Block, I32, Bits, Bits, Bits]),
        new(Ev.CarrotWant, ToHost, Drop, CatchUp, No, By.CarrotCheck, [Text, TimesU16, I32]),
        new(Ev.CarrotRestore, FromHost, Drop, CatchUp, No, By.CarrotCheck, [Text, Carrot, Pose]),

        // joining, and what each player has
        new(Ev.WorldRequest, ToHost, Now, Reload, No, By.Join, [Text]),
        new(Ev.WorldSnapshot, FromHost, Now, Reload, No, By.Join, []),
        new(Ev.WorldPad, FromHost, Now, Reload, No, By.Join, [Rest]),
        new(Ev.WorldChunk, FromHost, Now, Reload, No, By.Join, [Size, Rest]),
        new(Ev.WorldDone, FromHost, Now, Reload, No, By.Join, [Size, I32]),
        new(Ev.InvReport, ToHost, Now, CatchUp, No, By.Players, [Rest]),
        new(Ev.InvAssign, FromHost, Now, Reload, No, By.Players, [Text, Rest]),
        new(Ev.InvShare, FromHost, Hold, CatchUp, No, By.Players, [Text, Text, Rest]), // newer than the world, and forgotten when it loads

        // things of the world, each by the id it has in the save
        new(Ev.GateUnlocked, Everyone, Hold, CatchUp, PaysKey, By.World, [Text]),
        new(Ev.ChestOpened, Everyone, Hold, CatchUp, GetsCoins, By.World, [Text]),
        new(Ev.FieldKeyClaimed, Everyone, Hold, CatchUp, GetsKey, By.World, [Text]),
        new(Ev.LooseKeyTaken, Everyone, Hold, CatchUp, No, By.World, [Place]),
        new(Ev.ToolUnlocked, Everyone, Hold, CatchUp, PaysCoins, By.World, [I32]),
        new(Ev.UpgradeUnlocked, Everyone, Hold, CatchUp, PaysUltimate, By.World, [Text, Level]),
        new(Ev.DoorState, Everyone, Hold, SayBack, No, By.Interactables, [Text, U8, Rotation]),
        new(Ev.HingeDoorState, Everyone, Hold, SayBack, No, By.Interactables, [Text, U8, F32]),
        new(Ev.CoinPileTaken, Everyone, Hold, CatchUp, GetsCoins, By.Interactables, [Text]),
        new(Ev.SellPointUnlocked, Everyone, Hold, CatchUp, PaysCoins, By.Interactables, [Text]),
        new(Ev.TeleportStoneActivated, Everyone, Hold, CatchUp, PaysMandragora, By.Interactables, [Text]),
        new(Ev.ChainStoneActivated, Everyone, Hold, CatchUp, PaysMandragora, By.Interactables, [Text]),
        new(Ev.RabbitHoleFed, Everyone, Hold, CatchUp, PaysMandragora, By.Interactables, [Text, Some]),
        new(Ev.GreatGateOpened, Everyone, Hold, CatchUp, No, By.Interactables, [Text]),
        new(Ev.SafeOpened, Everyone, Hold, CatchUp, No, By.Interactables, [Text]),
        new(Ev.Objective, Everyone, Hold, CatchUp, No, By.Objectives, [Text, TimesU8, Text, Some]),
        new(Ev.PickedUp, Everyone, Hold, CatchUp, No, By.Objectives, [U8, Text]),
        new(Ev.ZoneUnlocked, Everyone, Hold, CatchUp, No, By.Objectives, [Text, F32]),
        new(Ev.PropPulled, Everyone, Hold, CatchUp, GetsCoins, By.Objectives, [Text, NotNegative, U8]),
        new(Ev.RaftReleased, Everyone, Hold, CatchUp, No, By.Expansion, [Text]),
        new(Ev.BridgePopped, Everyone, Hold, CatchUp, No, By.Expansion, [Text, U8]),
        new(Ev.TargetShattered, Everyone, Hold, CatchUp, No, By.Expansion, [Text]),
        new(Ev.WildCarrotWoke, Everyone, Hold, CatchUp, No, By.Expansion, [Text, Self, Place, Text]),
        new(Ev.WildCarrotGone, Everyone, Hold, CatchUp, No, By.Expansion, [Text, U8]),
        new(Ev.ElevatorCall, ToHost, Hold, Skip, No, By.Elevators, [I32, U8, U8]),
        new(Ev.HatchOpened, Everyone, Hold, CatchUp, No, By.Elevators, [Text]),
        new(Ev.BeaconPlaced, Everyone, Hold, CatchUp, Own, By.Beacons, [Place]),

        // the boss: the host runs it. Blows and noises of a fight are over after loading; the next stream shows where it is.
        new(Ev.BossField, FromHost, Hold, CatchUp, No, By.Boss, [Field, Change]),
        new(Ev.BossHit, ToHost, Hold, Skip, No, By.Boss, [Positive, U8, Triple, Triple]),
        new(Ev.BossWave, FromHost, Drop, Skip, No, By.Boss, [Triple, Triple, F32, F32, I32, F32, F32, F32]),
        new(Ev.BossEffect, FromHost, Drop, Skip, No, By.Boss, [U8, Place, F32, F32]),
        new(Ev.BossCarrotOut, FromHost, Drop, Skip, No, By.Boss, [I32, BossCarrot]),
        new(Ev.BossCarrotEnded, Everyone, Drop, CatchUp, No, By.Boss, [I32, U8]),

        // its carrots for everyone: players say what they picked up or moved, the host decides
        new(Ev.LootShare, FromHost, Hold, CatchUp, No, By.Loot, [Text, TimesU16, Loot, Pose, Flight]),
        new(Ev.LootAsk, ToHost, Hold, CatchUp, No, By.Loot, []),
        new(Ev.LootTaken, ViaHost, Hold, CatchUp, Own, By.Loot, [TimesU16, Loot, Field]),
        new(Ev.LootMoved, ViaHost, Hold, CatchUp, Own, By.Loot, [TimesU16, Loot, Pose]),

        // boxes: everyone claims them for themselves only
        new(Ev.BoxSpawn, Everyone, Hold, CatchUp, No, By.Boxes, [OwnBox, Place, Rotation, Amount, Amounts]),
        new(Ev.BoxDespawn, Everyone, Hold, CatchUp, Own, By.Boxes, [I32, U8]),
        new(Ev.BoxOwner, Everyone, Hold, CatchUp, Own, By.Boxes, [I32, Self, Amount, Amounts, U8]),
        new(Ev.BoxTable, FromHost, Hold, Reload, No, By.Boxes, [TimesU16, I32, U8, Place, Amount]),

        // creatures and robots; the host also says who carries what to someone who joins
        new(Ev.MandraDamage, ToHost, Hold, Skip, No, By.Creatures, [Text, Damage, U8]),
        new(Ev.MandraCaught, Everyone, Hold, CatchUp, Own, By.Creatures, [Text]),
        new(Ev.RobotPurchased, Everyone, Hold, CatchUp, PaysCoins, By.Robots, [Text]),
        new(Ev.RobotCarry, Everyone, Hold, CatchUp, Own, By.Robots, [Text, SelfOrHost]),
        new(Ev.RobotRelease, Everyone, Hold, CatchUp, No, By.Robots, [Text, Place, Rotation]),

        // propellers: players ask, the host answers, and everyone puts down their own
        new(Ev.PropTakeAsk, ToHost, Hold, Skip, Own, By.Propellers, [I32, Self]),
        new(Ev.PropTaken, FromHost, Hold, CatchUp, No, By.Propellers, [I32, U8]),
        new(Ev.PropPlaced, Everyone, Hold, CatchUp, No, By.Propellers, [I32, Self, Place]),
        new(Ev.PropInstallAsk, ToHost, Hold, Skip, Own, By.Propellers, [Text, I32, Self]),
        new(Ev.PropInstalled, FromHost, Hold, CatchUp, No, By.Propellers, [Text, I32, U8]),
        new(Ev.PropRefused, FromHost, Hold, CatchUp, No, By.Propellers, [I32, U8, U8]),

        // between the players, and the mods
        new(Ev.Lobby, FromHost, Now, CatchUp, No, By.Session, [I32, I32]), // the two halves of the Steam lobby's number
        new(Ev.Chat, Everyone, Now, CatchUp, No, By.Chat, [Text]),
        new(Ev.Ping, Everyone, Now, Skip, No, By.Pings, [Place]), // about a place in the world, but it changes nothing there: who loads leaves it out (Pings.Receive)
        new(Ev.Tweaks, ViaHost, Now, CatchUp, No, By.Tweaks, [Rest]),
        new(Ev.Emotes, ViaHost, Now, CatchUp, No, By.EmoteNode, [Rest]),
        new(Ev.Mods, ViaHost, Now, CatchUp, No, By.ModsTalk, [Rest]),
        new(Ev.Tally, ToHost, Now, CatchUp, No, By.Tally, [Rest]),
        new(Ev.TallyShare, FromHost, Now, CatchUp, No, By.Tally, [Rest]),
        // the harvest contest, about once a second: all of it each time, so nobody misses the one before
        new(Ev.Contest, FromHost, Now, Skip, No, By.Contest, [I32, UpTo3, Size, Size, TimesU8, U8, UpTo3, Amount, Text]),
        new(Ev.ContestCount, ToHost, Now, Skip, No, By.Contest, [I32, Amount, UpTo3]),
    ];

    public static readonly Message[] Streams =
    [
        // only boxes and robots can be in someone else's hands, and drones are their player's
        new(StreamKind.Boxes, Everyone, By.Boxes, [TimesU16, I32, Place, Turn, U8]),
        new(StreamKind.Robots, Everyone, By.Robots, [TimesU16, I32, Place, Turn, Animation]),
        new(StreamKind.Drones, Everyone, By.Drones, [TimesU16, I32, Place, Turn]), // those of the player who says it
        new(StreamKind.Creatures, FromHost, By.Creatures, [TimesU16, I32, Place, Turn, I32, AnyF32, Caught]),
        new(StreamKind.Wallet, FromHost, By.Wallet, [I32, F64]),
        new(StreamKind.Elevators, FromHost, By.Elevators, [TimesU16, I32, U8, U8, Place, Triple]),
        new(StreamKind.Carrots, FromHost, By.CarrotCheck, [TimesU8, Text, I32, Hashes]),
        new(StreamKind.Boss, FromHost, By.Boss, [U8, U8, I32, U8, Place, Rotation, Triple, AnyF32, I32, TimesU8, I32, AnyF32]),
    ];

    private static readonly Message?[] EventsByNumber = ByNumber(Events), StreamsByNumber = ByNumber(Streams);

    public static Message? Event(byte number) => EventsByNumber[number];
    public static Message? Stream(byte number) => StreamsByNumber[number];
    public static Message Of(Ev kind) => EventsByNumber[(byte)kind]!;

    /// <summary>The part of the mod that applies them is off (Groups.cs): from now on they are as unknown as a number that nothing has.</summary>
    public static void Without(By by)
    {
        foreach (var m in Events) if (m.By == by) EventsByNumber[m.Number] = null;
        foreach (var m in Streams) if (m.By == by) StreamsByNumber[m.Number] = null;
    }

    private static Message?[] ByNumber(Message[] all)
    {
        var table = new Message?[256];
        foreach (var m in all) table[m.Number] = m;
        return table;
    }
}
