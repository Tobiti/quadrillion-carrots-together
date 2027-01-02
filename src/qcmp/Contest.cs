using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The harvest contest in the game: the host starts it on the Multiplayer screen, and whoever gets the most carrots out of the ground wins.
/// Only for fun, there are no prizes. ContestNode.cs has the rules, ContestUi.cs the ranking at the edge of the screen. Main thread.
/// </summary>
internal static class Contest
{
    private sealed class Game : IContestGame
    {
        public long NowMs => Environment.TickCount64;
        public bool IsHost => Session.Net is { IsHost: true };
        public byte MyId => Session.Net?.MyId ?? 0;
        public string MyName => Session.Net?.MyName ?? "";
        public (object? Session, int Times) Link => Session.Net is { Connected: true } net ? (net, net.Reconnects) : default;
        public bool InWorld => Mod.InGameplay && Sync.InHostsWorld;
        // The player id comes along with the wish to get the host's world: from then on they take part.
        public IEnumerable<(byte Id, string Key, string Name, bool Here)> Others =>
            Session.Net is not { IsHost: true } net ? [] : net.Peers.Values.Where(p => p.PlayerId != null).Select(p => (p.Id, p.PlayerId!, p.Name, !p.Away));
        public long Harvested => Sync.CarrotsHarvested + _pretended;
        public bool Counts => !Groups.Tally.Off; // those who play together have the same parts
        public void Send(byte[] payload) => Session.Net?.SendEvent(payload);
        public void Say(string text) => Chat.Notice(text);
        public string CleanName(string name) => Net.CleanName(name);
    }

    public static readonly ContestNode Node = new(new Game());
    private static long _nextTickMs, _pretended; // _pretended: harvested by a test

    /// <summary>Every frame.</summary>
    public static void Tick()
    {
        if (Environment.TickCount64 >= _nextTickMs)
        {
            _nextTickMs = Environment.TickCount64 + 100;
            Node.Tick();
        }
        Menu.ContestTick();
    }

    public static void Receive(byte origin, Ev kind, BinaryReader r)
    {
        switch (kind)
        {
            case Ev.Contest: Node.Told(r); break;
            case Ev.ContestCount: Node.Counted(origin, r); break;
        }
    }

    public static bool HandleCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        switch (cmd)
        {
            case "contest": break;                                                     // {"cmd":"contest"}: how it stands
            case "contest_start": // {"cmd":"contest_start","seconds":20}: as with the button, but for any time
                w.WriteBoolean("started", Node.Start(req.GetProperty("seconds").GetInt32() * 1000));
                break;
            case "contest_stop": Node.Stop(); break;
            case "contest_add": _pretended += req.GetProperty("count").GetInt64(); break; // as if this player had harvested so many
            default: return false;
        }
        w.WriteString("phase", Node.Shown.ToString());
        w.WriteNumber("number", Node.Number);
        w.WriteNumber("starts_in", Node.StartsIn);
        w.WriteNumber("left", Node.Left);
        w.WriteNumber("own", Node.Own);
        w.WriteBoolean("can_start", Node.CanStart);
        w.WriteStartArray("ranking");
        foreach (var e in Node.Ranking)
        {
            w.WriteStartObject();
            w.WriteNumber("place", e.Place);
            w.WriteNumber("id", e.Id);
            w.WriteString("name", e.Name);
            w.WriteNumber("sum", e.Sum);
            w.WriteBoolean("here", e.Here);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        Menu.WriteContest(w);
        return true;
    }
}

internal static unsafe partial class Sync
{
    private static void ForgetContest() => Contest.Node.Forget();
}
