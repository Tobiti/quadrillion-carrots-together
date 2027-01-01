using System.Buffers.Binary;
using System.Numerics;

namespace Qcmp;

/// <summary>
/// What another player's PC may say. Every event and stream packet comes through here before the host passes it on and
/// before the game sees it: it has to be whole, its numbers have to be ones the game can live with, and what only the
/// host may say has to come from the host. A message without a rule here is refused, so a new one needs a rule
/// (harness/guardcheck finds the missing ones). No game calls in here.
///
/// This is about broken and made-up messages. Whether a player really had the coins for what they bought isn't known here.
/// </summary>
internal static class Guard
{
    /// <summary>Carrots in one message. Two of these still fit into an int, so that adding one can't turn a total negative.</summary>
    private const int MaxCount = 1_000_000_000;
    /// <summary>The game keeps a bit for each carrot that was dug up, so a number out of the network must not be any size.</summary>
    private const int MaxCarrotId = 100_000_000;
    /// <summary>The carrot check compares them in blocks of 256 (CarrotView): so many bits of the id are the place in one.</summary>
    public const int CarrotBlockBits = 8;
    private const int MaxFieldId = 100_000;
    /// <summary>The ids of the boss's shared carrots count down from here (Loot.cs). Not from -1: to the game that and -2 are
    /// special.</summary>
    public const int FirstLoot = -1000;
    /// <summary>The world is about 1 km wide. Something that falls through the floor keeps falling, and its owner's other
    /// things come in the same packet: this is hours of falling.</summary>
    private const float MaxCoordinate = 1e9f;
    /// <summary>Metres. A blast digs up all it reaches.</summary>
    private const float MaxBlast = 100;
    /// <summary>Bytes. As big as the reliable link makes its packets: that goes over the internet and Steam's relays in one piece.</summary>
    public const int MaxBundle = 1150;

    /// <summary>An event of player "from" (0 = the host). The numbers are those of Sync.Ev and the Ev constants beside it.</summary>
    public static bool Event(byte from, ReadOnlySpan<byte> payload)
    {
        var r = new In(payload);
        byte kind = r.Byte();
        bool host = from == 0;
        switch (kind)
        {
            // the wallet, fields and carrots
            case 1: r.Number(); break; // CoinsDelta
            case 2: r.Field(); r.Count(1); break; // FieldCollect
            case 4: r.Text(); r.Carrot(); r.Field(); r.Need(r.Byte() <= 3); break; // CarrotDug
            case 60: // CarrotBlast
                r.Text(); r.Place(); r.Blast();
                r.Numbers(3); r.Damage();
                break;
            case 61: r.Text(); r.Carrot(); r.Field(); r.Need(r.Number() >= 0); break; // CarrotTaken
            case 94: r.Need(host); r.Int(); r.Field(); break; // CarrotLate
            case 95: r.Field(); r.Count(1); break; // CarrotUnsold
            case 73: r.Place(); r.Numbers(3); r.Blast(); r.Byte(); break; // Explosion
            case 81: r.Text(); r.Carrot(); r.Pose(); break; // CarrotMoved
            case 82: r.Need(!host); r.Text(); r.Int(); r.Int(); r.Hashes(); break; // CarrotAsk
            case 83: r.Need(host); r.Text(); r.Block(); r.Int(); for (int i = 0; i < 3; i++) r.Skip(BitOperations.PopCount(r.Byte()) * 8); break; // CarrotBlock
            case 96: r.Need(host); r.Text(); r.Hashes(); break; // CarrotNews
            case 84: r.Need(!host); r.Text(); r.Skip(r.Short() * 4); break; // CarrotWant
            case 85: r.Need(host); r.Text(); r.Carrot(); r.Pose(); break; // CarrotRestore

            // joining
            case 10: r.Need(!host); r.Text(); break; // WorldRequest
            case 11 or 14: r.Need(host); break; // WorldSnapshot, WorldPad
            case 12: r.Need(host); r.Need(r.Int() >= 0); break; // WorldChunk
            case 13: r.Need(host); r.Need(r.Int() >= 0); r.Int(); break; // WorldDone
            case 30: r.Need(!host); break; // InvReport: PlayerInv.Read checks the rest
            case 31: r.Need(host); r.Text(); break; // InvAssign: the same

            // things of the world, each by the id it has in the save
            case 20 or 21 or 22: r.Text(); break; // GateUnlocked, ChestOpened, FieldKeyClaimed
            case 23: r.Place(); break; // LooseKeyTaken
            case 24: r.Int(); break; // ToolUnlocked
            case 25: r.Text(); r.Need(r.Int() is > 0 and <= 10_000); break; // UpgradeUnlocked
            case 26: // Objective
                r.Text();
                for (int n = r.Byte(); n > 0 && !r.Bad; n--) { r.Text(); r.Count(1); }
                break;
            case 27: r.Byte(); r.Text(); break; // PickedUp
            case 28: r.Text(); r.Number(); break; // ZoneUnlocked
            case 29: r.Text(); r.Need(r.Number() >= 0); r.Byte(); break; // PropPulled
            case 40: r.Text(); r.Byte(); r.Numbers(4); break; // DoorState
            case 41: r.Text(); r.Byte(); r.Number(); break; // HingeDoorState
            case 42 or 43 or 44 or 45 or 47 or 48: r.Text(); break; // CoinPileTaken, SellPointUnlocked, the stones, GreatGateOpened, SafeOpened
            case 46: r.Text(); r.Count(1); break; // RabbitHoleFed
            case 50 or 52: r.Text(); break; // RaftReleased, TargetShattered
            case 51 or 53: r.Text(); r.Byte(); break; // BridgePopped, WildCarrotGone
            case 86: r.Text(); r.Need(r.Byte() == from); r.Place(); r.Text(); break; // WildCarrotWoke
            case 72: r.Text(); break; // HatchOpened
            case 71: r.Need(!host); r.Int(); r.Byte(); r.Byte(); break; // ElevatorCall
            case 80: r.Place(); break; // BeaconPlaced

            // the boss: the host runs it
            case 34: r.Need(host); r.Field(); r.Need(r.Int() is >= -MaxCount and <= MaxCount); break; // BossField
            case 54: r.Need(!host); r.Need(r.Number() > 0); r.Byte(); r.Numbers(6); break; // BossHit
            case 55: r.Need(host); r.Numbers(8); r.Int(); r.Numbers(3); break; // BossWave
            case 56: r.Need(host); r.Byte(); r.Place(); r.Numbers(2); break; // BossEffect
            case 57: // BossCarrotOut
            {
                r.Need(host); r.Int();
                bool thrown = r.Byte() != 0;
                r.Place(); r.Place(); r.Number();
                if (thrown) { r.Number(); r.Int(); } else { r.Byte(); r.Text(); }
                break;
            }
            case 58: r.Int(); r.Byte(); break; // BossCarrotEnded

            // its carrots for everyone: players say what they picked up or moved, the host decides
            case 87: // LootShare
                r.Need(host); r.Text();
                for (int n = r.Short(); n > 0 && !r.Bad; n--) { r.Loot(); r.Pose(); if (r.Byte() != 0) r.Numbers(6); }
                break;
            case 88: r.Need(!host); break; // LootAsk
            case 89: // LootTaken
                for (int n = r.Short(); n > 0 && !r.Bad; n--) { r.Loot(); r.Field(); }
                break;
            case 93: for (int n = r.Short(); n > 0 && !r.Bad; n--) { r.Loot(); r.Pose(); } break; // LootMoved

            // boxes: the first byte of an id is the player who made it, and everyone claims boxes for themselves only
            case 62: r.Need((byte)(r.Int() >> 24) == from); r.Place(); r.Numbers(4); r.Count(0); r.Counts(); break; // BoxSpawn
            case 63: r.Int(); r.Byte(); break; // BoxDespawn
            case 64: r.Int(); r.Need(r.Byte() == from); r.Count(0); r.Counts(); r.Byte(); break; // BoxOwner
            case 65: // BoxTable
                r.Need(host);
                for (int n = r.Short(); n > 0 && !r.Bad; n--) { r.Int(); r.Byte(); r.Place(); }
                break;

            // creatures and robots; the host also says who carries what to someone who joins
            case 66 or 68: r.Text(); break; // RobotPurchased, MandraCaught
            case 67: r.Text(); r.Damage(); r.Byte(); break; // MandraDamage
            case 69: r.Text(); r.Need(r.Byte() == from || host); break; // RobotCarry
            case 70: r.Text(); r.Place(); r.Numbers(4); break; // RobotRelease

            // propellers: players ask, the host answers, and everyone puts down their own
            case 74: r.Need(!host); r.Int(); r.Need(r.Byte() == from); break; // PropTakeAsk
            case 75: r.Need(host); r.Int(); r.Byte(); break; // PropTaken
            case 76: r.Int(); r.Need(r.Byte() == from); r.Place(); break; // PropPlaced
            case 77: r.Need(!host); r.Text(); r.Int(); r.Need(r.Byte() == from); break; // PropInstallAsk
            case 78: r.Need(host); r.Text(); r.Int(); r.Byte(); break; // PropInstalled
            case 79: r.Need(host); r.Int(); r.Byte(); r.Byte(); break; // PropRefused

            case 32: r.Text(); break; // chat: Chat.Receive cleans it
            case 90 or 91 or 92: break; // options, emotes, messages of mods: Tweaks, EmoteNode and Mods check their own
            default: return false;
        }
        return !r.Bad;
    }

    /// <summary>A stream packet of player "from". The numbers are the Stream constants of Sync.</summary>
    public static bool Stream(byte from, ReadOnlySpan<byte> payload)
    {
        var r = new In(payload);
        byte kind = r.Byte();
        r.Need(from == 0 || kind is 1 or 2); // only boxes and robots can be in someone else's hands
        switch (kind)
        {
            case 1: // boxes
                for (int n = r.Short(); n > 0 && !r.Bad; n--) { r.Int(); r.Place(); r.Skip(Turn); r.Byte(); }
                break;
            case 2: // robots; the times of their animations are the game's own and can be infinite
                for (int n = r.Short(); n > 0 && !r.Bad; n--) { r.Int(); r.Place(); r.Skip(Turn); if (r.Byte() != 0) r.Skip(2 * 8 + 4); }
                break;
            case 3: // creatures
                for (int n = r.Short(); n > 0 && !r.Bad; n--) { r.Int(); r.Place(); r.Skip(Turn + 8); if ((r.Byte() & 4) != 0) r.Text(); }
                break;
            case 4: r.Int(); r.Need(double.IsFinite(r.Double())); break; // the wallet
            case 5: // elevators
                for (int n = r.Short(); n > 0 && !r.Bad; n--) { r.Int(); r.Byte(); r.Byte(); r.Place(); r.Numbers(3); }
                break;
            case 6: // carrot check
                for (int n = r.Byte(); n > 0 && !r.Bad; n--) { r.Text(); r.Int(); r.Hashes(); }
                break;
            case 7: // the boss
                r.Byte(); r.Byte(); r.Int(); r.Byte(); r.Place(); r.Numbers(4); r.Numbers(3); r.Skip(4 + 4);
                r.Skip(r.Byte() * 8);
                break;
            default: return false;
        }
        return !r.Bad;
    }

    /// <summary>Several messages in one packet, with its type byte (Bundle.cs): all of them whole, and none a bundle itself. Each is
    /// then checked on its own.</summary>
    public static bool Bundle(ReadOnlySpan<byte> packet)
    {
        if (packet.Length > MaxBundle) return false;
        var r = new In(packet);
        byte bundle = r.Byte();
        do
        {
            int length = r.Short();
            r.Need(r.Byte() != bundle);
            r.Skip(length - 1);
        }
        while (r.More);
        return !r.Bad;
    }

    /// <summary>Where a player is.</summary>
    public static bool Place(float x, float y, float z) => Within(x) && Within(y) && Within(z);

    private static bool Within(float v) => MathF.Abs(v) <= MaxCoordinate; // false for NaN too

    private const int Turn = 6; // a rotation in a stream (Poses.cs): whatever is in there, it is one

    /// <summary>Reads what BinaryWriter wrote. It never throws: once something isn't as it should be, Bad stays true.</summary>
    private ref struct In(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> _left = data;
        public bool Bad { get; private set; }
        public readonly bool More => !Bad && _left.Length > 0;

        public void Need(bool ok) { if (!ok) Bad = true; }

        private ReadOnlySpan<byte> Take(int n)
        {
            if (Bad || n < 0 || n > _left.Length) { Bad = true; return default; }
            var taken = _left[..n];
            _left = _left[n..];
            return taken;
        }

        public void Skip(int n) => Take(n);
        public byte Byte() => Take(1) is [var b] ? b : (byte)0;
        public int Short() => Take(2) is { Length: 2 } s ? BinaryPrimitives.ReadUInt16LittleEndian(s) : 0;
        public int Int() => Take(4) is { Length: 4 } s ? BinaryPrimitives.ReadInt32LittleEndian(s) : 0;
        public double Double() => Take(8) is { Length: 8 } s ? BinaryPrimitives.ReadDoubleLittleEndian(s) : 0;

        public float Number()
        {
            float v = Take(4) is { Length: 4 } s ? BinaryPrimitives.ReadSingleLittleEndian(s) : 0;
            Need(float.IsFinite(v));
            return v;
        }

        public void Numbers(int n) { while (n-- > 0) Number(); }
        public void Place() { Need(Within(Number())); Need(Within(Number())); Need(Within(Number())); }
        public void Blast() => Need(Number() is >= 0 and <= MaxBlast);
        /// <summary>Can be infinite: a game's way to say that something is gone for good.</summary>
        public void Damage() => Need(Take(4) is { Length: 4 } s && BinaryPrimitives.ReadSingleLittleEndian(s) >= 0);
        public void Count(int least) => Need(Int() is var n && n >= least && n <= MaxCount);
        public void Counts() { for (int n = Short(); n > 0 && !Bad; n--) Count(0); }
        public void Carrot() => Need(Int() is >= 0 and <= MaxCarrotId);
        /// <summary>The number of a CarrotView.Block.</summary>
        public void Block() => Need(Int() is >= 0 and <= MaxCarrotId >> CarrotBlockBits);
        /// <summary>Blocks, each with its hash.</summary>
        public void Hashes() { for (int n = Short(); n > 0 && !Bad; n--) { Block(); Int(); } }
        public void Loot() => Need(Int() is <= FirstLoot and >= FirstLoot - MaxCarrotId);
        public void Field() => Need(Int() is >= -1 and <= MaxFieldId);
        public void Pose() { Place(); Numbers(4); Need(Number() is >= 0 and <= 1000); Field(); }

        /// <summary>A string: its length in groups of 7 bits, then UTF-8.</summary>
        public void Text()
        {
            int length = 0;
            for (int shift = 0; ; shift += 7)
            {
                byte b = Byte();
                length |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                if (shift >= 14) { Bad = true; return; } // 2 MB, more than any message
            }
            Skip(length);
        }
    }
}
