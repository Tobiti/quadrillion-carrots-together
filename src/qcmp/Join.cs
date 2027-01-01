using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Join in progress: a client sitting in the main menu asks the host for its world. The host saves, marks the
/// exact moment the save was captured with a Snapshot event, then streams World.bin in chunks over the reliable
/// channel. The client drops world events from before the snapshot (they're in the file), buffers the ones after
/// it, writes the file into its own save folder, presses Continue, and replays the buffer once the world is loaded.
/// </summary>
internal static unsafe partial class Sync
{
    private const int ChunkSize = 1000;
    /// <summary>More than any world (they are a few MB): a bad host can't make us unpack or collect without end.</summary>
    private const int MaxWorldBytes = 256 * 1024 * 1024;
    /// <summary>Tests only (control "tune": join_pad_kb): filler sent with the world, as if it were that much bigger.</summary>
    public static int JoinPadKb; // kept: a setting of the tests

    private enum JoinState { Idle, Requested, Receiving, Loading }

    // client
    private static JoinState _join = JoinState.Idle;
    private static MemoryStream? _incoming;
    private static readonly List<(byte origin, byte[] payload)> _buffered = new();
    private static long _joinStartMs, _joinRequestMs;
    private static int _continueAtFrame;
    public static string JoinStatus = "idle";
    public static long WorldBytesReceived;

    // host
    private static DateTime _fileBefore;                             // the world file as it was at that capture. kept: each capture sets these anew
    private static long _fileDeadlineMs, _fileLastSize = -1, _fileStableSinceMs; // kept: as above
    public static long WorldsSent;

    private static nint _gameGetWorld, _gameGetSave, _worldSaveAsync, _worldIsLoaded, _worldIsLoading,
        _saveTryReadWorld, _saveSetHasSavedWorld, _menuScreenClass, _menuContinue, _captureWorldOrig;

    private static void InitJoin()
    {
        const string asm = "Assembly-CSharp";
        var game = Il2Cpp.Class(asm, "QuadrillionCarrots", "Game");
        var world = Il2Cpp.Class(asm, "QuadrillionCarrots", "WorldService");
        var save = Il2Cpp.Class(asm, "QuadrillionCarrots", "SaveService");
        _gameGetWorld = Il2Cpp.Method(game, "get_World", 0);
        _gameGetSave = Il2Cpp.Method(game, "get_Save", 0);
        _worldSaveAsync = Il2Cpp.Method(world, "SaveAsync", 1);
        _worldIsLoaded = Il2Cpp.Method(world, "get_IsLoaded", 0);
        _worldIsLoading = Il2Cpp.Method(world, "get_IsLoading", 0);
        _saveTryReadWorld = Il2Cpp.Method(save, "TryReadWorldAsync", 1);
        _saveSetHasSavedWorld = Il2Cpp.Method(save, "set_HasSavedWorld", 1);
        _menuScreenClass = Il2Cpp.Class(asm, "QuadrillionCarrots.UI", "MenuScreen");
        _menuContinue = Il2Cpp.Method(_menuScreenClass, "OnContinueButton", 0);
        _captureWorldOrig = Hooks.Install(Il2Cpp.Method(world, "CaptureWorldSave", 2),
            (nint)(delegate* unmanaged<nint, nint, nint, nint, void>)&CaptureWorldSaveHook, "WorldService.CaptureWorldSave");
        _newGameOrig = Hooks.Install(Il2Cpp.Method(_menuScreenClass, "OnNewGameButton", 0), (nint)(delegate* unmanaged<nint, nint, void>)&NewGameHook, "MenuScreen.OnNewGameButton");
        _newGamePlusOrig = Hooks.Install(Il2Cpp.Method(_menuScreenClass, "OnNewGamePlusButton", 0), (nint)(delegate* unmanaged<nint, nint, void>)&NewGamePlusHook, "MenuScreen.OnNewGamePlusButton");
        _loadWorldOrig = Hooks.Install(Il2Cpp.Method(world, "LoadAsync", 3),
            (nint)(delegate* unmanaged<nint, nint, int, nint, nint, nint, nint>)&LoadWorldHook, "WorldService.LoadAsync");
        _recoverSalesOrig = Hooks.Install(Il2Cpp.Method(world, "RecoverPendingSales", 1),
            (nint)(delegate* unmanaged<nint, nint, nint>)&RecoverPendingSalesHook, "WorldService.RecoverPendingSales");
        _wsaveSalesOff = Il2Cpp.ListField(Il2Cpp.Class(asm, "QuadrillionCarrots", "WorldSave"), "PendingSales");
    }

    private static nint _recoverSalesOrig;
    private static int _wsaveSalesOff;

    /// <summary>A sale takes half a second. The game ends those that were under way when the world was saved while it loads it:
    /// sold and paid. The host's go on there, and a client hears of their end like of any other.</summary>
    [UnmanagedCallersOnly]
    private static nint RecoverPendingSalesHook(nint worldSave, nint method)
    {
        try
        {
            if (_loadsHosts && _net is { IsHost: false } && worldSave != 0 && Il2Cpp.EmptyList(*(nint*)(worldSave + _wsaveSalesOff)) is > 0 and var n)
                Log.Info($"join: {n} sale(s) go on in the host's world");
        }
        catch (Exception e) { Log.Error("RecoverPendingSales hook", e); }
        return ((delegate* unmanaged<nint, nint, nint>)_recoverSalesOrig)(worldSave, method);
    }

    private static nint _newGameOrig, _newGamePlusOrig;

    [UnmanagedCallersOnly] private static void NewGameHook(nint self, nint method) => NewGame(_newGameOrig, self, method);
    [UnmanagedCallersOnly] private static void NewGamePlusHook(nint self, nint method) => NewGame(_newGamePlusOrig, self, method);

    /// <summary>Not while a friend's world is being opened: the new one would be saved in its place. Then these do nothing, as they do
    /// while the game looks for saves.</summary>
    private static void NewGame(nint orig, nint self, nint method)
    {
        if (Session.Opening) Log.Info("menu: no new game now, a friend's world is being opened");
        else ((delegate* unmanaged<nint, nint, void>)orig)(self, method);
    }

    private static nint _loadWorldOrig;
    private static bool _loadsHosts; // client: the last world that was loaded comes from the file the host sent. kept: set for every world

    /// <summary>A world is loaded. Of two presses in the menu the game takes the first: a player's New Game can win from our Continue.
    /// Where a friend's world is saved (CarryOn.cs) there are no new games: the question whether to replace the save was there before that
    /// world was chosen, and is answered only now. Then it is that world which is loaded. The task it returns is larger than a register, so where it goes comes first.</summary>
    [UnmanagedCallersOnly]
    private static nint LoadWorldHook(nint result, nint self, int mode, nint cancel, nint progress, nint method)
    {
        _loadsHosts = mode == 0 && _join == JoinState.Loading; // 0 = WorldLoadMode.Default: the saved world
        if (mode != 0 && Session.InCarried)
        {
            Log.Warn("join: no new game in the place of a friend's world, loading that one");
            mode = 0;
        }
        return ((delegate* unmanaged<nint, nint, int, nint, nint, nint, nint>)_loadWorldOrig)(result, self, mode, cancel, progress, method);
    }

    private static long NowMs => Environment.TickCount64;

    /// <summary>False while a client that gets its world from the host isn't in it (yet): nothing that happens in
    /// another world may reach the host's, nor the other way round.</summary>
    internal static bool InHostsWorld => _net == null || _net.IsHost || !Mod.AutoJoin || JoinStatus == "joined";

    /// <summary>At the main menu: the player went there on their own, not the mod to load the host's world again ("rejoining").</summary>
    internal static bool PlayerWentToMenu => _net is { IsHost: false } && Mod.AutoJoin && JoinStatus == "joined";

    /// <summary>Client: what the host sent isn't a world this game should load. Session leaves then.</summary>
    internal static bool WorldRefused => JoinStatus == "refused";

    /// <summary>Host: another world is being loaded here, or the lever for lost carrots changed this one (Lever.cs). Those who
    /// were in the old one connect again and get the new one.</summary>
    private static void HostWorldChanged()
    {
        if (_net is not { IsHost: true } net) return;
        AskCaptureAgain();
        foreach (var p in PeersWho(p => p.HasWorld || p.AwaitsFile)) net.Drop(p.Id);
    }

    /// <summary>Host: a copy, as they may go or change on the way.</summary>
    private static List<Peer> PeersWho(Func<Peer, bool> which) => _net!.Peers.Values.Where(which).ToList();

    private static string Ids(IEnumerable<Peer> peers) => string.Join(",", peers.Select(p => p.Id));

    private static void AskCaptureAgain()
    {
        foreach (var p in PeersWho(p => p.AwaitsCapture)) (p.AsksWorld, p.AwaitsCapture) = (true, false);
    }

    /// <summary>Saves go to another folder from now on. What was saved for those who are on their way in is in the old one, and what
    /// is in the new one is older.</summary>
    internal static void SavesMoved()
    {
        if (_net is not { IsHost: true }) return;
        AskCaptureAgain();
        if (PeersWho(p => p.AwaitsFile).Count > 0) AskAgain("the world is saved elsewhere now");
    }

    private static bool WorldReady()
    {
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        if (world == 0) return false;
        return Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_worldIsLoaded, world)) != 0
            && Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_worldIsLoading, world)) == 0;
    }

    private static byte[] Packet(Ev kind, Action<BinaryWriter> body)
    {
        var ms = new MemoryStream(16);
        using (var w = new BinaryWriter(ms)) { w.Write((byte)kind); body(w); }
        return ms.ToArray();
    }

    /// <summary>Called by Mod.Tick after the network pump.</summary>
    public static void JoinTick(string scene, bool inGameplay)
    {
        if (_net == null) return;
        if (_net.IsHost) HostJoinTick(inGameplay);
        else ClientJoinTick(scene, inGameplay);
    }

    /// <summary>Client: request the host's world (from the main menu), or "join" command from the harness.</summary>
    public static void RequestWorld()
    {
        if (_net == null || _net.IsHost || !_net.Connected) return;
        Forget(When.JoinBegins);
        _join = JoinState.Requested;
        _joinStartMs = _joinRequestMs = NowMs;
        JoinStatus = "requested";
        _net.SendEvent(Packet(Ev.WorldRequest, w => w.Write(PlayerId)));
        Log.Info("join: asked the host for its world");
    }

    private static bool _resync;
    private static nint _gameGetState, _stateLoadMenu, _stateIsTransitioning;
    private static int _checkingSavesOff;

    /// <summary>
    /// Client: connected to the host again after losing it. Events from the gap are lost both ways (and a restarted
    /// host went back to its last save), so the only safe world is the host's current one: load it again.
    /// </summary>
    private static void OnHostReconnected(bool newSession)
    {
        if (!Mod.AutoJoin) { Log.Info("join: reconnected (join = 0: keeping the world as it is)"); return; }
        _resync = true;
        if (_join != JoinState.Idle)
        {
            Log.Info($"join: reconnected during a join ({JoinStatus}): starting it over");
            Forget(When.JoinGivenUp);
        }
        else Log.Info($"join: reconnected to {(newSession ? "a restarted" : "the")} host: reloading its world");
    }

    private static void ForgetJoin()
    {
        _join = JoinState.Idle;
        _incoming = null;
        _buffered.Clear();
        _continueAtFrame = 0;
        JoinStatus = "idle";
    }

    private static void ForgetJoinSession()
    {
        _resync = false;
        ForgetJoin();
        WorldBytesReceived = 0;
    }

    private static nint StateClass => Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "StateService");

    /// <summary>What brings the game from the main menu into a world and back (0: it isn't there yet).</summary>
    private static nint GameState()
    {
        if (_gameGetState == 0) _gameGetState = Il2Cpp.Method(Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "Game"), "get_State", 0);
        return Il2Cpp.Invoke(_gameGetState, 0);
    }

    private static void LoadMenu()
    {
        if (_stateLoadMenu == 0) _stateLoadMenu = Il2Cpp.Method(StateClass, "LoadMenu", 1);
        byte fadeImmediate = 0;
        if (GameState() is not 0 and var state) Il2Cpp.Invoke(_stateLoadMenu, state, (nint)(&fadeImmediate));
    }

    private static void InitBusy()
    {
        _checkingSavesOff = Il2Cpp.FieldOffset(_menuScreenClass, "_checkingSaves");
        _stateIsTransitioning = Il2Cpp.Method(StateClass, "get_IsTransitioning", 0);
    }

    /// <summary>For the tests: the game would ignore New Game, Continue and LoadMenu now. It is on its way into a world, which ends with the
    /// intro and the player on the chair, or back to the main menu, or that one still looks for saves.</summary>
    internal static bool Busy(bool atMenu)
    {
        if (_stateIsTransitioning == 0) InitBusy();
        var state = GameState();
        if (state == 0 || Il2Cpp.Flag(_stateIsTransitioning, state)) return true;
        return atMenu && (Unity.FindAny(_menuScreenClass) is var menu && (menu == 0 || *(byte*)(menu + _checkingSavesOff) != 0));
    }

    /// <summary>As the game's autosave does: if a save is being written, this one starts once that is done.</summary>
    private static void SaveWorld()
    {
        nint token = 0; // default CancellationToken
        Il2Cpp.Invoke(_worldSaveAsync, Il2Cpp.Invoke(_gameGetWorld, 0), (nint)(&token));
    }

    private static long _menuAskedMs, _continuePressedMs;

    private static void ClientJoinTick(string scene, bool inGameplay)
    {
        // Back at the main menu while connected: the copy of the host's world on disk is out of date, so the next
        // world comes from the host again (also after a reconnect).
        if (scene == "Menu" && _join == JoinState.Idle && JoinStatus is "joined" or "rejoining")
        {
            Log.Info("join: at the main menu while connected: the host's world will be loaded again");
            JoinStatus = "idle";
        }
        if (scene == "Menu") _resync = false;
        // A world of their own, started while the host's was still on its way: back out of it.
        else if (Mod.AutoJoin && inGameplay && !_resync && _net!.Connected && WorldReady() && (_join == JoinState.Loading ? _continueAtFrame != 0 || !_loadsHosts : JoinStatus is "idle" or "requested" or "receiving"))
        {
            Log.Info($"join: in another world than the host's ({JoinStatus}): leaving it");
            Chat.Notice(Tr("This isn't the host's world: going back to load it."));
            Forget(When.JoinGivenUp);
            _resync = true;
        }
        if (_resync && inGameplay && _join == JoinState.Idle && _net!.Connected && WorldReady())
        {
            _resync = false;
            JoinStatus = "rejoining";
            Log.Info("join: back to the main menu to reload the host's world");
            _menuAskedMs = NowMs;
            try { LoadMenu(); }
            catch (Exception e) { Log.Error("join: loading the main menu", e); }
        }
        // The game ignores LoadMenu while it's still settling into a world it just loaded: ask again.
        if (JoinStatus == "rejoining" && scene != "Menu" && inGameplay && _join == JoinState.Idle && NowMs - _menuAskedMs > 6000)
        {
            _menuAskedMs = NowMs;
            Log.Warn("join: still in the old world, asking for the main menu again");
            try { LoadMenu(); }
            catch (Exception e) { Log.Error("join: loading the main menu", e); }
        }

        if (_join == JoinState.Idle && Mod.AutoJoin && scene == "Menu" && _net!.Connected && JoinStatus == "idle"
            && Il2Cpp.Invoke(_gameGetSave, 0) != 0 && Unity.FindAny(_menuScreenClass) != 0)
            RequestWorld();

        if (_join == JoinState.Requested && NowMs - _joinRequestMs > 15000)
        {
            Log.Warn("join: no snapshot from the host yet, asking again");
            RequestWorld();
        }

        if (_join == JoinState.Loading)
        {
            if (_continueAtFrame != 0 && Unity.FrameCount >= _continueAtFrame)
            {
                var menu = Unity.FindAny(_menuScreenClass);
                if (menu == 0) _continueAtFrame = Unity.FrameCount + 30; // a world of their own is loading: left again above
                else
                {
                    _continueAtFrame = 0;
                    Il2Cpp.Invoke(_menuContinue, menu);
                    Log.Info("join: pressed Continue");
                    _continuePressedMs = NowMs;
                }
            }
            // The menu can ignore Continue when it has only just come back: still there after 8 s, press it again.
            if (_continueAtFrame == 0 && scene == "Menu" && NowMs - _continuePressedMs > 8000)
            {
                _continuePressedMs = NowMs;
                var menu = Unity.FindAny(_menuScreenClass);
                if (menu != 0) { Il2Cpp.Invoke(_menuContinue, menu); Log.Warn("join: still at the main menu, pressed Continue again"); }
            }
            if (_continueAtFrame == 0 && inGameplay && WorldReady())
            {
                Log.Info($"join: world loaded after {NowMs - _joinStartMs} ms, replaying {_buffered.Count} buffered events");
                _join = JoinState.Idle;
                JoinStatus = "joined";
                try { FlyingIsTheirs(); } catch (Exception e) { Log.Error("join: carrots in the air", e); }
                Mod.StepAside();
                foreach (var (o, p) in _buffered)
                    try { ApplyEvent(o, p); }
                    catch (Exception e) { LogOnceSync($"join: replaying event {p[0]}", e); }
                _buffered.Clear();
                ApplyAssignedInventory();
            }
        }
    }

    private static void HostJoinTick(bool inGameplay)
    {
        bool asks = false, capture = false, file = false;
        foreach (var p in _net!.Peers.Values) (asks, capture, file) = (asks | p.AsksWorld, capture | p.AwaitsCapture, file | p.AwaitsFile);
        if (asks && !capture && !file && inGameplay && WorldReady())
        {
            var asking = PeersWho(p => p.AsksWorld);
            foreach (var p in asking) (p.AsksWorld, p.AwaitsCapture) = (false, true);
            Log.Info($"join: saving the world for player(s) {Ids(asking)}");
            _fileDeadlineMs = NowMs + 10000; // the capture happens inside SaveAsync itself, or once an autosave under way is written
            KeepTimeRunning();
            SaveWorld();
        }
        if (capture && NowMs > _fileDeadlineMs)
        {
            Log.Warn("join: save capture never happened; retrying");
            AskCaptureAgain();
        }
        if (file)
        {
            var info = new FileInfo(Mod.WorldSavePath);
            if (info.Exists && info.LastWriteTimeUtc != _fileBefore)
            {
                if (info.Length != _fileLastSize) { _fileLastSize = info.Length; _fileStableSinceMs = NowMs; }
                else if (NowMs - _fileStableSinceMs >= 300) SendWorldFile();
            }
            else if (NowMs > _fileDeadlineMs) AskAgain("the save file didn't change in time");
        }
    }

    /// <summary>Host: these players have a marker, but the world saved at that moment can't be had. Nothing fits it now: not an
    /// older file (what happened before the marker would be missing) nor a newer one (what happened after it would count twice).
    /// An empty world is one that didn't arrive whole: they ask for it again.</summary>
    private static void AskAgain(string why)
    {
        var waiting = PeersWho(p => p.AwaitsFile);
        Log.Warn($"join: {why}; player(s) {Ids(waiting)} must ask again");
        foreach (var p in waiting)
        {
            _net!.SendEventTo(p.Id, Packet(Ev.WorldDone, w => { w.Write(0); w.Write(0u); }));
            p.AwaitsFile = false;
        }
    }

    /// <summary>The year 1601 if there is none.</summary>
    private static DateTime WorldFileTime() => File.GetLastWriteTimeUtc(Mod.WorldSavePath);

    [UnmanagedCallersOnly]
    private static void CaptureWorldSaveHook(nint self, nint save, nint pose, nint method) // pose: Pose?, by reference
    {
        try { SettleUnreported(); } // it goes without what the others have taken, and that is in their bags
        catch (Exception e) { Log.Error("CaptureWorldSave pre", e); }
        ((delegate* unmanaged<nint, nint, nint, nint, void>)_captureWorldOrig)(self, save, pose, method);
        try
        {
            OnWorldCaptured(save);
            if (_net == null) return;
            // Another save (an autosave, the host leaving) before the last one went out. The game captures only when nothing is
            // being written, so for this moment the file is still the one that belongs to their marker.
            if (PeersWho(p => p.AwaitsFile).Count > 0 && WorldFileTime() != _fileBefore) SendWorldFile();
            if (PeersWho(p => p.AwaitsFile).Count > 0) AskAgain("the save before this one was never written");
            var waiting = PeersWho(p => p.AwaitsCapture);
            if (waiting.Count == 0) return;
            _fileBefore = WorldFileTime(); // not when we asked: an autosave may have been written since then
            // Everything this host applied so far is in the save; everything after goes out after this marker.
            // The boxes' table labels those in this save; the joiner replays it after loading.
            foreach (var packet in CarriedPackets().Prepend(BoxTablePacket()).Prepend(Packet(Ev.WorldSnapshot, _ => { })))
                foreach (var p in waiting) _net.SendEventTo(p.Id, packet);
            foreach (var p in waiting) (p.AwaitsCapture, p.AwaitsFile) = (false, true);
            _fileLastSize = -1;
            _fileDeadlineMs = NowMs + 10000;
            Log.Info("join: world captured, snapshot marker sent");
        }
        catch (Exception e) { Log.Error("CaptureWorldSave hook", e); }
    }

    private static void SendWorldFile()
    {
        byte[] data, raw;
        try { raw = File.ReadAllBytes(Mod.WorldSavePath); }
        catch (Exception e) { Log.Error("join: reading the world file", e); return; } // try again next frame
        if (WorldCheck.Problem(raw) is { } problem) Log.Warn($"join: the others will refuse this world: {problem}");
        data = Compress(raw);
        foreach (var peer in PeersWho(p => p.AwaitsFile))
        {
            byte id = peer.Id;
            for (int off = 0; off < data.Length; off += ChunkSize)
            {
                int n = Math.Min(ChunkSize, data.Length - off);
                _net!.SendEventTo(id, Packet(Ev.WorldChunk, w => { w.Write(off); w.Write(data, off, n); }));
            }
            if (JoinPadKb is var padKb && padKb > 0)
            {
                var rng = new Random(7);
                var filler = new byte[ChunkSize];
                for (int k = 0; k < padKb * 1024 / ChunkSize; k++)
                {
                    rng.NextBytes(filler);
                    _net!.SendEventTo(id, Packet(Ev.WorldPad, w => w.Write(filler)));
                }
            }
            _net!.SendEventTo(id, Packet(Ev.WorldDone, w => { w.Write(data.Length); w.Write(Fnv(data)); }));
            SendInventoryAssignment(peer);
            (peer.AwaitsFile, peer.HasWorld) = (false, true);
            WorldsSent++;
            Log.Info($"join: sending the world to player {id}: {raw.Length} bytes, {data.Length} compressed " +
                     $"({(data.Length + ChunkSize - 1) / ChunkSize} packets, paced)");
        }
    }

    // The world travels Brotli-compressed.
    private static byte[] Compress(byte[] raw)
    {
        var ms = new MemoryStream();
        using (var z = new System.IO.Compression.BrotliStream(ms, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            z.Write(raw);
        return ms.ToArray();
    }

    private static byte[] Decompress(byte[] data)
    {
        using var z = new System.IO.Compression.BrotliStream(new MemoryStream(data), System.IO.Compression.CompressionMode.Decompress);
        var ms = new MemoryStream();
        var buf = new byte[81920];
        for (int n; (n = z.Read(buf)) > 0; ms.Write(buf, 0, n))
            if (ms.Length + n > MaxWorldBytes) throw new InvalidDataException("the world is too big");
        return ms.ToArray();
    }

    private static uint Fnv(byte[] data)
    {
        uint h = 2166136261;
        foreach (var b in data) { h ^= b; h *= 16777619; }
        return h;
    }

    /// <summary>True when an event about the world must not be applied now: this game is still joining.</summary>
    private static bool HeldBack(Message m, byte origin, byte[] payload)
    {
        if (_join == JoinState.Idle && !InHostsWorld) return true;
        if (_join == JoinState.Requested) return true;            // already in the host's snapshot
        if (_join is JoinState.Receiving or JoinState.Loading)    // newer than the snapshot: replay after loading
        {
            if (m.Joining == Joining.Hold) _buffered.Add((origin, payload));
            return true;
        }
        return false;
    }

    private static void ApplyJoinEvent(byte origin, Ev kind, BinaryReader r, byte[] payload)
    {
        switch (kind)
        {
            case Ev.WorldRequest:
                if (_net!.Peers.TryGetValue(origin, out var peer))
                {
                    peer.AsksWorld = true;
                    peer.HasWorld = peer.SharesLoot = false; // it left the one it had
                    if (WorldReady()) ReleaseHeldBy(id => id == origin);
                    // A copied QCMP folder has the same id: while both are here, the second one gets an inventory of its own.
                    var pid = Chat.Trim(r.ReadString(), 64).TrimStart(TokenMark);
                    // One that has gone quiet is this player's own connection from before a crash: it only ends after Net.TimeoutMs.
                    // shortcut: a copy that freezes for 5 s just then counts as gone, until ids are tied to a PC.
                    foreach (var old in PeersWho(p => p.Id != origin && p.Away && p.PlayerId == pid)) _net.Drop(old.Id); // its place isn't needed any more
                    bool taken = _net.Peers.Values.Any(p => p.Id != origin && NowMs - p.LastHeardMs < 5000 && p.PlayerId == pid);
                    peer.PlayerId = taken ? $"{pid}-{origin}" : pid;
                    Log.Info($"join: player {origin} wants the world");
                }
                break;
            case Ev.WorldSnapshot:
                if (_join != JoinState.Requested) return;
                _join = JoinState.Receiving;
                _incoming = new MemoryStream();
                JoinStatus = "receiving";
                break;
            case Ev.WorldPad:
                break;
            case Ev.WorldChunk:
                if (_join != JoinState.Receiving || _incoming == null) return;
                int off = r.ReadInt32();
                // They come in order. Seeking to any other place would allocate everything up to it; leaving the chunk
                // out makes WorldDone find the file corrupt.
                if (off != _incoming.Length || off + payload.Length > MaxWorldBytes) return;
                _incoming.Write(payload, 5, payload.Length - 5);
                WorldBytesReceived = _incoming.Length;
                break;
            case Ev.WorldDone:
            {
                if (_join != JoinState.Receiving || _incoming == null) return;
                int size = r.ReadInt32();
                uint hash = r.ReadUInt32();
                var data = _incoming.ToArray();
                _incoming = null;
                if (data.Length != size || Fnv(data) != hash)
                {
                    Log.Warn($"join: world file corrupt ({data.Length}/{size} bytes); asking again");
                    RequestWorld();
                    return;
                }
                byte[] world;
                try { world = Decompress(data); }
                catch (Exception e)
                {
                    Log.Error("join: unpacking the world", e);
                    RequestWorld();
                    return;
                }
                Log.Info($"join: world received, {data.Length} bytes ({world.Length} unpacked)");
                if (WorldCheck.Problem(world) is { } problem)
                {
                    Log.Warn($"join: the host's world is refused: {problem}");
                    Forget(When.JoinGivenUp);
                    JoinStatus = "refused"; // not asked for again
                    return;
                }
                try { LoadReceivedWorld(world); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Log.Error("join: writing the world", e);
                    Session.LastError = Trf($"The host's world can't be saved on this PC ({Session.Why(e)}) Trying again...");
                    _buffered.Clear();
                    _join = JoinState.Requested; // asks again in 15 s
                    _joinRequestMs = NowMs;
                }
                break;
            }
        }
    }

    private static void LoadReceivedWorld(byte[] data)
    {
        var path = Mod.WorldSavePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Copy(path, path + ".before-join", overwrite: true);
        ForgetOldShares(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        var save = Il2Cpp.Invoke(_gameGetSave, 0);
        byte yes = 1;
        Il2Cpp.Invoke(_saveTryReadWorld, save, (nint)(&yes)); // requireExisting: the file was just written
        Il2Cpp.Invoke(_saveSetHasSavedWorld, save, (nint)(&yes));
        _join = JoinState.Loading;
        _continueAtFrame = Unity.FrameCount + 30; // let the async read finish
        JoinStatus = "loading";
        Log.Info($"join: wrote {data.Length} byte world to {path}");
    }

    public static void WriteJoin(Utf8JsonWriter w)
    {
        w.WriteStartObject("join");
        w.WriteString("status", JoinStatus);
        w.WriteNumber("bytes", WorldBytesReceived);
        w.WriteNumber("buffered", _buffered.Count);
        w.WriteNumber("worlds_sent", WorldsSent);
        if (_net?.Transport is UdpTransport udp)
        {
            var (refused, lost) = udp.SimCounts;
            w.WriteNumber("sim_refused", refused);
            w.WriteNumber("sim_lost", lost);
        }
        w.WriteEndObject();
    }
}
