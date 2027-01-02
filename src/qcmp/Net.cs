using System.Text;

namespace Qcmp;

internal enum MsgType : byte
{
    Hello = 1,     // client -> host: protoVersion, name, mod version, hash of its mods, connection, signed password (empty = none)
    Welcome = 2,   // host -> client: yourId, host session id, host mod version
    State = 3,     // any: playerId, seq, pos, yaw, pitch, flags, tool
    Bye = 4,       // any: playerId
    Name = 5,      // host -> clients: playerId, name, whether its connection is away (Net.HoldMs)
    Event = 6,     // reliable game events, packed: first seq, count, then per event origin, len, payload
    Ack = 7,       // cumulative ack: seq; client -> host also: the last event it has said itself
    Reset = 8,     // host -> unknown sender: "I don't know you (any more), say Hello again"
    Reject = 9,    // host -> client with another protoVersion: the host's, and its mod version in words. Never changes: older versions, the original and later ones read it
    Look = 10,     // any, every second and when it changes: playerId, how its animal is dressed; host relays
    TurnedAway = 11, // host -> client: why it can't come in (Net.Refusal), then for the password: the number to sign with it (Door.cs); for other mods: the host's list
    Back = 12,     // host -> client that was away (Net.HoldMs): is that still you? client -> host: playerId, the connection from its Hello. Both: the last event so far
    Stream = 20,   // unreliable world state stream (moving boxes, robots, ...): origin, payload; host relays
    Bundle = 21,   // any: several of the others in one packet, in order, each behind its length (Bundle.cs)
}

internal struct PlayerState
{
    public byte Id;
    public ushort Seq;
    public Vec3 Pos;
    public float Yaw, Pitch;
    public byte Flags; // bit0 in gameplay, bit1 crouched, bit2 sprinting, bit3 using tool, bit4 airborne (Mod.StateFlags)
    public byte Tool;  // selected ToolType, 255 = none
    public byte Work;  // does it run, and how often did it hit (ToolWork)
}

internal sealed class Peer
{
    public byte Id;
    public string Name = "";
    public string Version = "";       // host side: its mod version (from Hello)
    public uint Connection;           // host side: which of its connections this is (from Hello)
    public ulong? EndPoint;          // host side: transport address of this client
    public PlayerState Last;
    public bool HasState;
    public Look? Look;               // null until its first Look message
    public long LastHeardMs;
    public bool Away;                 // nothing heard for a while, but its place is kept (Net.HoldMs)
    public ReliableLink Link = new(); // host side: reliable channel to this client
    // Host side, from Join.cs. It can ask again while the world it asked for before is still being written.
    public bool AsksWorld;            // waits for the host to be in gameplay
    public bool AwaitsCapture;        // the game was told to save, and hasn't captured the world yet
    public bool AwaitsFile;           // it has the marker, the world file is being written
    public bool HasWorld;             // it was sent this world
    public string? PlayerId;          // whose inventory is its own (Players.cs)
    public readonly Dictionary<string, byte[]> Shared = []; // what it was told the others have (CarryOn.cs)
    public bool SharesLoot;           // host side: it asked for the boss's shared carrots (Loot.cs)
    public ulong ToldLobby;           // host side: the Steam lobby it was told that this game is in (Session.cs)
    public Bundle Bundle = new();     // host side: what goes to it at the end of this frame (Net._toHost is the client's)
}

/// <summary>
/// Star topology over a datagram transport (UDP or Steam): the host relays every player's state to everyone.
/// All game-facing state is touched on the main thread via Pump().
/// </summary>
internal sealed class Net : IDisposable
{
    /// <summary>Another number whenever the messages change: only games with the same one play together. This fork counts from 101.
    /// The original (17 in its 1.0.2) doesn't get that far, so that none of its versions, now or later, is taken for one of ours.</summary>
    public const byte ProtocolVersion = 104;
    public const int MaxClients = 16;
    /// <summary>Host: how many of them may play at once (max_players, without the host).</summary>
    public static int ClientLimit = MaxClients;
    /// <summary>Silence after which a player (or, on a client, the host) counts as gone.</summary>
    public static int TimeoutMs = 15000;
    /// <summary>A player in the host's world keeps their place for longer, until nothing was heard for this long (0: no longer). Both
    /// sides leave everything as it is: what there is to say waits in the link, which hands on everything once and in order however
    /// late that is, and everyone plays on in the same world. What each message is worth by then says the column Gap in Messages.cs.
    /// Whichever of the two gives it up throws its link away, so that the other can't go on with it either, and the world is loaded again.</summary>
    public static int HoldMs = 120_000;
    /// <summary>More than that doesn't wait for one player: then it is given up too. Bytes, as ReliableLink counts them.</summary>
    private const int MaxWaiting = 4 * 1024 * 1024;
    private readonly ITransport _transport;
    private readonly string _name;
    private readonly ulong _hostEp;
    private ushort _seq;
    private long _lastHelloMs, _lastBadMs;
    /// <summary>Client: another number for each connection it asks for, so the host can tell a new one from a Hello that
    /// was sent twice. Both sides start their reliable link afresh for the same connections.</summary>
    private uint _connection = NewSessionId();
    private readonly Dictionary<(ulong Address, string What), long> _saidMs = [];

    public ITransport Transport => _transport;
    /// <summary>The name this player goes by in the session.</summary>
    public string MyName => _name;
    public bool IsHost { get; }
    public byte MyId { get; private set; }
    public bool Connected => IsHost || MyId != 0;
    /// <summary>Client: nothing is heard of the host, but we go on in its world for a while (HoldMs). Still Connected.</summary>
    public bool Away { get; private set; }
    /// <summary>Connected, and the other side hears us too, as far as we know.</summary>
    public bool InTouch => Connected && !Away;
    /// <summary>Client: how long ago the host was heard last.</summary>
    public long HostSilentMs => NowMs - _lastStateFromHostMs;
    public readonly Dictionary<byte, Peer> Peers = new();
    public long PacketsIn, PacketsOut;
    /// <summary>For the tests: how many events and streams of each kind came from others since the game started.</summary>
    public static readonly int[] EventsHeard = new int[256], StreamsHeard = new int[256];
    private ReliableLink _hostLink = new(); // client side: reliable channel to the host
    private Bundle _toHost = new();         // client side: what goes to the host at the end of this frame

    /// <summary>Host: random per hosting session, sent in Welcome so a client can tell a restarted host apart.</summary>
    public uint SessionId { get; } = NewSessionId();
    private static uint NewSessionId() => (uint)Random.Shared.Next(1, int.MaxValue);

    /// <summary>Client: the host session we're connected to (0 = never connected).</summary>
    public uint HostSession { get; private set; }
    public readonly Breaks Breaks = new();
    /// <summary>Client: how often the connection to the host was lost and made again.</summary>
    public int Reconnects { get; private set; }
    /// <summary>Client: the host said goodbye (it stopped hosting or quit).</summary>
    public bool HostLeft { get; private set; }
    /// <summary>Client: the connection to the host was lost (timeout, host reset or goodbye) and not made again yet.</summary>
    public bool Lost => _lost || Away;
    private bool _lost;
    /// <summary>Client: the host's mod version (from Welcome).</summary>
    public string HostVersion { get; private set; } = "";
    public enum Refusal : byte { None, OtherVersion, OtherMods, Password, WrongPassword, Removed, Full } // sent as numbers
    /// <summary>Client: why the host doesn't let us in, as it last said.</summary>
    public Refusal Refused { get; private set; }
    public bool PasswordWanted => Refused is Refusal.Password or Refusal.WrongPassword;
    /// <summary>With OtherVersion: the host's.</summary>
    public string RejectedBy { get; private set; } = "";
    /// <summary>With OtherMods: how ours differ from the host's.</summary>
    public string ModMismatch { get; private set; } = "";
    private byte[] _helloMods = []; // what the last Hello said
    private string _password = "";  // client: what we answer the host
    private byte[] _challenge = [];

    private readonly Door _door;

    /// <summary>What the host asks strangers for, or what a client answers.</summary>
    public string Password
    {
        set
        {
            if (IsHost) { _door.Password = value; return; }
            _password = value;
            TurnedAway(Refusal.None);
            _lastHelloMs = 0;
        }
    }

    /// <summary>Host: how many people it removed and doesn't let back in.</summary>
    public int Removed => _door.Removed;
    public void LetRemovedBack() => _door.LetAllBack();

    /// <summary>Client that was turned away: tries again with the mods it has now.</summary>
    public void ModsChanged() { if (Refused == Refusal.OtherMods) TurnedAway(Refusal.None); }

    /// <summary>Client: what the host says replaces all that it said before.</summary>
    private void TurnedAway(Refusal why, string hostVersion = "", string mods = "") => (Refused, RejectedBy, ModMismatch) = (why, hostVersion, mods);

    /// <summary>Host, main thread: someone couldn't join because of their version of the mod: (name, version).</summary>
    public Action<string, string>? OnOtherVersion;

    /// <summary>Client, main thread: connected again after losing the host. Argument: the host is a new session
    /// (it restarted) rather than the same one we lost.</summary>
    public Action<bool>? OnReconnected;

    /// <summary>Client: whether we are in the host's world, and so can go on there after a break. Null: no.</summary>
    public Func<bool>? InItsWorld;

    /// <summary>Main thread callback for reliable game events from other players: (originPlayerId, payload).</summary>
    public Action<byte, byte[]>? OnEvent;

    /// <summary>Host: whether a client's event goes on to the other clients (null = all of them).</summary>
    public Func<byte[], bool>? ShouldRelay;

    /// <summary>Main thread callback for unreliable stream packets from other players: (originPlayerId, payload).</summary>
    public Action<byte, byte[]>? OnStream;

    /// <summary>Unreliable, unordered: latest-state data that is resent anyway (poses). Host relays client streams.</summary>
    public void SendStream(byte[] payload)
    {
        if (!InTouch) return;
        var data = StreamPacket(payload);
        if (IsHost) Broadcast(data, except: null);
        else Send(_hostEp, data);
    }

    /// <summary>Sends a game event to every other player (host relays client events).</summary>
    public void SendEvent(byte[] payload)
    {
        if (!Connected) return;
        if (IsHost)
        {
            foreach (var p in Peers.Values) Queue(p, MyId, payload);
        }
        else Queue(_hostLink, Away, MyId, payload);
    }

    /// <summary>Every event goes through here. away: of the one it is for, or of ourselves.</summary>
    private static void Queue(ReliableLink link, bool away, byte origin, byte[] payload)
    {
        var gap = Messages.Event(payload[0])?.Gap;
        if (away && gap == Gap.Skip) return;
        link.Enqueue(origin, payload);
        if (gap == Gap.Reload) link.LastReload = link.LastOut;
    }

    private static void Queue(Peer p, byte origin, byte[] payload)
    {
        if (p.EndPoint != null) Queue(p.Link, p.Away, origin, payload);
    }

    /// <summary>Whether a connection that has been silent for so long is kept, once the player is in the world.</summary>
    private static bool Holds(ReliableLink link, long silentMs) =>
        silentMs <= HoldMs && link.LastReload <= link.Acked && link.Waiting <= MaxWaiting;

    /// <summary>Host only: sends a game event to one client.</summary>
    public void SendEventTo(byte peerId, byte[] payload)
    {
        if (IsHost && Peers.TryGetValue(peerId, out var p)) Queue(p, MyId, payload);
    }

    /// <summary>Host only: an unreliable stream packet to one client.</summary>
    public void SendStreamTo(byte peerId, byte[] payload)
    {
        if (IsHost && Peers.TryGetValue(peerId, out var p) && p.EndPoint != null && !p.Away)
            Send(p.EndPoint.Value, StreamPacket(payload));
    }

    // Streams and acks are most of the packets: written by hand, without Build's stream, writer and closure.
    private byte[] StreamPacket(byte[] payload)
    {
        var data = new byte[payload.Length + 2];
        data[0] = (byte)MsgType.Stream;
        data[1] = MyId;
        payload.CopyTo(data, 2);
        return data;
    }

    /// <summary>Client: the last event from the host applied in order.</summary>
    public uint HostDelivered => _hostLink.Delivered;

    public int UnackedEvents => IsHost ? Peers.Values.Sum(p => p.Link.Unacked) : _hostLink.Unacked;

    /// <summary>Takes ownership of the transport. hostAddr is ignored for the host.</summary>
    public Net(ITransport transport, bool isHost, ulong hostAddr, string name)
    {
        _transport = transport;
        _name = Log.Private(name);
        IsHost = isHost;
        _hostEp = hostAddr;
        _door = new Door(transport.Person);
        MyId = 0;
        Log.Info(isHost ? $"net: hosting over {transport.Describe(0)}" : $"net: client, host at {transport.Describe(hostAddr)}");
    }

    private static long NowMs => Environment.TickCount64;
    public long SendFailures;
    private long _lastSendWarnMs, _lastBacklogLogMs;

    /// <summary>Tests only (control "tune"): without it this game makes no bundles.</summary>
    public static bool Bundles = true;
    public long BundlesIn, BundlesOut;
    private bool _collects;

    /// <summary>Around a frame's work: until it is disposed of, what goes to a player (or to the host) is kept, and then sent together.
    /// What is sent at any other time goes out at once.</summary>
    public FrameSends Frame()
    {
        _collects = Bundles;
        return new FrameSends(this);
    }

    public readonly struct FrameSends(Net net) : IDisposable { public void Dispose() => net.EndFrame(); }

    private void EndFrame()
    {
        _collects = false;
        if (!IsHost) SendBundle(_hostEp, _toHost);
        else foreach (var p in Peers.Values) if (p.EndPoint is { } ep) SendBundle(ep, p.Bundle);
    }

    private void SendBundle(ulong ep, Bundle bundle)
    {
        if (bundle.Count == 0) return;
        if (bundle.Count > 1) BundlesOut++;
        Post(ep, bundle.Take());
    }

    /// <summary>Every packet goes through here.</summary>
    private void Send(ulong ep, byte[] data)
    {
        // Strangers don't get any, nor does a host that doesn't know us yet.
        var bundle = !_collects ? null : IsHost ? PeerAt(ep)?.Bundle : Connected ? _toHost : null;
        if (bundle == null) { Post(ep, data); return; }
        if (!bundle.HasRoom(data)) SendBundle(ep, bundle);
        bundle.Add(data);
    }

    private void Post(ulong ep, byte[] data)
    {
        try { _transport.Send(ep, data); PacketsOut++; }
        catch (Exception e)
        {
            // Once a second at most: a stuck link used to write millions of these.
            SendFailures++;
            if (NowMs - _lastSendWarnMs >= 1000)
            {
                _lastSendWarnMs = NowMs;
                Log.Warn($"send to {_transport.Describe(ep)} failed: {e.Message} ({SendFailures} failed sends so far)");
            }
        }
    }

    /// <summary>Main thread: process inbound packets, handshake, timeouts.</summary>
    public void Pump()
    {
        _transport.Pump();
        while (_transport.TryReceive(out var from, out var data))
        {
            if (data.Length == 0) continue;
            PacketsIn++;
            Take(from, data);
        }

        if (IsHost)
        {
            foreach (var p in Peers.Values)
                if (p.EndPoint != null && !p.Away)
                    foreach (var pkt in p.Link.Flush(NowMs)) Send(p.EndPoint.Value, pkt);
            if (NowMs - _lastBacklogLogMs >= 3000)
            {
                _lastBacklogLogMs = NowMs;
                foreach (var p in Peers.Values)
                    if (p.Link.Unacked > 100)
                        Log.Info($"net: to player {p.Id}: {p.Link.Unacked} events on their way ({p.Link.Queued} waiting), " +
                                 $"window {p.Link.Window}, round trip {p.Link.RttMs} ms, {p.Link.Resends} resent");
            }
        }
        else if (InTouch)
        {
            foreach (var pkt in _hostLink.Flush(NowMs)) Send(_hostEp, pkt);
        }

        // Turned away: ask now and then, as the host can change its mods or its mind, and someone else can leave.
        if (!IsHost && MyId == 0 && NowMs - _lastHelloMs > (Refused is Refusal.OtherMods or Refusal.Removed or Refusal.Full ? 5000 : 1000))
        {
            _lastHelloMs = NowMs;
            var signed = _password.Length > 0 && _challenge.Length > 0 ? Door.Sign(_password, _challenge) : [];
            Send(_hostEp, Build(MsgType.Hello, w =>
            {
                w.Write(ProtocolVersion); w.Write(_name); w.Write(Mod.Version); w.Write(_helloMods = Mods.SetHash()); w.Write(_connection);
                w.Write((byte)signed.Length); w.Write(signed);
            }));
        }

        if (Connected && Wardrobe.Own != _lookSent)
        {
            _lookSent = Wardrobe.Own;
            if (IsHost) Broadcast(LookPacket(0, _lookSent), except: null);
            else Send(_hostEp, LookPacket(MyId, _lookSent));
        }
        // Again now and then: one that got lost would be missing for good.
        if (Connected && NowMs - _lookSentMs >= (IsHost ? 1000 / (Peers.Count + 1) : 1000))
        {
            _lookSentMs = NowMs;
            if (IsHost) RepeatOneLook();
            else Send(_hostEp, LookPacket(MyId, _lookSent));
        }

        if (IsHost) LookForSilence(); else LookForHost();
    }

    /// <summary>Host: players of whom nothing was heard for too long.</summary>
    private void LookForSilence()
    {
        List<Peer>? gone = null;
        foreach (var p in Peers.Values)
        {
            if (NowMs - p.LastHeardMs <= TimeoutMs) continue;
            if (!p.HasWorld || !Holds(p.Link, NowMs - p.LastHeardMs)) { (gone ??= new()).Add(p); continue; }
            if (p.Away) continue;
            GivenUp(p); // Breaks has it from here on: it counts when they are back
            (p.Away, p.Last.Flags) = (true, 0); // nobody stands around here any more
            Log.Info($"net: nothing heard of {Who(p)} for {TimeoutMs / 1000} s, its place is kept for now");
            SendName(p);
        }
        if (gone != null) foreach (var p in gone)
        {
            GivenUp(p);
            Gone(p, "timed out" + (p.Away ? $" ({(NowMs - p.LastHeardMs) / 1000} s, {p.Link.Unacked} events waiting)" : ""));
        }
    }

    private void GivenUp(Peer p) { if (p.EndPoint is { } ep) Breaks.GivenUp(_transport.Person(ep), Who(p), p.LastHeardMs); }

    /// <summary>Client: nothing heard of the host for too long, or of another player.</summary>
    private void LookForHost()
    {
        if (MyId != 0 && HostSilentMs > TimeoutMs)
        {
            if (InItsWorld?.Invoke() != true || !Holds(_hostLink, HostSilentMs))
            {
                LoseHost($"lost the host (nothing heard for {HostSilentMs / 1000} s), re-handshaking");
                return;
            }
            if (Away) return;
            Away = true;
            foreach (var p in Peers.Values) p.Last.Flags = 0; // what they do now isn't known
            Log.Info($"net: nothing heard of the host for {TimeoutMs / 1000} s, going on in its world for now");
            return;
        }
        // The host says who is away, and that gets here a little later. While it isn't heard itself, nobody is missed.
        if (MyId != 0 && HostSilentMs > 1000) return;
        List<Peer>? gone = null;
        foreach (var p in Peers.Values) if (NowMs - p.LastHeardMs > (p.Away ? HoldMs : TimeoutMs) + 2000) (gone ??= []).Add(p);
        if (gone != null) foreach (var p in gone) Gone(p, "timed out");
    }

    private void Take(ulong from, byte[] data)
    {
        try { Handle(from, data); }
        catch (Exception e)
        {
            if (NowMs - _lastBadMs < 1000) return; // anyone who reaches the port can send these
            _lastBadMs = NowMs;
            Log.Warn($"bad packet from {_transport.Describe(from)}: {e.Message}");
        }
    }

    private static string Who(Peer p) => $"player {p.Id} ({p.Name})";

    /// <summary>Host: a packet from this player.</summary>
    private void Heard(Peer p)
    {
        if (p.Away)
        {
            Log.Info($"net: {Who(p)} is back and goes on in this world, {p.Link.Unacked} events waited");
            Breaks.Back(_transport.Person(p.EndPoint!.Value), NowMs);
            p.Away = false;
            p.Link.Resume();
            SendName(p);
        }
        else if (NowMs - p.LastHeardMs > Breaks.LongMs) Breaks.Heard(Who(p), NowMs - p.LastHeardMs);
        p.LastHeardMs = NowMs;
    }

    /// <summary>Client: the same of the host.</summary>
    private void HeardHost()
    {
        Breaks.Heard("the host", HostSilentMs);
        _lastStateFromHostMs = NowMs;
        if (!Away) return;
        Away = false;
        _hostLink.Resume();
        foreach (var p in Peers.Values) p.LastHeardMs = NowMs; // nobody was heard
        Log.Info($"net: the host is there again, going on in its world, {_hostLink.Unacked} events waited");
    }

    /// <summary>Host: this player is in the game, and not away.</summary>
    public bool Here(byte id) => Peers.TryGetValue(id, out var p) && !p.Away;

    /// <summary>For OnEvent: this one was said before or during a break that is over now. Such events come all at once.</summary>
    public bool Late { get; private set; }

    private void Gone(Peer p, string why)
    {
        if (p.EndPoint is { } ep) SendBundle(ep, p.Bundle); // why it has to go may be in there
        Peers.Remove(p.Id);
        Log.Info($"net: {Who(p)} {why}");
        if (IsHost) Broadcast(Build(MsgType.Bye, w => w.Write(p.Id)), except: null);
    }

    /// <summary>Host: one player's look at a time, each once a second, and one name a round: with many players all of them together
    /// would take most of a frame.</summary>
    private void RepeatOneLook()
    {
        Peer? Player(int i) => Peers.Values.ElementAtOrDefault(i - 1); // null: the host itself
        var (round, turn) = Math.DivRem(_looksRepeated++, Peers.Count + 1);
        if (Player(turn) is not { } p) Broadcast(LookPacket(0, _lookSent), except: null);
        else if (p.Look is { } worn) Broadcast(LookPacket(p.Id, worn), except: p);
        if (turn != 0) return;
        if (Player(round % (Peers.Count + 1)) is { } named) SendName(named); else SendName(0, _name, away: false);
    }

    /// <summary>Host: tells everyone the names of everyone.</summary>
    private void SendNames()
    {
        SendName(0, _name, away: false);
        foreach (var p in Peers.Values) SendName(p);
    }

    private void SendName(Peer p) => SendName(p.Id, p.Name, p.Away);
    private void SendName(byte id, string name, bool away) => Broadcast(Build(MsgType.Name, w => { w.Write(id); w.Write(name); w.Write(away); }), except: null);

    private long _lastStateFromHostMs, _lookSentMs;
    private int _looksRepeated;
    private Look _lookSent;

    private static byte[] LookPacket(byte id, Look look) => Build(MsgType.Look, w => { w.Write(id); w.Write(Wardrobe.Bytes(look)); });

    /// <summary>Client: the session with the host is gone; keep saying Hello until it answers again.</summary>
    private void LoseHost(string why)
    {
        Log.Info("net: " + why);
        MyId = 0;
        (_lost, Away) = (true, false);
        Peers.Clear();
        _toHost = new Bundle(); // what it holds was for the old connection
        _lastHelloMs = 0;
        _connection = NewSessionId();
    }

    /// <summary>Host: ends a player's connection so that it makes a new one, which loads this host's world again.</summary>
    public void Drop(byte id) => SendAway(id, "has to connect again", Build(MsgType.Reset, _ => { }));

    /// <summary>Host: sends a player away for good, until it lets them back in.</summary>
    public void Remove(byte id)
    {
        if (SendAway(id, "removed by the host", RefusalPacket(Refusal.Removed)) is { } ep) _door.Remove(ep);
    }

    private ulong? SendAway(byte id, string why, byte[] packet)
    {
        if (!IsHost || !Peers.TryGetValue(id, out var p) || p.EndPoint is not { } ep) return null;
        Send(ep, packet);
        Gone(p, why);
        return ep;
    }

    private static byte[] RefusalPacket(Refusal why, Action<BinaryWriter>? more = null) => Build(MsgType.TurnedAway, w => { w.Write((byte)why); more?.Invoke(w); });

    /// <summary>Host: whether an address may be told (or the log about it) again, after so many ms: strangers can knock as
    /// often as they like.</summary>
    private bool Due(ulong ep, string what, int ms)
    {
        if (_saidMs.TryGetValue((ep, what), out var last) && NowMs - last < ms) return false;
        if (_saidMs.Count >= 1024) _saidMs.Clear();
        _saidMs[(ep, what)] = NowMs;
        return true;
    }

    /// <summary>Host: a packet from someone who isn't (or no longer is) a player here: tell them to say Hello.</summary>
    private void ResetUnknown(ulong ep)
    {
        if (!Due(ep, "reset", 1000)) return;
        Log.Info($"net: packet from unknown {_transport.Describe(ep)}: asking it to reconnect");
        Send(ep, Build(MsgType.Reset, _ => { }));
    }

    /// <summary>Host: the client at this address. A loop, as a lambda over the address would allocate for every packet.</summary>
    private Peer? PeerAt(ulong ep)
    {
        foreach (var p in Peers.Values) if (p.EndPoint == ep) return p;
        return null;
    }

    /// <summary>Host: a place that is kept goes to someone else only if there is no other, and first that of whoever is away longest.</summary>
    private byte? FreeId()
    {
        if (Peers.Count >= ClientLimit && Peers.Values.Where(p => p.Away).MinBy(p => p.LastHeardMs) is { } away) Gone(away, "had its place kept, which someone else needs");
        for (int id = 1; id <= MaxClients && Peers.Count < ClientLimit; id++)
            if (!Peers.ContainsKey((byte)id)) return (byte)id;
        return null;
    }

    /// <summary>A name (or a version) from another player: one short line.</summary>
    internal static string CleanName(string name) => Chat.Trim(Chat.Clean(name), 32);

    /// <summary>Host: answers a Hello of someone who may not come in (yet).</summary>
    private void TurnAway(ulong ep, (string Name, string Version) who, Refusal why, Action<BinaryWriter>? more = null)
    {
        // Each reason once in the log, not one for each Hello: they knock every second.
        if (why == Refusal.WrongPassword || Due(ep, why.ToString(), 60000)) Log.Info($"net: {Log.Private(who.Name)} at {_transport.Describe(ep)} (QCMP {who.Version}) turned away: " + why switch
        {
            Refusal.OtherMods => "not the same mods",
            Refusal.Password => "there's a password",
            Refusal.WrongPassword => "wrong password",
            Refusal.Removed => "the host removed them",
            _ => "the game is full",
        });
        Send(ep, RefusalPacket(why, more));
    }

    /// <summary>Host: answers a Hello of another version of this mod, or of the original. Only its first number is sure to mean the
    /// same there, so no more than that is needed; 1.0.2 and older take anything behind our answer for a list of mods.</summary>
    private void TurnAwayVersion(ulong ep, byte protocol, BinaryReader hello)
    {
        if (!Due(ep, "version", 3000)) return;
        string name = _transport.Describe(ep), version = "?";
        try
        {
            name = Log.Private(CleanName(hello.ReadString()));
            version = CleanName(hello.ReadString());
        }
        catch (Exception) { } // 0.x has no version in it
        Log.Warn($"net: {name} at {_transport.Describe(ep)} has QCMP {version} (protocol {protocol}), " +
                 $"we have {Mod.Version} (protocol {ProtocolVersion}): turned away");
        Send(ep, Build(MsgType.Reject, w => { w.Write(ProtocolVersion); w.Write(Mod.VersionAndHome); }));
        // This player hears of each of them once, and of no more than one in 10 s: a stranger can make up any number of them.
        if (_saidMs.ContainsKey((ep, "told")) || !Due(0, "told", 10000)) return;
        _saidMs[(ep, "told")] = NowMs;
        OnOtherVersion?.Invoke(name, version);
    }

    private long _refused, _lastRefusedMs;

    /// <summary>A message that Guard doesn't let through: neither passed on nor handled.</summary>
    private void Refuse(byte from, string what)
    {
        _refused++;
        if (NowMs - _lastRefusedMs < 1000) return;
        _lastRefusedMs = NowMs;
        Log.Warn($"net: {what} from player {from} refused ({_refused} refused so far)");
    }

    private void Handle(ulong ep, byte[] data)
    {
        if (!IsHost && ep != _hostEp) return; // a client only talks with its host
        using var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
        var type = (MsgType)r.ReadByte();
        // Someone else can have got the address meanwhile: nothing counts before they have said which connection they are. In a bundle
        // each message is looked at on its own.
        if (IsHost && type is not (MsgType.Hello or MsgType.Back or MsgType.Bye or MsgType.Bundle) && PeerAt(ep) is { Away: true } silent)
        {
            if (Due(ep, "back", 500)) Send(ep, Build(MsgType.Back, w => w.Write(silent.Link.LastOut)));
            return;
        }
        switch (type)
        {
            case MsgType.Hello when IsHost:
            {
                var ver = r.ReadByte();
                if (ver != ProtocolVersion) { TurnAwayVersion(ep, ver, r); return; }
                string name = CleanName(r.ReadString()), modVersion = CleanName(r.ReadString());
                var mods = r.ReadBytes(32);
                uint connection = r.ReadUInt32();
                var signed = r.ReadBytes(r.ReadByte());
                var peer = PeerAt(ep);
                if (peer is { Away: true } && peer.Connection != connection) // it gave up too, or is someone else
                {
                    Gone(peer, "has a new connection");
                    peer = null;
                }
                var who = (name, modVersion);
                // Before the mods: strangers needn't know which ones we have.
                switch (peer == null ? _door.Ask(ep, signed, NowMs) : Door.Answer.In)
                {
                    case Door.Answer.Wait: return;
                    case Door.Answer.Removed: TurnAway(ep, who, Refusal.Removed); return;
                    case Door.Answer.NeedsPassword: TurnAway(ep, who, Refusal.Password, w => w.Write(_door.Challenge(ep))); return;
                    case Door.Answer.WrongPassword: TurnAway(ep, who, Refusal.WrongPassword, w => w.Write(_door.Challenge(ep))); return;
                }
                if (!mods.AsSpan().SequenceEqual(Mods.SetHash()))
                {
                    if (Due(ep, "mods", 3000)) TurnAway(ep, who, Refusal.OtherMods, Mods.WriteHostList);
                    return;
                }
                if (peer == null)
                {
                    if (FreeId() is not byte id) { TurnAway(ep, who, Refusal.Full); return; }
                    peer = new Peer { Id = id, Name = name, EndPoint = ep, Version = modVersion, Connection = connection, LastHeardMs = NowMs };
                    Breaks.Back(_transport.Person(ep), NowMs);
                    Peers[peer.Id] = peer;
                    _door.LetIn(ep);
                    Log.Info($"net: player {peer.Id} ({Log.Private(name)}, QCMP {modVersion}) joined from {_transport.Describe(ep)}");
                }
                else if (peer.Connection != connection)
                {
                    Log.Info($"net: {Who(peer)} reconnected");
                    (peer.Connection, peer.Link) = (connection, new ReliableLink());
                    peer.Bundle = new Bundle(); // what it holds was for the old connection
                }
                Heard(peer);
                Send(ep, Build(MsgType.Welcome, w => { w.Write(peer.Id); w.Write(SessionId); w.Write(Mod.Version); }));
                SendNames();
                break;
            }
            case MsgType.Welcome when !IsHost:
            {
                if (MyId == 0 && !_helloMods.AsSpan().SequenceEqual(Mods.SetHash())) return; // for the mods we had a moment ago
                var id = r.ReadByte();
                uint session = r.ReadUInt32();
                var hostVersion = CleanName(r.ReadString());
                if (hostVersion != HostVersion)
                {
                    HostVersion = hostVersion;
                    if (hostVersion != Mod.Version) Log.Warn($"net: the host has QCMP {hostVersion}, we have {Mod.Version}");
                }
                TurnedAway(Refusal.None);
                if (MyId == id) { _lastStateFromHostMs = NowMs; break; } // repeated Welcome
                bool reconnect = HostSession != 0;
                bool newSession = reconnect && session != HostSession;
                Log.Info($"net: connected to host as player {id}" + (reconnect ? newSession ? " (the host restarted)" : " (reconnected)" : ""));
                _hostLink = new ReliableLink(); // fresh session
                MyId = id;
                Peers.Remove(id); // our own name got here before the Welcome
                HostSession = session;
                if (reconnect && !newSession && !HostLeft) Breaks.Heard("the host", NowMs - _lastStateFromHostMs);
                HostLeft = _lost = false;
                _lastStateFromHostMs = NowMs;
                if (reconnect)
                {
                    Reconnects++;
                    try { OnReconnected?.Invoke(newSession); }
                    catch (Exception e) { Log.Error("reconnect handler", e); }
                }
                break;
            }
            case MsgType.Reject when !IsHost:
            {
                if (MyId != 0) return;
                r.ReadByte();
                var hostVersion = CleanName(r.ReadString()); // what follows in a later version is none of our business
                if (Refused != Refusal.OtherVersion || RejectedBy != hostVersion)
                    Log.Warn($"net: the host has QCMP {hostVersion}, we have {Mod.Version}: it won't let us in");
                TurnedAway(Refusal.OtherVersion, hostVersion);
                break;
            }
            case MsgType.TurnedAway when !IsHost:
            {
                var why = (Refusal)r.ReadByte();
                if (why == Refusal.Removed) // also in the middle of the game
                {
                    if (Refused != why) LoseHost("the host removed us from its game");
                    HostLeft = true;
                    TurnedAway(why);
                    return;
                }
                if (MyId != 0) return;
                switch (why)
                {
                    case Refusal.OtherMods:
                        var mods = Mods.ParseMismatch(r);
                        if (mods != ModMismatch) Log.Warn("net: turned away: " + mods.Replace("\n", " / "));
                        TurnedAway(why, mods: mods);
                        break;
                    case Refusal.Password or Refusal.WrongPassword:
                        var challenge = r.ReadBytes(64);
                        // With another number than the one we signed, our answer was for the host before it restarted.
                        bool wrong = why == Refusal.WrongPassword && challenge.AsSpan().SequenceEqual(_challenge);
                        _challenge = challenge;
                        if (wrong)
                        {
                            _password = "";
                            Log.Info("net: that's not the host's password");
                            TurnedAway(Refusal.WrongPassword);
                        }
                        else if (_password.Length > 0) _lastHelloMs = 0; // now it can be signed
                        else if (!PasswordWanted)
                        {
                            Log.Info("net: the host wants a password");
                            TurnedAway(Refusal.Password);
                        }
                        break;
                    case Refusal.Full:
                        if (Refused != why) Log.Info("net: the host's game is full");
                        TurnedAway(why);
                        break;
                }
                break;
            }
            case MsgType.Reset when !IsHost:
                if (MyId != 0) LoseHost("the host doesn't know us any more, reconnecting");
                break;
            case MsgType.Back when IsHost:
            {
                var (id, connection, last) = (r.ReadByte(), r.ReadUInt32(), r.ReadUInt32());
                if (PeerAt(ep) is not { } peer || peer.Id != id || peer.Connection != connection) { ResetUnknown(ep); break; }
                if (peer.Away) peer.Link.LateUpTo = last;
                Heard(peer);
                break;
            }
            case MsgType.Back:
                if (MyId == 0) break;
                _hostLink.LateUpTo = r.ReadUInt32();
                Send(_hostEp, Build(MsgType.Back, w => { w.Write(MyId); w.Write(_connection); w.Write(_hostLink.LastOut); }));
                break;
            case MsgType.Name when !IsHost:
            {
                var id = r.ReadByte();
                var name = Log.Private(CleanName(r.ReadString()));
                bool away = r.ReadBoolean();
                if (id != 0 && id == MyId) break; // before the Welcome MyId is 0 too
                var p = GetOrAdd(id);
                (p.Name, p.Away) = (name, away);
                if (away) p.Last.Flags = 0;
                break;
            }
            case MsgType.State:
            {
                var s = ReadState(r);
                if (!Guard.Place(s.Pos.X, s.Pos.Y, s.Pos.Z)) { Refuse(s.Id, "a position"); return; }
                if (IsHost)
                {
                    var peer = PeerAt(ep);
                    if (peer == null) { ResetUnknown(ep); return; } // unknown sender: must Hello first
                    if (peer.Id != s.Id) return;
                    Heard(peer);
                    Apply(peer, s);
                    Broadcast(data, except: peer);
                }
                else
                {
                    if (s.Id == MyId) return;
                    if (Connected) HeardHost();
                    Apply(GetOrAdd(s.Id), s);
                }
                break;
            }
            case MsgType.Look:
            {
                var id = r.ReadByte();
                if (Wardrobe.From(r.ReadBytes(Look.Size + 1)) is not { } look) return;
                if (IsHost)
                {
                    if (PeerAt(ep) is not { } peer || peer.Id != id || peer.Look == look) return;
                    peer.Look = look;
                    Broadcast(LookPacket(id, look), except: peer);
                }
                else if (Peers.TryGetValue(id, out var peer)) peer.Look = look;
                break;
            }
            case MsgType.Event:
            {
                // Before our Welcome the link is still the old one, and what it took in would be missing from the new one.
                if (!Connected) return;
                ReliableLink link;
                Peer? from = null;
                if (IsHost)
                {
                    from = PeerAt(ep);
                    if (from == null) { ResetUnknown(ep); return; }
                    link = from.Link;
                }
                else link = _hostLink;
                var ready = new List<(byte origin, byte[] payload)>();
                link.Receive(data, ready);
                if (from != null) Heard(from);
                var ack = new byte[IsHost ? 5 : 9];
                ack[0] = (byte)MsgType.Ack;
                BitConverter.TryWriteBytes(ack.AsSpan(1), link.Delivered);
                if (!IsHost) BitConverter.TryWriteBytes(ack.AsSpan(5), link.LastOut);
                Send(ep, ack);
                uint seq = link.Delivered - (uint)ready.Count;
                foreach (var (o, pl) in ready)
                {
                    Late = ++seq <= link.LateUpTo;
                    if (from != null && o != from.Id) continue; // a client speaks for itself only, never for the host or another player
                    if (!Guard.Event(o, pl)) { Refuse(o, pl.Length > 0 ? $"event {pl[0]}" : "an empty event"); continue; }
                    var gap = Messages.Event(pl[0])!.Gap;
                    if (Late && gap == Gap.Skip) continue; // from before it was known that the line is cut
                    EventsHeard[pl[0]]++;
                    if (IsHost && (ShouldRelay == null || ShouldRelay(pl)))
                    {
                        // Relay to every other client, keeping the original author.
                        foreach (var p in Peers.Values)
                            if (p != from) Queue(p, o, pl);
                    }
                    // What we said during the break comes to them after they said this, and would undo it there.
                    if (from != null && gap == Gap.SayBack && seq <= from.Link.UnawareUpTo) Queue(from, MyId, pl);
                    try { OnEvent?.Invoke(o, pl); }
                    catch (Exception e) { Log.Error("event handler", e); }
                }
                Late = false;
                break;
            }
            case MsgType.Stream:
            {
                var origin = r.ReadByte();
                var payload = r.ReadBytes(data.Length - 2);
                Peer? from = null;
                if (IsHost)
                {
                    from = PeerAt(ep);
                    if (from == null) { ResetUnknown(ep); return; }
                    if (from.Id != origin) return;
                    Heard(from);
                }
                else if (origin == MyId) return;
                if (!Guard.Stream(origin, payload)) { Refuse(origin, "a stream packet"); return; }
                StreamsHeard[payload[0]]++;
                if (IsHost) Broadcast(data, except: from);
                try { OnStream?.Invoke(origin, payload); }
                catch (Exception e) { Log.Error("stream handler", e); }
                break;
            }
            case MsgType.Bundle:
                if (IsHost && PeerAt(ep) == null) { ResetUnknown(ep); return; }
                if (!Guard.Bundle(data)) { Refuse(PeerAt(ep)?.Id ?? 0, "a bundle"); return; }
                BundlesIn++;
                foreach (var message in Bundle.Split(data)) Take(ep, message);
                break;
            case MsgType.Ack:
            {
                if (!Connected) return;
                var upTo = r.ReadUInt32();
                if (!IsHost) { _hostLink.OnAck(upTo, NowMs); break; }
                var last = r.ReadUInt32();
                if (PeerAt(ep) is not { } acks) break;
                acks.Link.OnAck(upTo, NowMs);
                if (acks.Link.UnawareUpTo == uint.MaxValue && upTo >= acks.Link.SaidUpTo) acks.Link.UnawareUpTo = last;
                break;
            }
            case MsgType.Bye:
            {
                var id = r.ReadByte();
                if (IsHost)
                {
                    // Only a player can say goodbye for itself.
                    var who = PeerAt(ep);
                    if (who == null) return;
                    Gone(who, "left");
                }
                else
                {
                    if (id == 0)
                    {
                        if (HostLeft) return; // it says so more than once
                        LoseHost("the host stopped hosting");
                        HostLeft = true;
                        TurnedAway(Refusal.None);
                    }
                    else if (Peers.Remove(id)) Log.Info($"net: player {id} left");
                }
                break;
            }
        }
    }

    private Peer GetOrAdd(byte id)
    {
        if (!Peers.TryGetValue(id, out var p))
        {
            p = new Peer { Id = id, Name = $"player{id}", LastHeardMs = NowMs };
            Peers[id] = p;
            Log.Info($"net: now seeing player {id}");
        }
        return p;
    }

    private static void Apply(Peer p, PlayerState s)
    {
        // Drop out-of-order packets (seq starts again after 55 minutes at 20 Hz).
        if (p.HasState && (ushort)(p.Last.Seq - s.Seq) < 1000) { p.LastHeardMs = NowMs; return; }
        p.Last = s;
        p.HasState = true;
        p.Away = false;
        p.LastHeardMs = NowMs;
    }

    private long _lastKnockMs;

    public void SendLocalState(Vec3 pos, float yaw, float pitch, byte flags, byte tool = 255, byte work = 0)
    {
        if (!Connected || Away && NowMs - _lastKnockMs < 500) return; // away: only so that the host hears us once it can
        _lastKnockMs = NowMs;
        var s = new PlayerState { Id = MyId, Seq = ++_seq, Pos = pos, Yaw = yaw, Pitch = pitch, Flags = flags, Tool = tool, Work = work };
        var data = Build(MsgType.State, w => WriteState(w, s));
        if (IsHost) Broadcast(data, except: null);
        else Send(_hostEp, data);
    }

    private void Broadcast(byte[] data, Peer? except)
    {
        if (!IsHost) return;
        foreach (var p in Peers.Values)
            if (p != except && p.EndPoint != null && !p.Away) Send(p.EndPoint.Value, data);
    }

    private static byte[] Build(MsgType type, Action<BinaryWriter> body)
    {
        var ms = new MemoryStream(64);
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write((byte)type);
            body(w);
        }
        return ms.ToArray();
    }

    // With many players these are most of the packets: angles in 2 bytes are 0.005 degrees off at most.
    private const float AngleStep = 360f / 65536;

    private static void WriteState(BinaryWriter w, PlayerState s)
    {
        w.Write(s.Id); w.Write(s.Seq);
        w.WriteVec(s.Pos);
        w.Write((short)(int)MathF.Round(s.Yaw / AngleStep)); w.Write((short)(int)MathF.Round(s.Pitch / AngleStep)); // -180 to 180
        w.Write(s.Flags); w.Write(s.Tool); w.Write(s.Work);
    }

    private static PlayerState ReadState(BinaryReader r) => new()
    {
        Id = r.ReadByte(), Seq = r.ReadUInt16(),
        Pos = r.ReadVec(),
        Yaw = r.ReadInt16() * AngleStep, Pitch = r.ReadInt16() * AngleStep, Flags = r.ReadByte(), Tool = r.ReadByte(), Work = r.ReadByte(),
    };

    public void Dispose()
    {
        try
        {
            EndFrame();
            // Events still waiting go out first (as far as the window allows), as they did when each was sent at once.
            if (IsHost) { foreach (var p in Peers.Values) if (p.EndPoint != null) foreach (var pkt in p.Link.Flush(NowMs)) Send(p.EndPoint.Value, pkt); }
            else if (Connected) foreach (var pkt in _hostLink.Flush(NowMs)) Send(_hostEp, pkt);
            var bye = Build(MsgType.Bye, w => w.Write(MyId));
            // If it got lost, this place would be kept for us, and friends would wait for the host.
            for (int i = 0; i < 3; i++)
                if (!IsHost) { if (Connected) Send(_hostEp, bye); }
                else foreach (var p in Peers.Values) if (p.EndPoint is { } ep) Send(ep, bye);
        }
        catch { }
        Breaks.Sum(hostAway: Lost && !HostLeft);
        _transport.Dispose();
    }
}
