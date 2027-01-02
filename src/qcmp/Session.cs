using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Who we're playing with and over what. Two ways to get a session:
///   - role = host | client in qcmp.ini: plain UDP, started at boot (LAN, VPN, port forwarding, the test harness).
///   - role = steam (default): nothing at boot; the in-game Multiplayer panel hosts a Steam lobby or joins a
///     friend's, and Steam Networking Messages carries the traffic through Valve's relays (no port forwarding).
/// Also owns the save redirect: a client's world is the host's, so its saves go to QCMP\client-save. What becomes of that world when
/// the host is gone is in CarryOn.cs.
/// Main thread only.
/// </summary>
internal static partial class Session
{
    public enum Phase { Idle, CreatingLobby, Hosting, JoiningLobby, Client }

    public static Net? Net { get; private set; }
    public static Phase State { get; private set; } = Phase.Idle;
    public static bool SteamMode { get; private set; }
    private static readonly LobbyKeeper Lobbies = new(new SteamLobbies(), Net.ProtocolVersion.ToString());
    /// <summary>The Steam lobby of this game, also while Steam has us out of it. 0: none.</summary>
    public static ulong Lobby => Lobbies.Lobby;
    /// <summary>Hosting, and new friends can find the game.</summary>
    public static bool Findable => State == Phase.Hosting && Lobbies.In;
    public static ulong HostSteamId { get; private set; }
    public static string HostName = "";
    public static string LastError = "";

    /// <summary>A lobby to join once we're back at the main menu.</summary>
    public static ulong PendingLobby;
    private static ulong _pendingVia; // and the friend who led us there, if known
    public static string PendingName = "";

    /// <summary>Where the game's save files go right now ("" = the normal place).</summary>
    public static string SaveRedirect { get; private set; } = "";
    /// <summary>Redirect every save file (save_dir set), or only the world (a client in a friend's world keeps its
    /// own settings, achievements and New Game+ state).</summary>
    public static bool RedirectAll { get; private set; }

    private static void SetSaves(string dir)
    {
        // Guard first, so there's no moment in which the real save is open to writes meant for another world.
        Saves.Guard(dir, _cfg.SaveAll);
        SaveRedirect = dir;
        RedirectAll = _cfg.SaveAll;
        Sync.SavesMoved();
    }

    public static void SetSavesFrom(Config cfg)
    {
        _cfg = cfg;
        SetSaves(cfg.SaveDir);
    }

    private static Config _cfg = new();
    private static string _modDir = "";
    private static bool _clientWorld; // we're (or were) in a host's world: keep saves redirected until the main menu
    private static long _lastFriendScanMs;
    public static List<(ulong friend, string name, ulong lobby)> Friends = new();

    public static string ClientSaveDir => Path.Combine(_modDir, "client-save");

    /// <summary>role = off: no multiplayer, but save_dir still applies (the tests give every copy its own saves).</summary>
    public static void InitSavesOnly(Config cfg)
    {
        _cfg = cfg;
        SetSaves(cfg.SaveDir);
    }

    public static void Init(Config cfg, string modDir)
    {
        _cfg = cfg;
        _modDir = modDir;
        SteamMode = cfg.Role == "steam";
        SetSaves(cfg.SaveDir);
        if (cfg.Role is "host" or "client")
        {
            _clientWorld = cfg.Role == "client";
            UdpTransport? t = null;
            try
            {
                ulong hostAddr = cfg.Role == "host" ? 0 : UdpTransport.Address(cfg.HostAddress, cfg.Port);
                t = new UdpTransport(cfg.Role == "host" ? cfg.Port : 0);
                Start(new Net(t, cfg.Role == "host", hostAddr, cfg.Name) { Password = cfg.Password });
                State = cfg.Role == "host" ? Phase.Hosting : Phase.Client;
            }
            catch (Exception e)
            {
                // Never take the game down: it runs as single player and the panel says why.
                t?.Dispose();
                LastError = cfg.Role == "host"
                    ? Trf($"Can't host on UDP port {cfg.Port}: {e.Message}")
                    : Trf($"Can't find the host '{cfg.HostAddress}': {e.Message}");
                Log.Error("session: UDP start failed", e);
            }
        }
    }

    private static void Start(Net net)
    {
        Net = net;
        if (net.IsHost) WorldCopies.Want();
        net.OnOtherVersion = (name, version) =>
            Chat.Notice(Trf($"{name} couldn't join: their multiplayer mod is version {version}, yours is {Mod.Version}. Everyone needs the newest QCMP-Setup.exe from {Mod.Home}."));
        Sync.Attach(net);
        Tweaks.Refresh();
    }

    private static string MyName => _cfg.NameSet ? _cfg.Name : Steam.Ready && Steam.PersonaName.Length > 0 ? Steam.PersonaName : _cfg.Name;

    // ---------------------------------------------------------------- playing over an IP address (plain UDP)

    /// <summary>The session runs over UDP to an IP address the player typed (or hosts for one), not Steam.</summary>
    public static bool IpSession { get; private set; }
    public static int Port => _cfg.Port;
    /// <summary>The password of the games this player hosts by IP address ("" = none).</summary>
    public static string Password => _cfg.Password;
    private static long _ipJoinStartMs;
    private static string _lastAddress = "";
    private static string AddressFile => Path.Combine(Mod.PlayerDataDir, "last-address.txt");

    /// <summary>The address typed last time (kept in QCMP\last-address.txt).</summary>
    public static string LastAddress
    {
        get
        {
            if (_lastAddress.Length == 0)
                try { if (File.Exists(AddressFile)) _lastAddress = Log.Private(File.ReadAllText(AddressFile).Trim()); } catch { }
            return _lastAddress;
        }
        set
        {
            _lastAddress = Log.Private(value);
            try { File.WriteAllText(AddressFile, value); } catch (Exception e) { Log.Error("saving the address", e); }
        }
    }

    /// <summary>This PC's addresses on its local networks (what friends on the same network or VPN type).</summary>
    public static List<string> LocalAddresses()
    {
        try
        {
            return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                            && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.ToString().StartsWith("169.254."))
                .Select(a => a.ToString()).Distinct().ToList();
        }
        catch (Exception e) { Log.Error("local addresses", e); return []; }
    }

    /// <summary>Hosts over UDP on the game port: friends connect to this PC's IP address.</summary>
    public static void HostByIp()
    {
        if (State != Phase.Idle || Restoring) return;
        LastError = "";
        UdpTransport? t = null;
        try
        {
            t = new UdpTransport(_cfg.Port);
            Start(new Net(t, true, 0, MyName) { Password = Password });
            State = Phase.Hosting;
            IpSession = true;
            HostName = MyName;
            Log.Info($"session: hosting by IP on UDP port {_cfg.Port} ({string.Join(", ", LocalAddresses())})");
        }
        catch (Exception e)
        {
            t?.Dispose();
            LastError = Trf($"Can't host on UDP port {_cfg.Port}: {e.Message} Another program may be using it (the port is set in QCMP\\qcmp.ini).");
            Log.Error("session: IP host failed", e);
        }
    }

    /// <summary>Connects to a host by "address" or "address:port", from the main menu (the host's world replaces
    /// ours, as with Steam).</summary>
    public static void JoinByIp(string text)
    {
        text = text.Trim();
        if (State != Phase.Idle || Restoring || text.Length == 0) return;
        LastError = "";
        string host = text;
        int port = _cfg.Port;
        int colon = text.LastIndexOf(':');
        if (colon > 0 && text.IndexOf(':') == colon)
        {
            if (!int.TryParse(text[(colon + 1)..], out port) || port is <= 0 or > 65535) { LastError = Trf($"'{text}': the port after ':' must be a number up to 65535."); return; }
            host = text[..colon];
        }
        Log.Private(host);
        UdpTransport? t = null;
        try
        {
            ulong addr = UdpTransport.Address(host, port);
            t = new UdpTransport(0);
            SavesForJoining(byIp: true);
            Start(new Net(t, false, addr, MyName));
            State = Phase.Client;
            IpSession = true;
            HostName = text;
            LastAddress = text;
            _ipJoinStartMs = Environment.TickCount64;
            Log.Info($"session: joining {text} by IP; saves -> {SaveRedirect}");
        }
        catch (Exception e)
        {
            t?.Dispose();
            LastError = Trf($"Can't find '{host}': {e.Message}");
            Log.Error("session: IP join failed", e);
        }
    }

    private static void IpTick()
    {
        if (!IpSession || Net == null || State != Phase.Client) return;
        if (Net.InTouch)
        {
            LastError = "";
            _ipJoinStartMs = 0;
            // Call the host by its name once we know it, rather than by the address typed.
            if (Net.Peers.TryGetValue(0, out var host) && host.Name.Length > 0) HostName = host.Name;
        }
        else if (Net.Refused != Net.Refusal.None) LastError = ""; // the panel says why
        else if (_ipJoinStartMs != 0 && Environment.TickCount64 - _ipJoinStartMs > 10000)
            LastError = Trf($"No answer from {HostName} yet. Check the address, that they're hosting by IP, and (over the internet) that UDP port {(HostName.Contains(':') ? HostName[(HostName.LastIndexOf(':') + 1)..] : _cfg.Port.ToString())} is forwarded to their PC. Still trying...");
        else if (Net.Lost) LastError = Trf($"Lost the connection to {HostName}. Reconnecting...");
        if (Net.HostLeft) HostGone();
    }

    /// <summary>The player typed a password: the host's, if it asked for one, else one for the games they host themselves.</summary>
    private static void PasswordTyped(string text)
    {
        text = text.Trim(); // as qcmp.ini gives it back
        if (Net is { IsHost: false } net)
        {
            if (net.PasswordWanted && text.Length > 0) { net.Password = text; _ipJoinStartMs = Environment.TickCount64; }
            return;
        }
        _cfg.Password = text;
        if (Net is { Transport: UdpTransport }) Net.Password = text;
        Tweaks.Save([("password", text)]);
        Log.Info($"session: games hosted by IP have {(text.Length > 0 ? "a new" : "no")} password");
    }

    private static void HostGone()
    {
        var host = HostName;
        bool removed = Net!.Refused == Net.Refusal.Removed;
        Log.Info($"session: {host} {(removed ? "removed us" : "stopped hosting")}");
        Leave();
        if (removed) Sync.ForgetShared();
        LastError = removed ? Trf($"{host} removed you from the game. You can keep playing their world on your own; your own save comes back at the main menu.")
            : Trf($"{host} stopped hosting. You can keep playing their world on your own; your own save comes back at the main menu.");
    }

    // ---------------------------------------------------------------- actions (from the panel / control port)

    public static void Host()
    {
        if (!SteamMode || State != Phase.Idle || Restoring) return;
        if (!Steam.TryInit()) { LastError = Steam.Error; return; }
        LastError = "";
        // Other versions of the mod, the original's too, look at "qcmp" and "proto" and then show their player "version": these stay.
        bool asked = Lobbies.Open([("qcmp", "1"), ("proto", Net.ProtocolVersion.ToString()), ("version", Mod.VersionAndHome), ("host_name", MyName),
            ("host_id", Steam.MySteamId.ToString())], Environment.TickCount64);
        if (asked) State = Phase.CreatingLobby;
        else LastError = Tr("Steam refused to create a lobby");
        Log.Info("session: creating a Steam lobby");
    }

    /// <summary>Joins a friend's lobby, right away at the main menu, else after the player goes back to it. via: that friend, if known.</summary>
    public static void Join(ulong lobby, string name, ulong via = 0)
    {
        if (!SteamMode || lobby == 0) return;
        if (State != Phase.Idle)
        {
            if (!Lobbies.LeavesFor(lobby, playing: Net is { IsHost: false, InTouch: true }))
            {
                Log.Info($"session: staying in this game, not joining lobby {lobby} ({name})");
                return;
            }
            Leave();
        }
        if (!Steam.TryInit()) { LastError = Steam.Error; return; }
        LastError = "";
        (PendingLobby, PendingName, _pendingVia) = (lobby, name, via);
        Log.Info($"session: want to join lobby {lobby} ({name})");
    }

    public static void CancelPending()
    {
        (PendingLobby, PendingName, _pendingVia) = (0, "", 0);
    }

    public static void Invite()
    {
        if (Findable) Steam.OpenInviteDialog(Lobby);
    }

    public static string OtherVersion(string host, string version) =>
        Trf($"{host} has multiplayer mod version {version} and you have {Mod.Version}: everyone needs the same version. Update with the newest QCMP-Setup.exe from {Mod.Home}.");

    public static void Leave()
    {
        Log.Info($"session: leaving ({State})");
        if (State == Phase.Hosting) LastError = "";
        CancelPending();
        if (Net != null)
        {
            try { Sync.ShareInventories(now: true); } // the last word: one of them may go on with this world
            catch (Exception e) { Log.Error("session: telling the others what everyone has", e); }
            Net.Dispose();
            Net = null;
            Sync.Detach();
            Tweaks.Refresh(); // back to our own options
        }
        if (Lobby != 0)
        {
            Steam.SetRichPresence("connect", "");
            Steam.SetRichPresence("status", "");
        }
        Lobbies.Stop();
        HostSteamId = 0;
        IpSession = false;
        State = Phase.Idle;
    }

    // ---------------------------------------------------------------- per frame

    public static void Tick(string scene)
    {
        if (SteamMode) SteamTick(scene);
        IpTick();
        CopyTick();
        RestoreTick(scene);
        CarryOnTick(scene);
        Tweaks.Tick();
        if (Chat.FieldDone is string typed)
        {
            Chat.FieldDone = null;
            if (Chat.Field == Chat.Box.Password) PasswordTyped(typed);
            else if (scene == "Menu") JoinByIp(typed);
        }

        // The player went to the main menu from the host's world: they leave, or it would load again and they could never quit.
        // With role = client in qcmp.ini there is no way to join again from the menu, so there it does load again.
        if (State == Phase.Client && (SteamMode || IpSession) && scene == "Menu" && Sync.PlayerWentToMenu) Leave();
        if (Sync.WorldRefused)
        {
            Leave();
            LastError = Tr("The host's world has something in it that doesn't belong in a world, so it wasn't loaded. Its file may be damaged, or someone changed it.");
        }

        // Back at the main menu after playing in someone else's world: saves go home again.
        if (_clientWorld && !_opening && Net == null && State == Phase.Idle && scene == "Menu")
        {
            _clientWorld = false;
            SetSaves(_cfg.SaveDir);
            Log.Info($"session: saves back to {(SaveRedirect.Length > 0 ? SaveRedirect : "the normal save folder")}");
            Sync.ReloadSave();
        }
    }

    /// <summary>What went wrong with a file, in Windows' own words: .NET's are left out of the mod (UseSystemResourceKeys).</summary>
    public static string Why(Exception e) => (e.HResult & 0xFFFF0000) == 0x80070000 ? new System.ComponentModel.Win32Exception(e.HResult & 0xFFFF).Message : e.Message;

    /// <summary>A copy of the world from before friends come in. Not of a friend's world that goes on here after they left: that isn't
    /// the player's own.</summary>
    private static void CopyTick()
    {
        if (State != Phase.Hosting || _clientWorld || WorldCopies.Idle || !Mod.InGameplay || !Sync.WorldReady()) return; // or it would be of the last world
        if (WorldCopies.Tick(Mod.WorldSavePath, WorldCopiesDir) is not { } problem) return;
        LastError = Trf($"Your world couldn't be copied as a backup ({Why(problem)}) You can play on: the game saves it as always.");
        Chat.Notice(LastError); // the Multiplayer screen shows it too
    }

    private static void SteamTick(string scene)
    {
        if (!Steam.TryInit()) return;
        long now = Environment.TickCount64;
        LobbyTick(now); // over an IP address too: an answer can still come that nobody waits for any more
        if (IpSession) return;

        if (Steam.RequestedLobby != 0)
        {
            var lobby = Steam.RequestedLobby;
            Steam.RequestedLobby = 0;
            Join(lobby, Tr("a friend"), Steam.RequestedVia);
        }

        if (PendingLobby != 0 && State == Phase.Idle && scene == "Menu" && !_clientWorld && !Restoring) // else saves go home first, see Tick
        {
            bool asked = Lobbies.Join(PendingLobby, _pendingVia, now);
            HostName = PendingName;
            CancelPending();
            if (asked) State = Phase.JoiningLobby;
            else LastError = Tr("Steam refused to join that lobby");
        }

        if (Net != null && State == Phase.Client)
        {
            if (Net.InTouch) LastError = "";
            else if (HostSteamId != 0)
                LastError = Net.Lost ? Trf($"Lost the connection to {HostName}. Reconnecting...") : Trf($"Can't reach {HostName}. Still trying...");
            // The host stopped hosting or quit: it said goodbye, or it can't be reached and isn't in the lobby any more. As long as Net
            // keeps the connection (Net.HoldMs) they may come back.
            if (Net.HostLeft || Lobbies.HostGone(Net.Connected || Net.HostSilentMs <= 5000, now)) HostGone();
        }
        if (now - _lastFriendScanMs > 3000 && State == Phase.Idle)
        {
            _lastFriendScanMs = now;
            try
            {
                // One line for each game, whoever of them are in it: every lobby is one of this mod, or of another version of it.
                Friends = Steam.FriendsInLobbies().GroupBy(f => f.lobby)
                    .Select(g => (g.First().friend, string.Join(", ", g.Take(3).Select(f => f.name)) + (g.Count() > 3 ? "..." : ""), g.Key)).ToList();
            }
            catch (Exception e) { Log.Error("friend scan", e); }
        }
    }

    // ---------------------------------------------------------------- the lobby

    /// <summary>What the LobbyKeeper has come to (Lobby.cs). Once the game runs that is only Back, and nobody in it notices.</summary>
    private static void LobbyTick(long now)
    {
        while (Steam.News.TryDequeue(out var news)) Lobbies.Heard(news.What, news.Lobby, now);
        switch (Lobbies.Tick(now))
        {
            case LobbyKeeper.Did.In when State == Phase.CreatingLobby: OnLobbyCreated(); break;
            case LobbyKeeper.Did.In when State == Phase.JoiningLobby: OnLobbyEntered(); break;
            case LobbyKeeper.Did.Refused: OnLobbyRefused(); break;
            case LobbyKeeper.Did.Back: ShowLobby(); break;
        }
        TellLobby();
    }

    /// <summary>In the Steam friends list: what "Join game" on us leads to.</summary>
    private static void ShowLobby()
    {
        Steam.SetRichPresence("connect", $"+connect_lobby {Lobby}");
        Steam.SetRichPresence("status", State == Phase.Hosting ? Tr("Hosting a multiplayer game") : Trf($"Playing with {HostName}"));
    }

    /// <summary>Host: whoever is in the world hears once which lobby this game has, and again when it is another one: their own friends find the
    /// game by them.</summary>
    private static void TellLobby()
    {
        if (State != Phase.Hosting || Net is not { } net) return;
        foreach (var peer in net.Peers.Values)
        {
            if (peer.EndPoint is { } friend) Lobbies.Knows(friend);
            if (!peer.HasWorld) peer.ToldLobby = 0; // it may have a new connection, and what was on its way in the old one is lost
            else if (Findable && !peer.Away && peer.ToldLobby != Lobby)
            {
                peer.ToldLobby = Lobby;
                net.SendEventTo(peer.Id, [(byte)Ev.Lobby, .. BitConverter.GetBytes(Lobby)]);
            }
        }
    }

    /// <summary>Client: Ev.Lobby. Only for a game that we joined by Steam.</summary>
    public static void LobbyMoved(BinaryReader r)
    {
        if (State == Phase.Client) Lobbies.Moved(r.ReadUInt64());
    }

    private static void OnLobbyCreated()
    {
        Start(new Net(new SteamTransport { Allow = Lobbies.LetsIn }, true, 0, MyName));
        State = Phase.Hosting;
        HostSteamId = Steam.MySteamId;
        ShowLobby();
        Log.Info($"session: hosting Steam lobby {Lobby}");
    }

    private static void OnLobbyRefused()
    {
        const string offline = "offline"; // as Steam itself calls it, in every language
        LastError = !Steam.Online ? Trf($"Steam isn't available ({offline}), but you can play over an IP address.")
            : State == Phase.CreatingLobby ? Trf($"Couldn't create a Steam lobby (result {Lobbies.Result})") : Lobbies.Why switch
        {
            LobbyKeeper.Reason.NoGame => Tr("That friend isn't hosting a multiplayer game"),
            LobbyKeeper.Reason.OtherVersion => OtherVersion(Tr("The host"), Net.CleanName(Lobbies.Version)),
            LobbyKeeper.Reason.HostLeft => Tr("The host isn't there: they stopped hosting, or Steam lost them for a moment. If they are still playing, try again in a minute."),
            _ => Lobbies.Result switch
            {
                LobbyAnswer.Gone => Tr("That game doesn't exist any more"),
                4 => Tr("That game is full"),
                5 => Tr("Steam said no (error)"),
                var response => Trf($"Couldn't join that game (response {response})"),
            },
        };
        Log.Warn("session: " + LastError);
        State = Phase.Idle;
    }

    private static void OnLobbyEntered()
    {
        HostSteamId = Lobbies.Host;
        var name = Log.Private(Net.CleanName(Steam.LobbyData(Lobby, "host_name")));
        if (name.Length > 0) HostName = name;
        SavesForJoining(byIp: false);
        Start(new Net(new SteamTransport(), false, HostSteamId, MyName));
        State = Phase.Client;
        ShowLobby();
        Log.Info($"session: in lobby {Lobby}, host {HostSteamId} ({HostName}); saves -> {SaveRedirect}");
    }

    // ---------------------------------------------------------------- control port

    public static bool HandleCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        switch (cmd)
        {
            case "mp_host": Host(); break;
            case "mp_join": Join(ulong.Parse(req.GetProperty("lobby").GetString()!), "test"); break;
            case "mp_leave": Leave(); break;
            case "mp_invite": Invite(); break;
            case "mp_lose_lobby": if (Lobby != 0) Steam.LeaveLobby(Lobby); break; // as if Steam had taken us out of it, and hadn't said so
            case "mp_host_ip": HostByIp(); break;
            case "mp_start":
                // {"cmd":"mp_start","role":"steam","port":1234,"host":"127.0.0.1"}: as if the game had just started with these in qcmp.ini
                // and no password, so that the tests needn't start it for that.
                Leave();
                (LastError, HostName, _lastAddress) = ("", "", ""); // the last one is read from its file again
                (_cfg.Role, _cfg.Port) = (req.GetProperty("role").GetString()!, req.GetProperty("port").GetInt32());
                (_cfg.HostAddress, _cfg.Password) = (req.GetProperty("host").GetString()!, "");
                _savesApart = req.TryGetProperty("apart", out var apart) && apart.GetBoolean();
                Init(_cfg, _modDir);
                break;
            case "mp_join_ip": JoinByIp(req.GetProperty("address").GetString() ?? ""); break;
            case "mp_type_address":
            case "mp_type_password":
                // Test hook: opens the box (as clicking it does) and types, Enter included if "enter" is true.
                if (cmd == "mp_type_address") Menu.OpenAddressBox();
                else Menu.OpenPasswordBox();
                foreach (var ch in req.GetProperty("text").GetString() ?? "") Chat.TypeForTest(ch);
                if (req.TryGetProperty("enter", out var en) && en.GetBoolean()) Chat.EnterForTest();
                break;
            case "mp_go_on": GoOn(); break;
            case "mp_go_home": GoHome(); break;
            case "mp_open_world":
                if (FriendsWorlds(false).Find(f => Path.GetFileName(f.Folder) == req.GetProperty("folder").GetString()) is { } theirs) OpenWorld(theirs);
                break;
            case "mp_state": break;
            default: return false;
        }
        WriteState(w);
        return true;
    }

    public static void WriteState(Utf8JsonWriter w)
    {
        w.WriteStartObject("mp");
        w.WriteString("phase", State.ToString());
        w.WriteBoolean("steam_mode", SteamMode);
        w.WriteBoolean("steam_ready", Steam.Ready);
        w.WriteString("steam_error", Steam.Error);
        w.WriteNumber("steam_callbacks", Steam.CallbacksSeen);
        w.WriteNumber("relay_status", Steam.RelayStatus);
        w.WriteString("my_steam_id", Steam.MySteamId.ToString());
        w.WriteString("lobby", Lobby.ToString());
        if (Lobby != 0)
        {
            w.WriteBoolean("lobby_in", Lobbies.In);
            w.WriteStartObject("lobby_data");
            foreach (var key in new[] { "qcmp", "proto", "version", "host_name", "host_id" }) w.WriteString(key, Steam.LobbyData(Lobby, key));
            w.WriteEndObject();
            w.WriteNumber("lobby_members", Steam.LobbyMembers(Lobby));
        }
        w.WriteString("host", HostSteamId.ToString());
        w.WriteString("pending", PendingLobby.ToString());
        w.WriteString("error", LastError);
        w.WriteString("save_redirect", SaveRedirect);
        w.WriteString("world_copy", WorldCopies.Last);
        w.WriteBoolean("ip_session", IpSession);
        w.WriteString("last_address", LastAddress);
        w.WriteNumber("friends_in_lobbies", Friends.Count);
        WriteCarryOn(w);
        WriteRestore(w);
        Menu.WriteState(w);
        w.WriteEndObject();
    }
}
