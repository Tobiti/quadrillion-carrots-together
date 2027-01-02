namespace Qcmp;

// What the streams say of a box, a robot or a creature, ten times a second while it moves. Each friend gets all of it, so with many
// of them this is most of what a host sends: what isn't needed every time goes along once a second.

internal readonly record struct BoxPose(int Id, Vec3 At, Quat Turn, byte Flags)
{
    public void Write(BinaryWriter w) { w.Write(Id); Poses.Write(w, At, Turn); w.Write(Flags); }

    public static BoxPose Read(BinaryReader r)
    {
        int id = r.ReadInt32();
        var (at, turn) = Poses.Read(r);
        return new(id, at, turn, r.ReadByte());
    }
}

/// <summary>Key: Fnv32 of its save id. Look: null if it's the same as lately.</summary>
internal readonly record struct RobotPose(uint Key, Vec3 At, Quat Turn, RobotLook? Look)
{
    public void Write(BinaryWriter w)
    {
        w.Write(Key);
        Poses.Write(w, At, Turn);
        w.Write(Look != null);
        if (Look is not { } l) return;
        w.Write(l.Anim0); w.Write(l.Time0); w.Write(l.Anim1); w.Write(l.Time1); w.Write(l.Props);
    }

    public static RobotPose Read(BinaryReader r)
    {
        uint key = r.ReadUInt32();
        var (at, turn) = Poses.Read(r);
        return new(key, at, turn, !r.ReadBoolean() ? null
            : new RobotLook(r.ReadInt32(), r.ReadSingle(), r.ReadInt32(), r.ReadSingle(), r.ReadUInt32()));
    }
}

/// <summary>What its animator plays in two layers, since when, and what it carries.</summary>
internal readonly record struct RobotLook(int Anim0, float Time0, int Anim1, float Time1, uint Props);

/// <summary>Key: Fnv32 of its id. Id: null if it was told lately. Flags: 1 asleep, 2 dead.</summary>
internal readonly record struct CreaturePose(uint Key, string? Id, Vec3 At, Quat Turn, int Anim, float Time, byte Flags)
{
    private const byte Named = 4;

    public void Write(BinaryWriter w)
    {
        w.Write(Key);
        Poses.Write(w, At, Turn);
        w.Write(Anim); w.Write(Time);
        w.Write((byte)(Flags | (Id != null ? Named : 0)));
        if (Id != null) w.Write(Id);
    }

    public static CreaturePose Read(BinaryReader r)
    {
        uint key = r.ReadUInt32();
        var (at, turn) = Poses.Read(r);
        var (anim, time, flags) = (r.ReadInt32(), r.ReadSingle(), r.ReadByte());
        return new(key, (flags & Named) != 0 ? r.ReadString() : null, at, turn, anim, time, (byte)(flags & ~Named));
    }
}

internal static class Poses
{
    /// <summary>A point in space, or a direction: the same in every message that has one.</summary>
    public static void WriteVec(this BinaryWriter w, Vec3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    public static Vec3 ReadVec(this BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    /// <summary>A rotation that is told only once: all of it, and not in 6 bytes.</summary>
    public static void WriteQuat(this BinaryWriter w, Quat q) { w.Write(q.X); w.Write(q.Y); w.Write(q.Z); w.Write(q.W); }
    public static Quat ReadQuat(this BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    private const int Most = (1 << 15) - 2; // even, so that 0 is exactly 0
    private const float Half = 0.70710678f; // none but the largest number of a rotation is further from 0

    /// <summary>A place, and a rotation in 6 bytes instead of 16: which of its four numbers is the largest, which follows from the
    /// others as the length is 1, and those in 15 bits each. That is less than 0.01 degrees off.</summary>
    public static void Write(BinaryWriter w, Vec3 at, Quat turn)
    {
        w.WriteVec(at);
        ReadOnlySpan<float> q = [turn.X, turn.Y, turn.Z, turn.W];
        int largest = 0;
        for (int i = 1; i < 4; i++) if (MathF.Abs(q[i]) > MathF.Abs(q[largest])) largest = i;
        float sign = q[largest] < 0 ? -1 : 1; // all four the other way round are the same rotation
        ulong bits = (ulong)largest;
        for (int i = 0; i < 4; i++)
            if (i != largest) bits = bits << 15 | (uint)Math.Clamp((int)MathF.Round((q[i] * sign / Half + 1) * (Most / 2)), 0, Most);
        w.Write((uint)bits);
        w.Write((ushort)(bits >> 32));
    }

    public static (Vec3 At, Quat Turn) Read(BinaryReader r)
    {
        var at = r.ReadVec();
        ulong bits = r.ReadUInt32() | (ulong)r.ReadUInt16() << 32;
        int largest = (int)(bits >> 45) & 3;
        Span<float> q = stackalloc float[4];
        float rest = 1;
        for (int i = 3; i >= 0; i--)
        {
            if (i == largest) continue;
            q[i] = ((bits & 0x7FFF) / (float)(Most / 2) - 1) * Half;
            rest -= q[i] * q[i];
            bits >>= 15;
        }
        q[largest] = MathF.Sqrt(MathF.Max(0, rest));
        return (at, new Quat(q[0], q[1], q[2], q[3]));
    }

    /// <summary>Stream packets with all of them, so many in one that it fits into a bundle.</summary>
    public static IEnumerable<byte[]> Packets<T>(byte stream, List<T> poses, int most, Action<T, BinaryWriter> write)
    {
        for (int start = 0; start < poses.Count; start += most) yield return Packet(stream, poses, start, Math.Min(most, poses.Count - start), write);
    }

    public static byte[] Packet<T>(byte stream, List<T> poses, int start, int count, Action<T, BinaryWriter> write)
    {
        var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(stream);
        w.Write((ushort)count);
        for (int i = start; i < start + count; i++) write(poses[i], w);
        return ms.ToArray();
    }
}
