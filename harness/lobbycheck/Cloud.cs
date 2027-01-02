// A made-up Steam with any number of PCs, and the games on them, for lobbycheck. Like the real one it gives a lobby to somebody else when its
// owner goes, and ends it with the last one in it. It drops out, answers late or never, says no and comes back, as the checks want it.
namespace Qcmp;

internal sealed class Room(ulong id, int most)
{
    public readonly ulong Id = id;
    public readonly int Most = most;
    public ulong Owner;
    public readonly List<ulong> Members = [];
    public readonly Dictionary<string, string> Data = [];
}

internal sealed class Cloud
{
    public long Now = 1_000_000;
    public readonly Dictionary<ulong, Room> Rooms = [];
    public readonly Dictionary<ulong, Game> Games = [];
    /// <summary>How long it takes until the others see what a host has set.</summary>
    public Func<int> DataTakes = () => 300;
    private readonly Dictionary<(ulong, ulong), long> _sessions = []; // who can send to whom, and when they did last
    /// <summary>That long it stays open when nobody sends any more, whatever the games do. Until then nobody is asked who may connect.</summary>
    public const int SessionMs = 180_000;
    private readonly PriorityQueue<Action, (long, long)> _later = new();
    private ulong _rooms = 109775240000000000;
    private long _n;

    public void After(int ms, Action what) => _later.Enqueue(what, (Now + ms, _n++));

    public void Step(int ms)
    {
        Now += ms;
        while (_later.TryPeek(out _, out var at) && at.Item1 <= Now) _later.Dequeue()();
    }

    public Room New(ulong owner, int most)
    {
        var room = new Room(++_rooms, most) { Owner = owner };
        room.Members.Add(owner);
        return Rooms[room.Id] = room;
    }

    public void TakeOut(Room room, ulong who)
    {
        if (!room.Members.Remove(who)) return;
        if (room.Members.Count == 0) Rooms.Remove(room.Id);
        else if (room.Owner == who) room.Owner = room.Members[0];
    }

    private static (ulong, ulong) Both(ulong a, ulong b) => a < b ? (a, b) : (b, a);

    /// <summary>Whether what this player sends gets to the host. Only who has no session with them is asked about.</summary>
    public bool Reaches(ulong from, ulong host)
    {
        if (!Games.TryGetValue(host, out var game) || Games[from].Steam.Cut || game.Steam.Cut || game.Lobbies.Part != LobbyKeeper.Role.Host) return false;
        if (Now - _sessions.GetValueOrDefault(Both(from, host), -SessionMs) >= SessionMs && !game.LetsIn(from)) return false;
        _sessions[Both(from, host)] = Now;
        return true;
    }

    public void EndSessions(ulong who)
    {
        foreach (var two in _sessions.Keys.Where(k => k.Item1 == who || k.Item2 == who).ToList()) _sessions.Remove(two);
    }

    /// <summary>Whoever of this player's friends looks: which lobby they would click on.</summary>
    public Room? RoomOf(ulong who) => Rooms.Values.LastOrDefault(r => r.Members.Contains(who));
}

/// <summary>Steam on one PC.</summary>
internal sealed class Pc : ILobbies
{
    private readonly Cloud _cloud;
    private readonly Dictionary<ulong, LobbyAnswer> _answers = [];
    private readonly HashSet<ulong> _seen = [];      // the lobbies this PC thinks it is in
    private readonly Dictionary<(ulong, string), string> _set = []; // what it set itself, which it sees at once
    private ulong _questions;

    public Pc(Cloud cloud, ulong me) => (_cloud, Me) = (cloud, me);

    public ulong Me { get; }
    public bool Online { get; private set; } = true;
    /// <summary>No internet at all, so the games don't reach each other either.</summary>
    public bool Cut { get; private set; }
    /// <summary>What it tells the game without being asked.</summary>
    public readonly Queue<(LobbyNews What, ulong Lobby)> News = new();
    /// <summary>Says nothing when it loses the connection or a lobby: then only asking helps.</summary>
    public bool Silent;
    /// <summary>A PC that enters a lobby is out of the one it was in, without a word.</summary>
    public bool OnlyOne = true;
    /// <summary>How long an answer takes; null: it never comes.</summary>
    public Func<int?> Takes = () => 200;
    /// <summary>What Steam says instead of doing it: to a new lobby, to entering one. 1: it does it.</summary>
    public Func<int> ToCreate = () => 1, ToEnter = () => 1;
    public int Created, Entered;
    public readonly List<long> AskedAt = [];
    public int Questions => Created + Entered;

    public ulong Create()
    {
        Created++;
        return Ask(() =>
        {
            if (ToCreate() is not 1 and var no) return new(no, 0);
            if (OnlyOne) DropAll();
            var room = _cloud.New(Me, 8);
            _seen.Add(room.Id);
            return new(1, room.Id);
        }, offline: 3);
    }

    public ulong Enter(ulong lobby)
    {
        Entered++;
        return Ask(() =>
        {
            if (ToEnter() is not 1 and var no) return new(no, lobby);
            if (!_cloud.Rooms.TryGetValue(lobby, out var room)) return new(LobbyAnswer.Gone, lobby);
            if (!room.Members.Contains(Me))
            {
                if (room.Members.Count >= room.Most) return new(4, lobby);
                if (OnlyOne) DropAll();
                room.Members.Add(Me);
            }
            _seen.Add(lobby);
            return new(1, lobby);
        }, offline: 5);
    }

    private ulong Ask(Func<LobbyAnswer> what, int offline)
    {
        ulong number = ++_questions;
        AskedAt.Add(_cloud.Now);
        // Steam does it at once, but the answer is on its way for so long.
        // Without one it was done all the same or not. If it was, nobody can know which lobby that is, and only entering another ends it.
        int? ms = Takes();
        var answer = !Online ? new(offline, 0) : ms != null || OnlyOne ? what() : default;
        if (ms is { } wait) _cloud.After(wait, () => _answers[number] = answer);
        return number;
    }

    private void DropAll()
    {
        foreach (var id in _seen) if (_cloud.Rooms.TryGetValue(id, out var room)) _cloud.TakeOut(room, Me);
        _seen.Clear();
    }

    public bool Answered(ulong question, out LobbyAnswer answer) => _answers.Remove(question, out answer);

    public void Leave(ulong lobby)
    {
        _seen.Remove(lobby);
        if (Online && _cloud.Rooms.TryGetValue(lobby, out var room)) _cloud.TakeOut(room, Me);
    }

    public bool IsIn(ulong lobby, ulong who) => _seen.Contains(lobby) && _cloud.Rooms.TryGetValue(lobby, out var room) && room.Members.Contains(who);
    public string Data(ulong lobby, string key) => !_seen.Contains(lobby) || !_cloud.Rooms.TryGetValue(lobby, out var room) ? ""
        : room.Owner == Me && _set.TryGetValue((lobby, key), out var mine) ? mine : room.Data.GetValueOrDefault(key, "");
    public void SetData(ulong lobby, string key, string value)
    {
        if (!_cloud.Rooms.TryGetValue(lobby, out var room) || room.Owner != Me) return;
        _set[(lobby, key)] = value;
        if (key != "host_id") return; // the last one: they go together
        _cloud.After(_cloud.DataTakes(), () =>
        {
            if (room.Owner == Me) foreach (var (at, set) in _set) if (at.Item1 == lobby) room.Data[at.Item2] = set;
        });
    }
    public ulong LobbyOf(ulong friend) => _cloud.RoomOf(friend)?.Id ?? 0;

    /// <summary>The connection to Steam breaks: Steam takes this PC out of its lobby.</summary>
    public void Down()
    {
        if (!Online) return;
        Online = false;
        foreach (var id in _seen)
        {
            if (_cloud.Rooms.TryGetValue(id, out var room)) _cloud.TakeOut(room, Me);
            if (!Silent) News.Enqueue((LobbyNews.Out, id));
        }
        _seen.Clear();
        if (!Silent) News.Enqueue((LobbyNews.Offline, 0));
    }

    public void CutOff() { Cut = true; _cloud.EndSessions(Me); Down(); }

    public void Up()
    {
        Cut = false;
        if (Online) return;
        Online = true;
        if (!Silent) News.Enqueue((LobbyNews.Online, 0));
    }

    /// <summary>Steam takes it out of its lobbies, and it stays connected.</summary>
    public void Lose(bool say)
    {
        foreach (var id in _seen.ToList())
        {
            if (_cloud.Rooms.TryGetValue(id, out var room)) _cloud.TakeOut(room, Me);
            _seen.Remove(id);
            if (say) News.Enqueue((LobbyNews.Out, id));
        }
    }
}

/// <summary>A game: of Session.cs only what has to do with the lobby, and of Net.cs only who reaches whom. The games' own connections don't
/// need Steam's lobby, but who makes one has to be let in by it.</summary>
internal sealed class Game
{
    public Game(Cloud cloud, ulong me)
    {
        (_cloud, Steam) = (cloud, new(cloud, me));
        Lobbies = new(Steam, Protocol);
        cloud.Games[me] = this;
    }

    public const string Protocol = "104";
    public readonly Pc Steam;
    public readonly LobbyKeeper Lobbies;
    private readonly Cloud _cloud;
    /// <summary>Between In and the end of the session.</summary>
    public bool Playing;
    /// <summary>All that the keeper came to, and how often it did that after the game had begun.</summary>
    public readonly List<LobbyKeeper.Did> Said = [];
    public int Backs;
    public ulong Shown;                   // where "Join game" on this player leads to
    /// <summary>Friend: the host is reached (Net.InTouch).</summary>
    public bool InTouch;
    private long _knockedMs;
    private const int HoldMs = 120_000;   // Net.HoldMs
    /// <summary>Host: who plays in its game, when they were heard last and which lobby they were told.</summary>
    private readonly Dictionary<Game, (long HeardMs, ulong Told)> _peers = [];
    /// <summary>How often Steam asked whether somebody may connect.</summary>
    public int Asked;

    public static (string, string)[] DataOf(ulong host, string protocol = Protocol, string version = "1.0.2.6") =>
        [("qcmp", "1"), ("proto", protocol), ("version", version), ("host_name", "host" + host), ("host_id", host.ToString())];

    public bool Host() => Lobbies.Open(DataOf(Steam.Me), _cloud.Now);
    public bool Join(ulong lobby, ulong via = 0) => Lobbies.Join(lobby, via, _cloud.Now);
    public void Stop()
    {
        if (_cloud.Games.TryGetValue(Lobbies.Host, out var host)) host._peers.Remove(this);
        Lobbies.Stop();
        (Playing, Shown, InTouch) = (false, 0, false);
        _peers.Clear();
    }

    /// <summary>An invitation is accepted. False: we stay where we are (Session.Join).</summary>
    public bool Invited(ulong lobby)
    {
        if (Lobbies.Part != LobbyKeeper.Role.None)
        {
            if (!Lobbies.LeavesFor(lobby, playing: InTouch)) return false;
            Stop();
        }
        return Join(lobby);
    }

    private void Heard(Game friend, long now) => _peers[friend] = (now, _peers.GetValueOrDefault(friend).Told);
    public bool LetsIn(ulong who) { Asked++; return Lobbies.LetsIn(who); }

    public void Tick()
    {
        long now = _cloud.Now;
        while (Steam.News.TryDequeue(out var news)) Lobbies.Heard(news.What, news.Lobby, now);
        var did = Lobbies.Tick(now);
        if (did != LobbyKeeper.Did.Nothing) Said.Add(did);
        if (did == LobbyKeeper.Did.In) Playing = true;
        if (did == LobbyKeeper.Did.Back) Backs++;
        if (did is LobbyKeeper.Did.In or LobbyKeeper.Did.Back) Shown = Lobbies.Lobby;
        if (Playing && Lobbies.Part == LobbyKeeper.Role.Guest && now - _knockedMs >= 1000)
        {
            _knockedMs = now;
            InTouch = _cloud.Reaches(Steam.Me, Lobbies.Host);
            if (InTouch) _cloud.Games[Lobbies.Host].Heard(this, now);
        }
        if (Lobbies.Part != LobbyKeeper.Role.Host) return;
        foreach (var (friend, (heard, told)) in _peers.ToList())
        {
            if (now - heard > HoldMs) { _peers.Remove(friend); continue; }
            Lobbies.Knows(friend.Steam.Me);
            if (!Lobbies.In || !friend.InTouch || told == Lobbies.Lobby) continue;
            _peers[friend] = (heard, Lobbies.Lobby);
            friend.Lobbies.Moved(Lobbies.Lobby);
        }
    }
}

internal static class Log
{
    public static readonly List<string> Lines = [];
    public static void Info(string text) => Lines.Add(text);
}
