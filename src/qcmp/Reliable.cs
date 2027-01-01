using System.Buffers.Binary;

namespace Qcmp;

/// <summary>
/// Reliable, ordered delivery of small game events over one datagram link (one per client on the host,
/// one to the host on a client). Every event has its own sequence number and acks are cumulative over them, but
/// events travel packed together: each datagram (a batch) carries as many consecutive events as fit.
/// Sending is paced like TCP: only a window of batches is in flight at once (it grows while acks come back and
/// shrinks when something has to be resent), and the resend timer follows the measured round trip, backing off
/// when the link is slow. Without pacing a joining player's world was resent faster than Steam's relays can carry
/// it and nothing got through. Without batching (one event per datagram, up to 1.0.11) a few players digging with
/// big tools made hundreds of events a second, the window let a few dozen through, and the queue grew without end.
/// </summary>
internal sealed class ReliableLink
{
    private const double MinWindow = 8, MaxWindow = 256, StartWindow = 16;
    private const long MinRto = 200, MaxRto = 3000;
    /// <summary>Datagram size to fill up to: below the usual 1200-byte safe size for UDP and Steam relays.</summary>
    public const int MaxDatagram = 1150;
    /// <summary>Type byte, first sequence number, event count.</summary>
    public const int BatchHeader = 1 + 4 + 2;
    /// <summary>How long the lowest round trip seen counts before it is measured afresh.</summary>
    private const long MinRttSpanMs = 10_000;
    /// <summary>How far ahead of the next event one may arrive and be kept: a full window of the smallest events. No
    /// sender gets further, so anything beyond is not from this mod and must not fill the memory.</summary>
    private const uint MaxEarly = (uint)MaxWindow * ((MaxDatagram - BatchHeader) / 3);

    private sealed class Batch
    {
        public required byte[] Packet;
        public uint First, Last;
        public long FirstSent, LastSent;
        public bool Resent;
    }

    private uint _nextOut = 1;
    /// <summary>Events not sent yet, oldest first; the first has sequence _nextPending.</summary>
    private readonly Queue<(byte origin, byte[] payload)> _pending = new();
    private uint _nextPending = 1;
    /// <summary>Batches sent and not acked yet, oldest first.</summary>
    private readonly Queue<Batch> _flight = new();
    private int _flightEvents;
    private readonly List<byte[]> _out = new();

    private uint _nextIn = 1;
    private readonly Dictionary<uint, (byte origin, byte[] payload)> _early = new();
    private double _window = StartWindow, _threshold = MaxWindow;
    private double _srtt = -1, _rttVar, _minRtt = -1, _minRttNext = -1;
    private long _rto = 250, _lastCut, _minRttSince;
    private uint _lastAck;
    private int _dupAcks;
    private bool _fastResend;
    /// <summary>The last event that was on its way when something was sent again.</summary>
    private uint _recover;
    private bool _resume;

    /// <summary>Events sent or waiting, not acked yet.</summary>
    public int Unacked => _pending.Count + _flightEvents;
    /// <summary>Events waiting for room in the window.</summary>
    public int Queued => _pending.Count;
    /// <summary>Batches allowed in flight at once.</summary>
    public int Window => (int)_window;
    public int RttMs => _srtt < 0 ? -1 : (int)_srtt;
    /// <summary>Sequence number of the last event handed to this link (0 = none).</summary>
    public uint LastOut => _nextOut - 1;
    /// <summary>Sequence number of the last event received and handed on in order (0 = none).</summary>
    public uint Delivered => _nextIn - 1;
    public long Resends;
    /// <summary>Sequence number of the last event the other side has (0 = none).</summary>
    public uint Acked => _lastAck;
    /// <summary>Sequence number of the last event that can't come late (Gap.Reload in Messages.cs; 0 = none).</summary>
    public uint LastReload;
    /// <summary>Of what comes in: the last event that the other side had said before a break was over (0 = none).</summary>
    public uint LateUpTo;
    /// <summary>Host, since that break: the last event that had waited for the other side, and the last one that they had said themselves
    /// before they heard that one (uint.MaxValue: not known yet).</summary>
    public uint SaidUpTo, UnawareUpTo;
    /// <summary>What waits for room in the window, in bytes, with about as much as it takes to keep each event.</summary>
    public int Waiting { get; private set; }
    private const int Keeping = 64;

    /// <summary>Queues a new event. It goes out, packed with others, from Flush. The payload is kept, not copied (one
    /// array serves every player's link): it must not change any more.</summary>
    public void Enqueue(byte origin, byte[] payload)
    {
        if (payload.Length > ushort.MaxValue) throw new ArgumentException("event too big: " + payload.Length + " bytes");
        _nextOut++;
        _pending.Enqueue((origin, payload));
        Waiting += payload.Length + Keeping;
    }

    /// <summary>The line was cut for a while and is there again. All that was on its way is lost, so Flush sends it again at once: one
    /// batch after the other, as when a few get lost, would take a round trip for each. Then it starts as on a new line.</summary>
    public void Resume() => (_resume, SaidUpTo, UnawareUpTo) = (true, LastOut, uint.MaxValue);

    public void OnAck(uint upTo, long nowMs)
    {
        // The other side acks every datagram with the last event it has in order. The same ack again and again means
        // later batches arrive but the next one in line was lost: resend just that one now (as TCP does).
        if (upTo == _lastAck && _flight.Count > 0)
        {
            if (++_dupAcks == 3) _fastResend = true;
            return;
        }
        if (upTo < _lastAck) return; // an old ack, overtaken
        _lastAck = upTo;
        _dupAcks = 0;
        _fastResend = false;
        int acked = 0;
        long sent = 0;
        bool resent = false;
        // Batches are in order, so the acked ones are all at the front.
        while (_flight.Count > 0 && _flight.Peek().Last <= upTo)
        {
            var b = _flight.Dequeue();
            _flightEvents -= (int)(b.Last - b.First + 1);
            acked++;
            sent = b.FirstSent;
            resent |= b.Resent;
        }
        if (acked == 0) return;
        // The round trip is that of the last one. With a resent one among them there is none to be had: the others were
        // there long ago and only waited for it. Counting that wait made the next resend later and later.
        if (!resent) Sample(nowMs - sent, nowMs);
        // The resent one arrived, but not all that was sent before it was sent again: the next one was lost too.
        else if (_flight.Count > 0 && _flight.Peek().Last <= _recover) _fastResend = true;
        // Grow: fast until the last cut's level, then about one more per round trip. Not while the round trip is far
        // above the quickest seen lately: then datagrams are piling up in a queue on the way, and a full queue is what
        // makes Steam refuse sends. The margin is wide because both games' frame times are part of every round trip.
        if (_srtt > 0 && _minRtt > 0 && _srtt > 2 * _minRtt + 100) return;
        for (int i = 0; i < acked; i++)
            _window = Math.Min(MaxWindow, _window < _threshold ? _window + 1 : _window + 2 / _window);
    }

    private void Sample(long rtt, long nowMs)
    {
        if (rtt < 0) return;
        // Lowest round trip over the last span or so, so one lucky early sample doesn't hold the window down forever.
        if (_minRttNext < 0 || rtt < _minRttNext) _minRttNext = rtt;
        if (_minRtt < 0 || rtt < _minRtt) _minRtt = rtt;
        if (nowMs - _minRttSince >= MinRttSpanMs)
        {
            _minRtt = _minRttNext;
            _minRttNext = -1;
            _minRttSince = nowMs;
        }
        if (_srtt < 0) { _srtt = rtt; _rttVar = rtt / 2.0; }
        else
        {
            _rttVar = 0.75 * _rttVar + 0.25 * Math.Abs(_srtt - rtt);
            _srtt = 0.875 * _srtt + 0.125 * rtt;
        }
        _rto = Math.Clamp((long)(_srtt + 4 * _rttVar), MinRto, MaxRto);
    }

    /// <summary>Datagrams to send now: a resend of the oldest batch if it timed out, then new batches of waiting
    /// events while the window has room. The list is used again by the next Flush.</summary>
    public List<byte[]> Flush(long nowMs)
    {
        _out.Clear();
        if (_resume)
        {
            _resume = _fastResend = false;
            _dupAcks = 0;
            _recover = 0;
            (_window, _threshold) = (StartWindow, MaxWindow);
            foreach (var b in _flight)
            {
                b.LastSent = nowMs;
                b.Resent = true;
                Resends++;
                _out.Add(b.Packet);
            }
        }
        // Only the oldest batch is resent: acks are cumulative, so the ones after it most likely arrived and wait on
        // the other side for it. Resending the whole window each time is what used to flood the link.
        if (_flight.Count > 0)
        {
            var head = _flight.Peek();
            bool timedOut = nowMs - head.LastSent >= _rto;
            // Not again right after the last time: the acks that come in meanwhile were on their way before that.
            if (timedOut || _fastResend && nowMs - head.LastSent >= _srtt + 2 * _rttVar)
            {
                _recover = _nextPending - 1;
                head.LastSent = nowMs;
                head.Resent = true;
                Resends++;
                _out.Add(head.Packet);
                if (nowMs - _lastCut >= Math.Max(_srtt, MinRto))
                {
                    // Lost (or stuck in a queue): send less.
                    _lastCut = nowMs;
                    _threshold = Math.Max(MinWindow, _window * 0.7);
                    _window = _threshold;
                }
                if (timedOut && !_fastResend) _rto = Math.Min(MaxRto, _rto * 2); // nothing comes back: wait longer
                _fastResend = false;
                _dupAcks = 0;
            }
        }
        while (_pending.Count > 0 && _flight.Count < (int)_window)
        {
            var b = NextBatch(nowMs);
            _flight.Enqueue(b);
            _out.Add(b.Packet);
        }
        return _out;
    }

    /// <summary>Packs the oldest waiting events into one datagram (at least one, even if it alone is bigger).</summary>
    private Batch NextBatch(long nowMs)
    {
        int size = BatchHeader, count = 0;
        foreach (var (_, payload) in _pending)
        {
            if (count > 0 && (size + 3 + payload.Length > MaxDatagram || count == ushort.MaxValue)) break;
            size += 3 + payload.Length;
            count++;
        }
        var packet = new byte[size];
        packet[0] = (byte)MsgType.Event;
        BitConverter.TryWriteBytes(packet.AsSpan(1, 4), _nextPending);
        BitConverter.TryWriteBytes(packet.AsSpan(5, 2), (ushort)count);
        int at = BatchHeader;
        for (int i = 0; i < count; i++)
        {
            var (origin, payload) = _pending.Dequeue();
            Waiting -= payload.Length + Keeping;
            packet[at] = origin;
            BitConverter.TryWriteBytes(packet.AsSpan(at + 1, 2), (ushort)payload.Length);
            payload.CopyTo(packet, at + 3);
            at += 3 + payload.Length;
        }
        var b = new Batch { Packet = packet, First = _nextPending, Last = _nextPending + (uint)count - 1, FirstSent = nowMs, LastSent = nowMs };
        _nextPending += (uint)count;
        _flightEvents += count;
        return b;
    }

    /// <summary>Takes in a batch datagram and adds the events now deliverable in order to ready (ack with Delivered).
    /// Throws, taking none of it, when it is cut short.</summary>
    public void Receive(ReadOnlySpan<byte> packet, List<(byte origin, byte[] payload)> ready)
    {
        uint first = BinaryPrimitives.ReadUInt32LittleEndian(packet[1..]);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(packet[5..]);
        int at = BatchHeader;
        for (int i = 0; i < count; i++) at += 3 + BinaryPrimitives.ReadUInt16LittleEndian(packet[(at + 1)..]);
        if (at > packet.Length) throw new EndOfStreamException("event batch cut short");
        at = BatchHeader;
        for (uint i = 0; i < count; i++)
        {
            uint seq = first + i;
            byte origin = packet[at];
            var payload = packet.Slice(at + 3, BinaryPrimitives.ReadUInt16LittleEndian(packet[(at + 1)..]));
            at += 3 + payload.Length;
            if (seq < _nextIn) continue; // had it already
            if (seq > _nextIn)
            {
                if (seq - _nextIn < MaxEarly && !_early.ContainsKey(seq)) _early[seq] = (origin, payload.ToArray());
                continue;
            }
            ready.Add((origin, payload.ToArray()));
            _nextIn++;
            while (_early.Count > 0 && _early.Remove(_nextIn, out var e)) { ready.Add(e); _nextIn++; }
        }
    }
}
