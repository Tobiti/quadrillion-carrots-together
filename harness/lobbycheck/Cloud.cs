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
    public readonly Dictionary<ulong, Pc> Pcs = [];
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

    /// <summary>Whoever of this player's friends looks: which lobby they would click on.</summary>
    public Room? RoomOf(ulong who) => Rooms.Values.LastOrDefault(r => r.Members.Contains(who));
}

/// <summary>Steam on one PC.</summary>
internal sealed class Pc : ILobbies
{
    private readonly Cloud _cloud;
    private readonly Dictionary<ulong, LobbyAnswer> _answers = [];
    private readonly HashSet<ulong> _seen = [];      // the lobbies this PC thinks it is in
    private ulong _questions;

    public Pc(Cloud cloud, ulong me) { (_cloud, Me) = (cloud, me); cloud.Pcs[me] = this; }

    public ulong Me { get; }
    public bool Online { get; private set; } = true;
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
    public string Data(ulong lobby, string key) => _seen.Contains(lobby) && _cloud.Rooms.TryGetValue(lobby, out var room) ? room.Data.GetValueOrDefault(key, "") : "";
    public void SetData(ulong lobby, string key, string value) { if (_cloud.Rooms.TryGetValue(lobby, out var room) && room.Owner == Me) room.Data[key] = value; }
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

    public void Up()
    {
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

/// <summary>A game: of Session.cs only what has to do with the lobby. The games' own connections (Net.cs) don't need Steam's lobby, so here
/// they are always there.</summary>
internal sealed class Game(Cloud cloud, ulong me)
{
    public const string Protocol = "104";
    public readonly Pc Steam = new(cloud, me);
    public LobbyKeeper Lobbies => _keeper ??= new(Steam, Protocol);
    private LobbyKeeper? _keeper;
    /// <summary>Between In and the end of the session.</summary>
    public bool Playing;
    /// <summary>All that the keeper came to, and how often it did that after the game had begun.</summary>
    public readonly List<LobbyKeeper.Did> Said = [];
    public int Backs;
    public ulong Shown;                   // where "Join game" on this player leads to
    public readonly List<Game> Friends = []; // host: who plays in its game
    private readonly Dictionary<Game, ulong> _told = [];

    public static (string, string)[] DataOf(ulong host, string protocol = Protocol, string version = "1.0.2.6") =>
        [("qcmp", "1"), ("proto", protocol), ("version", version), ("host_name", "host" + host), ("host_id", host.ToString())];

    public bool Host() => Lobbies.Open(DataOf(Steam.Me), cloud.Now);
    public bool Join(ulong lobby, ulong via = 0) => Lobbies.Join(lobby, via, cloud.Now);
    public void Stop() { Lobbies.Stop(); (Playing, Shown) = (false, 0); Friends.Clear(); _told.Clear(); }

    public void Tick()
    {
        while (Steam.News.TryDequeue(out var news)) Lobbies.Heard(news.What, news.Lobby, cloud.Now);
        var did = Lobbies.Tick(cloud.Now);
        if (did != LobbyKeeper.Did.Nothing) Said.Add(did);
        if (did == LobbyKeeper.Did.In) Playing = true;
        if (did == LobbyKeeper.Did.Back) Backs++;
        if (did is LobbyKeeper.Did.In or LobbyKeeper.Did.Back) Shown = Lobbies.Lobby;
        if (!Lobbies.In || Lobbies.Part != LobbyKeeper.Role.Host) return;
        foreach (var friend in Friends)
            if (friend.Playing && _told.GetValueOrDefault(friend) != Lobbies.Lobby) friend.Lobbies.Moved(_told[friend] = Lobbies.Lobby);
    }
}

internal static class Log
{
    public static readonly List<string> Lines = [];
    public static void Info(string text) => Lines.Add(text);
}
