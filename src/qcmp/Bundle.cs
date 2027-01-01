using System.Buffers.Binary;

namespace Qcmp;

/// <summary>
/// What goes to one player in one frame, as one packet. With 16 friends the host passes on some 140 messages a frame, and a
/// packet costs Windows, Steam, the line and the other PC nearly the same with one in it as with twenty. The type byte, then
/// each message behind its length (2 bytes). One alone goes as it is, so with one friend most packets stay the same.
/// Only for players who said that they take them: 1.0.2.2 and older don't know them.
/// </summary>
internal sealed class Bundle
{
    private readonly List<byte[]> _messages = [];
    private int _size = 1;

    public int Count => _messages.Count;
    /// <summary>A message that is too big for any bundle has to be alone in one.</summary>
    public bool HasRoom(byte[] message) => Count == 0 || _size + 2 + message.Length <= Guard.MaxBundle;
    public void Add(byte[] message) { _messages.Add(message); _size += 2 + message.Length; }

    /// <summary>The packet with all of them. This one is empty after that.</summary>
    public byte[] Take()
    {
        var packet = _messages[0];
        if (Count > 1)
        {
            packet = new byte[_size];
            packet[0] = (byte)MsgType.Bundle;
            int at = 1;
            foreach (var m in _messages)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(at), (ushort)m.Length);
                m.CopyTo(packet, at + 2);
                at += 2 + m.Length;
            }
        }
        _messages.Clear();
        _size = 1;
        return packet;
    }

    /// <summary>The messages in a packet that Guard.Bundle let through.</summary>
    public static IEnumerable<byte[]> Split(byte[] packet)
    {
        for (int at = 1, length; at < packet.Length; at += 2 + length)
        {
            length = BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(at));
            yield return packet[(at + 2)..(at + 2 + length)];
        }
    }
}
