using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Text chat between the players. Enter opens a line at the bottom left, Enter sends it, Esc cancels. Messages go as
/// a reliable event (the host relays them); the game also writes who joined and left. Typing goes through our own
/// hook on the game window's messages (WM_CHAR), and the game's keyboard and mouse are switched off while the line is
/// open so typing doesn't walk the player around. Nothing here may take the game down: any failure turns chat off.
/// </summary>
internal static unsafe class Chat
{
    public const int MaxLength = 200;
    private const int MaxLines = 60;

    /// <summary>A chat line; Id is the sender's player id (their colour), unused for game notices.</summary>
    public sealed record Line(string Who, string Text, long AtMs, bool System, byte Id = 0);

    public static readonly List<Line> Lines = new();
    /// <summary>Bumped on every change, so the UI knows when to redraw.</summary>
    public static int Revision;

    private static long NowMs => Environment.TickCount64;

    // ---------------------------------------------------------------- messages

    /// <summary>Sends a line to everyone and shows it here. False when there's nobody to send to or nothing to send.</summary>
    public static bool Send(string text)
    {
        text = Clean(text);
        var net = Session.Net;
        if (text.Length == 0 || net == null || !net.Connected || !Tweaks.ChatOn) return false;
        if (Mods.ChatTaken(net.MyId, text)) return true;
        var ms = new MemoryStream(text.Length * 2 + 32);
        using (var w = new BinaryWriter(ms, Encoding.UTF8))
        {
            w.Write((byte)Ev.Chat);
            w.Write(text);
        }
        net.SendEvent(ms.ToArray());
        Add(net.MyName, text, false, net.MyId);
        Log.Info($"chat: {net.MyName}: {text}");
        return true;
    }

    /// <summary>A chat event from another player (the host has already passed it on to the others).</summary>
    public static void Receive(byte origin, BinaryReader r)
    {
        var who = Session.Net is { } net && net.Peers.TryGetValue(origin, out var peer) ? peer.Name : origin == 0 ? Session.HostName : "";
        var text = Clean(r.ReadString());
        if (text.Length == 0) return;
        if (who.Length == 0) who = Trf($"Player {origin}");
        if (Mods.ChatTaken(origin, text)) return;
        Add(who, text, false, origin);
        Log.Info($"chat: {who}: {text}");
    }

    public static void Notice(string text)
    {
        Add("", text, true);
        Log.Info($"chat: * {text}");
    }

    private static void Add(string who, string text, bool system, byte id = 0)
    {
        if (!Tweaks.ChatOn) return;
        Lines.Add(new Line(who, text, NowMs, system, id));
        if (Lines.Count > MaxLines) Lines.RemoveRange(0, Lines.Count - MaxLines);
        Revision++;
    }

    /// <summary>One line of plain text: no control characters, line breaks or marks that turn the direction of what follows,
    /// at most MaxLength characters.</summary>
    public static string Clean(string s)
    {
        var sb = new StringBuilder(Math.Min(s.Length, MaxLength));
        foreach (var ch in s)
        {
            if (sb.Length >= MaxLength) break;
            if (ch is '\u200E' or '\u200F' or '\u061C' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')) continue;
            sb.Append(char.IsControl(ch) || ch is '\u2028' or '\u2029' ? ' ' : ch);
        }
        return sb.ToString().Trim();
    }

    public static string Trim(string s, int max) => s.Length <= max ? s : s[..max];

    // ---------------------------------------------------------------- who joined and left

    private static Net? _watched;
    private static readonly Dictionary<byte, string> _known = new();
    private static readonly HashSet<byte> _away = new(); // of those: no connection just now
    private static bool _wasConnected, _hinted;

    /// <summary>Every frame: turns changes in the player list into chat lines.</summary>
    public static void WatchPlayers()
    {
        var net = Session.Net;
        if (net != _watched)
        {
            _watched = net;
            _known.Clear();
            _away.Clear();
            _wasConnected = false;
            _hinted = false;
            if (net == null) { Close(); return; }
        }
        if (net == null) return;
        if (!net.InTouch)
        {
            // Keep the list as it was: when we're back, only real changes are news.
            if (_wasConnected && !net.IsHost)
                Notice(net.HostLeft ? Tr("The host left the game.") : Tr("Lost the connection to the host. Reconnecting..."));
            _wasConnected = false;
            return;
        }
        bool first = !_wasConnected && _known.Count == 0;
        if (!_wasConnected && !first) Notice(Tr("Connected to the host again."));
        _wasConnected = true;
        foreach (var p in net.Peers.Values)
        {
            if (p.Name.Length == 0) continue; // the name comes a moment after the player
            if (_known.TryGetValue(p.Id, out var name) && name == p.Name) continue;
            bool isNew = !_known.ContainsKey(p.Id);
            _known[p.Id] = p.Name;
            if (isNew && !first) Notice(Trf($"{p.Name} joined the game."));
        }
        foreach (var (id, name) in _known)
            if (net.Peers.TryGetValue(id, out var p) && (p.Away ? _away.Add(id) : _away.Remove(id)))
                Notice(p.Away ? Trf($"{name} has lost the connection. If it comes back soon, they play on.") : Trf($"{name} is back."));
        foreach (var id in _known.Keys.Where(id => !net.Peers.ContainsKey(id)).ToList())
        {
            Notice(Trf($"{_known[id]} left the game."));
            _known.Remove(id);
            _away.Remove(id);
        }
    }

    // ---------------------------------------------------------------- typing

    /// <summary>The chat line is open for typing.</summary>
    public static bool IsOpen => _open && !_field;
    public static string Draft => _draft;

    // The Multiplayer panel's boxes for an address and for a password use the same typing: the game's input is off while
    // one is open, Enter hands the text to FieldDone, Esc cancels.
    public enum Box { Address, Password }
    public static bool FieldOpen => _open && _field;
    /// <summary>Which box is open, or was the last one.</summary>
    public static Box Field { get; private set; }
    public static bool Typing(Box box) => FieldOpen && Field == box;
    public static volatile string? FieldDone;
    private static volatile bool _field, _fieldFresh;
    public const int FieldMax = 64;

    public static void OpenField(Box box, string initial)
    {
        if (_open) Close();
        Field = box;
        _draft = initial.Length <= FieldMax ? initial : "";
        _field = true;
        _fieldFresh = _draft.Length > 0; // what was there before: typing replaces it, as if it were selected
        _open = true;
        Revision++;
    }

    /// <summary>A friend can type any password the host may have. The host's own is written to qcmp.ini, where # and ; can start
    /// a comment.</summary>
    private static bool FieldChar(char c) => Field == Box.Password ? !char.IsControl(c) && (c is not ('#' or ';') || Session.Net is { IsHost: false })
        : char.IsAsciiLetterOrDigit(c) || c is '.' or ':' or '-' or '[' or ']';

    private static volatile bool _open, _canOpen, _walking; // _walking: also without a session
    private static string _draft = "";
    private static int _closeOnKeyUp;    // the Enter/Esc that closed the line: swallow its key-up too
    private static bool _devicesOff;
    private static bool _broken;
    private static nint _hwnd, _origProc;

    private static nint _keyboardCurrent, _mouseCurrent, _cursorLockState;

    /// <summary>Every frame, main thread: hooks the window once, keeps the game's input off while typing.</summary>
    public static void Tick(bool panelOpen)
    {
        if (_broken)
        {
            // Broken while typing (in the window's messages): nobody else would give the game its keyboard and mouse back.
            try { if (_devicesOff) SetGameInput(true); Controller.GameBack(); }
            catch (Exception e) { Log.Error("chat: game input", e); }
            return;
        }
        try
        {
            if (_hwnd == 0) Hook();
            WatchPlayers();
            SendPending();
            var net = Session.Net;
            bool inWorld = net != null && Mod.InGameplay && !panelOpen && !Menu.ChatBroken; // no typing, no wheel that nobody can see
            bool free = inWorld && net!.Connected && (CursorLocked() || Emotes.WheelOpen);
            _canOpen = free && Tweaks.ChatOn;
            Emotes.SetFree(free && !_open);
            Pings.SetFree(free && !_open && !Emotes.WheelOpen);
            Emotes.PadTick(typing: _open);
            Emotes.PointTick(_hwnd, Mod.InGameplay && !panelOpen); // also when the session has just ended
            _walking = Mod.InGameplay && !panelOpen && !_open && CursorLocked();
            if (_canOpen && !_hinted) { _hinted = true; Notice(Tr("Press Enter to chat.")); }
            if (_open && !_field && !inWorld) Close(); // left the world, or a menu came up
            if (_open && _field && !panelOpen) Close(); // the panel went away under the address box
            // Input comes back once the Enter/Esc that closed the line is up again: the Input System reads the
            // keyboard's state when it's switched on, and a held Esc would open the pause menu.
            bool off = _open || Emotes.WheelOpen || Emotes.Listening || (_closeOnKeyUp != 0 && (GetAsyncKeyState(_closeOnKeyUp) & 0x8000) != 0);
            if (off != _devicesOff) SetGameInput(!off);
        }
        catch (Exception e)
        {
            _broken = true;
            Log.Error("chat input (typing disabled)", e);
            try { _open = false; Emotes.SetFree(false); Pings.SetFree(false); Controller.GameBack(); if (_devicesOff) SetGameInput(true); } catch { }
        }
    }

    public static void Open()
    {
        if (_open) return;
        _draft = "";
        _open = true;
        Revision++;
    }

    public static void Close()
    {
        if (!_open) return;
        _open = false;
        _field = false;
        _draft = "";
        Revision++;
    }

    private static bool CursorLocked()
    {
        if (_cursorLockState == 0)
            _cursorLockState = Il2Cpp.Method(Il2Cpp.Class("UnityEngine.CoreModule", "UnityEngine", "Cursor"), "get_lockState", 0);
        return Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_cursorLockState, 0)) == 1; // CursorLockMode.Locked: in gameplay
    }

    /// <summary>The game reads the keyboard and mouse through the Input System: switch both devices off while typing.</summary>
    private static void SetGameInput(bool on)
    {
        if (_keyboardCurrent == 0)
        {
            const string asm = "Unity.InputSystem", ns = "UnityEngine.InputSystem";
            _keyboardCurrent = Il2Cpp.Method(Il2Cpp.Class(asm, ns, "Keyboard"), "get_current", 0);
            _mouseCurrent = Il2Cpp.Method(Il2Cpp.Class(asm, ns, "Mouse"), "get_current", 0);
        }
        _devicesOff = !on;
        foreach (var current in new[] { _keyboardCurrent, _mouseCurrent })
        {
            var device = Il2Cpp.Invoke(current, 0);
            if (device != 0) Unity.SetInputDevice(device, on);
        }
        Log.Info(on ? "chat: game input back on" : "chat: game input off");
    }

    // ---------------------------------------------------------------- the game window's messages

    private const int GWLP_WNDPROC = -4;
    private const uint WM_KILLFOCUS = 0x08, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_CHAR = 0x102, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private const int VK_RETURN = 0x0D, VK_ESCAPE = 0x1B;

    [DllImport("user32.dll")] private static extern bool EnumWindows(delegate* unmanaged<nint, nint, int> cb, nint lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint hwnd, char* name, int max);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] private static extern nint CallWindowProcW(nint proc, nint hwnd, uint msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint mem);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint mem);

    private static nint _found;

    private static void Hook()
    {
        _found = 0;
        EnumWindows(&FindGameWindow, 0);
        if (_found == 0) return; // not up yet: try again next frame
        _hwnd = _found;
        _origProc = SetWindowLongPtrW(_hwnd, GWLP_WNDPROC, (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WndProc);
        if (_origProc == 0) throw new InvalidOperationException($"SetWindowLongPtr failed ({Marshal.GetLastPInvokeError()})");
        Log.Info($"chat: listening to the game window 0x{_hwnd:X} (Enter to chat)");
    }

    [UnmanagedCallersOnly]
    private static int FindGameWindow(nint hwnd, nint _)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid != (uint)Environment.ProcessId || !IsWindowVisible(hwnd)) return 1;
        var buf = stackalloc char[64];
        int n = GetClassNameW(hwnd, buf, 64);
        if (new string(buf, 0, n) != "UnityWndClass") return 1;
        _found = hwnd;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (!_broken && Handle(msg, (int)wParam)) return 0;
        }
        catch (Exception e)
        {
            _broken = true;
            _open = false;
            Emotes.SetFree(false);
            Pings.SetFree(false);
            try { Log.Error("chat window hook (typing disabled)", e); } catch { }
        }
        return CallWindowProcW(_origProc, hwnd, msg, wParam, lParam);
    }

    /// <summary>True when the message is ours (the game doesn't see it).</summary>
    private static bool Handle(uint msg, int key)
    {
        if (msg == WM_KILLFOCUS) { Emotes.LostFocus(); Pings.LostFocus(); _closeOnKeyUp = 0; return false; }
        if (!_open)
        {
            if (_closeOnKeyUp != 0 && msg == WM_KEYUP && key == _closeOnKeyUp) { _closeOnKeyUp = 0; return true; }
            if (key != _closeOnKeyUp && Emotes.Key(msg, key) || Emotes.Mouse(msg, key) || Pings.Key(msg, key)) return true;
            if (msg == WM_KEYDOWN && key == VK_RETURN && _canOpen) { Open(); return true; }
            if (msg is WM_KEYDOWN or WM_KEYUP) Mods.Key(key, msg == WM_KEYDOWN, _walking);
            if (msg == WM_CHAR && _closeOnKeyUp != 0) return true; // the Enter/Esc that closed it, as a character
            return false;
        }
        switch (msg)
        {
            case WM_KEYDOWN:
            case WM_SYSKEYDOWN when key != 0x73: // let Alt+F4 through
                if (key == VK_RETURN || key == VK_ESCAPE)
                {
                    if (key == VK_RETURN) { if (_field) FieldDone = _draft; else Pending = _draft; }
                    _closeOnKeyUp = key;
                    Close();
                }
                return true;
            case WM_KEYUP:
            case WM_SYSKEYUP when key != 0x73:
                return true;
            case WM_CHAR:
                if (_field && _fieldFresh && key >= 8) { _fieldFresh = false; if (key is 8 or 22 || FieldChar((char)key)) _draft = ""; }
                if (key == 8) { if (_draft.Length > 0) { _draft = _draft[..^1]; Revision++; } }
                else if (key == 22) Paste();                                   // Ctrl+V
                else if (key == 0x17 || key == 0x7F) { _draft = ""; Revision++; } // Ctrl+Backspace / Ctrl+W
                else if (_field) { if (FieldChar((char)key) && _draft.Length < FieldMax) { _draft += (char)key; Revision++; } }
                else if (key >= 32 && _draft.Length < MaxLength) { _draft += (char)key; Revision++; }
                return true;
        }
        return false;
    }

    /// <summary>The emote wheel closed with this key: the game's input stays off until it's up again.</summary>
    public static void SwallowUntilUp(int key) => _closeOnKeyUp = key;

    /// <summary>away: the player switches to another window with the key still down.</summary>
    public static void KeyForTest(int key, bool away = false) { Handle(WM_KEYDOWN, key); Handle(away ? WM_KILLFOCUS : WM_KEYUP, key); }

    public static void MessageForTest((uint msg, int wParam) m) => Handle(m.msg, m.wParam);

    /// <summary>Test hooks: a typed character, and Enter, as the window would send them.</summary>
    public static void TypeForTest(char c) => Handle(WM_CHAR, c);
    public static void EnterForTest() { Handle(WM_KEYDOWN, VK_RETURN); _closeOnKeyUp = 0; }

    /// <summary>What Enter sent: picked up on the main thread by SendPending.</summary>
    private static volatile string? Pending;

    /// <summary>Main thread: sends what was typed.</summary>
    public static void SendPending()
    {
        var text = Pending;
        if (text == null) return;
        Pending = null;
        if (Clean(text).Length > 0 && !Send(text)) Notice(Tr("Nobody's connected: the message wasn't sent."));
    }

    private static void Paste()
    {
        if (!OpenClipboard(0)) return;
        try
        {
            var h = GetClipboardData(13); // CF_UNICODETEXT
            var p = h != 0 ? GlobalLock(h) : 0;
            if (p == 0) return;
            try
            {
                var text = Clean(new string((char*)p));
                if (_field) text = new string(text.Where(FieldChar).ToArray());
                _draft = (_draft + text)[..Math.Min(_field ? FieldMax : MaxLength, _draft.Length + text.Length)];
                Revision++;
            }
            finally { GlobalUnlock(h); }
        }
        finally { CloseClipboard(); }
    }

    // ---------------------------------------------------------------- control port

    public static void WriteState(Utf8JsonWriter w)
    {
        w.WriteStartObject("chat");
        w.WriteBoolean("open", _open);
        w.WriteBoolean("hooked", _hwnd != 0);
        w.WriteBoolean("broken", _broken);
        w.WriteBoolean("input_off", _devicesOff);
        w.WriteBoolean("actions_off", Controller.GameIsOff);
        w.WriteBoolean("can_open", _canOpen);
        w.WriteString("draft", _draft);
        w.WriteString("input_text", Menu.ChatInputText); // what the typing line shows ("" once it's closed)
        w.WriteStartArray("lines");
        foreach (var l in Lines.TakeLast(20))
        {
            w.WriteStartObject();
            w.WriteString("who", l.Who);
            w.WriteString("text", l.Text);
            w.WriteBoolean("system", l.System);
            if (!l.System) w.WriteString("color", PlayerColors.Hex(l.Id));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    public static bool HandleCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        switch (cmd)
        {
            case "chat_send":
            {
                bool ok = Send(req.GetProperty("text").GetString() ?? "");
                w.WriteBoolean("sent", ok);
                return true;
            }
            case "chat_state":
                WriteState(w);
                return true;
        }
        return false;
    }
}
