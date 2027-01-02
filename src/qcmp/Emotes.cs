using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Emotes and interactions in the game (EmoteNode.cs has the rules): the wheel, opened with emote_key and used with the
/// mouse, or with a controller (EmoteWheel.cs draws it), who the player is looking at, and the lines on screen. The window's
/// messages come from Chat.cs, which also keeps the game's input off while the wheel is open. Main thread, except Key and Mouse.
/// </summary>
internal static unsafe class Emotes
{
    private const float Reach = 2.5f, HostReach = 4f; // the host sees the others a little late
    private const int NoteMs = 2500;

    private sealed class Game : IEmoteGame
    {
        public long NowMs => Environment.TickCount64;
        public bool IsHost => _net is { IsHost: true };
        public byte MyId => _net?.MyId ?? 0;
        public IEnumerable<byte> Others => _net == null ? [] : _net.Peers.Keys;

        public object? Link(byte player)
        {
            if (_net is not { Connected: true } net) return null;
            if (!net.IsHost) return (net, net.Reconnects);
            return player == 0 ? net : net.Peers.TryGetValue(player, out var p) ? p.Link : null;
        }

        public void Send(byte player, byte[] payload)
        {
            if (_net is not { } net) return;
            if (net.IsHost) net.SendEventTo(player, payload); else net.SendEvent(payload);
        }

        public bool InWorld(byte player) => Position(player) != null;
        public bool Near(byte a, byte b) => Position(a) is { } p && Position(b) is { } q && p.DistanceTo(q) <= HostReach;

        public bool Enabled => Tweaks.EmotesOn;
        public bool Ready => Sync.InventoryReady();
        public string PlayerKey => Sync.PlayerKey;
        public int[] Take(int n) => Sync.TakeCarrots(n);
        public int Put(int[] fields) => Sync.PutCarrots(fields);
        public int[] Undo(int[] fields) => Sync.UndoCarrots(fields);
        public void Commit() => Sync.CommitInventory();

        public void Show(byte player, byte emote) => Emotes.Show(player, emote);
        public void Played(byte player, byte emote, byte other) => Mods.EmotePlayed(player, emote, other);

        public string Name(byte player)
        {
            var name = _net != null && _net.Peers.TryGetValue(player, out var p) ? Chat.Clean(p.Name) : "";
            return name.Length == 0 ? Trf($"Player {player}") : name.Length <= 32 ? name : name[..32];
        }

        public void Say(string text) { Chat.Notice(text); Flash(text); }
        public void Flash(string text) { _note = text; _noteUntilMs = NowMs + NoteMs; }
    }

    public static readonly EmoteNode Node = new(new Game());

    private static Net? _net;
    private static long _nextTickMs;
    private static Vec3? _loopAt;
    private static string _note = "";
    private static long _noteUntilMs;
    private static readonly Dictionary<int, int> _shown = new(); // for the tests: the last emote of each player

    public static void Start(Net net) => _net = net;

    public static void Stop()
    {
        foreach (var id in _shown.Keys) ModSounds.Emote(id, Emote.None);
        Node.Stop();
        _net = null;
    }

    /// <summary>Every frame of a session.</summary>
    public static void Tick()
    {
        var net = _net;
        if (net == null) return;
        if (Node.Looping.ContainsKey(net.MyId) && Mod.LocalLook() is var (pos, _))
        {
            if (_loopAt is { } at && at.DistanceTo(pos) > 0.25f) { Node.Do(Emote.None); _loopAt = pos; }
            _loopAt ??= pos;
        }
        else _loopAt = null;
        int picked = _picked;
        _picked = 0;
        if (picked == Accept) Node.Accept();
        else if (picked != 0) Choose((byte)picked);
        if (Environment.TickCount64 < _nextTickMs) return;
        _nextTickMs = Environment.TickCount64 + 100;
        Node.Tick();
    }

    /// <summary>A player starts (or, with 0, ends) an emote. Id 12 is the one being patted.</summary>
    public static void Show(int playerId, byte id)
    {
        _shown[playerId] = id;
        if (playerId == _net?.MyId && id is not (Emote.None or Emote.Patted)) Sync.TallyEmote();
        Mod.PlayEmote((byte)playerId, id);
        ModSounds.Emote(playerId, id);
        Log.Info($"emotes: player {playerId} plays {id}");
    }

    public static Vec3? Position(byte player)
    {
        if (_net == null) return null;
        if (player == _net.MyId) return Mod.LocalLook()?.pos;
        return _net.Peers.TryGetValue(player, out var p) && p.HasState && (p.Last.Flags & 1) != 0 ? p.Last.Pos : null;
    }

    /// <summary>Where a player in the world stands and looks: any other one, or this one, also without a session (id 0).</summary>
    public static (Vec3 At, float Yaw)? Place(int id)
    {
        if (id == (_net?.MyId ?? 0)) return Mod.LocalLook();
        return id is >= 0 and < 255 && Position((byte)id) is { } at ? (at, _net!.Peers[(byte)id].Last.Yaw) : null;
    }

    /// <summary>The player in front of this one, close enough to touch.</summary>
    public static byte? InFront()
    {
        if (_net == null || Mod.LocalLook() is not var (pos, yaw)) return null;
        var (sin, cos) = MathF.SinCos(yaw * MathF.PI / 180f);
        byte? best = null;
        float bestCos = 0.8f; // about 37 degrees to either side
        foreach (var id in _net.Peers.Keys)
        {
            if (Position(id) is not { } p || p.DistanceTo(pos) > Reach) continue;
            float dx = p.X - pos.X, dz = p.Z - pos.Z, d = MathF.Sqrt(dx * dx + dz * dz);
            float c = d < 0.01f ? 1 : (dx * sin + dz * cos) / d;
            if (c > bestCos) { bestCos = c; best = id; }
        }
        return best;
    }

    // ---------------------------------------------------------------- the wheel

    /// <summary>The game's own, in the order of the wheel: clockwise from the top. Those of the mods come after them.</summary>
    public static readonly (byte Emote, string Name)[] Wheel =
    [
        (Emote.Wave, "Wave"), (Emote.ThumbsUp, "Thumbs up"), (Emote.Clap, "Clap"), (Emote.Laugh, "Laugh"), (Emote.Dance, "Dance"), (Emote.Sit, "Sit"), (Emote.Sad, "Sad"),
        (Emote.Give, "Give carrots"), (Emote.Hug, "Hug"), (Emote.Pat, "Pat"), (Emote.HighFive, "High five"),
        (Emote.Point, "Point here"), // a controller has no button left for it
    ];

    /// <summary>The wheel makes as many pages as it takes. One with few emotes still has a few slices, for its looks.</summary>
    public const int PerPage = 12;
    private const int Fewest = 6;
    private static volatile byte[] _all = [];
    private static volatile int _page;
    public static int Page => _page;
    public static int Pages => Math.Max(1, (_all.Length + PerPage - 1) / PerPage);
    public static ReadOnlySpan<byte> OnPage => _all.AsSpan().Slice(Math.Min(_page * PerPage, _all.Length)) is var rest && rest.Length > PerPage ? rest[..PerPage] : rest;
    public static int Slices => Math.Max(OnPage.Length, Fewest);

    /// <summary>All emotes there are to choose from.</summary>
    public static byte[] Choices() => [.. Wheel.Select(w => w.Emote).Where(e => e != Emote.Point), .. ModEmotes.Ids];

    /// <summary>It takes another player who stands in front of this one.</summary>
    public static bool WithOther(byte emote) => emote != Emote.Point && !Emote.Alone(emote);

    /// <summary>In the player's language, without any tags.</summary>
    public static string NameOf(byte emote) => ModEmotes.Get(emote) is { } mod ? Menu.Plain(mod.Name) : Tr(Wheel.First(w => w.Emote == emote).Name);

    private static void Turn(int by)
    {
        (_page, _point) = ((_page + by + Pages) % Pages, -1);
        _testPoint = -1;
    }

    private const int VK_ESCAPE = 0x1B, VK_PRIOR = 0x21, VK_NEXT = 0x22, VK_LEFT = 0x25, VK_RIGHT = 0x27, Accept = -1, Empty = -2;
    private const uint WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_CHAR = 0x102, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105,
        WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205, WM_MOUSEWHEEL = 0x20A;

    /// <summary>emote_key in qcmp.ini, as a virtual-key code (Config.KeyOf).</summary>
    public static int OpenKey = 'B';
    public static bool WheelOpen => _open;
    /// <summary>The slice the mouse or the stick points at, or below 0: in the middle, or on a slice without an emote.</summary>
    public static int Pointed => _point;
    private static volatile bool _open, _free, _held, _cursorFree;
    private static bool _onlyPoint; // emotes are off: a controller's button then points at a place, right away
    private static volatile int _picked, _point = -1;
    private static long _openedMs;
    private static int _rolled; // of the mouse wheel: some send less than a step at a time
    private static int _testPoint = -1;

    /// <summary>Every frame, from Chat.Tick: whether the player is walking around in a game with others, with no menu,
    /// chat line or other screen open. If not, the wheel closes.</summary>
    public static void SetFree(bool free)
    {
        _free = free && Tweaks.EmotesOn;
        _onlyPoint = free && !Tweaks.EmotesOn;
        if (!_free) _open = false;
    }

    /// <summary>The player went to another window: keys that are down now are let go there, and nobody tells this one.</summary>
    public static void LostFocus() { _held = false; _open = false; }

    /// <summary>A key message of the game window. True when it's ours (the game doesn't see it).</summary>
    public static bool Key(uint msg, int key)
    {
        if (Listening)
        {
            if (msg == WM_KEYDOWN)
            {
                if (key == VK_ESCAPE) _listening = false; else _taken = key;
                Chat.SwallowUntilUp(key);
            }
            return msg is WM_KEYDOWN or WM_KEYUP or WM_CHAR;
        }
        if (msg == WM_KEYUP && key == OpenKey)
        {
            // Held down, it chooses when it's let go; after a short press the wheel stays open for a click.
            if (_open && _held && Environment.TickCount64 - _openedMs > PadWheel.HoldMs) Pick();
            _held = false;
        }
        if (!_open)
        {
            if (msg != WM_KEYDOWN || key != OpenKey || !_free || _held) return false;
            _held = true; // the key repeats while it's down
            if (Node.Question != null) { _picked = Accept; return true; }
            OpenWheel(byPad: false);
            return true;
        }
        if (msg == WM_KEYDOWN && (key == OpenKey && !_held || key == VK_ESCAPE))
        {
            _open = false;
            Chat.SwallowUntilUp(key);
        }
        else if (msg == WM_KEYDOWN && key is VK_LEFT or VK_PRIOR) Turn(-1);
        else if (msg == WM_KEYDOWN && key is VK_RIGHT or VK_NEXT) Turn(1);
        return msg is WM_KEYDOWN or WM_KEYUP or WM_CHAR || (msg is WM_SYSKEYDOWN or WM_SYSKEYUP && key != 0x73); // let Alt+F4 through
    }

    /// <summary>A mouse message of the game window. True when it's ours. Letting go is what counts: the game's input comes
    /// back when the wheel closes, and a button still down would be a click in the game.</summary>
    public static bool Mouse(uint msg, int wParam)
    {
        if (Listening && _forPoint && PingMark.Pressed(msg, wParam) is (var button, true)) { _taken = button; return false; }
        if (!_open || msg is < WM_LBUTTONDOWN or > WM_MOUSEWHEEL) return false;
        if (msg == WM_LBUTTONUP && _point >= 0) Pick();
        else if (msg == WM_LBUTTONUP && _point == -1) Turn(1);
        else if (msg == WM_MOUSEWHEEL)
        {
            _rolled += wParam >> 16; // 120 a step, above 0 away from the player
            if (Math.Abs(_rolled) >= 120) { Turn(_rolled > 0 ? -1 : 1); _rolled = 0; }
        }
        else if (msg == WM_RBUTTONUP) _open = false;
        return true;
    }

    private static void OpenWheel(bool byPad)
    {
        _all = [.. Wheel.Select(w => w.Emote).Where(e => e != Emote.Point || !Groups.Pings.Off), .. ModEmotes.Ids];
        (_page, _point, _rolled, _openedMs, _byPad) = (0, -1, 0, Environment.TickCount64, byPad);
        _open = true;
    }

    private static void Pick()
    {
        int point = _point;
        if (point >= 0 && point < OnPage.Length) _picked = OnPage[point];
        _open = false;
    }

    private static void Choose(byte emote)
    {
        if (emote == Emote.Point) Pings.Point();
        else if (Emote.Alone(emote)) Node.Do(emote);
        else if (InFront() is byte other) Node.Do(emote, other);
        else { _note = Tr("Nobody is in front of you."); _noteUntilMs = Environment.TickCount64 + NoteMs; }
    }

    /// <summary>emote_button in qcmp.ini: which of Config.EmoteButtons opens the wheel, below 0 for none.</summary>
    public static int OpenButton;
    private static volatile bool _byPad; // the wheel was opened with the controller, and is used with it
    private static readonly PadWheel PadKeys = new();
    private static (string Choose, string Before, string Next) _padNames;
    private static bool _padBroken;

    /// <summary>Every frame, after SetFree. A controller sends the window no messages, so it is asked, but only while the wheel can be
    /// opened or was opened with it. typing: in the chat or a box. The game gets nothing of the controller then either, and B is Esc:
    /// without it, somebody with only a controller would be stuck.</summary>
    public static void PadTick(bool typing)
    {
        bool mine = _open && _byPad, off = typing || Controller.GameIsOff;
        if (_padBroken || !off && (OpenButton < 0 || !mine && (_open || !(_free || _onlyPoint)))) { PadKeys.Forget(); return; }
        try
        {
            long now = Environment.TickCount64;
            nint pad = Controller.Current();
            if (pad == 0) // none there, or it was unplugged
            {
                PadKeys.Forget();
                if (mine) _open = false;
                Controller.GameBack();
                return;
            }
            var down = Controller.Down(pad, OpenButton, all: mine || off);
            var act = PadKeys.Step(mine || typing, down, now);
            if (typing)
            {
                if (act == PadWheel.Act.Close && (down & PadWheel.Keys.Close) != 0) Chat.Close();
                Controller.KeepGameOff();
                return;
            }
            switch (act)
            {
                case PadWheel.Act.Open when _onlyPoint: Pings.Point(); break;
                case PadWheel.Act.Open when _free && Controller.PlayerWalks():
                    if (Node.Question != null) _picked = Accept;
                    else { _padNames = Controller.Names(pad); OpenWheel(byPad: true); }
                    break;
                case PadWheel.Act.Choose when _point >= 0: Pick(); break;
                case PadWheel.Act.LetGo: Pick(); break;
                case PadWheel.Act.Close: _open = false; break;
                case PadWheel.Act.Before: Turn(-1); break;
                case PadWheel.Act.Next: Turn(1); break;
            }
            if (!(_open && _byPad) && !off) return;
            var (x, y) = Controller.Stick(pad);
            bool open = _open && _byPad;
            if (!open && PadKeys.Done(down, x, y, now)) { Controller.GameBack(); return; }
            Controller.KeepGameOff(); // also until the button that closed it is let go: a menu that changes meanwhile switches the game's on again
            if (open && PadWheel.Slice(x, y, Slices) is int slice) _point = slice < OnPage.Length ? slice : Empty;
        }
        catch (Exception e)
        {
            _padBroken = true;
            Log.Error("the emote wheel with a controller (left out; the keyboard still works)", e);
            if (_byPad) _open = false;
            try { Controller.GameBack(); } catch { }
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref Point p);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out Rect r);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();

    /// <summary>Every frame: the mouse pointer is free while the wheel is open, and says which slice is meant (with a controller, the
    /// stick does). playing: no menu is up, which would want the pointer for itself.</summary>
    public static void PointTick(nint window, bool playing)
    {
        bool open = _open && !_byPad;
        if (open != _cursorFree)
        {
            _cursorFree = open;
            _testPoint = -1;
            int locked = open ? 0 : 1;
            byte visible = open ? (byte)1 : (byte)0;
            var cursor = Il2Cpp.Class("UnityEngine.CoreModule", "UnityEngine", "Cursor");
            if (playing) { Il2Cpp.Invoke(Il2Cpp.Method(cursor, "set_lockState", 1), 0, (nint)(&locked)); Il2Cpp.Invoke(Il2Cpp.Method(cursor, "set_visible", 1), 0, (nint)(&visible)); }
            if (open && GetForegroundWindow() == window && Centre(window) is var (x, y, _)) SetCursorPos(x, y);
        }
        if (!open) return;
        if (_testPoint != -1) _point = _testPoint;
        else if (GetForegroundWindow() == window && GetCursorPos(out var p) && Centre(window) is var (x, y, height))
        {
            float dx = p.X - x, dy = y - p.Y;
            int slice = PadWheel.At(dx, dy, Slices);
            _point = MathF.Sqrt(dx * dx + dy * dy) < 0.07f * height ? -1 : slice < OnPage.Length ? slice : Empty;
        }
        else _point = -1;
    }

    /// <summary>In Windows' pixels: the game can draw at another resolution than its window's.</summary>
    private static (int X, int Y, int Height) Centre(nint window)
    {
        GetClientRect(window, out var r);
        var p = new Point { X = r.Right / 2, Y = r.Bottom / 2 };
        ClientToScreen(window, ref p);
        return (p.X, p.Y, r.Bottom);
    }

    /// <summary>What it says in the middle of the wheel.</summary>
    public static string WheelText()
    {
        string page = Pages == 1 ? "" : $"\n<size=75%>{Trf($"Page {_page + 1} of {Pages}")}</size>";
        int point = _point;
        if (point < 0 || point >= OnPage.Length)
        {
            string how = _byPad ? Trf($"Point with a stick\nand press {_padNames.Choose}") : Tr("Point at one\nand click");
            string turn = _byPad ? Trf($"{_padNames.Before} and {_padNames.Next}: other pages") : Tr("Mouse wheel: next page");
            return $"<b>{Tr("Emotes")}</b>\n<size=75%>{how}</size>{page}" + (page.Length > 0 ? $"\n<size=75%>{turn}</size>" : "");
        }
        byte emote = OnPage[point];
        string hint = ModEmotes.Get(emote)?.Text("hint") is { Length: > 0 } own ? $"\n<size=75%>{Menu.Plain(own)}</size>" : "";
        string with = !WithOther(emote) ? "" : InFront() is not byte id ? Tr("Stand in front of another player")
            : emote == Emote.Give ? Trf($"up to {EmoteNode.GiftSize} to {Menu.Plain(Node.NameOf(id))}") : Trf($"with {Menu.Plain(Node.NameOf(id))}");
        return $"<b>{NameOf(emote)}</b>{hint}{(with.Length > 0 ? $"\n<size=75%>{with}</size>" : "")}{page}";
    }

    /// <summary>What the box above the middle of the screen says ("" = no box). Player names in it can't hold tags.</summary>
    public static string BoxText()
    {
        if (_open) return "";
        if (_free && Node.Question is var (from, emote, _))
        {
            string name = Menu.Plain(Node.NameOf(from)), key = $"<b>{OpenName()}</b>";
            if (ModEmotes.Get(emote) is { } mod)
            {
                string question = mod.Text("question") is { Length: > 0 } own ? Menu.Plain(own).Replace("{0}", name) : $"{name}: {NameOf(emote)}";
                return Trf($"{question}: press {key}");
            }
            return emote == Emote.Hug ? Trf($"{name} wants to hug: press {key}") : Trf($"{name} wants to high five: press {key}");
        }
        return Environment.TickCount64 < _noteUntilMs ? Menu.Plain(_note) : "";
    }

    /// <summary>The key or the button that opens the wheel, for what the player used last.</summary>
    private static string OpenName() => !_padBroken && OpenButton >= 0 && Controller.InUse() ? Controller.OpenerName(Controller.Current(), OpenButton) : Config.KeyName(OpenKey);

    // ---------------------------------------------------------------- changing its key, in Settings

    private static volatile bool _listening, _forPoint; // _forPoint: it is the key to point at a place that gets changed (Pings.cs)
    private static volatile int _taken;
    private static long _listenUntilMs, _refusedUntilMs;

    /// <summary>The next key pressed becomes the wheel's, or the one to point with; not for long, as the game gets no input meanwhile.</summary>
    public static bool Listening => _listening && Environment.TickCount64 < _listenUntilMs;

    public static void Listen(bool point)
    {
        _forPoint = point;
        (_taken, _refusedUntilMs, _listenUntilMs) = (0, 0, Environment.TickCount64 + 10000);
        _listening = true;
    }

    public static void StopListening() => _listening = false;

    /// <summary>Takes the key that was pressed, if it can be one: one that Config knows, and that neither the game nor our other one uses.</summary>
    public static void TakeKey()
    {
        int key = _taken;
        if (key == 0) return;
        _taken = 0;
        _listening = false;
        string name = Config.KeyName(key), setting = _forPoint ? "ping_key" : "emote_key";
        if (key == (_forPoint ? OpenKey : Pings.PointKey) || Config.KeyOf(name) == key && GameKeys().Contains(PlaceOf(key))
            || (_forPoint ? Config.PointKeyOf(name) : Config.KeyOf(name)) != key) { _refusedUntilMs = Environment.TickCount64 + NoteMs; return; }
        if (_forPoint) Pings.PointKey = key; else OpenKey = key;
        Tweaks.Save([(setting, name)]);
        Log.Info($"{setting} is now {name}");
    }

    public static string KeyText(bool point)
    {
        if (_forPoint == point && Listening) return Tr("Press a key");
        return _forPoint == point && Environment.TickCount64 < _refusedUntilMs ? Tr("Not that one") : Config.KeyShown(point ? Pings.PointKey : OpenKey);
    }

    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint type);

    /// <summary>The game goes by where a key is, and calls it what it is on an American keyboard.</summary>
    private static string PlaceOf(int key)
    {
        int at = (int)MapVirtualKeyW((uint)key, 0);
        foreach (var (first, row) in new[] { (0x02, "1234567890"), (0x10, "qwertyuiop"), (0x1E, "asdfghjkl"), (0x2C, "zxcvbnm") })
            if (at >= first && at < first + row.Length) return row[at - first].ToString();
        return Config.KeyName(key).ToLowerInvariant();
    }

    // ---------------------------------------------------------------- control port

    public static bool HandleCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        switch (cmd)
        {
            case "emote":
                // {"cmd":"emote","id":9,"target":1}: as if chosen on the wheel; without a target, who is in front.
                Node.Do(req.GetProperty("id").GetByte(), req.TryGetProperty("target", out var t) ? t.GetByte() : InFront() ?? Emote.Nobody);
                break;
            case "emote_accept":
                w.WriteBoolean("accepted", Node.Accept());
                break;
            case "emote_key":
                // {"cmd":"emote_key","vk":66}: a key pressed and let go, as the window would send it. "away": true: not let go
                // here, since the player switched to another window meanwhile.
                Chat.KeyForTest(req.GetProperty("vk").GetInt32(), req.TryGetProperty("away", out var away) && away.GetBoolean());
                break;
            case "emote_point":
                // {"cmd":"emote_point","slot":3,"click":true}: the mouse on that slice of the open wheel, and a click.
                int slot = req.GetProperty("slot").GetInt32();
                _testPoint = _point = slot < OnPage.Length ? slot : Empty;
                if (req.TryGetProperty("click", out var click) && click.GetBoolean()) Mouse(WM_LBUTTONUP, 0);
                break;
            case "emote_listen":
                // Opens Settings' Controls tab and presses the button there; emote_key is then the key.
                Menu.PressKeyButton(point: false);
                break;
            case "emote_bindings":
                // The keys the game itself uses, from its input actions: emote_key must not be one of them. "pad": the same for a
                // controller and emote_button, as "map/button", since the game's menus use nearly all of them.
                w.WriteStartArray("keys");
                foreach (var k in GameKeys()) w.WriteStringValue(k);
                w.WriteEndArray();
                w.WriteStartArray("pad");
                foreach (var b in GameButtons()) w.WriteStringValue(b);
                w.WriteEndArray();
                return true;
            case "emote_state":
                break;
            default:
                return false;
        }
        w.WriteString("key", Config.KeyName(OpenKey));
        w.WriteNumber("vk", OpenKey);
        w.WriteString("key_text", KeyText(point: false));
        w.WriteString("wheel_text", _open ? WheelText() : "");
        w.WriteNumber("page", _page);
        w.WriteNumber("pages", Pages);
        w.WriteStartArray("on_page");
        if (_open) foreach (var id in OnPage) w.WriteStringValue(id == Emote.Point ? "point" : Emote.KeyOf(id));
        w.WriteEndArray();
        w.WriteStartObject("mod_emotes");
        foreach (var id in ModEmotes.Ids) w.WriteNumber(Emote.KeyOf(id), id);
        w.WriteEndObject();
        ModSounds.WriteState(w);
        w.WriteBoolean("free", _free);
        w.WriteBoolean("open", _open);
        w.WriteBoolean("by_pad", _open && _byPad);
        w.WriteNumber("point", _point);
        w.WriteString("button", OpenButton < 0 ? Config.NoButton : Config.EmoteButtons[OpenButton]);
        w.WriteString("open_name", OpenName());
        w.WriteBoolean("actions_off", Controller.GameIsOff);
        w.WriteBoolean("walks", Controller.PlayerWalks());
        w.WriteBoolean("ready", Node.Known);
        w.WriteString("text", BoxText());
        w.WriteNumber("in_front", InFront() ?? -1);
        w.WriteNumber("asked_by", Node.Question?.from ?? -1);
        w.WriteNumber("open_gifts", Node.Gifts.Count);
        w.WriteNumber("deals", Node.Deals.Count);
        w.WriteBoolean("room", Sync.InventoryReady() && Sync.HasRoom());
        w.WriteStartObject("looping");
        foreach (var (id, e) in Node.Looping) w.WriteNumber(id.ToString(), e);
        w.WriteEndObject();
        w.WriteStartObject("shown");
        foreach (var (id, e) in _shown) w.WriteNumber(id.ToString(), e);
        w.WriteEndObject();
        return true;
    }

    /// <summary>The game's input actions, as JSON.</summary>
    private static IEnumerable<string> GameActions()
    {
        var asset = Il2Cpp.Class("Unity.InputSystem", "UnityEngine.InputSystem", "InputActionAsset");
        var toJson = Il2Cpp.Method(asset, "ToJson", 0);
        return Probe.AllLoaded(asset).Select(a => Il2Cpp.ReadString(Il2Cpp.Invoke(toJson, a)) ?? "");
    }

    private static SortedSet<string> GameButtons()
    {
        var found = new SortedSet<string>();
        foreach (var json in GameActions().Where(j => j.Length > 0))
        {
            using var asset = JsonDocument.Parse(json);
            foreach (var map in asset.RootElement.GetProperty("maps").EnumerateArray())
                foreach (var binding in map.GetProperty("bindings").EnumerateArray())
                    if (binding.GetProperty("path").GetString() is { } path && path.Contains("Gamepad") && path.IndexOf('/') is > 0 and var at)
                        found.Add($"{map.GetProperty("name").GetString()}{path[at..]}");
        }
        return found;
    }

    private static List<string> GameKeys()
    {
        const string path = "<Keyboard>/";
        var keys = new SortedSet<string>();
        foreach (var json in GameActions())
        {
            for (int i = 0; (i = json.IndexOf(path, i, StringComparison.Ordinal)) >= 0;)
            {
                i += path.Length;
                keys.Add(json[i..json.IndexOf('"', i)].ToLowerInvariant());
            }
        }
        return keys.ToList();
    }
}
