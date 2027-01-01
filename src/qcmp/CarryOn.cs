using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Qcmp;

// A friend goes on hosting: when the host quits or crashes, someone who was in the game can take the world over, and give it back later.
//
// The host is always player 0, here too: nobody becomes the host of a session that is there. The friend starts a new one with what is
// on their own PC, and the others join that one like any other. How the world goes round:
//   1. Ann hosts and allows it (Options: "Friends may go on hosting", off unless she turns it on). Her game then tells every friend, a
//      few seconds after it changed, what each player has in this world, her own inventory included (InvShare). The world itself needs
//      nothing: every game runs it, and saves it to QCMP\client-save. From now on the file with the inventories is beside it there.
//   2. Ann's game is gone. In Ben's nothing ended: he stands in the same world. "Go on hosting this world" points his saves to a new
//      folder in QCMP\friends-worlds (FriendWorlds.cs), has the game save there, and hosts. His own save isn't touched, and that folder
//      stays when he joins somebody else, which replaces client-save. If he goes to the main menu first, he finds the world there too.
//   3. Carl joins Ben and gets what he had, from the file or from his own PC, whichever is newer: as at any host's (Players.cs).
//   4. Ann comes back, joins Ben, and gets what she had as a host. A world that isn't the host's own is always handed on as in 1. So
//      when Ben stops, she has the same button. Her game sees that she has a save of this very world: this one takes its place there, if
//      she says so, after a copy of hers went to QCMP\world-copies\replaced. From then on it is her world again, and Ben's folder stays as it is.
// Which state counts nobody decides but the player: where there are two, both are shown with how long they were played and when they were
// saved. A world is only ever written by the game's own code, to where nothing is yet or, in 4, where the older one is kept twice: by
// that copy and by the game itself. If it doesn't get there within half a minute, saves go to where they went before.
//
// The others' ids (PlayerId) aren't handed on, nor anything else about them but the name they have in the game: what each of them has
// goes under a hash of the id and the world (Token). It is made again from the id they join with, and is of no use for anything else.

/// <summary>The saves and the session of it. Main thread only.</summary>
internal static partial class Session
{
    private const int ArrivesWithinMs = 30_000;

    private static bool _joinedByIp;                // how the host of the world that runs here was joined: it goes on the same way
    private static bool _opening;                   // from the main menu into such a world
    private static long _openedMs, _pressMs;
    private static Task<string>? _copying;
    private static (string From, string Of, long AtMs)? _moved; // not seen on the disk yet
    private static Task<bool>? _arrived;
    private static long _checkedMs, _lookedMs;
    private static (string Run, DateTime Saved, Task<FriendWorlds.Found?> Look)? _own;
    private static List<FriendWorlds.Found>? _worlds; // null: not looked up since the player came to the main menu
    private static Task<List<FriendWorlds.Found>>? _look;

    /// <summary>Tests only (mp_start: apart). With save_dir a game for tests has one folder for its own world and for those it joins.</summary>
    private static bool _savesApart;

    /// <summary>Where files go that aren't of a world, whatever world is played ("" = the normal place).</summary>
    public static string OwnSaves => _cfg.SaveDir;
    private static string JoinedSaves => _cfg.SaveDir.Length == 0 ? ClientSaveDir : _savesApart ? Path.Combine(_cfg.SaveDir, "client-save") : _cfg.SaveDir;
    /// <summary>Joining somebody doesn't touch the player's own world.</summary>
    public static bool SavesApart => JoinedSaves != _cfg.SaveDir;
    private static string FriendWorldsDir => Path.Combine(Mod.PlayerDataDir, "friends-worlds");
    private static string OwnFolder => _cfg.SaveDir.Length > 0 ? _cfg.SaveDir : Saves.PersistentPath;

    /// <summary>From here on the world on disk is the host's, never the player's own save.</summary>
    private static void SavesForJoining(bool byIp)
    {
        (_clientWorld, _opening, _joinedByIp) = (true, false, byIp);
        SetSaves(JoinedSaves);
        Directory.CreateDirectory(SaveRedirect);
    }

    // ---------------------------------------------------------------- what the Multiplayer screen asks

    public static bool Opening => _opening;
    /// <summary>A friend's world is played here, or opened, by one who goes on with it: saves go to its folder, not to the one for joining.</summary>
    public static bool InCarried => _clientWorld && SaveRedirect != JoinedSaves;
    public static bool Copying => _copying != null;

    private static bool InFriendsWorld => SteamMode && SavesApart && _clientWorld && !_opening && _moved == null && Sync.WorldOf.Length > 0 && Sync.CanSave;

    /// <summary>The host of this world is gone, and allowed this player to go on with it. Lost is also one who is only away so far
    /// (Net.HoldMs): after a crash nobody has to wait until that is over.</summary>
    public static bool CanGoOn => !InCarried && Net is null or { IsHost: false, Lost: true } && State is Phase.Idle or Phase.Client && InFriendsWorld && OwnKnown;

    /// <summary>The world that is played here is one of the player's own, as a friend went on with it: it can go back to its place.</summary>
    public static bool CanGoHome => (InCarried ? InFriendsWorld && OwnKnown : CanGoOn) && OwnSave != null;

    /// <summary>The player's own save of the world that runs here, if they have one. Only for sure once OwnKnown.</summary>
    public static FriendWorlds.Found? OwnSave => _own is { Look.IsCompletedSuccessfully: true } own ? own.Look.Result : null;

    private static bool OwnKnown
    {
        get
        {
            var (run, folder) = (Sync.RunId, OwnFolder);
            var saved = File.GetLastWriteTime(WorldCopies.WorldIn(folder));
            if (_own is not { } own || own.Run != run || own.Saved != saved) _own = own = (run, saved, Task.Run(() => FriendWorlds.Look(folder, run)));
            return own.Look.IsCompleted;
        }
    }

    /// <summary>At the main menu: the friends' worlds that are on this PC. Looked up again each time the player comes there, and while their
    /// page is open now and then.</summary>
    public static List<FriendWorlds.Found> FriendsWorlds(bool again)
    {
        if (!SteamMode || !SavesApart || _clientWorld) return [];
        if (_look is { IsCompleted: true } done) (_worlds, _look) = (done.IsCompletedSuccessfully ? done.Result : [], null);
        if (_look == null && (_worlds == null || again && Environment.TickCount64 - _lookedMs > 5000))
        {
            var (theirs, joined, own, before) = (FriendWorldsDir, JoinedSaves, OwnFolder, _worlds);
            _lookedMs = Environment.TickCount64;
            _look = Task.Run(() => FriendWorlds.All(theirs, joined, own, before));
        }
        return _worlds ?? [];
    }

    // ---------------------------------------------------------------- what its buttons do

    /// <summary>In the world of a host who is gone: it goes on here, in a place of its own, for the others to join.</summary>
    public static void GoOn()
    {
        if (CanGoOn && OwnSave == null) MoveWorld(home: false);
    }

    /// <summary>This world takes the place of the player's own save of it, once that one is copied. If its host is gone, it is hosted then.</summary>
    public static void GoHome()
    {
        if (!CanGoHome || _copying != null) return;
        LastError = "";
        var (world, run, copies) = (WorldCopies.WorldIn(OwnFolder), Guid.Parse(Sync.RunId), Path.Combine(Mod.PlayerDataDir, "world-copies", "replaced"));
        _copying = Task.Run(() => WorldCopies.MakeOf(world, run, copies, DateTime.Now));
    }

    /// <summary>The world that runs here is saved to another folder from now on: the player's own, or a new one in friends-worlds.</summary>
    private static void MoveWorld(bool home)
    {
        var folder = home ? _cfg.SaveDir : FriendWorlds.NewFolder(FriendWorldsDir, DateTime.Now);
        bool host = CanGoOn;
        try
        {
            LastError = "";
            if (!home) Directory.CreateDirectory(Path.Combine(folder, "Game")); // the players are written before the game makes it
            if (host && Net != null) Leave(); // it still waits for the host
            if (home) Sync.KeepStateOf(OwnSave!);
            (_moved, _arrived) = ((SaveRedirect, Sync.WorldOf, Environment.TickCount64), null);
            SetSaves(folder);
            _clientWorld = !home;
            if (home) Sync.WorldOf = "";
            Log.Info($"session: this world is saved to {(folder.Length > 0 ? folder : "the normal save folder")} from now on");
            Sync.SaveNow();
        }
        catch (Exception e)
        {
            Log.Error("session: moving the world", e);
            MoveBack();
            return;
        }
        if (!host) return;
        if (_joinedByIp) HostByIp(); else Host();
    }

    private static void MoveBack()
    {
        if (_moved is { } moved)
        {
            SetSaves(moved.From);
            (_clientWorld, Sync.WorldOf, _moved, _arrived) = (true, moved.Of, null, null);
        }
        LastError = Tr("The game couldn't save this world in its new place. It is saved where it was before.");
    }

    /// <summary>At the main menu: one of the friends' worlds is loaded, and saved where it is from then on.</summary>
    public static void OpenWorld(FriendWorlds.Found world)
    {
        if (State != Phase.Idle || _clientWorld || _opening || Restoring) return;
        LastError = "";
        var folder = world.Folder;
        try
        {
            if (folder == JoinedSaves)
            {
                // The next host's world would replace it there.
                folder = FriendWorlds.NewFolder(FriendWorldsDir, DateTime.Now);
                Directory.CreateDirectory(FriendWorldsDir);
                Directory.Move(JoinedSaves, folder);
            }
            SetSaves(folder);
        }
        catch (Exception e)
        {
            Log.Error("session: opening a friend's world", e);
            LastError = Trf($"That world can't be opened ({Why(e)}) Try again in a moment.");
            _worlds = null;
            return;
        }
        (_clientWorld, _opening, _openedMs, _pressMs) = (true, true, Environment.TickCount64, Environment.TickCount64 + 500);
        Log.Info($"session: opening {Log.Private(world.Of)}'s world in {folder}");
        Sync.ReloadSave();
    }

    // ---------------------------------------------------------------- every frame

    private static void CarryOnTick(string scene)
    {
        long now = Environment.TickCount64;
        if (scene == "Menu") _moved = null; // that world isn't there any more
        else (_worlds, _look) = (null, null);
        if (_opening)
        {
            if (scene != "Menu") _opening = false;
            else if (!Sync.Busy(atMenu: true))
            {
                if (now - _openedMs > 25_000)
                {
                    _opening = false; // and with that the saves go home
                    LastError = Tr("The game didn't load that world. It is still in QCMP\\friends-worlds.");
                }
                else if (now > _pressMs) { _pressMs = now + 8000; Sync.PressContinue(); } // the menu can ignore it, as in ClientJoinTick
            }
        }
        // Back at the main menu from there. Nobody can go on hosting it from here: a new game would be saved in its place.
        else if (_clientWorld && scene == "Menu" && State is Phase.Hosting or Phase.CreatingLobby) Leave();

        if (_copying is { IsCompleted: true } copied)
        {
            _copying = null;
            if (!copied.IsCompletedSuccessfully)
            {
                var e = copied.Exception!.InnerException!;
                Log.Error("session: copying the player's own world", e);
                LastError = Trf($"Your own save couldn't be copied, so it stays as it is ({Why(e)})");
            }
            else
            {
                Log.Info("session: the player's own world: " + copied.Result);
                if (CanGoHome) MoveWorld(home: true); // not if the host came back meanwhile
            }
        }

        if (_moved is not { } moved) return;
        if (_arrived is { IsCompletedSuccessfully: true, Result: true })
        {
            Log.Info($"session: the world is in {Mod.WorldSavePath}");
            (_moved, _arrived, _own) = (null, null, null);
        }
        else if (now - moved.AtMs > ArrivesWithinMs)
        {
            // The game can't write there, or won't: it leaves a file alone that it didn't write itself.
            Log.Error("session: the world was never saved in its new place, saves go back to " + moved.From);
            MoveBack();
            Chat.Notice(LastError);
        }
        else if (_arrived is not { IsCompleted: false } && now > _checkedMs + 500 && WorldCopies.Newest is { At: >= 0 } save)
        {
            _checkedMs = now;
            var file = Mod.WorldSavePath;
            _arrived = Task.Run(() => FriendWorlds.Holds(file, save.Run, save.At));
        }
    }

    private static void WriteCarryOn(Utf8JsonWriter w)
    {
        w.WriteString("world_of", Sync.WorldOf);
        w.WriteString("carried", InCarried ? SaveRedirect : "");
        w.WriteBoolean("can_go_on", CanGoOn);
        w.WriteBoolean("can_go_home", CanGoHome);
        w.WriteBoolean("moving", _moved != null || _copying != null || _opening);
        w.WriteStartArray("friends_worlds"); // at the main menu
        foreach (var world in Mod.InGameplay ? [] : FriendsWorlds(again: false)) w.WriteStringValue(Path.GetFileName(world.Folder));
        w.WriteEndArray();
    }
}

/// <summary>What the host tells the others for it.</summary>
internal static unsafe partial class Sync
{
    private const int ShareEveryMs = 5000, MaxShared = 100;
    private const char TokenMark = '#';

    /// <summary>Whose world this is, if it isn't this player's own and they may go on hosting it; "" = neither.</summary>
    public static string WorldOf = "";
    private static PlayerInv? _ownShared;       // host: its own inventory as it was told last in this session
    private static long _nextShareMs;

    internal static string RunId => _runId;
    internal static bool CanSave => Mod.InGameplay && _loadingDepth == 0 && WorldReady();

    /// <summary>From the pause menu, where alone the world stands still: as when somebody joins.</summary>
    internal static void SaveNow()
    {
        KeepTimeRunning();
        SaveWorld();
    }

    /// <summary>This world is saved over the player's own save of it. Until the game has written it, the file beside that one has to fit both:
    /// it gets what the others have now, and keeps what they had then.</summary>
    internal static void KeepStateOf(FriendWorlds.Found own)
    {
        _saves.Clear();
        if (own.At < 0) return;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(WorldCopies.PlayersBeside(WorldCopies.WorldIn(own.Folder), own.Run)));
        _saves.AddRange(doc.RootElement.GetProperty("saves").EnumerateArray().Select(Saved.FromJson).Where(s => s.At == own.At).Take(1));
    }

    /// <summary>False if the main menu isn't there.</summary>
    internal static bool PressContinue()
    {
        if (Unity.FindAny(_menuScreenClass) is not (not 0 and var menu)) return false;
        Il2Cpp.Invoke(_menuContinue, menu);
        return true;
    }

    /// <summary>What stands for a player in files on other PCs. Only in this world, and only whoever has the id can make it.</summary>
    private static string Token(string id) => id.StartsWith(TokenMark) ? id
        : TokenMark + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{_runId} {id}")).AsSpan(0, 16));

    /// <summary>Host: this player is here. What was told under their token is theirs.</summary>
    private static void KnowAgain(string id)
    {
        var token = Token(id);
        foreach (var players in _saves.Select(s => s.Players).Append(_players))
            if (players.Remove(token, out var inv) && (!players.TryGetValue(id, out var has) || has.Rev < inv.Rev)) players[id] = inv;
    }

    /// <summary>Host: everyone in this world hears what changed in the others' inventories. Now and then, and when the host goes.</summary>
    public static void ShareInventories(bool now = false)
    {
        if (_net is { IsHost: true } net && (now || NowMs >= _nextShareMs)) ShareInventories(net);
    }

    private static void ShareInventories(Net net)
    {
        _nextShareMs = NowMs + ShareEveryMs;
        if (_playersRunId.Length == 0 || net.Peers.Count == 0) return;
        bool may = Tweaks.FriendsMayHost || WorldOf.Length > 0;
        var all = new List<(string Token, byte[] Inv)>();
        if (may)
        {
            static byte[] Bytes(PlayerInv p) { var ms = new MemoryStream(); using (var w = new BinaryWriter(ms)) p.Write(w); return ms.ToArray(); }
            if (Mod.InGameplay && !WorldBusy() && CaptureWithSales() is { } own)
            {
                (own.Name, own.Gifts) = (net.MyName, [.. Emotes.Node.Gifts]);
                if (_ownShared == null || !_ownShared.SameAs(own))
                {
                    // There may be one from when this player was a guest in this world, by the clock of that host.
                    own.Rev = (_ownShared ?? LoadLocalInv(_playersRunId))?.Rev ?? 0;
                    own.Outrank();
                    _ownShared = own;
                }
                all.Add((Token(PlayerId), Bytes(_ownShared)));
            }
            foreach (var (id, p) in _players) all.Add((Token(id), Bytes(p)));
        }
        var packets = new byte[]?[all.Count]; // one serves everybody
        foreach (var peer in net.Peers.Values)
        {
            if (!peer.HasWorld || peer.Away) continue; // away: they get the newest once they are back
            if (!may && peer.Shared.Count > 0) // the host changed their mind
            {
                peer.Shared.Clear();
                net.SendEventTo(peer.Id, Packet(Ev.InvShare, w => { w.Write(""); w.Write(""); }));
            }
            var theirs = peer.PlayerId is { } id ? Token(id) : "";
            for (int i = 0; i < all.Count; i++)
            {
                var (token, inv) = all[i];
                if (token == theirs || peer.Shared.TryGetValue(token, out var told) && told.AsSpan().SequenceEqual(inv)) continue;
                peer.Shared[token] = inv;
                net.SendEventTo(peer.Id, packets[i] ??= Packet(Ev.InvShare, w => { w.Write(WorldOf.Length > 0 ? WorldOf : net.MyName); w.Write(token); w.Write(inv); }));
            }
        }
    }

    private static void ForgetOwnShared() => _ownShared = null;

    /// <summary>Client: kept as a host keeps it, and saved with the world from now on (OnWorldCaptured).</summary>
    private static void OnInvShare(BinaryReader r)
    {
        if (_net is not { IsHost: false } || _runId.Length == 0) return;
        var (of, token) = (Net.CleanName(r.ReadString()), r.ReadString());
        if (token.Length == 0) { ForgetShared(); return; }
        var inv = PlayerInv.Read(r);
        inv.Name = Net.CleanName(inv.Name);
        bool fits = of.Length > 0 && token.Length == 33 && token.StartsWith(TokenMark) && token.Skip(1).All(char.IsAsciiHexDigitLower) && inv.IsPossible
            && (_players.ContainsKey(token) || _players.Count < MaxShared);
        if (!fits) { LogOnceSync("players: the host's share", new InvalidDataException($"refused ({token.Length} characters, {_players.Count} players so far)")); return; }
        if (token == Token(PlayerId)) return; // this player's own are in the world's save
        if (WorldOf.Length == 0) Log.Info($"players: {Log.Private(of)} lets us go on hosting this world");
        (WorldOf, _playersRunId) = (Log.Private(of), _runId);
        _players[token] = inv;
    }

    /// <summary>Client: the host doesn't want this player to go on with their world, or not any more.</summary>
    internal static void ForgetShared()
    {
        if (WorldOf.Length == 0) return;
        Log.Info("players: we may not go on hosting this world any more");
        var file = PlayersPath;
        ForgetPlayers();
        ForgetOldShares(Path.GetDirectoryName(file)!);
    }

    /// <summary>What an earlier host told about their world doesn't belong to the one that is saved here next.</summary>
    private static void ForgetOldShares(string folder)
    {
        if (Session.SaveRedirect == Session.OwnSaves || !Directory.Exists(folder)) return; // never in the player's own saves: in a test both can be there
        foreach (var file in Directory.GetFiles(folder, WorldCopies.PlayersFile("*")))
            try { File.Delete(file); }
            catch (Exception e) when (WorldCopies.IsDisk(e)) { Log.Error("players: deleting " + file, e); }
    }
}
