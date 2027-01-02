using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The in-game Multiplayer screen, opened with a "Multiplayer" button in the game's main menu and pause menu: play with
/// friends, how you look, options, mods. This file says what's on it; MenuView.cs makes it out of the game's own Settings screen.
/// </summary>
internal static unsafe partial class Menu
{
    [StructLayout(LayoutKind.Sequential)] private struct Vec2(float x, float y) { public float X = x, Y = y; }

    private const string Core = "UnityEngine.CoreModule", UI = "UnityEngine.UI";
    private const float CardEdge = 60; // the game's popup picture has that much empty room around the card, for its shadow
    private static readonly Unity.Color Dark = new(0.224f, 0.365f, 0.247f); // the game's text on light backgrounds

    private enum Tab { Play, Character, Difficulty, Options, Mods }
    private enum View { Main, HostChoice, Join, Absent, Remove, Update, Replace, FriendWorlds, Contest, Evening, Copies } // steps of the Play tab
    private enum Kind { Button, Switch, Choice }

    /// <summary>A line of a tab. A Switch has two choices (off, on).</summary>
    private sealed record Row(Kind Kind, string Label, string[] Choices, int Value, Action<int> Do)
    {
        public string Shown => Kind == Kind.Button ? Label : $"{Label}: {Choices[Value]}";
        /// <summary>null: its button is in the middle of a line of its own.</summary>
        public Spot? Spot { get; init; }
        /// <summary>What is on the button, with formatting, if that isn't the label.</summary>
        public string? Looks { get; init; }
        /// <summary>This one is selected when the page opens or _refocus says so, not the first.</summary>
        public bool Focus { get; init; }
    }

    private enum On { Line, SameLine, SideCard }

    /// <summary>Where a button is. X: of its middle, from the middle of the list; on the side card X and Y are its upper left corner.
    /// List: it is one of things to choose from, with its text at the left; with Value 1 there is a ring around it.</summary>
    private sealed record Spot(On On, float X, float Y, float W, float H, bool List = false);

    private static readonly string[] OffOn = ["off", "on"];
    private static Tab _tab;
    private static View _view;
    private static List<Row> _rows = [];
    private static string _status = "", _title = "", _alert = "";
    private static bool _refocus;
    private static bool _visible, _broken; // _visible: the main menu or the pause menu is there
    private static int _lastCheckFrame;
    private static long _typedMs;
    private static nint _menuScreenClass, _pauseOnMenu;
    private static long _atMenuMs; // when the main menu was there first, 0 = it isn't
    private static readonly HashSet<Peer> _told = []; // the friends whose game the player agreed to end with their own, for an update

    // ---------------------------------------------------------------- per frame

    public static void Tick(string scene, int frame)
    {
        if (_broken) return;
        try
        {
            if (Chat.FieldOpen) _typedMs = Environment.TickCount64;
            if (frame - _lastCheckFrame < 10) return;
            _lastCheckFrame = frame;
            var menu = scene == "Menu" ? Unity.FindAny(_menuScreenClass) : 0;
            bool inMenu = menu != 0;
            if (!inMenu) menu = PauseMenu;
            _visible = menu != 0;
            if (!_visible) { _atMenuMs = 0; Emotes.StopListening(); CloseScreen(); return; }
            LanguageTick();
            PrepareScreen(inMenu ? 0 : 1, Unity.ComponentTransform(menu));
            KeyLineTick();
            ReadScreen();
            _rows = [];
            (_title, _drawn, _side, _listAt) = ("", null, null, _listUsual);
            UpdateTick(inMenu);
            var net = Session.Net;
            _status = _tab switch
            {
                Tab.Character => CharacterTab(),
                Tab.Difficulty => DifficultyTab(net),
                Tab.Options => OptionsTab(),
                Tab.Mods => ModsTab(),
                _ => PlayTab(inMenu, net),
            };
            // Something the player must see (an accepted invite, a refusal, an error) opens the screen by itself, once.
            var alert = $"{Session.State is Session.Phase.JoiningLobby or Session.Phase.Client}|{Session.PendingLobby}|" +
                        $"{net?.Refused ?? Net.Refusal.None}|{Session.LastError}";
            // Not while they're turning on the host's mods one by one: that tab says what is left.
            if (alert != _alert && alert != "False|0|None|" && !(ScreenShown && _tab == Tab.Mods)) Open(Tab.Play);
            _alert = alert;
            ShowRows();
        }
        catch (Exception e)
        {
            _broken = true; // never take the game down over a menu
            Emotes.StopListening(); // for a new emote key: the game's input is off meanwhile
            Log.Error("menu tick (screen disabled)", e);
        }
    }

    private static void Do(Row row, int value)
    {
        Log.Info($"menu: '{row.Shown}'{(row.Kind == Kind.Button ? "" : $" -> {row.Choices[value]}")}");
        try { row.Do(value); }
        catch (Exception e) { Log.Error($"menu action '{row.Label}'", e); }
        _lastCheckFrame = 0; // refresh right away
    }

    // ---------------------------------------------------------------- options and mods

    private static void AddButton(string label, Action action) => _rows.Add(new(Kind.Button, label, [], 0, _ => action()));

    private static void AddOption(int option)
    {
        var o = Option.All[option];
        float own = Tweaks.Own(option);
        if (Tweaks.Problem[option].Length > 0) { _rows.Add(new(Kind.Choice, Tr(o.Label), [Tr("not available")], 0, _ => { })); return; }
        // A value typed in qcmp.ini doesn't have to be one of ours.
        var steps = o.Steps.Append(own).Distinct().Order().ToArray();
        bool onOff = o is { Multiplier: false, Max: 1 };
        _rows.Add(new(onOff ? Kind.Switch : Kind.Choice, Tr(o.Label), steps.Select(o.Show).ToArray(), Array.IndexOf(steps, own),
            i => Tweaks.Choose(option, steps[i])));
    }

    private static string CharacterTab()
    {
        var own = Wardrobe.Own;
        foreach (var part in Wardrobe.Parts)
            _rows.Add(new(Kind.Choice, Tr(part.Label), part.Choices(own).Select(Tr).ToArray(), part.Get(own), i => Wardrobe.Wear(part.With(Wardrobe.Own, (byte)i))));
        AddButton(Tr("Surprise me"), Wardrobe.WearRandom);
        byte[] emotes = [Emote.None, .. Emotes.Choices()];
        _rows.Add(new(Kind.Choice, Tr("Try an emote"), [.. emotes.Select(e => e == Emote.None ? "-" : Emotes.NameOf(e))], Math.Max(0, Array.IndexOf(emotes, _trying)), i => TryEmote(emotes[i])));
        return Saved(Tr("This is how the others see you. They see a change right away."));
    }

    private static string DifficultyTab(Net? net)
    {
        if (net is { IsHost: false })
            return Tweaks.FromHost is not { } host ? Tr("The host decides these; their values haven't arrived yet.")
                : Tr("The host decides these:") + string.Concat(Enumerable.Range(Option.FirstGameplay, Option.LastGameplay)
                    .Select(i => $"\n{Tr(Option.All[i].Label)}: {(Tweaks.Problem[i].Length > 0 ? Tr("not available") : Option.All[i].Show(host[i]))}"));
        int preset = Array.FindIndex(Option.Presets, p => p.Values.Select((v, i) => v == Tweaks.Own(i)).All(same => same));
        var names = Option.Presets.Select(p => Tr(p.Name));
        _rows.Add(new(Kind.Choice, Tr("Difficulty"), (preset < 0 ? names.Append(Tr("Custom")) : names).ToArray(),
            preset < 0 ? Option.Presets.Length : preset, i => { if (i < Option.Presets.Length) Tweaks.Use(Option.Presets[i].Values); }));
        for (int i = Option.Tweaks; i <= Option.LastGameplay; i++) AddOption(i);
        return Saved(Tweaks.Own(Option.Tweaks) == 0 ? Tr("Off: the game plays as usual, whatever is set below.")
            : Tr("They count for everyone in your game. Coins won or saved this way stay in your saved world."));
    }

    private static string OptionsTab()
    {
        for (int i = Option.MaxPlayers; i < Option.All.Length; i++) AddOption(i);
        AddButton(Tr("Reset to default"), () => Tweaks.Reset(Option.MaxPlayers, Option.All.Length - 1));
        AddButton(Tr("Pack the logs for sending"), PackLogs);
        return Saved(Tr("The two numbers of players count for games you host.") + "\n" + Tr("If you let friends go on hosting, they can take over your world when you stop or your game crashes, and you can take it back later.") + _packing switch
        {
            null => "",
            { IsCompleted: false } => "\n" + Tr("Packing the logs..."),
            { IsCompletedSuccessfully: true } p => "\n" + Trf($"The logs are in {p.Result} now. Names, addresses, Steam numbers and the chat aren't in them: you can send this file to others."),
            var p => "\n" + Trf($"The logs couldn't be packed: {Session.Why(p.Exception!.InnerException!)}"),
        });
    }

    private static Task<string>? _packing;

    /// <summary>When something goes wrong in a game with friends, it takes everyone's logs to find out why.</summary>
    private static void PackLogs()
    {
        if (_packing is { IsCompleted: false }) return;
        string[] own = [Environment.UserName, Environment.MachineName, Environment.UserDomainName, Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), Session.Password];
        var (folder, name) = (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"QCMP-logs-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        // With Proton (Steam Deck) the desktop is one that nobody sees.
        if (Mod.ForTests || !Directory.Exists(folder) || NativeLibrary.TryGetExport(NativeLibrary.Load("ntdll"), "wine_get_version", out _)) folder = Mod.PlayerDataDir;
        _packing = Task.Run(() =>
        {
            try { LogPack.Write(Path.Combine(folder, name), Mod.Folder, Path.GetDirectoryName(Log.FileName)!, own); }
            catch (Exception e) { Log.Error("packing the logs", e); throw; }
            Log.Info($"logs packed: {folder}\\{name}");
            return Path.GetFileName(folder) + "\\" + name;
        });
    }

    private static string Saved(string status) => Tweaks.SaveError.Length > 0 ? status + "\n" + Tweaks.SaveError : status;

    private static string ModsTab()
    {
        var items = new List<(string label, Action action)>();
        var status = Mods.Page(items, int.MaxValue); // the screen scrolls: no pages
        foreach (var (label, action) in items)
            if (label.StartsWith("[ON] ")) _rows.Add(new(Kind.Switch, label[5..], OffOn, 1, _ => action()));
            else if (label.StartsWith("[OFF] ")) _rows.Add(new(Kind.Switch, label[6..], OffOn, 0, _ => action()));
            else AddButton(label, action);
        return Session.Net is { Refused: Net.Refusal.OtherMods } net ? $"{net.ModMismatch}\n\n{status}" : status;
    }

    // ---------------------------------------------------------------- hosting and joining

    private static string PlayTab(bool inMenu, Net? net)
    {
        if (EveningPage(net) is { } evening) return evening; // Tally.cs
        var items = new List<(string label, Action action)>();
        string status;
        var absent = inMenu ? [] : Sync.Absent();
        if (_view == View.Absent && absent.Count == 0) _view = View.Main;
        var removable = net is { IsHost: true } ? net.Peers.Values.ToList() : [];
        if (_view == View.Remove && removable.Count == 0) _view = View.Main;
        if (_view == View.Replace && !Session.CanGoHome && !Session.Copying || _view is View.FriendWorlds or View.Copies && (!inMenu || Session.State != Session.Phase.Idle)) _view = View.Main;
        if (_view == View.Contest && !Contest.Node.CanStart) _view = View.Main;
        if (_view == View.Remove)
        {
            status = Tr("Choose who has to leave. They can't come back until you let them, or host anew.");
            foreach (var p in removable) items.Add((p.Name, () => { net!.Remove(p.Id); _view = View.Main; }));
            items.Add((Tr("Back"), Back));
        }
        else if (_view == View.Absent)
        {
            status = Tr("These players aren't here. Choose one, and what they have in this world is yours. If they come back, they start with an empty inventory.");
            foreach (var (id, name, things) in absent) items.Add(($"{name} ({things})", () => Sync.TakeOver(id)));
            items.Add((Tr("Back"), Back));
        }
        else if (_view == View.Update)
        {
            status = UpdatePage(inMenu, items);
        }
        else if (_view == View.Replace)
        {
            status = ReplacePage(items);
        }
        else if (_view == View.FriendWorlds)
        {
            status = FriendWorldsPage(items);
        }
        else if (_view == View.Contest)
        {
            status = ContestPage(items);
        }
        else if (_view == View.Copies || Session.Restoring)
        {
            status = CopiesPage(items);
        }
        else if (Session.Opening)
        {
            status = Tr("Loading the world...");
        }
        else if (!Session.SteamMode)
        {
            status = net == null ? (Session.LastError.Length > 0 ? Session.LastError : Tr("Multiplayer is off (role = off in QCMP\\qcmp.ini)."))
                : net.IsHost ? ErrorLine + Trf($"Hosting over UDP. {Players(net)}")
                : WhyNot(net, Tr("The host"), items)
                ?? (!net.InTouch ? (net.Lost ? Tr("Lost the host. Reconnecting over UDP...") : Tr("Looking for the host over UDP..."))
                : Sync.JoinStatus == "rejoining" ? Tr("Reconnected: reloading the host's world...")
                : Trf($"Connected over UDP. {Players(net)}"));
        }
        else if (Session.IpSession || _view != View.Main || !Steam.Ready)
        {
            status = IpPanel(inMenu, items, net);
        }
        else switch (Session.State)
        {
            case Session.Phase.Idle when Session.PendingLobby != 0:
                status = Trf($"Joining {Session.PendingName}: go back to the main menu first (the game saves your world).");
                if (!inMenu) items.Add((Tr("Back to main menu"), ReturnToMenu));
                items.Add((Tr("Cancel"), Session.CancelPending));
                break;
            case Session.Phase.Idle:
                status = Session.LastError.Length > 0 ? Session.LastError
                    : inMenu ? Tr("Host a game and invite your Steam friends, or join a friend who's hosting.")
                    : Tr("Host this world and invite your Steam friends.");
                items.Add((Tr("Host a game"), () => _view = View.HostChoice));
                if (inMenu) items.Add((Tr("Join by IP address"), () => _view = View.Join));
                foreach (var (friend, name, lobby) in Session.Friends)
                    items.Add((Trf($"Join {name}"), () => Session.Join(lobby, name, friend)));
                break;
            case Session.Phase.CreatingLobby:
                status = Tr("Creating a Steam lobby...");
                break;
            case Session.Phase.Hosting:
                status = ErrorLine + Trf($"Hosting. {Players(net!)}") + (inMenu ? "\n" + Tr("Start or continue a game: friends join your world.") : "");
                if (Session.Findable) items.Add((Tr("Invite friends"), Session.Invite));
                else status += "\n" + Tr("Steam can't be reached right now: nobody new finds this game until it is back, and everyone in it plays on. If Steam was closed, friends can only join again once you have restarted the game.");
                items.Add((Tr("Stop hosting"), Session.Leave));
                break;
            case Session.Phase.JoiningLobby:
                status = Trf($"Joining {Session.HostName}...");
                items.Add((Tr("Cancel"), Session.Leave));
                break;
            case Session.Phase.Client:
                status = WhyNot(net!, Session.HostName, items)
                    ?? (!net!.InTouch ? (Session.LastError.Length > 0 ? Session.LastError : Trf($"Connecting to {Session.HostName}..."))
                    : Sync.JoinStatus switch
                    {
                        "joined" or "idle" when !inMenu => Trf($"Playing in {Session.HostName}'s world. {Players(net)}"),
                        "requested" => Trf($"Connected. Waiting for {Session.HostName} to be in the game..."),
                        "receiving" => Trf($"Downloading {Session.HostName}'s world ({Sync.WorldBytesReceived / 1024} KB)..."),
                        "loading" => Tr("Loading the world..."),
                        "rejoining" => Trf($"Reconnected to {Session.HostName}: reloading their world..."),
                        _ => Trf($"Connected to {Session.HostName}."),
                    });
                items.Add((Tr("Leave"), Session.Leave));
                break;
            default:
                status = "";
                break;
        }
        if (_view == View.Main)
        {
            status += CarryOnRows(inMenu, items);
            status += ContestRows(items);
            if (inMenu && !Session.Restoring) CopiesRow(items);
            if (absent.Count > 0) items.Add((Tr("Take over an absent player's things"), () => _view = View.Absent));
            if (removable.Count > 0) items.Add((Tr("Remove a player"), () => _view = View.Remove));
            if (net is { IsHost: true, Removed: > 0 }) items.Add((Tr("Let removed players back in"), net.LetRemovedBack));
            EveningRow(items);
            // Always the last line, also for a player whom a host refused for their version: when GitHub has answered, only its text
            // changes, and nobody presses it instead of another one.
            items.Add((Updates.Version.Length > 0 && Updates.Now != Updates.Step.Newest ? Trf($"Update now (version {Updates.Version})") : Tr("Look for updates"), PressUpdate));
        }

        if (net != null && !net.IsHost && net.Connected && net.HostVersion != Mod.Version)
            status += "\n" + Trf($"The host has mod version {net.HostVersion}, you have {Mod.Version}.");
        if (Groups.Told is { Length: > 0 } missing && _view == View.Main)
            status += (status.Length > 0 ? "\n" : "") + Trf($"Missing in this version of the multiplayer mod since the game's last update: {missing}");
        // Names and versions in here come from other PCs: they are shown as they are, not as formatting.
        foreach (var (label, action) in items) AddButton(Plain(label), action);
        string title = _title.Length > 0 ? $"<size=170%><b>{Plain(_title)}</b></size>\n" : "";
        return $"{title}{Plain(status)}\n<size=75%><alpha=#99>Quadrillion Carrots Together {Mod.Version}";
    }

    /// <summary>Test hook and the address box's click: start typing the host's address.</summary>
    public static void OpenAddressBox()
    {
        _tab = Tab.Play;
        _view = View.Join;
        if (!Chat.Typing(Chat.Box.Address)) Chat.OpenField(Chat.Box.Address, Session.LastAddress);
        _lastCheckFrame = 0;
    }

    /// <summary>Test hook and the password line's click: start typing the password.</summary>
    public static void OpenPasswordBox()
    {
        _tab = Tab.Play;
        if (!Chat.Typing(Chat.Box.Password)) Chat.OpenField(Chat.Box.Password, "");
        _lastCheckFrame = 0;
    }

    /// <summary>The line for a password. What is typed isn't on it: the lines a player clicks are in the log.</summary>
    private static (string label, Action action) PasswordRow(string label) =>
        (Chat.Typing(Chat.Box.Password) ? Trf($"Password: {new string('*', Chat.Draft.Length)}_") : label, OpenPasswordBox);

    /// <summary>For the games this player hosts by IP address: what friends have to type.</summary>
    private static string OwnPassword(List<(string label, Action action)> items)
    {
        items.Add(PasswordRow(Session.Password.Length > 0 ? Tr("Change the password") : Tr("Set a password")));
        return Chat.Typing(Chat.Box.Password) ? Trf($"New password: {Chat.Draft}_ (Enter sets it, empty = none, Esc cancels)")
            : Session.Password.Length > 0 ? Trf($"Password for your friends: {Session.Password}")
            : Tr("No password: whoever has your address and the mod can come in.");
    }

    /// <summary>Why the host doesn't let us in, and what can be done about it; null: it does, or hasn't answered yet.</summary>
    private static string? WhyNot(Net net, string host, List<(string label, Action action)> items)
    {
        if (net.PasswordWanted)
        {
            items.Add(PasswordRow(Tr("Type the password")));
            return (net.Refused == Net.Refusal.WrongPassword ? Tr("That's not the password.") + "\n" : "") + Tr("The host set a password. Click the line below, type it and press Enter.");
        }
        return net.Refused switch
        {
            Net.Refusal.Removed => Tr("The host removed you from the game."),
            Net.Refusal.OtherMods => net.ModMismatch,
            Net.Refusal.OtherVersion => Session.OtherVersion(host, net.RejectedBy),
            Net.Refusal.Full => Tr("That game is full"),
            _ => null,
        };
    }

    // ---------------------------------------------------------------- going on with a friend's world (CarryOn.cs)

    private static string CarryOnRows(bool inMenu, List<(string label, Action action)> items)
    {
        if (inMenu)
        {
            if (Session.State == Session.Phase.Idle && !Session.Opening && Session.FriendsWorlds(again: false).Count > 0) items.Add((Tr("Go on with a friend's world"), () => _view = View.FriendWorlds));
            return "";
        }
        Action ask = () => _view = View.Replace;
        if (Session.CanGoOn)
        {
            items.RemoveAll(i => i.label == Tr("Host a game")); // the next host's world would replace this one
            items.Insert(0, (Tr("Go on hosting this world"), Session.CanGoHome ? ask : Session.GoOn));
            return "\n" + Tr("You may go on hosting this world: the others can join you, and everyone keeps what they had.");
        }
        if (Session.CanGoHome) items.Add((Tr("Make this my own save again"), ask));
        return "";
    }

    private static string ReplacePage(List<(string label, Action action)> items)
    {
        if (Session.Copying) return Tr("Copying your own save first...");
        items.Add((Session.CanGoOn ? Tr("Go on hosting this world") : Tr("Make this my own save again"), Session.GoHome));
        items.Add((Tr("Back"), Back));
        return ErrorLine + Tr("This is your own world, as your friends went on with it. It takes the place of the save you have, which is copied to QCMP\\world-copies\\replaced first.") +
               "\n" + Trf($"Yours: {Described(Session.OwnSave!)}") + "\n" + Trf($"This one: {Played(WorldCopies.Newest?.At ?? -1)}");
    }

    private static string FriendWorldsPage(List<(string label, Action action)> items)
    {
        var worlds = Session.FriendsWorlds(again: true).Take(10).ToList();
        foreach (var w in worlds)
            items.Add((w.Own == null ? Trf($"{w.Of}'s world: {Described(w)}") : Trf($"Your own world, as friends went on with it: {Described(w)}"), () => { Back(); Session.OpenWorld(w); }));
        items.Add((Tr("Back"), Back));
        return ErrorLine + Tr("You may go on with these worlds. Choose one: it is loaded, and you can host it like your own. Your own save stays as it is.") +
               (worlds.Find(w => w.Own != null)?.Own is { } own ? "\n" + Trf($"Yours: {Described(own)}") : "");
    }

    private static string Described(FriendWorlds.Found world) => (world.At < 0 ? "" : Played(world.At) + ", ") + SavedAt(world.Saved);
    private static string SavedAt(DateTime when) => Trf($"saved {when.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)}");
    private static string Played(double seconds) => seconds < 0 ? "?" : Trf($"played for {(int)(seconds / 3600)} h {(int)(seconds / 60) % 60} min");

    // ---------------------------------------------------------------- a newer version

    /// <summary>The friends whose game ends when this player's does.</summary>
    private static IEnumerable<Peer> Friends => Session.Net is { IsHost: true } net ? net.Peers.Values : [];

    private static void UpdateTick(bool inMenu)
    {
        if (!inMenu) _atMenuMs = 0;
        else if (_atMenuMs == 0) _atMenuMs = Environment.TickCount64;
        if (ScreenShown && Tweaks.UpdateCheck && !Mod.ForTests) Updates.LookOnce();
        bool close = false;
        if (inMenu && Updates.Now is Updates.Step.Ready or Updates.Step.Starting)
        {
            if (!ScreenShown) Open(Tab.Play);
            _view = View.Update;
            close = Friends.All(_told.Contains);
            if (close && (Session.Net != null || Session.Lobby != 0)) Session.Leave(); // or a client would load the host's world again
        }
        // At the main menu the world is saved. A few seconds more, for whatever else the game writes, and to read what happens now.
        if (Updates.Tick(close && Environment.TickCount64 - _atMenuMs > 3000)) Unity.Quit();
    }

    private static void PressUpdate()
    {
        _view = View.Update;
        Updates.Look();
        if (!Friends.Any()) Updates.Get();
    }

    private static string UpdatePage(bool inMenu, List<(string label, Action action)> items)
    {
        var names = string.Join(", ", Friends.Select(p => p.Name));
        string others = Friends.Any() ? "\n" + Trf($"You're the host: the game ends for {names} too.") : "";
        void Agree() => _told.UnionWith(Friends);
        void Get() { Agree(); Updates.Get(); }
        void Cancel() { _told.Clear(); Updates.Cancel(); Back(); }
        switch (Updates.Now)
        {
            case Updates.Step.Newer:
                items.Add((Tr("Update now"), Get));
                items.Add((Tr("Back"), Back));
                return Trf($"Version {Updates.Version} is out, you have {Mod.Version}.") + others;
            case Updates.Step.Downloading:
                items.Add((Tr("Cancel"), Cancel));
                return Trf($"Downloading version {Updates.Version}...") + $" {(int)(Updates.Progress * 100)}%\n" + Tr("Then the game closes, the update is installed, and the game starts again.");
            case Updates.Step.Ready when !inMenu:
                items.Add((Tr("Back to main menu"), () => { Agree(); ReturnToMenu(); }));
                items.Add((Tr("Cancel"), Cancel));
                return Tr("The update is ready. Go back to the main menu (the game saves your world): there the game closes, the update is installed, and the game starts again.") + others;
            case Updates.Step.Ready when !Friends.All(_told.Contains): // also one who joined since
                items.Add((Tr("Update now"), Agree));
                items.Add((Tr("Cancel"), Cancel));
                return Tr("The update is ready.") + others;
            case Updates.Step.Ready or Updates.Step.Starting or Updates.Step.Close:
                if (Updates.Now == Updates.Step.Ready) items.Add((Tr("Cancel"), Cancel));
                return Tr("The game closes now. The update is installed, and then the game starts again.");
            case Updates.Step.NoDownload or Updates.Step.NotStarted:
                items.Add((Tr("Try again"), Get));
                items.Add((Tr("Back"), Back));
                return (Updates.Now == Updates.Step.NoDownload ? Tr("The download failed. Check your internet connection and try again.")
                    : Trf($"Windows didn't start the update. Close the game and use the newest QCMP-Setup.exe from {Mod.Home}.")) + others;
            case Updates.Step.NoAnswer:
                items.Add((Tr("Try again"), Updates.Look));
                items.Add((Tr("Back"), Back));
                return Tr("Couldn't reach GitHub. Check your internet connection and try again.");
            case Updates.Step.Newest:
                items.Add((Tr("Back"), Back));
                return Trf($"You have the newest version ({Mod.Version}). If a friend has another one, they have to update.");
            default:
                items.Add((Tr("Back"), Back));
                return Tr("Looking for a newer version...");
        }
    }

    private static void Back()
    {
        if (Chat.FieldOpen) Chat.Close();
        _view = View.Main;
    }

    /// <summary>The Play tab while choosing how to host, typing an address, or playing over an IP address (also when
    /// Steam isn't there: playing by IP doesn't need it).</summary>
    private static string IpPanel(bool inMenu, List<(string label, Action action)> items, Net? net)
    {
        if (Session.IpSession && net != null)
        {
            _view = View.Main;
            if (net.IsHost)
            {
                var mine = Session.LocalAddresses();
                items.Add((Tr("Stop hosting"), Session.Leave));
                return ErrorLine + Trf($"Hosting by IP address on UDP port {Session.Port}. {Players(net)}") + "\n" + OwnPassword(items) + "\n" +
                       (mine.Count > 0 ? Trf($"Friends on your network (or VPN) type: {string.Join("  /  ", mine)}") + "\n" : "") +
                       Trf($"Over the internet they type your public IP, and your router must forward UDP port {Session.Port} to this PC.") +
                       (inMenu ? "\n" + Tr("Start or continue a game: friends join your world.") : "");
            }
            var refused = WhyNot(net, Session.HostName, items);
            items.Add((Tr("Leave"), Session.Leave));
            if (refused != null) return refused;
            return !net.InTouch ? (Session.LastError.Length > 0 ? Session.LastError : Trf($"Connecting to {Session.HostName}..."))
                : Sync.JoinStatus switch
                {
                    "joined" or "idle" when !inMenu => Trf($"Playing in {Session.HostName}'s world. {Players(net)}"),
                    "requested" => Trf($"Connected. Waiting for {Session.HostName} to be in the game..."),
                    "receiving" => Trf($"Downloading the host's world ({Sync.WorldBytesReceived / 1024} KB)..."),
                    "loading" => Tr("Loading the world..."),
                    "rejoining" => Tr("Reconnected: reloading the host's world..."),
                    _ => Trf($"Connected to {Session.HostName}."),
                };
        }
        if (Session.State != Session.Phase.Idle) { _view = View.Main; return ""; }
        string steamNote = Steam.Ready ? "" : Trf($"Steam isn't available ({Steam.Error}), but you can play over an IP address.") + "\n";
        switch (_view)
        {
            case View.HostChoice:
                if (Steam.Ready) items.Add((Tr("Host on Steam (invite friends)"), () => { _view = View.Main; Session.Host(); }));
                items.Add((Tr("Host by IP address"), () => { _view = View.Main; Session.HostByIp(); }));
                string password = OwnPassword(items);
                items.Add((Tr("Back"), Back));
                return steamNote + ErrorLine +
                       Tr("Steam: your Steam friends join from their panel.") + "\n" +
                       Trf($"IP address: friends type your IP address (UDP port {Session.Port}).") + " " + password;
            case View.Join when inMenu:
            {
                bool typing = Chat.Typing(Chat.Box.Address);
                var typed = typing ? Chat.Draft : Session.LastAddress;
                items.Add((typing ? $"IP: {typed}_" : typed.Length > 0 ? Trf($"IP: {typed}  (click to change)") : Tr("IP: click to type the address"), OpenAddressBox));
                if (!typing && typed.Length > 0) items.Add((Trf($"Connect to {typed}"), () => Session.JoinByIp(typed)));
                items.Add((Tr("Back"), Back));
                return steamNote + ErrorLine +
                       (typing ? Tr("Type the host's IP address, then press Enter to connect (Esc cancels).")
                                       : Trf($"The host's IP address, like 192.168.1.20 (add :port if it isn't {Session.Port})."));
            }
            default:
                _view = View.Main;
                items.Add((Tr("Host a game"), () => _view = View.HostChoice));
                if (inMenu) items.Add((Tr("Join by IP address"), () => _view = View.Join));
                return steamNote + (Session.LastError.Length > 0 ? Session.LastError : Tr("Host a game, or join a friend's by their IP address."));
        }
    }

    private static string ErrorLine => Session.LastError.Length > 0 ? Session.LastError + "\n" : "";

    private static string Players(Net net)
    {
        var names = net.Peers.Values.Select(p => p.Away ? Trf($"{p.Name} (no connection)") : p.Name).ToList();
        return names.Count == 0 ? Tr("Nobody else here yet.") : Trf($"With: {string.Join(", ", names)}.");
    }

    private static void ReturnToMenu()
    {
        if (PauseMenu is not 0 and var pause) Il2Cpp.Invoke(_pauseOnMenu, pause); // the game's own "back to main menu?" popup
    }

    // ---------------------------------------------------------------- control port

    public static void WriteState(Utf8JsonWriter w)
    {
        w.WriteBoolean("panel_visible", _visible && !_broken);
        w.WriteBoolean("panel_open", ScreenShown);
        w.WriteBoolean("panel_broken", _broken);
        w.WriteBoolean("panel_plain", _plain); // what MenuDrawn.cs draws went wrong, and is left out
        w.WriteString("panel_tab", _tab.ToString());
        w.WriteString("panel_status", _status);
        w.WriteString("update", Updates.Now.ToString());
        w.WriteString("language", Lang.Code);
        w.WriteStartArray("panel_buttons");
        foreach (var row in _rows) w.WriteStringValue(row.Shown);
        w.WriteEndArray();
    }

    /// <summary>Test hook: choose a tab by name, or press a line by its text (a choice goes to the next one).</summary>
    public static bool Press(string label)
    {
        if (Enum.TryParse<Tab>(label, out var tab)) { GoTo(tab); return true; }
        if (_rows.Find(r => r.Shown == label) is not { } row) return false;
        Do(row, row.Kind == Kind.Button ? 0 : (row.Value + 1) % row.Choices.Length);
        return true;
    }
}
