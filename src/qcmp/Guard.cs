using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Qcmp;

/// <summary>
/// What another player's PC may say. Every event and stream packet comes through here before the host passes it on and
/// before the game sees it: it has to be whole, its numbers have to be ones the game can live with, and what only the
/// host may say has to come from the host. What each is made of says the table in Messages.cs, and one that isn't in there is
/// refused. No game calls in here.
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
    /// <summary>Metres per second. A grenade starts with 30 at most.</summary>
    private const float MaxSpeed = 1000;
    /// <summary>Bytes. As big as the reliable link makes its packets: that goes over the internet and Steam's relays in one piece.</summary>
    public const int MaxBundle = 1150;

    /// <summary>An event of player "from" (0 = the host).</summary>
    public static bool Event(byte from, ReadOnlySpan<byte> payload) => payload.Length > 0 && Fits(Messages.Event(payload[0]), from, payload[1..]);

    /// <summary>A stream packet of player "from".</summary>
    public static bool Stream(byte from, ReadOnlySpan<byte> payload) => payload.Length > 0 && Fits(Messages.Stream(payload[0]), from, payload[1..]);

    private static bool Fits(Message? m, byte from, ReadOnlySpan<byte> body)
    {
        if (m == null || (from == 0 ? m.Way == Way.ToHost : m.Way == Way.FromHost)) return false;
        var r = new In(body);
        r.Parts(m.Layout, from);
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

        public void Parts(ReadOnlySpan<Part> parts, byte from)
        {
            for (int i = 0; i < parts.Length && !Bad; i++)
            {
                if (parts[i] is not (Part.TimesU8 or Part.TimesU16)) { Read(parts[i], from); continue; }
                for (int n = parts[i] == Part.TimesU8 ? Byte() : Short(); n > 0 && !Bad; n--) Parts(parts[(i + 1)..], from);
                return;
            }
        }

        private void Read(Part part, byte from)
        {
            switch (part)
            {
                case Part.U8: Byte(); break;
                case Part.I32: Int(); break;
                case Part.F32: Number(); break;
                case Part.F64: Need(Take(8) is { Length: 8 } d && double.IsFinite(BinaryPrimitives.ReadDoubleLittleEndian(d))); break;
                case Part.Text: Text(); break;
                case Part.AnyF32: Skip(4); break;
                case Part.Place: Place(); break;
                case Part.Triple: Numbers(3); break;
                case Part.Rotation: Numbers(4); break;
                case Part.Turn: Skip(6); break; // whatever is in there, it is one
                case Part.Field: Field(); break;
                case Part.Carrot: Need(Int() is >= 0 and <= MaxCarrotId); break;
                case Part.Loot: Need(Int() is <= FirstLoot and >= FirstLoot - MaxCarrotId); break;
                case Part.Pose: Place(); Numbers(4); Need(Number() is >= 0 and <= 1000); Field(); break;
                case Part.Amount: Amount(); break;
                case Part.Some: Need(Int() is >= 1 and <= MaxCount); break;
                case Part.Change: Need(Int() is >= -MaxCount and <= MaxCount); break;
                case Part.Amounts: for (int n = Short(); n > 0 && !Bad; n--) Amount(); break;
                case Part.Block: Block(); break;
                case Part.Hashes: for (int n = Short(); n > 0 && !Bad; n--) { Block(); Int(); } break;
                case Part.Bits: Skip(BitOperations.PopCount(Byte()) * 8); break;
                case Part.Level: Need(Int() is > 0 and <= 10_000); break;
                case Part.Blast: Need(Number() is >= 0 and <= MaxBlast); break;
                case Part.Speed: for (int n = 3; n > 0 && !Bad; n--) Need(MathF.Abs(Number()) <= MaxSpeed); break;
                case Part.Damage: Need(Take(4) is { Length: 4 } s && BinaryPrimitives.ReadSingleLittleEndian(s) >= 0); break; // infinite: gone for good
                case Part.NotNegative: Need(Number() >= 0); break;
                case Part.Positive: Need(Number() > 0); break;
                case Part.Size: Need(Int() >= 0); break;
                case Part.UpTo3: Need(Byte() <= 3); break;
                case Part.Self: Need(Byte() == from); break;
                case Part.SelfOrHost: Need(Byte() == from || from == 0); break;
                case Part.OwnBox: Need((byte)(Int() >> 24) == from); break; // the first byte is the player who made it
                case Part.Flight: if (Byte() != 0) Numbers(6); break;
                case Part.Animation: if (Byte() != 0) Skip(2 * 8 + 4); break; // its times are the game's own and can be infinite
                case Part.Caught: if ((Byte() & 4) != 0) Text(); break;
                case Part.BossCarrot:
                {
                    bool thrown = Byte() != 0;
                    Place(); Place(); Number();
                    if (thrown) { Number(); Int(); } else { Byte(); Text(); }
                    break;
                }
                case Part.Rest: break;
                default: Bad = true; break;
            }
        }

        public void Skip(int n) => Take(n);
        public byte Byte() => Take(1) is [var b] ? b : (byte)0;
        public int Short() => Take(2) is { Length: 2 } s ? BinaryPrimitives.ReadUInt16LittleEndian(s) : 0;
        private int Int() => Take(4) is { Length: 4 } s ? BinaryPrimitives.ReadInt32LittleEndian(s) : 0;

        private float Number()
        {
            float v = Take(4) is { Length: 4 } s ? BinaryPrimitives.ReadSingleLittleEndian(s) : 0;
            Need(float.IsFinite(v));
            return v;
        }

        /// <summary>All of them at once: most of what comes in are places and rotations.</summary>
        private ReadOnlySpan<float> Floats(int n) => MemoryMarshal.Cast<byte, float>(Take(n * 4));
        private void Numbers(int n) { foreach (float v in Floats(n)) Need(float.IsFinite(v)); }
        private void Place() => Need(Floats(3) is [var x, var y, var z] && Guard.Place(x, y, z));
        private void Field() => Need(Int() is >= -1 and <= MaxFieldId);
        private void Amount() => Need(Int() is >= 0 and <= MaxCount);
        private void Block() => Need(Int() is >= 0 and <= MaxCarrotId >> CarrotBlockBits);

        /// <summary>A string: its length in groups of 7 bits, then UTF-8.</summary>
        private void Text()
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
