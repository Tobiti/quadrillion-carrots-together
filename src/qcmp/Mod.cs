using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

public static unsafe class Mod
{
    private static Config _cfg = new();
    private static Net? _net => Session.Net;
    private static string _modDir = "";
    private static Control? _control;
    private static bool _ready;
    private static int _lastTickFrame = -1;
    private static float _lastSend;
    private static float _lastTime;
    private static string _scene = "";
    private static int _sceneCheckFrame;

    // PlayerCharacter
    private static nint _playerUpdateOrig, _eventSystemUpdateOrig;
    private static nint _playerHandle; // gchandle to the live PlayerCharacter
    private static int _yawOffset, _pitchOffset;
    private static nint _playerTeleport, _playerIsSitting;

    private static readonly Dictionary<byte, RemoteAvatar> Avatars = new();

    /// <summary>This mod's release version (the VERSION file, built into the dll).</summary>
    public static readonly string Version = System.Reflection.CustomAttributeExtensions
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(Mod).Assembly)?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    /// <summary>Where this mod is on GitHub: OWNER/NAME, from the REPOSITORY file.</summary>
    private static readonly string Repository = Resource("REPOSITORY").Trim();
    private static string Resource(string name)
    {
        using var r = new StreamReader(typeof(Mod).Assembly.GetManifestResourceStream(name)!);
        return r.ReadToEnd();
    }
    /// <summary>Where players get it. The original's setup brings the original's version, and the two don't play together.</summary>
    public static string Home => "github.com/" + Repository;
    /// <summary>For players with another version of the mod: theirs says that they need this one, and maybe nothing else. It cuts
    /// this off after 32 characters.</summary>
    public static string VersionAndHome => $"{Version} (github.com/{Repository.Split('/')[0]})";

    public static bool AutoJoin { get => _cfg.AutoJoin; set => _cfg.AutoJoin = value; }
    public static string PlayerName => _cfg.Name;
    /// <summary>A copy of the game that only runs for a test.</summary>
    public static bool ForTests => _cfg.SaveDirSet;
    /// <summary>The QCMP folder in the game's.</summary>
    public static string Folder => _modDir;
    /// <summary>Where this player's own multiplayer files live (player id, inventory copies): the configured save
    /// folder (tests give each copy its own), else the QCMP folder. Never the game's own save folder.</summary>
    public static string PlayerDataDir => _cfg.SaveDir.Length > 0 ? _cfg.SaveDir : _modDir;
    /// <summary>The game's world save file (after our save-folder redirect).</summary>
    public static string WorldSavePath => Path.GetFullPath(Path.Combine(
        Session.SaveRedirect.Length > 0 ? Session.SaveRedirect : _persistentPath, "Game", "World.bin"));

    [UnmanagedCallersOnly(EntryPoint = "qcmp_init")]
    public static int Init(HostApi* api, char* dir)
    {
        try
        {
            var modDir = new string(dir);
            _modDir = modDir;
            _cfg = Config.Load(modDir);
            Log.Init(modDir, _cfg.Tag);
            if (UpdateSettings(Path.Combine(modDir, "qcmp.ini"))) _cfg = Config.Load(modDir);
            foreach (var own in new[] { _cfg.Name, _cfg.HostAddress, _cfg.SaveDir }) Log.Private(own);
            Log.Info($"QCMP {Version} starting (protocol {Net.ProtocolVersion}), {_cfg}");
            if (_cfg.Warning.Length > 0) Log.Warn(_cfg.Warning);
            (Net.TimeoutMs, Net.HoldMs) = (_cfg.TimeoutSec * 1000, _cfg.HoldSec * 1000);
            if (api->Version < 2) throw new InvalidOperationException("version.dll is older than qcmp.dll: install the mod again");
            Hooks.Api = *api;
            Saves.InitGuard(_cfg);
            var t = new Thread(Boot) { IsBackground = true, Name = "qcmp-boot" };
            t.Start();
            return 0;
        }
        catch (Exception e)
        {
            try
            {
                if (Log.FileName.Length == 0) Log.Init(_modDir, _cfg.Tag); // the settings couldn't be read
                Log.Error("init", e);
            }
            catch { }
            TellNotStarted(NormalSaves());
            return 1;
        }
    }

    private static bool UpdateSettings(string ini)
    {
        try { return OldFiles.Settings(ini, Resource("qcmp.ini")); }
        catch (Exception e) { Log.Error("the settings stay as they are", e); return false; }
    }

    /// <summary>The game runs without us: nothing sends its saves elsewhere, so it must be able to write them where it always does.
    /// Not with save_dir set: that is there to keep a copy of the game away from the player's own. False if they may still be guarded.</summary>
    private static bool NormalSaves()
    {
        if (_cfg.SaveDirSet) return false;
        if (_cfg.SaveDir.Length == 0 || Hooks.Api.Version == 0) return true; // they never were
        try { Saves.Guard("", false); return true; }
        catch (Exception e) { Log.Error("save guard", e); return false; }
    }

    /// <summary>Without this, the player only wonders where Multiplayer is. gone: nothing of the mod is left in the game.</summary>
    private static void TellNotStarted(bool gone)
    {
        var log = Log.FileName.Length > 0 ? Log.FileName : Path.Combine(_modDir, "boot.log");
        Tell(() => gone
            ? Trf($"The multiplayer mod didn't start. The game runs normally without it, and your saves are fine.\n\nThe log says why:\n{log}")
            : Trf($"The multiplayer mod didn't start properly and couldn't be turned off either. Please quit the game and start it again.\n\nThe log says why:\n{log}"));
    }

    /// <summary>A message in the language of Windows: the game's isn't known yet.</summary>
    private static void Tell(Func<string> text, Action? ifYes = null)
    {
        // In the tests nobody clicks it away (the variable: also when it was the settings that couldn't be read), and with
        // role = off nobody waits for Multiplayer.
        if (_cfg.SaveDirSet || _cfg.Role == "off" || Environment.GetEnvironmentVariable("QCMP_SAVE_DIR") is { Length: > 0 }) return;
        try
        {
            Lang.UseWindows();
            Notice.Show(text(), ifYes);
        }
        catch (Exception e) { Log.Error("notice", e); }
    }

    /// <summary>The Multiplayer screen with its "Update now" isn't there in a build that the mod isn't for. But the setup is that installed the mod.</summary>
    private static void TellUpdated()
    {
        var setup = Path.Combine(_modDir, Releases.SetupName);
        bool there = File.Exists(setup); // not if the mod was unpacked by hand
        Tell(() => Tr("Quadrillion Carrots was updated, and this version of the multiplayer mod is for another version of the game.\n\nThe game runs without the mod until you install a newer version of it.")
                + "\n\n" + (there ? Tr("Look for a newer version now?") : Trf($"You get it with the newest QCMP-Setup.exe from {Home}.")),
            there ? () => Updates.StartWithWindows(setup) : null);
    }

    /// <summary>The start failed. Half a mod is worse than none: without the hooks of the saves, a client would take its own
    /// world for the host's, and the guard wouldn't let it save. So the game runs without us.</summary>
    private static void StandAside()
    {
        if (_cfg.SaveDirSet) { Hooks.GoLive(); return; } // whatever there is of the redirect, and the guard stays
        bool off = Hooks.AllOff();
        TellNotStarted(off && NormalSaves());
        if (!off) return;
        try { _net?.Dispose(); }
        catch (Exception e) { Log.Error("session", e); }
        Log.Info("the game runs without the mod");
    }

    private static nint _runtimeInvokeOrig;
    private static int _mainInitState; // 0 = waiting, 1 = done

    /// <summary>
    /// Background thread: wait for GameAssembly.dll, then hook il2cpp_runtime_invoke. Unity's first
    /// runtime_invoke happens on the main thread after il2cpp_init has fully finished, which is where we
    /// do the real setup (no racing the runtime's initialization, no foreign thread attach needed).
    /// </summary>
    private static void Boot()
    {
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!Il2Cpp.TryBind()) Thread.Sleep(1);
            Log.Info($"GameAssembly.dll loaded after {sw.ElapsedMilliseconds} ms");
            uint build = Il2Cpp.BuildStamp;
            if (Names.Load() is var made && made != build)
            {
                // The scrambled names may stand for anything else now, also in what writes the saves: touch nothing.
                Log.Error($"this is another build of the game ({build:x8}) than the one this version of the mod is for ({made:x8}): the mod stays off");
                NormalSaves();
                TellUpdated();
                return;
            }
            if (Il2Cpp.IsInitialized) Log.Warn("il2cpp already initialized when we got here (late attach)");
            Hooks.InstallAt(Il2Cpp.RuntimeInvokeExport,
                (nint)(delegate* unmanaged<nint, nint, void**, nint*, nint>)&RuntimeInvokeHook, "il2cpp_runtime_invoke",
                orig => { _runtimeInvokeOrig = orig; Il2Cpp.UseRuntimeInvoke(orig); });
        }
        catch (Exception e)
        {
            Log.Error("boot failed", e);
            TellNotStarted(NormalSaves());
        }
    }

    [UnmanagedCallersOnly]
    private static nint RuntimeInvokeHook(nint method, nint obj, void** args, nint* exc)
    {
        if (_mainInitState == 0)
        {
            _mainInitState = 1;
            MainThreadInit();
        }
        return ((delegate* unmanaged<nint, nint, void**, nint*, nint>)_runtimeInvokeOrig)(method, obj, args, exc);
    }

    private static void MainThreadInit()
    {
        try
        {
            Log.Info("first il2cpp_runtime_invoke: initializing on main thread");
            Hooks.Collect();
            Il2Cpp.LoadImages();
            Log.Info($"{Il2Cpp.ImageNames.Count()} assemblies loaded");

            Il2Cpp.CheckLayout();
            Unity.Init();

            var player = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "PlayerCharacter");
            _yawOffset = Il2Cpp.FieldOffset(player, "_yaw");
            _pitchOffset = Il2Cpp.FieldOffset(player, "_pitch");
            _playerTeleport = Il2Cpp.Method(player, "Teleport", 1);
            _playerIsSitting = Il2Cpp.Method(player, "get_IsSitting", 0);

            _playerUpdateOrig = Hooks.Install(Il2Cpp.Method(player, "Update", 0),
                (nint)(delegate* unmanaged<nint, nint, void>)&PlayerUpdateHook, "PlayerCharacter.Update");
            var eventSystem = Il2Cpp.Class("UnityEngine.UI", "UnityEngine.EventSystems", "EventSystem");
            _eventSystemUpdateOrig = Hooks.Install(Il2Cpp.Method(eventSystem, "Update", 0),
                (nint)(delegate* unmanaged<nint, nint, void>)&EventSystemUpdateHook, "EventSystem.Update");

            // Saves can be redirected at any time (a client plays in a copy of the host's world), so always hook.
            _persistentPath = Unity.PersistentDataPath;
            if (_cfg.Role == "off") Session.InitSavesOnly(_cfg); else Session.SetSavesFrom(_cfg);
            Saves.InitHooks();
            var storage = Il2Cpp.Class("TryMyGames.Platform", "TryMyGames.Platform", "DefaultStorageModule");
            _getSystemPathOrig = Hooks.Install(Il2Cpp.Method(storage, "GetSystemPath", 1),
                (nint)(delegate* unmanaged<nint, nint, nint, nint>)&GetSystemPathHook, "DefaultStorageModule.GetSystemPath");

            Sync.Init();

            if (_cfg.ControlPort > 0) _control = new Control(_cfg.ControlPort, HandleCommand);
            if (_cfg.SkipIntro) Groups.Start(Groups.Intro, Intro.Init);
            if (_cfg.Role != "off")
            {
                Tweaks.Init(_cfg, Path.Combine(_modDir, "qcmp.ini"));
                Wardrobe.Init(_cfg);
                Emotes.OpenKey = _cfg.EmoteKey;
                Emotes.OpenButton = _cfg.EmoteButton;
                Pings.PointKey = _cfg.PingKey;
                Session.Init(_cfg, _modDir);
                // Quitting from the game's menu: say goodbye so the others don't wait for a timeout.
                Groups.Start(Groups.Goodbye, () => _quitOrig = Hooks.Install(Il2Cpp.Method(Il2Cpp.Class("UnityEngine.CoreModule", "UnityEngine", "Application"), "Quit", 0),
                    (nint)(delegate* unmanaged<nint, void>)&QuitHook, "Application.Quit"));
                if (Session.SaveRedirect.Length > 0) Log.Info($"saves redirected: {_persistentPath} -> {Session.SaveRedirect}");
                Updates.Init(Repository, Version, Path.GetDirectoryName(_modDir)!);
                if (Session.SteamMode) Menu.Init(); else Groups.Start(Groups.Menu, Menu.Init);
                if (!Groups.Start(Groups.OwnBody, OwnBody.Init)) Tweaks.Problem[Option.OwnBody] = Groups.OwnBody.Problem;
                Groups.Start(Groups.Map, MapMarks.Init);
                Groups.Start(Groups.Pings, Pings.Init);
                Groups.Start(Groups.ToolEffects, ToolEffects.Init);
            }
            else Session.InitSavesOnly(_cfg);
            if (!Hooks.GoLive()) throw new InvalidOperationException("not all hooks went live");
            Mods.UseContent = files => { ModSounds.Reset(); return Content.Use(files); };
            if (_cfg.Role != "off") Mods.LoadEnabled(_modDir); // before the first Hello, which says which mods run
            _ready = true;
            Log.Info("boot complete");
        }
        catch (Exception e)
        {
            Log.Error("boot failed", e);
            StandAside();
        }
    }

    private static nint _quitOrig;

    [UnmanagedCallersOnly]
    private static void QuitHook(nint method)
    {
        try { if (Session.Net != null || Session.Lobby != 0) Session.Leave(); }
        catch (Exception e) { LogOnce("quit hook", e); }
        ((delegate* unmanaged<nint, void>)_quitOrig)(method);
    }

    private static nint _getSystemPathOrig;
    private static string _persistentPath = "";

    /// <summary>StoragePath is a 48-byte struct, so it arrives as a pointer.</summary>
    [UnmanagedCallersOnly]
    private static nint GetSystemPathHook(nint self, nint storagePath, nint method)
    {
        var result = ((delegate* unmanaged<nint, nint, nint, nint>)_getSystemPathOrig)(self, storagePath, method);
        try
        {
            var dir = Session.SaveRedirect;
            var path = dir.Length > 0 ? Il2Cpp.ReadString(result) : null;
            if (path != null && Saves.Map(path) is var redirected && redirected != path)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(redirected)!);
                if (Logged.Add("save path " + path)) Log.Info($"save path {path} -> {redirected}");
                return Il2Cpp.NewString(redirected);
            }
        }
        catch (Exception e) { LogOnce("GetSystemPath hook", e); }
        return result;
    }

    [UnmanagedCallersOnly]
    private static void PlayerUpdateHook(nint self, nint method)
    {
        ((delegate* unmanaged<nint, nint, void>)_playerUpdateOrig)(self, method);
        try
        {
            if (Il2Cpp.Target(_playerHandle) != self)
            {
                Il2Cpp.Free(_playerHandle);
                _playerHandle = Il2Cpp.Pin(self);
                Log.Info($"tracking PlayerCharacter 0x{self:X}");
            }
            Tick();
        }
        catch (Exception e) { LogOnce("player hook", e); }
    }

    [UnmanagedCallersOnly]
    private static void EventSystemUpdateHook(nint self, nint method)
    {
        ((delegate* unmanaged<nint, nint, void>)_eventSystemUpdateOrig)(self, method);
        try { Tick(); }
        catch (Exception e) { LogOnce("eventsystem hook", e); }
    }

    private static readonly HashSet<string> Logged = new();
    internal static void LogOnce(string where, Exception e)
    {
        if (Logged.Add(where + e.Message)) Log.Error(where, e);
    }

    /// <summary>Once per frame on the main thread.</summary>
    private static void Tick()
    {
        if (!_ready) return;
        int frame = Unity.FrameCount;
        if (frame == _lastTickFrame) return;
        _lastTickFrame = frame;
        float now = Unity.RealTime;
        float dt = Math.Clamp(now - _lastTime, 0f, 0.25f);
        _lastTime = now;

        if (frame - _sceneCheckFrame > 30 || _scene.Length == 0)
        {
            _sceneCheckFrame = frame;
            var s = Unity.ActiveSceneName();
            if (s != _scene) { Log.Info($"scene: '{_scene}' -> '{s}'"); _scene = s; }
        }

        if (_cfg.WindowWidth > 0 && frame % 60 == 0 && (Unity.ScreenWidth != _cfg.WindowWidth || Unity.ScreenHeight != _cfg.WindowHeight))
        {
            Log.Info($"forcing window {_cfg.WindowWidth}x{_cfg.WindowHeight} (was {Unity.ScreenWidth}x{Unity.ScreenHeight})");
            Unity.SetWindowed(_cfg.WindowWidth, _cfg.WindowHeight);
        }

        Mods.Locked = _scene != "Menu" || Session.Net is { } n && (n.IsHost ? n.Peers.Count > 0 : n.Connected);
        Pad.Tick();
        _control?.Pump();
        long start = System.Diagnostics.Stopwatch.GetTimestamp(), t = start;
        Mods.Tick();
        Content.Tick();
        ModSounds.Tick();
        if (_cfg.Role != "off")
        {
            Session.Tick(_scene);
            Menu.Tick(_scene, frame);
            Menu.PreviewTick();
            Menu.ChatTick();
            Contest.Tick();
        }
        t = Cost.Lap(Cost.Part.Menu, t);

        if (_net != null)
        {
            using var sends = _net.Frame();
            Sync.InventoryTick(InGameplay);
            _net.Pump();
            t = Cost.Lap(Cost.Part.Net, t);
            var player = LivePlayer();
            if (now - _lastSend >= 1f / _cfg.SendRateHz)
            {
                _lastSend = now;
                if (player != 0)
                    {
                    var (flags, tool) = LocalFlags(player);
                    if (!Sync.InHostsWorld) flags &= (byte)~StateFlags.InGame; // walking in another world
                    _net.SendLocalState(PlayerPosition(player), *(float*)(player + _yawOffset), *(float*)(player + _pitchOffset), flags, tool, ToolEffects.Work());
                }
                else
                    _net.SendLocalState(default, 0, 0, 0);
            }
            UpdateAvatars(dt);
            t = Cost.Lap(Cost.Part.Players, t);
            Sync.JoinTick(_scene, player != 0);
            Emotes.Tick();
            Sync.TallyTick();
            Pings.Tick();
            if (player != 0) Sync.MoversTick(dt);
            Cost.Lap(Cost.Part.World, t);
        }
        else
        {
            // The session ended: nobody else is here any more.
            ToolEffects.Clear();
            foreach (var av in Avatars.Values) av.Destroy();
            Avatars.Clear();
        }
        Cost.Lap(Cost.Part.All, start);
    }

    [Flags]
    public enum StateFlags : byte { InGame = 1, Crouched = 2, Sprinting = 4, UsingTool = 8, Airborne = 16 }

    private static nint _isCrouched, _isSprinting, _isGrounded, _toolSelectorClass, _selectorSelected, _toolType, _toolHarvesting;
    private static nint _selectorHandle;
    private static int _toolStartedOff, _toolInputOff;
    private static nint _refGetAction, _actionIsPressed;

    /// <summary>Movement and tool state the remote avatar animates from.</summary>
    public static (byte flags, byte tool) LocalFlags(nint player)
    {
        var f = StateFlags.InGame;
        byte tool = 255;
        try
        {
            if (_isCrouched == 0)
            {
                var character = Il2Cpp.Class("ECM2", "ECM2", "Character");
                _isCrouched = Il2Cpp.Method(character, "IsCrouched", 0);
                _isGrounded = Il2Cpp.Method(character, "IsGrounded", 0);
                _isSprinting = Il2Cpp.Method(Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "PlayerCharacter"), "IsSprinting", 0);
                _toolSelectorClass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "ToolSelector");
                _selectorSelected = Il2Cpp.Method(_toolSelectorClass, "get_Selected", 0);
                var toolClass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "Tool");
                _toolType = Il2Cpp.Method(toolClass, "get_Type", 0);
                _toolHarvesting = Il2Cpp.Method(toolClass, "get_IsHarvesting", 0);
                _toolStartedOff = Il2Cpp.FieldOffset(toolClass, "_isStarted");
                _toolInputOff = Il2Cpp.FieldOffset(toolClass, "_inputAction");
                _refGetAction = Il2Cpp.Method(Il2Cpp.Class("Unity.InputSystem", "UnityEngine.InputSystem", "InputActionReference"), "get_action", 0);
                _actionIsPressed = Il2Cpp.Method(Il2Cpp.Class("Unity.InputSystem", "UnityEngine.InputSystem", "InputAction"), "IsPressed", 0);
            }
            if (Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(Il2Cpp.Virtual(player, _isCrouched), player)) != 0) f |= StateFlags.Crouched;
            if (Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_isSprinting, player)) != 0) f |= StateFlags.Sprinting;
            if (Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_isGrounded, player)) == 0) f |= StateFlags.Airborne;
            var sel = Il2Cpp.Target(_selectorHandle);
            if (!Unity.Alive(sel))
            {
                Il2Cpp.Free(_selectorHandle);
                sel = Unity.FindAny(_toolSelectorClass);
                _selectorHandle = sel != 0 ? Il2Cpp.Pin(sel) : 0;
            }
            var t = sel != 0 ? Il2Cpp.Invoke(_selectorSelected, sel) : 0;
            if (t != 0)
            {
                tool = (byte)Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_toolType, t));
                // _isStarted: the use button is held (OnStart..OnStop); IsHarvesting: pulling a carrot.
                // ...or the tool's use button is held (bare hands only start once they reach a carrot).
                bool pressed = false;
                var aref = *(nint*)(t + _toolInputOff);
                var action = aref != 0 ? Il2Cpp.Invoke(_refGetAction, aref) : 0;
                if (action != 0) pressed = Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_actionIsPressed, action)) != 0;
                if (pressed || *(byte*)(t + _toolStartedOff) != 0 || Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_toolHarvesting, t)) != 0)
                    f |= StateFlags.UsingTool;
            }
        }
        catch (Exception e) { LogOnce("local flags", e); }
        if (Sync.CarryingPropeller()) tool = Sync.ToolPropeller; // others see it in our hands
        return ((byte)f, tool);
    }

    /// <summary>The player is walking around in a world (not in a menu or loading).</summary>
    public static bool InGameplay => LivePlayer() != 0;

    public static string Scene => _scene;
    public static float Yaw(nint player) => *(float*)(player + _yawOffset);

    /// <summary>The ToolSelector and the tool in hand, 0 if there is none. After LocalFlags.</summary>
    public static (nint selector, nint tool) SelectedTool() =>
        Il2Cpp.Target(_selectorHandle) is var s && Unity.Alive(s) ? (s, Il2Cpp.Invoke(_selectorSelected, s)) : (0, 0);

    public static nint LivePlayer()
    {
        var p = Il2Cpp.Target(_playerHandle);
        return Unity.Alive(p) ? p : 0;
    }

    /// <summary>
    /// A joining client spawns where the host stood when it saved; step 1.5 m to the side so the two players
    /// aren't inside each other.
    /// </summary>
    public static void StepAside()
    {
        var p = LivePlayer();
        if (p == 0) return;
        var pos = PlayerPosition(p);
        float yaw = *(float*)(p + _yawOffset) * MathF.PI / 180f;
        var v = new Vec3(pos.X + MathF.Cos(yaw) * 1.5f, pos.Y + 0.3f, pos.Z - MathF.Sin(yaw) * 1.5f);
        Il2Cpp.Invoke(_playerTeleport, p, (nint)(&v));
    }

    /// <summary>Where the player stands and which way they look (degrees), or null outside the world.</summary>
    public static (Vec3 pos, float yaw)? LocalLook() => LivePlayer() is var p && p != 0 ? (PlayerPosition(p), *(float*)(p + _yawOffset)) : null;

    private static Vec3 PlayerPosition(nint player) => Unity.GetPosition(Unity.ComponentTransform(player));

    private static void UpdateAvatars(float dt)
    {
        var net = _net!;
        var local = LivePlayer();
        bool inGame = local != 0;
        var camera = inGame ? Unity.Find(Unity.ComponentTransform(local), "Body/PlayerCamera") : 0;
        ToolEffects.Tick(net, local, dt);
        // Remove avatars of departed players.
        foreach (var id in Avatars.Keys.Where(id => !net.Peers.ContainsKey(id)).ToList())
        {
            Avatars[id].Destroy();
            Avatars.Remove(id);
        }
        foreach (var peer in net.Peers.Values)
        {
            bool show = inGame && peer is { HasState: true, Look: not null } && (peer.Last.Flags & 1) != 0;
            Avatars.TryGetValue(peer.Id, out var av);
            if (av != null && !av.Alive)
            {
                // Scene change destroyed it.
                av.Destroy();
                Avatars.Remove(peer.Id);
                av = null;
            }
            if (!show)
            {
                if (av != null) { av.Destroy(); Avatars.Remove(peer.Id); }
                continue;
            }
            if (av == null)
            {
                av = RemoteAvatar.Create(peer.Id, peer.Look!.Value);
                Avatars[peer.Id] = av;
                if (Emotes.Node.Looping.TryGetValue(peer.Id, out var emote)) av.PlayEmote(emote); // still sitting or dancing
            }
            bool inside = PlayerPosition(local).DistanceTo(peer.Last.Pos) < 0.6f; // the body would fill the screen
            av.SetHidden(inside);
            ToolEffects.Show(peer.Id, av, inside, dt);
            if (inside) continue;
            if (Environment.TickCount64 - av.DressedMs > 250) av.SetLook(peer.Look!.Value); // repainting takes a moment: not at any rate a peer likes
            av.Update(peer.Last, dt, local);
            av.UpdateTag(peer.Name, camera);
        }
    }

    /// <summary>For mods: the figure of another player, or this player's own object; 0 if there is none now.</summary>
    public static nint PlayerObject(int id) => id == (_net?.MyId ?? 0) ? LivePlayer() is not 0 and var p ? Unity.ComponentGameObject(p) : 0
        : id is >= 0 and < 255 && Avatars.TryGetValue((byte)id, out var av) && av.Alive ? av.Object : 0;

    /// <summary>What another player's figure holds; 0 if it holds nothing, or isn't there.</summary>
    public static nint ToolObject(byte id) => Avatars.TryGetValue(id, out var av) && av.Alive ? av.ToolObject : 0;

    /// <summary>For tests: that isn't seen now, as it is in the air (Throws.cs) or they wave with that hand.</summary>
    public static bool HandEmpty(byte id) => Avatars.TryGetValue(id, out var av) && av.Alive && av.ToolHidden;

    public static void PlayEmote(byte player, byte emote)
    {
        if (player == _net?.MyId) OwnBody.PlayEmote(emote);
        else if (Avatars.TryGetValue(player, out var av) && av.Alive) av.PlayEmote(emote);
    }

    // ---------------- control commands (main thread) ----------------

    internal static void WritePlayer(Utf8JsonWriter w)
    {
        var p = LivePlayer();
        if (p == 0) { w.WriteNull("player"); return; }
        w.WriteStartObject("player");
        w.WriteVec("pos", PlayerPosition(p));
        w.WriteNumber("yaw", *(float*)(p + _yawOffset));
        w.WriteNumber("pitch", *(float*)(p + _pitchOffset));
        w.WriteBoolean("sitting", Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_playerIsSitting, p)) != 0);
        var going = Il2Cpp.UnboxValue<Vec3>(Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(p), "GetVelocity", 0), p));
        w.WriteNumber("speed", MathF.Sqrt(going.X * going.X + going.Z * going.Z));
        w.WriteNumber("max_speed", Il2Cpp.UnboxValue<float>(Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(p), "GetMaxSpeed", 0), p)));
        var (flags, tool) = LocalFlags(p);
        w.WriteNumber("flags", flags);
        w.WriteNumber("tool", tool);
        w.WriteEndObject();
    }

    private static bool HandleCommand(JsonElement req, Utf8JsonWriter w)
    {
        var cmd = req.GetProperty("cmd").GetString();
        switch (cmd)
        {
            case "state":
            {
                w.WriteString("version", Version);
                w.WriteNumber("frame", Unity.FrameCount);
                w.WriteNumber("time", Unity.RealTime);
                w.WriteString("scene", _scene);
                w.WriteBoolean("busy", _scene != Unity.ActiveSceneName() || Sync.Busy(_scene == "Menu"));
                WritePlayer(w);
                if (_net != null)
                {
                    w.WriteStartObject("net");
                    w.WriteString("role", _net.IsHost ? "host" : "client");
                    w.WriteBoolean("connected", _net.Connected);
                    w.WriteNumber("my_id", _net.MyId);
                    w.WriteString("look", Wardrobe.Text(Wardrobe.Own));
                    w.WriteNumber("packets_in", _net.PacketsIn);
                    w.WriteNumber("packets_out", _net.PacketsOut);
                    w.WriteNumber("bundles_in", _net.BundlesIn);
                    w.WriteNumber("bundles_out", _net.BundlesOut);
                    w.WriteBoolean("lost", _net.Lost);
                    w.WriteBoolean("away", _net.Away);
                    w.WriteBoolean("host_left", _net.HostLeft);
                    w.WriteNumber("reconnects", _net.Reconnects);
                    w.WriteNumber("long_breaks", _net.Breaks.Count);
                    w.WriteNumber("session", _net.IsHost ? _net.SessionId : _net.HostSession);
                    w.WriteString("host_version", _net.IsHost ? Version : _net.HostVersion);
                    w.WriteString("rejected_by", _net.RejectedBy);
                    w.WriteStartArray("peers");
                    foreach (var peer in _net.Peers.Values)
                    {
                        w.WriteStartObject();
                        w.WriteNumber("id", peer.Id);
                        w.WriteString("name", peer.Name);
                        if (peer.Version.Length > 0) w.WriteString("version", peer.Version);
                        w.WriteBoolean("has_state", peer.HasState);
                        w.WriteBoolean("away", peer.Away);
                        if (peer.Look is { } worn) w.WriteString("look", Wardrobe.Text(worn));
                        w.WriteBoolean("in_game", (peer.Last.Flags & 1) != 0);
                        w.WriteVec("pos", peer.Last.Pos);
                        w.WriteNumber("yaw", peer.Last.Yaw);
                        w.WriteNumber("flags", peer.Last.Flags);
                        w.WriteNumber("tool", peer.Last.Tool);
                        ToolEffects.WriteState(w, peer.Id);
                        if (Avatars.TryGetValue(peer.Id, out var av))
                        {
                            w.WriteVec("avatar_pos", av.Pos);
                            w.WriteString("pose", av.Pose);
                            w.WriteNumber("avatar_speed", Math.Round(av.Speed, 2));
                            w.WriteNumber("avatar_tool", av.Tool);
                            w.WriteNumber("tool_parts", av.ToolParts);
                            w.WriteBoolean("whirls", av.Whirls);
                            w.WriteNumber("whirl", av.WhirlParticles);
                            w.WriteString("name_tag", av.TagText);
                            w.WriteString("avatar_look", Wardrobe.Text(av.Look));
                        }
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    Sync.WriteJoin(w);
                    w.WriteEndObject();
                }
                OwnBody.WriteState(w);
                ToolEffects.WriteState(w);
                Tweaks.WriteState(w);
                w.WriteStartObject("off"); // parts of the mod that are missing, and why
                foreach (var g in Groups.All) if (g.Off) w.WriteString(g.Key, g.Problem);
                w.WriteEndObject();
                Mods.WriteState(w);
                Content.WriteState(w);
                if (LivePlayer() != 0) Sync.WriteState(w);
                if (_cfg.Role != "off") { Session.WriteState(w); Chat.WriteState(w); }
                return true;
            }
            case "heard": // which kinds of events and streams came from others since the game started, and how many
                foreach (var (what, kinds) in new[] { ("events", Net.EventsHeard), ("streams", Net.StreamsHeard) })
                {
                    w.WriteStartObject(what);
                    for (int kind = 0; kind < kinds.Length; kind++)
                        if (kinds[kind] > 0) w.WriteNumber(kind.ToString(), kinds[kind]);
                    w.WriteEndObject();
                }
                return true;
            case "teleport":
            {
                var p = LivePlayer();
                if (p == 0) { w.WriteString("error", "no player"); return false; }
                var v = req.GetProperty("pos").ReadVec();
                Il2Cpp.Invoke(_playerTeleport, p, (nint)(&v));
                w.WriteVec("pos", PlayerPosition(p));
                return true;
            }
            case "stand": // leave the chair, as with its key
            {
                var p = LivePlayer();
                var chair = p != 0 ? Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(p), "get_CurrentChair", 0), p) : 0;
                if (chair == 0) { w.WriteString("error", "not sitting"); return false; }
                Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(chair), "StandUp", 0), chair);
                return true;
            }
            case "call":
            {
                // {"cmd":"call","class":"QuadrillionCarrots.UI.MenuScreen","method":"OnNewGameButton","static":false}
                // Parameterless methods only; instance methods run on any live instance found in the scene.
                var klass = Il2Cpp.ClassByFullName(req.GetProperty("class").GetString()!,
                    req.TryGetProperty("assembly", out var asm) ? asm.GetString() : null);
                var method = Il2Cpp.Method(klass, req.GetProperty("method").GetString()!, 0);
                nint target = 0;
                if (!(req.TryGetProperty("static", out var st) && st.GetBoolean()))
                {
                    target = Unity.FindAny(klass);
                    if (target == 0) { w.WriteString("error", "no live instance"); return false; }
                }
                var result = Il2Cpp.Invoke(method, target);
                w.WriteString("result", result == 0 ? "null" : Il2Cpp.ClassName(Il2Cpp.ObjectClass(result)));
                return true;
            }
            case "look":
            {
                // {"cmd":"look","yaw":90,"pitch":30}: aim the first-person camera (pitch > 0 looks down).
                var p = LivePlayer();
                if (p == 0) { w.WriteString("error", "no player"); return false; }
                if (req.TryGetProperty("yaw", out var yaw)) *(float*)(p + _yawOffset) = yaw.GetSingle();
                if (req.TryGetProperty("pitch", out var pitch))
                {
                    var chair = Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(p), "get_CurrentChair", 0), p);
                    *(float*)(chair != 0 ? chair + Il2Cpp.FieldOffset(Il2Cpp.ObjectClass(chair), "_lookPitch") : p + _pitchOffset) = pitch.GetSingle();
                }
                return true;
            }
            case "pad":
                return Pad.HandleCommand(req, w);
            case "mp_press":
            {
                // {"cmd":"mp_press","label":"Host a game"}: press a Multiplayer panel button.
                var ok = Menu.Press(req.GetProperty("label").GetString()!);
                if (!ok) w.WriteString("error", "no such button");
                Session.WriteState(w);
                return ok;
            }
            case "update_test":
            {
                // {"cmd":"update_test","url":"http://127.0.0.1:1234/latest","folder":"..."}: "Update now" asks a server on this PC. Instead of
                // starting the setup, only its answer: the note is gone, and the game closes.
                var folder = req.GetProperty("folder").GetString()!;
                Updates.Test(req.GetProperty("url").GetString()!, folder, _ => File.Delete(Path.Combine(folder, Releases.HandoverNote)));
                return true;
            }
            case "mp_button":
            {
                // Where a panel button is on screen (client-area pixels, origin top-left), for real mouse clicks.
                Menu.Open();
                var c = Menu.ButtonCenter(req.GetProperty("label").GetString()!);
                if (c == null) { w.WriteString("error", "no such button"); return false; }
                w.WriteNumber("x", c.Value.x);
                w.WriteNumber("y", Unity.ScreenHeight - c.Value.y);
                return true;
            }
            case "equip":
            {
                // {"cmd":"equip","tool":1}: unlock (if needed) and select a tool by ToolType.
                var p = LivePlayer();
                if (p == 0) { w.WriteString("error", "no player"); return false; }
                LocalFlags(p); // initialises the ToolSelector lookups
                int type = req.GetProperty("tool").GetInt32();
                var sel = Unity.GetComponent(Unity.ComponentGameObject(p), _toolSelectorClass);
                int unlockType = type;
                Il2Cpp.Invoke(Il2Cpp.Method(_toolSelectorClass, "Unlock", 1), sel, (nint)(&unlockType));
                var tool = Il2Cpp.ListItems(Il2Cpp.Invoke(Il2Cpp.Method(_toolSelectorClass, "get_All", 0), sel))
                    .FirstOrDefault(t => Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_toolType, t)) == type);
                if (tool == 0) { w.WriteString("error", $"no tool {type}"); return false; }
                var ok = Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(Il2Cpp.Method(_toolSelectorClass, "TryEquip", 1), sel, tool)) != 0;
                w.WriteBoolean("equipped", ok);
                return true;
            }
            case "wear": // {"cmd":"wear","look":"4 0 0 0 0 0"}: as if chosen on the Character tab
                if (Wardrobe.Parse(req.GetProperty("look").GetString()!) is not { } look) { w.WriteString("error", "not a look"); return false; }
                Wardrobe.Wear(look);
                return true;
            case "content_sound":
                return Content.WriteSound(req.GetProperty("name").GetString()!, w);
            case "content_pixels":
                Content.WritePixels(req.GetProperty("name").GetString()!, req.TryGetProperty("limit", out var limit) ? limit.GetInt32() : -1, w);
                return true;
            case "content_names":
                Content.WriteNames(w);
                return true;
            case "tweaks":
                return Tweaks.HandleCommand(req, w);
            case "map":
                return MapMarks.HandleCommand(req, w);
            case "cost":
                Cost.Write(w);
                return true;
            case "locale": // {"cmd":"locale","code":"ja"}: the game's language, as its own Settings change it
                Menu.SetLocale(req.GetProperty("code").GetString()!);
                return true;
            case "glyphs": // {"cmd":"glyphs","text":"..."}: which of these letters the game's font hasn't got
                w.WriteString("missing", Menu.MissingLetters(req.GetProperty("text").GetString()!));
                return true;
            case "quit":
                Unity.Quit();
                return true;
            default:
                if (_cfg.Role != "off" && (Session.HandleCommand(cmd!, req, w) || Chat.HandleCommand(cmd!, req, w) || Emotes.HandleCommand(cmd!, req, w) || Contest.HandleCommand(cmd!, req, w) || Pings.HandleCommand(cmd!, req, w))) return true;
                if (Probe.Handle(cmd!, req, w, LivePlayer())) return true;
                return Sync.HandleCommand(cmd!, req, w);
        }
    }
}
