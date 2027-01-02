namespace Qcmp;

/// <summary>What the LobbyKeeper needs of Steam: Steam.cs has it, and harness/lobbycheck makes one up. Main thread only.</summary>
internal interface ILobbies
{
    ulong Me { get; }
    /// <summary>Steam is there, and has a connection to its servers.</summary>
    bool Online { get; }
    /// <summary>Asks for a new lobby, or to be let into one. What comes back stands for the question; 0: it wasn't even taken.</summary>
    ulong Create();
    ulong Enter(ulong lobby);
    /// <summary>Whether that question has been answered, maybe much later. Each answer comes once.</summary>
    bool Answered(ulong question, out LobbyAnswer answer);
    void Leave(ulong lobby);
    /// <summary>As far as this PC knows: of a lobby that we aren't in it knows nobody.</summary>
    bool IsIn(ulong lobby, ulong who);
    string Data(ulong lobby, string key);
    void SetData(ulong lobby, string key, string value);
    /// <summary>The lobby a friend is in right now, 0: none.</summary>
    ulong LobbyOf(ulong friend);
}

/// <summary>Result: 1 is yes, 0 that the question got lost on its way. Every other one is Steam's reason (EResult for a new lobby,
/// EChatRoomEnterResponse for one that is there).</summary>
internal readonly record struct LobbyAnswer(int Result, ulong Lobby)
{
    public const int Lost = 0, Gone = 2, TooOften = 15;
    public bool Yes => Result == 1 && Lobby != 0;
}

/// <summary>What Steam says without being asked.</summary>
internal enum LobbyNews { Offline, Online, Out }

/// <summary>
/// Keeps this player in the Steam lobby of the game they host or play in. The games talk to each other without it, but friends find
/// the game by it, and invitations lead to it. Steam takes everyone out of it whose connection to Steam breaks, and doesn't put them back:
///   - The host goes back into the same lobby. It is still there if a friend stayed in it, who didn't notice anything, and invitations to
///     it stay good. Steam has given it to one of them meanwhile, which does no harm: whoever comes in looks whether the host is in it,
///     not whether it is the host's.
///   - If it is gone, or doesn't let the host in, they make a new one with the same data, and the friends who are in the game are
///     told (Ev.Lobby), so that their friends find it through them as well.
///   - A friend goes back into the host's lobby, and into the new one when told.
/// It never ends a game that runs. Until then it asks at most every 30 seconds, less and less often. What was asked isn't
/// forgotten when nobody waits for the answer any more: a lobby that it lets us into much later has to be left again, or friends would
/// find us in there.
/// Which is where, and when to ask, is all decided here, without Steam and without the game.
/// </summary>
internal sealed class LobbyKeeper(ILobbies steam, string protocol)
{
    public const int LookEveryMs = 5000, AnswerMs = 30_000, AgainMs = 30_000, AgainMostMs = 300_000;
    /// <summary>After Steam has its connection back it takes a moment until lobbies work.</summary>
    public const int SettleMs = 3000;
    /// <summary>Steam would have answered by then, or never will (it was closed).</summary>
    public const int ForgetMs = 600_000;
    /// <summary>A host who isn't in the lobby and whom we can't reach has gone. One whose PC slept or had no internet needs a while to
    /// come back into it.</summary>
    public const int HostMissingMs = 60_000;
    /// <summary>What a host has just set takes Steam "a slight delay" to pass on. Who comes in before that finds nothing set yet.</summary>
    public const int DataMs = 10_000;

    public enum Role { None, Host, Guest }

    /// <summary>In: what the player asked for is there. Refused: it isn't, see Why. Back: in a lobby again, the old one or another.</summary>
    public enum Did { Nothing, In, Refused, Back }

    /// <summary>Steam: see Result. The others: what is in that lobby isn't a game that we can join.</summary>
    public enum Reason { Steam, NoGame, OtherVersion, HostLeft }

    private readonly record struct Question(ulong Number, bool Create, long AtMs);

    public Role Part { get; private set; }
    /// <summary>The lobby we are in, or want to be in (again). 0: none.</summary>
    public ulong Lobby { get; private set; }
    public bool In { get; private set; }
    /// <summary>Whose game it is.</summary>
    public ulong Host { get; private set; }
    public Reason Why { get; private set; }
    public int Result { get; private set; }
    /// <summary>With OtherVersion: theirs.</summary>
    public string Version { get; private set; } = "";

    private readonly List<Question> _asked = [];   // the newest is the last
    private ulong _waiting;                        // the one of them whose answer counts
    private bool _first;                           // the player waits for it
    private ulong _via;                            // the friend whose invitation it was
    private (string Key, string Value)[] _data = [];
    private readonly HashSet<ulong> _letIn = [], _before = [];
    private ulong _told;                           // guest: where the host's game is now, until the next look
    private bool _online, _dead;                   // _dead: Steam said that there is no way back into Lobby
    private int _missed, _tries;
    private long _lookMs, _askedMs, _againMs, _outMs, _hostLookMs, _hostMissingMs;
    private long _readMs, _readAgainMs;            // since when we are in Lobby and wait for its data, 0: we don't

    // ---------------------------------------------------------------- what the player does

    /// <summary>Opens a lobby with this data. False: Steam didn't even take the question.</summary>
    public bool Open((string Key, string Value)[] data, long now)
    {
        Start(Role.Host, 0, now);
        (Host, _data) = (steam.Me, data);
        return Ask(now) || NotTaken();
    }

    /// <summary>via: the friend who invited us, or whom we clicked on, if known (else 0). If that lobby is gone, we go where they are now.</summary>
    public bool Join(ulong lobby, ulong via, long now)
    {
        Start(Role.Guest, lobby, now);
        _via = via;
        return Ask(now) || NotTaken();
    }

    private void Start(Role part, ulong lobby, long now)
    {
        Stop();
        (Part, Lobby, _first, _online, _lookMs, _tries) = (part, lobby, true, true, now + LookEveryMs, 0);
    }

    private bool NotTaken() { Stop(); return false; }

    public void Stop()
    {
        if (Lobby != 0) steam.Leave(Lobby);
        (Part, Lobby, Host, In, _first, _waiting, _dead, _via) = (Role.None, 0, 0, false, false, 0, false, 0);
        (_missed, _hostMissingMs, _told, _readMs) = (0, 0, 0, 0);
        _letIn.Clear();
        _before.Clear();
    }

    /// <summary>This one, or one that it took the place of: an old invitation to the game we are in.</summary>
    public bool IsOurs(ulong lobby) => lobby != 0 && (lobby == Lobby || _before.Contains(lobby));

    /// <summary>The player accepted an invitation to this one: whether we leave for it what we are in, or are about to join. playing: as
    /// a friend in a game whose host we reach. One whose host we don't reach may never come back, so it doesn't hold anybody.</summary>
    public bool LeavesFor(ulong lobby, bool playing) => !playing && !IsOurs(lobby);

    // ---------------------------------------------------------------- who is there

    /// <summary>Host: who may connect. Once they were in, they may always come back (the host's own list of whom it removed is in Door.cs):
    /// Steam takes whoever loses the connection out of the lobby, and that one may be gone when they are back.</summary>
    public bool LetsIn(ulong who)
    {
        if (Part != Role.Host) return false;
        if (steam.IsIn(Lobby, who)) _letIn.Add(who);
        return _letIn.Contains(who);
    }

    /// <summary>Host: this one plays here. LetsIn isn't asked about everyone: the connection of a game before stays open for minutes, and
    /// who still has one comes in by that.</summary>
    public void Knows(ulong who)
    {
        if (Part == Role.Host) _letIn.Add(who);
    }

    /// <summary>Guest: the host can't be reached, and isn't in the lobby any more either. Steam would hand that on to one of us, and friends
    /// would join a player who isn't hosting.</summary>
    public bool HostGone(bool connected, long now)
    {
        if (connected) { _hostMissingMs = 0; return false; }
        if (now - _hostLookMs < 2000) return false;
        _hostLookMs = now;
        // Who isn't in it can't tell.
        if (!In || !steam.IsIn(Lobby, steam.Me) || steam.IsIn(Lobby, Host)) { _hostMissingMs = 0; return false; }
        if (_hostMissingMs == 0) _hostMissingMs = now;
        return now - _hostMissingMs >= HostMissingMs;
    }

    // ---------------------------------------------------------------- what we hear

    /// <summary>From Steam. Out: we aren't in this lobby any more. Not everything is said, so Look asks as well.</summary>
    public void Heard(LobbyNews news, ulong lobby, long now)
    {
        if (Part == Role.None) return;
        if (news == LobbyNews.Offline) GoneOffline(now);
        else if (news == LobbyNews.Online) BackOnline(now);
        else if (lobby == Lobby) Out("Steam took us out of it", now);
    }

    /// <summary>Guest: the host says that this is the lobby of its game. We go there at the next look, so a host who says so all the time
    /// gets no more than that, and stay if it is (Misfit).</summary>
    public void Moved(ulong lobby)
    {
        if (Part == Role.Guest && !_first) _told = lobby;
    }

    private void Move(ulong lobby, long now)
    {
        _told = 0;
        if (lobby == Lobby) return;
        Log.Info($"lobby: the host's game is in lobby {lobby} now, we go there");
        steam.Leave(Lobby); // Steam has everyone in one at most
        Replaced(Lobby);
        if (In) _outMs = now;
        (Lobby, In, _dead, _waiting, _tries, _readMs) = (lobby, false, false, 0, 0, 0);
        _againMs = Math.Max(now, _askedMs + AgainMs);
    }

    private void Replaced(ulong old)
    {
        if (_before.Count >= 100) _before.Clear();
        _before.Add(old);
    }

    // ---------------------------------------------------------------- each frame

    public Did Tick(long now)
    {
        bool look = now >= _lookMs;
        if (look) { _lookMs = now + LookEveryMs; if (Part != Role.None) Look(now); }
        for (int i = 0; i < _asked.Count; i++)
        {
            var q = _asked[i];
            if (q.Number != _waiting && !look) continue; // nobody waits for it
            if (steam.Answered(q.Number, out var answer)) { _asked.RemoveAt(i); return Take(q, answer, now); }
            if (now - q.AtMs > ForgetMs) _asked.RemoveAt(i--);
        }
        if (_waiting != 0)
        {
            if (now - _askedMs <= AnswerMs) return Did.Nothing;
            bool create = _asked.Exists(q => q.Number == _waiting && q.Create);
            _waiting = 0;
            return Refused(create, LobbyAnswer.Lost, now);
        }
        if (_readMs != 0) return now >= _readAgainMs ? Read(now) : Did.Nothing;
        if (Part != Role.None && !In && _online && now >= _againMs && !Ask(now)) return Refused(false, LobbyAnswer.Lost, now);
        return Did.Nothing;
    }

    private void Look(long now)
    {
        if (_online != steam.Online) { if (_online) GoneOffline(now); else BackOnline(now); }
        if (!In || steam.IsIn(Lobby, steam.Me)) _missed = 0;
        else if (++_missed == 2) Out("we aren't in it any more", now);
        if (_told != 0) Move(_told, now);
    }

    private void GoneOffline(long now)
    {
        _online = false;
        Out("Steam has no connection", now);
    }

    private void BackOnline(long now)
    {
        (_online, _tries) = (true, 0);
        _againMs = Math.Max(now + SettleMs, _askedMs + AgainMs);
    }

    private void Out(string why, long now)
    {
        if (!In) return;
        Log.Info($"lobby: out of lobby {Lobby} ({why}). Everyone plays on, and we go back into it when we can");
        (In, _outMs, _tries, _missed) = (false, now, 0, 0);
        _againMs = Math.Max(now + SettleMs, _askedMs + AgainMs);
    }

    // ---------------------------------------------------------------- asking, and the answers

    private bool Ask(long now)
    {
        _askedMs = now;
        // The old one first. A question that got no answer says nothing about it: then a new one, and the old one again after that.
        bool create = Part == Role.Host && (Lobby == 0 || _dead || _tries % 2 == 1);
        if (create && Lobby != 0) steam.Leave(Lobby); // in case Steam still has us in there
        _waiting = create ? steam.Create() : steam.Enter(Lobby);
        if (_waiting == 0) return false;
        _asked.Add(new(_waiting, create, now));
        return true;
    }

    private Did Take(Question q, LobbyAnswer a, long now)
    {
        bool waited = q.Number == _waiting;
        if (waited) _waiting = 0;
        if (!a.Yes) return waited ? Refused(q.Create, a.Result, now) : Did.Nothing;
        if ((In || _readMs != 0) && a.Lobby == Lobby) return Did.Nothing;
        if (In || Part == Role.None || (q.Create ? Part != Role.Host : a.Lobby != Lobby))
        {
            Log.Info($"lobby: {a.Lobby} let us in when it wasn't wanted any more: left it again");
            steam.Leave(a.Lobby);
            return Did.Nothing;
        }
        _waiting = 0; // one that was asked later isn't needed
        if (!q.Create) return Read(now);
        ulong old = Lobby;
        if (_readMs != 0) steam.Leave(old); // the new one is good for sure
        Lobby = a.Lobby;
        foreach (var (key, value) in _data) steam.SetData(Lobby, key, value);
        if (old != 0) Replaced(old);
        return Entered(old, now);
    }

    /// <summary>We are in Lobby: is it the right one? If its data isn't there yet we stay in it and look again.</summary>
    private Did Read(long now)
    {
        if (_readMs == 0) _readMs = now;
        if (Misfit() is not { } why) return Entered(Lobby, now);
        if (now - _readMs < DataMs && (why == Reason.NoGame && steam.Data(Lobby, "qcmp") == "" || why == Reason.HostLeft && steam.Data(Lobby, "host_id") == ""))
        {
            _readAgainMs = now + 500;
            return Did.Nothing;
        }
        _readMs = 0;
        steam.Leave(Lobby);
        return Refused(false, LobbyAnswer.Gone, now, why);
    }

    private Did Entered(ulong old, long now)
    {
        (In, _dead, _missed, _readMs) = (true, false, 0, 0);
        if (_first) { _first = false; return Did.In; }
        Log.Info(old == Lobby ? $"lobby: in {Lobby} again after {(now - _outMs) / 1000} s" : $"lobby: in {Lobby} now, in place of {old}, after {(now - _outMs) / 1000} s");
        return Did.Back;
    }

    /// <summary>Why the lobby that we just came into isn't that of a game we can join, or not that of the game we are in. Its data is set by
    /// whoever Steam has given it to, and a host who tells us of another one could name any.</summary>
    private Reason? Misfit()
    {
        ulong.TryParse(steam.Data(Lobby, "host_id"), out var host);
        if (!_first) return host == Host ? null : Reason.HostLeft;
        Version = steam.Data(Lobby, "version"); // once we have left it nobody tells us
        if (steam.Data(Lobby, "qcmp") != "1") return Reason.NoGame;
        if (steam.Data(Lobby, "proto") != protocol) return Reason.OtherVersion;
        if (host == 0 || host == steam.Me || !steam.IsIn(Lobby, host)) return Reason.HostLeft;
        Host = host;
        return null;
    }

    private Did Refused(bool create, int result, long now, Reason why = Reason.Steam)
    {
        if (_first) return FirstRefused(result, now, why);
        // Without a connection Steam says no to everything. It can also be that it wants to be asked less often.
        if (!create && result is not (LobbyAnswer.Lost or LobbyAnswer.TooOften) && steam.Online)
        {
            _dead = true;
            if (Part == Role.Host && Ask(now)) return Did.Nothing; // a new one, at once
        }
        if (_tries == 0) Log.Info($"lobby: not in one yet (Steam's answer: {result}). Trying again now and then");
        _againMs = now + Math.Min(AgainMs << Math.Min(_tries++, 8), AgainMostMs);
        return Did.Nothing;
    }

    private Did FirstRefused(int result, long now, Reason why)
    {
        (Why, Result) = (why, result);
        bool over = why == Reason.HostLeft || why == Reason.Steam && result == LobbyAnswer.Gone;
        if (Part == Role.Guest && over && _via != 0 && steam.LobbyOf(_via) is not 0 and var other && other != Lobby)
        {
            Log.Info($"lobby: the game in {Lobby} is over, but the friend who led us there is in {other}");
            (Lobby, _via) = (other, 0);
            if (Ask(now)) return Did.Nothing;
        }
        Stop();
        return Did.Refused;
    }
}
