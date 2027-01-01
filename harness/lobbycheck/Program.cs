// Checks who is in which Steam lobby, and when to ask for one (Lobby.cs), with a made-up Steam that drops out, answers late, never or with
// an error, and comes back (Cloud.cs). Needs neither the game nor Steam:
//   dotnet run -c Release --project harness/lobbycheck
using Qcmp;
using Did = Qcmp.LobbyKeeper.Did;
using Reason = Qcmp.LobbyKeeper.Reason;

int bad = 0;
void Check(bool ok, string what) { if (!ok) bad++; Console.WriteLine((ok ? "ok   " : "FAIL ") + what); }

const int Second = 1000, Minute = 60 * Second, Hour = 60 * Minute;
const ulong Ann = 76561198000000001, Ben = Ann + 1, Carl = Ann + 2, Dora = Ann + 3;

// A host and friends who play with her, all in her lobby.
(Cloud, Game[], ulong) Playing(int friends)
{
    var cloud = new Cloud();
    var games = Enumerable.Range(0, friends + 1).Select(i => new Game(cloud, Ann + (ulong)i)).ToArray();
    games[0].Host();
    Run(cloud, games, 2 * Second);
    var lobby = games[0].Lobbies.Lobby;
    foreach (var g in games[1..]) g.Join(lobby);
    Run(cloud, games, 40 * Second); // longer than it waits between two questions
    if (lobby == 0 || !games.All(g => g.Playing && g.Lobbies.In && g.Lobbies.Lobby == lobby) || !games[1..].All(g => g.InTouch)) throw new Exception("they don't get into the first lobby");
    Log.Lines.Clear();
    return (cloud, games, lobby);
}

void Run(Cloud cloud, Game[] games, int ms, Action? eachStep = null)
{
    for (int t = 0; t < ms; t += 50) { cloud.Step(50); eachStep?.Invoke(); foreach (var g in games) g.Tick(); }
}

// All in one lobby, which has the host's data and is shown to their friends; nobody is in another one.
string Together(Cloud cloud, params Game[] games)
{
    var wrong = new List<string>();
    var lobby = games[0].Lobbies.Lobby;
    if (!cloud.Rooms.TryGetValue(lobby, out var room)) return $"the host's lobby {lobby} isn't there";
    if (!games[0].Lobbies.In) wrong.Add("the host thinks that it isn't in it");
    foreach (var (key, value) in Game.DataOf(games[0].Steam.Me)) if (room.Data.GetValueOrDefault(key) != value) wrong.Add($"its {key} is '{room.Data.GetValueOrDefault(key)}'");
    foreach (var g in games)
    {
        if (!room.Members.Contains(g.Steam.Me)) wrong.Add($"{g.Steam.Me - Ann} isn't in it");
        if (g.Lobbies.Lobby != lobby) wrong.Add($"{g.Steam.Me - Ann} wants to be in another");
        if (g.Shown != lobby) wrong.Add($"{g.Steam.Me - Ann} shows another");
        if (g != games[0] && !g.InTouch) wrong.Add($"{g.Steam.Me - Ann} doesn't reach the host");
        if (cloud.Rooms.Values.Count(r => r.Members.Contains(g.Steam.Me)) != 1) wrong.Add($"{g.Steam.Me - Ann} is in more than one");
    }
    return string.Join(", ", wrong);
}

// Somebody new who clicks on one of them.
bool CanJoin(Cloud cloud, Game[] games, ulong through)
{
    var dora = new Game(cloud, Dora + 100);
    var room = cloud.RoomOf(through);
    if (room == null) return false;
    dora.Join(room.Id, through);
    Run(cloud, [.. games, dora], 2 * Second);
    bool can = dora.Playing && dora.InTouch && dora.Lobbies.Host == games[0].Steam.Me;
    dora.Stop();
    return can;
}

bool Undisturbed(params Game[] games) => games.All(g => g.Playing && g.Said[0] == Did.In && g.Said.Skip(1).All(d => d == Did.Back));

// ---------------------------------------------------------------- the host drops out

{
    var (cloud, games, first) = Playing(0);
    var ann = games[0];
    ann.Steam.Down();
    Run(cloud, games, 20 * Second);
    Check(!ann.Lobbies.In && ann.Lobbies.Lobby == first && cloud.Rooms.Count == 0, "the host alone, Steam goes: it knows that it is out, and the lobby is gone");
    int asked = ann.Steam.Questions;
    Run(cloud, games, 10 * Minute);
    Check(ann.Steam.Questions == asked && Log.Lines.Count == 1, $"while Steam is away it asks nothing, and the log has one line about it: {string.Join(" | ", Log.Lines)}");
    ann.Steam.Up();
    Run(cloud, games, 10 * Second);
    Check(Together(cloud, games) is "" && ann.Lobbies.Lobby != first && Undisturbed(games), "Steam is back: within 10 s there is a new one with the same data " + Together(cloud, games));
    Check(ann.Steam is { Entered: 1, Created: 2 } && ann.Lobbies.IsOurs(first) && ann.Lobbies.IsOurs(ann.Lobbies.Lobby) && !ann.Lobbies.IsOurs(first + 77),
        "it asked once for the old one and once for a new one, and knows the old one as its own");
    Check(CanJoin(cloud, games, Ann), "a friend can join in it");
}
{
    var (cloud, games, first) = Playing(2);
    var (ann, ben, carl) = (games[0], games[1], games[2]);
    int before = ben.Steam.Questions + carl.Steam.Questions;
    ann.Steam.Down();
    Run(cloud, games, 20 * Second);
    Check(cloud.Rooms[first].Owner == Ben, "the host drops out, two friends stay: Steam gives the lobby to one of them");
    var dora = new Game(cloud, Dora);
    dora.Join(first, Ben);
    Run(cloud, [.. games, dora], 2 * Second);
    Check(dora.Said is [Did.Refused] && dora.Lobbies.Why == Reason.HostLeft && !cloud.Rooms[first].Members.Contains(Dora), "who joins just then is told that the host isn't there, and isn't left in it");
    ann.Steam.Up();
    Run(cloud, games, 10 * Second);
    Check(Together(cloud, games) is "" && ann.Lobbies.Lobby == first && ann.Steam.Created == 1 && Undisturbed(games), "the host goes back into the same one " + Together(cloud, games));
    Check(ben.Steam.Questions + carl.Steam.Questions == before && ben.Backs + carl.Backs == 0, "the friends have nothing to do");
    Check(cloud.Rooms[first].Owner == Ben && CanJoin(cloud, games, Ann) && CanJoin(cloud, games, Carl), "it is still the friend's as Steam sees it, and whoever joins finds the host all the same");
    ann.Stop();
    dora = new Game(cloud, Dora);
    dora.Join(first, Ben);
    Run(cloud, [.. games, dora], 2 * Second);
    Check(dora.Said is [Did.Refused] && dora.Lobbies.Why == Reason.HostLeft, "once the host has stopped nobody joins there any more");
}
foreach (bool onlyOne in new[] { true, false })
{
    var (cloud, games, first) = Playing(3);
    foreach (var g in games) g.Steam.OnlyOne = onlyOne;
    foreach (var g in games) g.Steam.Down();
    Run(cloud, games, 5 * Minute);
    Check(cloud.Rooms.Count == 0, "Steam is away for everyone: the lobby is gone");
    foreach (var g in games[1..]) g.Steam.Up(); // the friends first: they can't get into it
    Run(cloud, games, 45 * Second);
    games[0].Steam.Up();
    Run(cloud, games, 40 * Second);
    Check(Together(cloud, games) is "" && games[0].Lobbies.Lobby != first && Undisturbed(games), "the host makes a new one, tells the friends, and all are in that one " + Together(cloud, games));
    Check(games.All(g => CanJoin(cloud, games, g.Steam.Me)), "friends of any of them find the game");
}
{
    var (cloud, games, _) = Playing(1);
    games[1].Steam.Down();
    Run(cloud, games, Minute);
    games[1].Steam.Up();
    Run(cloud, games, 10 * Second);
    Check(Together(cloud, games) is "" && games[0].Steam.Questions == 1 && Undisturbed(games), "a friend drops out: back into the host's " + Together(cloud, games));
}
{
    var (cloud, games, first) = Playing(2);
    games[0].Steam.ToEnter = () => 3; // not allowed
    games[0].Steam.Lose(say: true);
    Run(cloud, games, 40 * Second);
    Check(Together(cloud, games) is "" && games[0].Lobbies.Lobby != first && !cloud.Rooms.ContainsKey(first) && Undisturbed(games),
        "the old one is there but doesn't let the host in: a new one, the friends come along, and nobody stays in the old one " + Together(cloud, games));
}
{
    var (cloud, games, first) = Playing(1);
    games[0].Steam.Lose(say: false);
    cloud.Rooms[first].Data["host_id"] = Ben.ToString(); // it is his now, and he says that the game is, too
    Run(cloud, games, 50 * Second);
    Check(games[0].Lobbies.Lobby != first && games[0].Lobbies.In && !cloud.Rooms.ContainsKey(first) && games[0].Said.Count == 2, "one that says it is somebody else's game isn't taken back");
}

{
    var (cloud, games, first) = Playing(1);
    var ann = games[0];
    (ann.Steam.Silent, ann.Steam.OnlyOne) = (true, false);
    Run(cloud, games, 3500); // it looks every 5 s: not between the two
    ann.Steam.Lose(say: true);
    Run(cloud, games, 2500);
    ann.Steam.Down(); // and then it asks
    Run(cloud, games, 10 * Second);
    bool refused = ann.Steam.Questions == 2;
    ann.Steam.Up();
    Run(cloud, games, Minute);
    Check(refused && ann.Lobbies.Lobby == first && ann.Steam.Created == 1 && Together(cloud, games) is "", "Steam's no was only because its connection was gone just then: into the old one all the same " + Together(cloud, games));
    ann.Steam.ToEnter = () => 5;
    ann.Steam.News.Enqueue((LobbyNews.Out, first)); // but Steam has the host in there still
    Run(cloud, games, Minute);
    Check(ann.Lobbies.Lobby != first && Together(cloud, games) is "", "Steam says that the host is out, which isn't so: then in the new one only " + Together(cloud, games));
}

// ---------------------------------------------------------------- who comes in by a connection that is open still

{
    var (cloud, games, _) = Playing(1);
    var (ann, ben) = (games[0], games[1]);
    ann.Stop();
    ben.Stop();
    ben.Host();
    Run(cloud, games, 2 * Second);
    ann.Join(ben.Lobbies.Lobby);
    Run(cloud, games, 40 * Second);
    Check(ann.InTouch && ben.Asked == 0, "the friend hosts now, and the host before joins: Steam never asks whether she may connect, as the two still have a session");
    foreach (var g in games) g.Steam.CutOff();
    Run(cloud, games, 5 * Minute);
    foreach (var g in games) g.Steam.Up();
    Run(cloud, games, Minute);
    Check(ben.Asked > 0 && Together(cloud, ben, ann) is "" && ann.Said is [Did.In, Did.In, Did.Back], "no internet for both until that lobby is gone: she gets in all the same, and into the new one " + Together(cloud, ben, ann));
    ann.Stop();
    var dora = new Game(cloud, Dora);
    Check(!ben.Lobbies.LetsIn(Dora), "who never was in still isn't let in");
}

// ---------------------------------------------------------------- what the host has set comes late

foreach (int late in new[] { 4, 9 })
{
    var (cloud, games, first) = Playing(2);
    cloud.DataTakes = () => late * Second;
    games[0].Steam.ToEnter = () => 3; // not allowed: the friends stay in the old one until they are told
    games[0].Steam.Lose(say: true);
    bool before = false;
    Run(cloud, games, 20 * Second, () => before |= cloud.RoomOf(Ben) is { } at && at.Id != first && at.Data.Count == 0);
    Check(before && Together(cloud, games) is "" && Undisturbed(games) && games[1..].All(g => g.Steam.Entered == 2),
        $"the friends are in the new lobby {late} s before its data is: they wait for it, and don't leave it again " + Together(cloud, games));
}
{
    var cloud = new Cloud { DataTakes = () => 4 * Second };
    var (ann, ben, carl) = (new Game(cloud, Ann), new Game(cloud, Ben), new Game(cloud, Carl));
    ann.Host();
    Run(cloud, [ann, ben, carl], 300);
    ben.Join(ann.Lobbies.Lobby);
    carl.Join(ann.Lobbies.Lobby);
    Run(cloud, [ann, ben, carl], 2 * Second);
    bool waits = ben.Said.Count == 0;
    carl.Stop();
    Run(cloud, [ann, ben, carl], 5 * Second);
    Check(waits && ben.Said is [Did.In] && ben.InTouch, "joining a game that was hosted just now: the same");
    Check(carl.Said.Count == 0 && cloud.RoomOf(Carl) == null, "stopped meanwhile: not left in it");
    var empty = cloud.New(Dora, 8);
    carl.Join(empty.Id);
    Run(cloud, [ann, ben, carl], 9 * Second);
    waits = carl.Said.Count == 0;
    Run(cloud, [ann, ben, carl], 3 * Second);
    Check(waits && carl.Said is [Did.Refused] && carl.Lobbies.Why == Reason.NoGame && empty.Members.Count == 1, "a lobby whose data never comes: after 10 s the player is told, and isn't left in it");
}
{
    var (cloud, games, first) = Playing(1);
    cloud.Rooms[first].Data.Clear(); // the host dropped out before it got to Steam
    games[0].Steam.Lose(say: true);
    Run(cloud, games, 50 * Second);
    Check(Together(cloud, games) is "" && games[0].Lobbies.Lobby != first && Undisturbed(games), "the host comes back into one without its data, and can't set it any more: a new one " + Together(cloud, games));
}

{
    var (cloud, games, _) = Playing(1);
    var ben = games[1];
    var empty = cloud.New(Dora, 8);
    ben.Lobbies.Moved(empty.Id);
    for (int i = 0; i < 100 && !empty.Members.Contains(Ben); i++) Run(cloud, games, 100);
    bool waits = empty.Members.Contains(Ben) && !ben.Lobbies.In;
    ben.Lobbies.Moved(games[0].Lobbies.Lobby);
    Run(cloud, games, 35 * Second);
    Check(waits && Together(cloud, games) is "" && empty.Members.Count == 1, "sent on while waiting for the data of one: out of that, and into the right one as soon as it may ask " + Together(cloud, games));
}
{
    var (cloud, games, first) = Playing(1);
    var ann = games[0].Steam;
    cloud.Rooms[first].Data.Clear();
    ann.OnlyOne = false;
    int asked = 0;
    ann.Takes = () => asked++ switch { 0 => null, 1 => 91 * Second, _ => 200 }; // the old one, a new one, and then the old one again
    ann.Lose(say: true);
    Run(cloud, games, 154 * Second);
    bool waits = ann is { Entered: 2, Created: 2 } && !games[0].Lobbies.In && cloud.Rooms[first].Members.Contains(Ann);
    Run(cloud, games, 45 * Second);
    Check(waits && Together(cloud, games) is "" && ann.Created == 2 && cloud.Rooms.Count == 1, "the host waits for the data of the old one, and the new one that it asked for before comes: that one, and out of the old one " + Together(cloud, games));
}

// ---------------------------------------------------------------- invitations while somebody plays

{
    var (cloud, games, _) = Playing(1);
    var (ann, ben, carl) = (games[0], games[1], new Game(cloud, Carl));
    Game[] all = [ann, ben, carl];
    carl.Host();
    Run(cloud, all, 2 * Second);
    Check(!ben.Invited(carl.Lobbies.Lobby) && ben.InTouch, "an invitation to another game, and the host is there: we stay");
    ann.Steam.Takes = () => null;
    ann.Steam.CutOff(); // and never comes back
    Run(cloud, all, 30 * Second);
    Check(ben is { Playing: true, InTouch: false } && !ben.Invited(ben.Lobbies.Lobby) && ben.Playing, "the host can't be reached, and it is an invitation to this same game: we stay and go on trying");
    Check(ben.Invited(carl.Lobbies.Lobby), "one to another game: that doesn't wait until the host counts as gone");
    Run(cloud, all, 5 * Second);
    Check(ben.InTouch && ben.Lobbies.Host == Carl && Together(cloud, carl, ben) is "", "and we are in it " + Together(cloud, carl, ben));
    var second = cloud.New(Dora, 8);
    var dora = new Game(cloud, Dora);
    ben.Stop();
    ben.Steam.Takes = () => null;
    ben.Join(second.Id);
    Run(cloud, all, Second);
    ben.Steam.Takes = () => 200;
    Check(ben.Invited(carl.Lobbies.Lobby), "while Steam hasn't answered about another: the newer one counts");
    Run(cloud, all, 35 * Second);
    Check(ben.InTouch && Together(cloud, carl, ben) is "", "and only that " + Together(cloud, carl, ben));
}

// ---------------------------------------------------------------- how it notices

foreach (var (what, lose) in new (string, Action<Pc>)[]
    { ("only the member list shows it", pc => pc.Lose(say: false)), ("Steam says that it is out", pc => pc.Lose(say: true)),
      ("Steam goes without a word", pc => { pc.Silent = true; pc.Down(); }), ("Steam goes and says so", pc => pc.Down()) })
{
    var (cloud, games, _) = Playing(1);
    lose(games[0].Steam);
    long from = cloud.Now, noticed = 0;
    Run(cloud, games, 15 * Second, () => { if (noticed == 0 && !games[0].Lobbies.In) noticed = cloud.Now; });
    games[0].Steam.Up();
    Run(cloud, games, 45 * Second);
    Check(noticed > 0 && noticed - from <= 11 * Second && Together(cloud, games) is "", $"{what}: noticed within {(noticed - from) / 1000.0:0.0} s, and in it again");
}
{
    var (cloud, games, first) = Playing(1);
    games[0].Steam.News.Enqueue((LobbyNews.Out, first + 5));
    Run(cloud, games, Minute);
    Check(games[0].Lobbies.In && games[0].Steam.Questions == 1 && Log.Lines.Count == 0, "out of some other lobby: nothing happens");
    Run(cloud, games, Hour);
    Check(games.All(g => g.Steam.Questions == 1) && Log.Lines.Count == 0, "an hour in which nothing happens: nothing is asked or logged");
}

// ---------------------------------------------------------------- answers that are late, missing or no

{
    var (cloud, games, first) = Playing(0);
    var ann = games[0];
    ann.Steam.Takes = () => null;
    ann.Steam.ToCreate = ann.Steam.ToEnter = () => 16;
    ann.Steam.Lose(say: true);
    Run(cloud, games, Hour);
    Check(ann.Steam.Questions is > 5 and < 20 && ann.Steam.AskedAt.Skip(1).Zip(ann.Steam.AskedAt.Skip(2)).All(t => t.Second - t.First >= 30 * Second),
        $"no answer for an hour: asked {ann.Steam.Questions - 1} times, never twice within 30 s");
    Check(Log.Lines.Count == 2, $"and the log stays quiet: {Log.Lines.Count} lines");
    ann.Steam.Takes = () => 100;
    ann.Steam.ToCreate = ann.Steam.ToEnter = () => 1;
    ann.Steam.News.Enqueue((LobbyNews.Online, 0));
    Run(cloud, games, 35 * Second);
    Check(Together(cloud, games) is "" && ann.Lobbies.Lobby != first, "when it answers again, one is there soon " + Together(cloud, games));
}
{
    var (cloud, games, _) = Playing(1);
    games[0].Steam.ToCreate = () => 25;  // too many lobbies
    games[0].Steam.ToEnter = () => 2;
    games[0].Steam.Lose(say: true);
    Run(cloud, games, Hour);
    var apart = games[0].Steam.AskedAt.Skip(2).Zip(games[0].Steam.AskedAt.Skip(3)).Select(t => (t.Second - t.First) / 1000).ToList();
    Check(games[0].Steam.Entered == 1 && apart.All(s => s >= 30) && apart[^1] == 300 && Log.Lines.Count == 2 && Undisturbed(games),
        $"Steam says no to every new one: less and less often ({string.Join(", ", apart.Take(6))} s ...), {Log.Lines.Count} lines in the log, and the game goes on");
    games[0].Steam.ToCreate = () => 1;
    Run(cloud, games, 6 * Minute);
    Check(Together(cloud, games) is "", "and once it says yes, all are in it " + Together(cloud, games));
}
foreach (int late in new[] { 31, 65, 200, 500 })
    foreach (bool onlyOne in new[] { true, false })
    {
        var (cloud, games, _) = Playing(1);
        foreach (var g in games) g.Steam.OnlyOne = onlyOne;
        int answers = 0;
        games[0].Steam.Takes = () => answers++ < 3 ? late * Second : 200;
        games[0].Steam.Lose(say: true);
        Run(cloud, games, 15 * Minute);
        Check(Together(cloud, games) is "" && cloud.Rooms.Count == 1 && Undisturbed(games), $"answers that come after {late} s{(onlyOne ? "" : ", and Steam lets a PC be in several lobbies")}: in one lobby in the end, and in no other " + Together(cloud, games));
    }

// ---------------------------------------------------------------- starting and stopping

{
    var cloud = new Cloud();
    var ann = new Game(cloud, Ann);
    int lines = Log.Lines.Count(l => !l.Contains("left it again"));
    ann.Steam.Takes = () => 2 * Second;
    ann.Host();
    Run(cloud, [ann], Second);
    ann.Stop();
    Run(cloud, [ann], Minute);
    Check(ann.Said.Count == 0 && cloud.Rooms.Count == 0 && ann.Steam.Questions == 1 && Log.Lines.Count(l => !l.Contains("left it again")) == lines, "stopped before Steam had answered: the lobby that comes then is left again");
    ann.Steam.Takes = () => null;
    ann.Host();
    Run(cloud, [ann], Second);
    ann.Stop();
    lines = Log.Lines.Count;
    Run(cloud, [ann], 20 * Minute);
    Check(ann.Said.Count == 0 && ann.Steam.Questions == 2 && Log.Lines.Count == lines, "stopped, and the answer never comes: nothing happens, and nothing is logged");
    cloud = new Cloud(); // that one has a lobby which nobody can know of
    ann = new Game(cloud, Ann);
    ann.Steam.Takes = () => 2 * Second;
    ann.Host();
    Run(cloud, [ann], Second);
    ann.Stop();
    ann.Host();
    Run(cloud, [ann], 10 * Second);
    Check(ann.Said is [Did.In] && cloud.Rooms.Count == 1 && Together(cloud, ann) is "", "stopped and hosted again at once: one lobby, not two " + Together(cloud, ann));
    var ben = new Game(cloud, Ben);
    ben.Steam.Takes = () => 2 * Second;
    ben.Join(ann.Lobbies.Lobby);
    Run(cloud, [ann, ben], Second);
    ben.Stop();
    Run(cloud, [ann, ben], 10 * Second);
    Check(ben.Said.Count == 0 && cloud.RoomOf(Ben) == null, "joining cancelled: not left in the host's lobby");
    ben.Join(ann.Lobbies.Lobby);
    Run(cloud, [ann, ben], 500);
    ben.Stop();
    ben.Host();
    Run(cloud, [ann, ben], 10 * Second);
    Check(ben.Lobbies is { In: true, Part: LobbyKeeper.Role.Host } && Together(cloud, ben) is "", "joining cancelled, and hosted instead: in the own one " + Together(cloud, ben));
}
{
    var cloud = new Cloud();
    var ann = new Game(cloud, Ann);
    ann.Steam.Takes = () => null;
    ann.Host();
    Run(cloud, [ann], 40 * Second);
    Check(ann.Said is [Did.Refused] && ann.Lobbies is { Why: Reason.Steam, Result: 0, Part: LobbyKeeper.Role.None }, "no answer to the first one: after 30 s the player is told, and can do something else");
    ann.Steam.Takes = () => 100;
    ann.Steam.Down();
    ann.Host();
    Run(cloud, [ann], 5 * Second);
    Check(ann.Said is [_, Did.Refused] && ann.Lobbies.Result == 3, "hosting without a connection to Steam: refused, and not tried on its own");
    Run(cloud, [ann], 10 * Minute);
    ann.Steam.Up();
    Run(cloud, [ann], 10 * Minute);
    Check(ann.Steam.Questions == 2 && ann.Said.Count == 2 && cloud.Rooms.Count == 0, "and nothing comes of it later");
}

// ---------------------------------------------------------------- joining: what is in the lobby, and old invitations

{
    var (cloud, games, first) = Playing(1);
    Game Try(ulong lobby, ulong via = 0) { var g = new Game(cloud, Dora); g.Join(lobby, via); Run(cloud, [.. games, g], 12 * Second); return g; }
    Room Other(Action<Dictionary<string, string>> change)
    {
        var room = cloud.New(Carl, 8);
        foreach (var (key, value) in Game.DataOf(Carl)) room.Data[key] = value;
        change(room.Data);
        return room;
    }
    Check(Try(Other(_ => { }).Id) is { Playing: true } fine && fine.Lobbies.Host == Carl, "a good one");
    Check(Try(Other(d => { d["proto"] = "17"; d["version"] = "1.0.2"; }).Id) is { Playing: false, Lobbies: { Why: Reason.OtherVersion, Version: "1.0.2" } }, "another version of the mod, also the original: with its version, to tell the player");
    Check(Try(Other(d => d.Clear()).Id) is { Playing: false, Lobbies.Why: Reason.NoGame }, "a lobby of something else");
    Check(new[] { "", "0", "x", Dora.ToString(), (Carl + 50).ToString() }.All(id => Try(Other(d => d["host_id"] = id).Id) is { Playing: false, Lobbies.Why: Reason.HostLeft }), "one without a host, or whose host isn't in it");
    Check(cloud.RoomOf(Dora + 0) is not { } left || left.Data["host_id"] == Carl.ToString(), "and it stays in none of those");
    var full = cloud.New(Carl, 1);
    Check(Try(full.Id) is { Playing: false, Lobbies: { Why: Reason.Steam, Result: 4 } }, "a full one: Steam's own answer");

    foreach (var g in games) g.Steam.Down();
    Run(cloud, games, Minute);
    foreach (var g in games) g.Steam.Up();
    Run(cloud, games, Minute);
    var second = games[0].Lobbies.Lobby;
    Check(second != first && Try(first) is { Playing: false, Lobbies.Result: LobbyAnswer.Gone }, "an invitation from before Steam dropped out: that game is gone");
    Check(Try(first, via: Ben) is { Playing: true } via && via.Lobbies.Lobby == second && via.Lobbies.Host == Ann, "but with the friend it came from known, it leads to where they are now");
    Check(Try(first, via: Carl + 9) is { Playing: false } none && none.Steam.Entered == 1, "if that friend isn't in a game any more, it doesn't");
}

// ---------------------------------------------------------------- a host who tells nonsense

{
    var (cloud, games, _) = Playing(1);
    var ben = games[1];
    var theirs = cloud.New(Carl, 8);
    foreach (var (key, value) in Game.DataOf(Carl)) theirs.Data[key] = value;
    ben.Lobbies.Moved(theirs.Id);
    Run(cloud, games, Minute);
    Check(!theirs.Members.Contains(Ben) && ben.Playing && ben.Said.Count == 1, "sent to the lobby of somebody else's game: not there, and the game goes on");
    int asked = ben.Steam.Questions, lines = Log.Lines.Count;
    ulong n = 5;
    Run(cloud, games, 10 * Minute, () => { for (int i = 0; i < 20; i++) ben.Lobbies.Moved(n++); });
    Check(ben.Steam.Questions - asked <= 21 && Log.Lines.Count - lines <= 150, $"another one 400 times a second for ten minutes: {ben.Steam.Questions - asked} questions, {Log.Lines.Count - lines} lines");
    ben.Lobbies.Moved(games[0].Lobbies.Lobby);
    Run(cloud, games, Minute);
    Check(Together(cloud, games) is "", "and back in the right one " + Together(cloud, games));
    ben.Stop();
    ben.Lobbies.Moved(theirs.Id);
    Run(cloud, games, Minute);
    Check(cloud.RoomOf(Ben) == null, "said after we left: nothing happens");
}

// ---------------------------------------------------------------- who may connect, and when the host is gone

{
    var (cloud, games, _) = Playing(2);
    var (ann, ben) = (games[0].Lobbies, games[1].Lobbies);
    Check(ann.LetsIn(Ben) && !ann.LetsIn(Dora) && !ben.LetsIn(Ann), "only who is in the host's lobby may connect, and only to the host");
    foreach (var g in games) g.Steam.Down();
    Run(cloud, games, Minute);
    Check(ann.LetsIn(Ben) && ann.LetsIn(Carl) && !ann.LetsIn(Dora), "who was in once may come back, whatever became of the lobby");
    games[0].Stop();
    Check(!ann.LetsIn(Ben), "but not when it is over");
}
{
    var (cloud, games, _) = Playing(1);
    var (ann, ben) = (games[0], games[1].Lobbies);
    long? Gone(int ms, bool connected = false)
    {
        long from = cloud.Now;
        long? at = null;
        Run(cloud, games, ms, () => { if (ben.HostGone(connected, cloud.Now)) at ??= cloud.Now - from; });
        return at;
    }
    ann.Steam.Takes = () => null; // a crash: Steam on that PC is gone, and nobody comes back
    ann.Steam.Down();
    Check(Gone(5 * Minute, connected: true) == null, "the host isn't in the lobby, but we are connected: it isn't gone");
    Check(Gone(5 * Minute) is >= 60_000 and < 66_000, "not connected either: after a minute it is");
    (cloud, games, _) = Playing(1);
    (ann, ben) = (games[0], games[1].Lobbies);
    ann.Steam.Down();
    Check(Gone(50 * Second) == null, "a host whose PC slept is back before that");
    ann.Steam.Up();
    Check(Gone(5 * Minute) == null, "then it isn't gone");
    games[1].Steam.Down();
    ann.Steam.Down();
    Check(Gone(5 * Minute) == null, "who isn't in the lobby can't tell, and goes on trying");
}

// ---------------------------------------------------------------- anything at any time

{
    int seeds = 400, wrongs = 0, most = 0;
    double questions = 0;
    string firstWrong = "";
    for (int seed = 0; seed < seeds; seed++)
    {
        var rng = new Random(seed);
        var (cloud, games, _) = Playing(rng.Next(0, 5));
        cloud.DataTakes = () => rng.Next(3) == 0 ? rng.Next(1000, 20_000) : 300;
        foreach (var g in games)
        {
            bool onlyOne = rng.Next(3) > 0, silent = rng.Next(3) == 0;
            (g.Steam.OnlyOne, g.Steam.Silent) = (onlyOne, silent);
            g.Steam.Takes = () => rng.Next(10) switch { 0 => null, 1 => rng.Next(25_000, 400_000), 2 => rng.Next(5000, 40_000), _ => rng.Next(50, 3000) };
            g.Steam.ToEnter = () => rng.Next(4) == 0 ? rng.Next(2, 16) : 1;
            g.Steam.ToCreate = () => rng.Next(4) == 0 ? new[] { 2, 3, 15, 16, 25 }[rng.Next(5)] : 1;
        }
        Run(cloud, games, 20 * Minute, () =>
        {
            if (rng.Next(400) != 0) return;
            var pc = games[rng.Next(games.Length)].Steam;
            switch (rng.Next(8))
            {
                case 0: case 1: pc.Down(); break;
                case 2: case 3: pc.Up(); break;
                case 4: pc.Lose(say: rng.Next(2) == 0); break;
                case 5: foreach (var g in games) if (rng.Next(2) == 0) g.Steam.Down(); else g.Steam.Up(); break;
                case 6: pc.CutOff(); break;
                case 7: foreach (var g in games) if (rng.Next(2) == 0) g.Steam.CutOff(); break;
            }
        });
        most = Math.Max(most, games.Max(g => g.Steam.Questions));
        questions += games.Average(g => g.Steam.Questions);
        var times = games.SelectMany(g => g.Steam.AskedAt.Skip(1).Zip(g.Steam.AskedAt.Skip(3)).Select(t => t.Second - t.First));
        var wrong = times.Any(t => t < 30 * Second) ? "asked three times within 30 s" : ""; // the old one, then at once for a new one
        // Then Steam is as it should be again. What is still on its way comes, and has to find nobody in the wrong place.
        cloud.DataTakes = () => 300;
        foreach (var g in games) { g.Steam.Up(); g.Steam.Takes = () => 200; g.Steam.ToEnter = g.Steam.ToCreate = () => 1; }
        Run(cloud, games, 16 * Minute);
        if (wrong == "") wrong = Together(cloud, games);
        if (wrong == "" && cloud.Rooms.Count != 1) wrong = $"{cloud.Rooms.Count} lobbies";
        if (wrong == "" && !Undisturbed(games)) wrong = "a game was disturbed: " + string.Join(", ", games.SelectMany(g => g.Said).Distinct());
        foreach (var g in games) g.Stop();
        Run(cloud, games, Minute);
        if (wrong == "" && cloud.Rooms.Count != 0) wrong = "somebody is still in a lobby after the end";
        if (wrong == "") continue;
        wrongs++;
        if (firstWrong == "") firstWrong = $", first with seed {seed}: {wrong}";
    }
    Check(wrongs == 0, $"{seeds} evenings of 20 minutes of trouble each: then all are in one lobby, and after the end in none, and no game noticed ({questions / seeds:0} questions a PC, {most} at most){firstWrong}");
}

Console.WriteLine(bad == 0 ? "all good" : $"{bad} FAILED");
return bad == 0 ? 0 : 1;
