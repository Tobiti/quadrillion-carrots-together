namespace Qcmp;

/// <summary>
/// The player's controller, for the emote wheel: read through the game's Input System, whatever make it is. While the wheel is open
/// or somebody types, the game's own actions are off. Switching off the device, as the chat does with keyboard and mouse, would
/// leave nothing to read. Main thread.
/// </summary>
internal static unsafe class Controller
{
    private const string Input = "Unity.InputSystem", InputNs = "UnityEngine.InputSystem";

    private static nint _gamepad, _current, _isPressed, _magnitude, _displayName, _shortName, _prompts;
    private static nint _actions, _mapEnabled, _mapDisable, _uiInput, _requested, _player;
    private static int _mapsOff, _dirtyOff;

    private static void Init()
    {
        if (_requested != 0) return;
        _gamepad = Il2Cpp.Class(Input, InputNs, "Gamepad");
        _current = Il2Cpp.Method(_gamepad, "get_current", 0);
        _isPressed = Il2Cpp.Method(Il2Cpp.Class(Input, InputNs + ".Controls", "ButtonControl"), "get_isPressed", 0);
        var control = Il2Cpp.Class(Input, InputNs, "InputControl");
        _magnitude = Il2Cpp.Method(control, "EvaluateMagnitude", 0);
        _displayName = Il2Cpp.Method(control, "get_displayName", 0);
        _shortName = Il2Cpp.Method(control, "get_shortDisplayName", 0);
        _prompts = Il2Cpp.Class("InputSystemActionPrompts_Runtime", "InputSystemActionPrompts", "InputDevicePromptSystem");
        _actions = Il2Cpp.Method(Il2Cpp.Class(Input, InputNs, "InputSystem"), "get_actions", 0);
        _mapsOff = Il2Cpp.FieldOffset(Il2Cpp.Class(Input, InputNs, "InputActionAsset"), "m_ActionMaps");
        var map = Il2Cpp.Class(Input, InputNs, "InputActionMap");
        _mapEnabled = Il2Cpp.Method(map, "get_enabled", 0);
        _mapDisable = Il2Cpp.Method(map, "Disable", 0);
        const string ui = "TryMyGames.UIManager", uiNs = "TryMyGames.UI";
        _uiInput = Il2Cpp.Method(Il2Cpp.Class(ui, uiNs, "UIManager"), "get_Input", 0);
        var changer = Il2Cpp.Class(ui, uiNs, "InputMapChanger");
        _dirtyOff = Il2Cpp.FieldOffset(changer, "_isDirty");
        _player = Il2Cpp.Pin(Il2Cpp.NewString("Player"));
        _requested = Il2Cpp.Method(changer, "IsActionMapRequested", 1);
    }

    /// <summary>The one used last, or 0.</summary>
    public static nint Current()
    {
        Init();
        return Il2Cpp.Invoke(_current, 0);
    }

    /// <summary>The player's last button was one of a controller: what the game goes by for the buttons it shows.</summary>
    public static bool InUse()
    {
        if (Current() == 0) return false;
        var device = Il2Cpp.StaticFieldObject(_prompts, "s_ActiveDevice");
        return device != 0 && Il2Cpp.IsSubclass(Il2Cpp.ObjectClass(device), _gamepad);
    }

    private static nint Part(nint of, string getter) => Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(of), getter, 0), of);

    /// <summary>In the order of Config.EmoteButtons: the game uses none of them while the player walks around.</summary>
    private static nint Opener(nint pad, int opener) => opener switch
    {
        0 => Part(Part(pad, "get_dpad"), "get_up"),
        1 => Part(Part(pad, "get_dpad"), "get_left"),
        2 => Part(Part(pad, "get_dpad"), "get_right"),
        3 => Part(pad, "get_rightStickButton"),
        _ => Part(pad, "get_leftTrigger"),
    };

    private static bool Pressed(nint button) => Il2Cpp.Flag(_isPressed, button);

    /// <summary>all: also the buttons that only count while the wheel is open.</summary>
    public static PadWheel.Keys Down(nint pad, int opener, bool all)
    {
        var down = opener >= 0 && Pressed(Opener(pad, opener)) ? PadWheel.Keys.Open : 0;
        if (!all) return down;
        if (Pressed(Part(pad, "get_buttonSouth"))) down |= PadWheel.Keys.Choose;
        if (Pressed(Part(pad, "get_buttonEast"))) down |= PadWheel.Keys.Close;
        if (Pressed(Part(pad, "get_leftShoulder"))) down |= PadWheel.Keys.Before;
        if (Pressed(Part(pad, "get_rightShoulder"))) down |= PadWheel.Keys.Next;
        return down;
    }

    /// <summary>Whichever stick is pushed further: with a thumb on the cross only the right one is free.</summary>
    public static (float X, float Y) Stick(nint pad)
    {
        var (l, r) = (Read("get_leftStick"), Read("get_rightStick"));
        return l.X * l.X + l.Y * l.Y > r.X * r.X + r.Y * r.Y ? l : r;

        // The Input System's own ReadValue is generic, and this build need not have its code.
        (float X, float Y) Read(string stick)
        {
            var s = Part(pad, stick);
            return (Much(s, "get_right") - Much(s, "get_left"), Much(s, "get_up") - Much(s, "get_down"));
        }
        static float Much(nint stick, string side) => Il2Cpp.UnboxValue<float>(Il2Cpp.Invoke(_magnitude, Part(stick, side)));
    }

    /// <summary>The button that opens the wheel. The last two are called what that controller calls them.</summary>
    public static string OpenerName(nint pad, int opener) => opener switch
    {
        0 => Tr("D-pad up"),
        1 => Tr("D-pad left"),
        2 => Tr("D-pad right"),
        _ => NameOf(Opener(pad, opener)),
    };

    /// <summary>A, Cross..., and LB or L1.</summary>
    public static (string Choose, string Before, string Next) Names(nint pad) =>
        (NameOf(Part(pad, "get_buttonSouth")), NameOf(Part(pad, "get_leftShoulder")), NameOf(Part(pad, "get_rightShoulder")));

    private static string NameOf(nint control)
    {
        var brief = Il2Cpp.ReadString(Il2Cpp.Invoke(_shortName, control));
        return Menu.Plain(string.IsNullOrEmpty(brief) ? Il2Cpp.ReadString(Il2Cpp.Invoke(_displayName, control)) ?? "" : brief);
    }

    // ---------------------------------------------------------------- the game's actions

    private static readonly List<nint> Off = new(); // the action maps that were on; the game keeps them all
    public static bool GameIsOff { get; private set; }

    /// <summary>The player walks around, as far as the game's controls go. With a controller the mouse pointer is locked in the game's
    /// menus too, so that says nothing.</summary>
    public static bool PlayerWalks()
    {
        Init();
        var input = Il2Cpp.Invoke(_uiInput, 0);
        return input != 0 && Il2Cpp.Flag(_requested, input, Il2Cpp.Target(_player));
    }

    /// <summary>The same for what is drawn: looked at ten times a second.</summary>
    public static bool WalksNow
    {
        get
        {
            long now = Environment.TickCount64;
            if (now - _walksMs >= 100) (_walksMs, _walks) = (now, PlayerWalks());
            return _walks;
        }
    }
    private static long _walksMs;
    private static bool _walks;

    /// <summary>Every frame while the wheel is open, or somebody types. The game switches its maps itself, and may do so in between.</summary>
    public static void KeepGameOff()
    {
        var actions = Il2Cpp.Invoke(_actions, 0);
        if (actions == 0) return;
        foreach (var map in Il2Cpp.ArrayItems(*(nint*)(actions + _mapsOff)))
        {
            if (!Il2Cpp.Flag(_mapEnabled, map)) continue;
            Il2Cpp.Invoke(_mapDisable, map);
            if (!Off.Contains(map)) Off.Add(map); // a screen that is just opening turns its own on a moment later
        }
        GameIsOff = true;
    }

    /// <summary>The game works out again which maps belong on now: a menu may have come up meanwhile.</summary>
    public static void GameBack()
    {
        if (!GameIsOff) return;
        GameIsOff = false;
        var maps = Off.ToArray();
        Off.Clear();
        nint input = 0;
        try { input = Il2Cpp.Invoke(_uiInput, 0); }
        catch (Exception e) { Log.Error("controller: the game's input", e); }
        if (input != 0) *(byte*)(input + _dirtyOff) = 1;
        else foreach (var map in maps) Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(map), "Enable", 0), map); // or the player could do nothing any more
    }
}
