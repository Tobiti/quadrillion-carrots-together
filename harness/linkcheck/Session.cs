// Whole sessions of Net.cs over a network and a clock that are made up, for linkcheck. What Net.cs needs of the rest of
// the mod is at the end.
namespace Qcmp;

/// <summary>A host and its friends, 100 frames a second. What one of them sends goes through Lose and Delay.</summary>
internal sealed class Session
{
    public readonly Net[] Games;
    /// <summary>Whether a packet (to which game, which type) gets lost; how much later than 20 ms it arrives.</summary>
    public Func<int, MsgType, bool> Lose = (_, _) => false;
    public Func<int, MsgType, int> Delay = (_, _) => 0;
    /// <summary>Sees every packet that is sent: from which game, to which.</summary>
    public Action<int, int, byte[]>? Seen;
    /// <summary>What a game does in each of its frames besides.</summary>
    public Action<Net>? EachFrame;
    private readonly PriorityQueue<(int from, int to, byte[] data), (long due, long n)> _air = new();
    private readonly Queue<(ulong from, byte[] data)>[] _inbox;
    private long _n;

    public Session(int friends)
    {
        _inbox = Enumerable.Range(0, friends + 1).Select(_ => new Queue<(ulong, byte[])>()).ToArray();
        Games = Enumerable.Range(0, friends + 1).Select(Start).ToArray();
    }

    /// <summary>Game i as it is right after its start. In Games[i] it takes the place of one that crashed.</summary>
    public Net Start(int i) => new(new Wire(this, i), i == 0, 1, "name" + i);

    public void Run(int ms)
    {
        for (int t = 0; t < ms; t += 10)
        {
            Environment.TickCount64 += 10;
            while (_air.TryPeek(out var m, out var at) && at.due <= Environment.TickCount64)
            {
                _air.Dequeue();
                _inbox[m.to].Enqueue(((ulong)m.from + 1, m.data));
            }
            foreach (var g in Games)
            {
                using var sends = g.Frame();
                g.Pump();
                if (t % 50 == 0) g.SendLocalState(default, 0, 0, 1);
                EachFrame?.Invoke(g);
            }
        }
    }

    /// <summary>A packet from any address, as anyone could send it.</summary>
    public void Forge(ulong from, int to, byte[] data) => _inbox[to].Enqueue((from, data));

    /// <summary>The address of game i is i + 1.</summary>
    private sealed class Wire(Session s, int me) : ITransport
    {
        public void Send(ulong to, byte[] data)
        {
            var (i, type) = ((int)to - 1, (MsgType)data[0]);
            s.Seen?.Invoke(me, i, data);
            if (!s.Lose(i, type)) s._air.Enqueue((me, i, data), (Environment.TickCount64 + 20 + s.Delay(i, type), s._n++));
        }
        public void Pump() { }
        public bool TryReceive(out ulong from, out byte[] data)
        {
            bool any = s._inbox[me].TryDequeue(out var m);
            (from, data) = any ? m : (0, []);
            return any;
        }
        public string Describe(ulong addr) => addr.ToString();
        public ulong Person(ulong addr) => addr;
        public void Dispose() { }
    }
}

/// <summary>The clock of everything in here, as this one is found before System.Environment.</summary>
internal static class Environment { public static long TickCount64 = 1_000_000; }

internal static class Log
{
    public static readonly List<string> Errors = new(), Infos = new();
    public const string PrivateLine = "private: ";
    public static string Private(string what) { Info(PrivateLine + what); return what; }
    public static void Info(string text) { lock (Infos) Infos.Add(text); }
    public static void Warn(string text) => Info(text);
    public static void Error(string text, Exception e) { lock (Errors) Errors.Add($"{text}: {e.Message}"); }
}

internal struct Vec3(float x, float y, float z)
{
    public float X = x, Y = y, Z = z;
    public readonly float DistanceTo(Vec3 o) => MathF.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y) + (Z - o.Z) * (Z - o.Z));
}
internal struct Quat(float x, float y, float z, float w) { public float X = x, Y = y, Z = z, W = w; }
internal static class Mod { public const string Version = "linkcheck", VersionAndHome = "linkcheck (home)"; }
internal static class Chat { public static string Trim(string text, int most) => text; public static string Clean(string text) => text; }
internal readonly record struct Look(byte Kind) { public const int Size = 1; }

internal static class Wardrobe
{
    public static Look Own = new(1);
    public static byte[] Bytes(Look look) => [look.Kind, 0];
    public static Look? From(byte[] bytes) => new Look(bytes[0]);
}

internal static class Mods
{
    public static byte[] SetHash() => new byte[32];
    public static void WriteHostList(BinaryWriter w) { }
    public static string ParseMismatch(BinaryReader r) => "";
}
