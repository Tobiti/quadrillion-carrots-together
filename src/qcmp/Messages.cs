namespace Qcmp;

/// <summary>The events: what has to arrive, once and in order. The number is the first byte of each. A new one takes any number that is
/// free, and needs a rule in Guard.cs.</summary>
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
