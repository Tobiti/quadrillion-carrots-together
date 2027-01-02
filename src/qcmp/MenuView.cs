using System.Runtime.InteropServices;

namespace Qcmp;

/// <summary>
/// The Multiplayer screen itself. It's a copy of the game's Settings screen, registered with the game's screen manager:
/// so the game opens, closes, blurs, animates and sounds it, and Esc, the tab keys and a controller work on it. Its lines
/// are copies of the game's own switches, choices and menu buttons. We can't hand IL2CPP a managed listener, so buttons
/// come in through hooks on Button, and switches and choices are looked at while the screen is open.
/// </summary>
internal static unsafe partial class Menu
{
    private const string ScreenId = "QCMP_Multiplayer"; // the game's screens go by the name of their object
    private static readonly string[] GameTabs = ["Game", "Display", "Graphics", "Audio", "Controls"]; // the copied tabs, one for each of ours

    /// <summary>One line on the screen: a copy of one of the game's controls.</summary>
    private sealed class Widget
    {
        public Kind Kind;
        public Spot? Spot;
        public nint Go, Control, Label, Ring; // gchandles; Control = Button, Toggle or Dropdown
        public string Text = "", Choices = "";
        public int Value = -1;
    }

    private static readonly List<Widget>[] _widgets = [[], [], [], [], []]; // per tab
    private static readonly nint[] _contents = new nint[5], _panels = new nint[5], _statusTexts = new nint[5]; // gchandles
    private static readonly string[] _statusShown = ["", "", "", "", ""];
    private static nint _screen, _tabScreen, _workshop, _switchSample, _choiceSample, _buttonSample; // gchandles
    private static readonly nint[] _entries = new nint[2]; // gchandles: our button in the main menu and in the pause menu

    private static nint _goClass, _goCtor, _addComponent, _dontDestroy, _rtClass;
    private static nint _canvasType, _scalerType, _imageType, _tmpType, _tmpClass, _componentType;
    private static nint _rtAnchorMin, _rtAnchorMax, _rtPivot, _rtPos, _rtSize;
    private static nint _graphicSetColor, _graphicSetRaycast, _tmpSetText, _tmpSetSize, _tmpSetAlign, _tmpSetFont,
        _tmpGetFont, _tmpSetWrap, _tmpSetStyle;
    private static nint _instantiate, _destroyNow, _setName, _setSibling, _getSibling, _childCount, _getChild,
        _setOnClick, _clickedEvent, _clickedEventCtor, _spriteClass, _manager, _tabScreenClass, _optionData, _optionDataCtor, _layOut;
    private static nint _clickOrig, _submitOrig, _pauseOpensOrig, _pauseClosesOrig;
    private static nint _pauseMenu; // gchandle
    private static int _buildTries;
    private static bool _wasShown;

    public static void Init()
    {
        var go = Il2Cpp.Class(Core, "UnityEngine", "GameObject");
        _goClass = go;
        _goCtor = Il2Cpp.Method(go, ".ctor", "System.String");
        _addComponent = Il2Cpp.Method(go, "AddComponent", "System.Type");
        var obj = Il2Cpp.Class(Core, "UnityEngine", "Object");
        _dontDestroy = Il2Cpp.Method(obj, "DontDestroyOnLoad", 1);
        _instantiate = Il2Cpp.Method(obj, "Instantiate", "UnityEngine.Object", "UnityEngine.Transform", "System.Boolean");
        _destroyNow = Il2Cpp.Method(obj, "DestroyImmediate", "UnityEngine.Object");
        _setName = Il2Cpp.Method(obj, "set_name", 1);
        _componentType = Il2Cpp.TypeObject(Il2Cpp.Class(Core, "UnityEngine", "Component"));
        var transform = Il2Cpp.Class(Core, "UnityEngine", "Transform");
        _setSibling = Il2Cpp.Method(transform, "SetSiblingIndex", 1);
        _getSibling = Il2Cpp.Method(transform, "GetSiblingIndex", 0);
        _childCount = Il2Cpp.Method(transform, "get_childCount", 0);
        _getChild = Il2Cpp.Method(transform, "GetChild", 1);
        _rtClass = Il2Cpp.Class(Core, "UnityEngine", "RectTransform");
        _rtAnchorMin = Il2Cpp.Method(_rtClass, "set_anchorMin", 1);
        _rtAnchorMax = Il2Cpp.Method(_rtClass, "set_anchorMax", 1);
        _rtPivot = Il2Cpp.Method(_rtClass, "set_pivot", 1);
        _rtPos = Il2Cpp.Method(_rtClass, "set_anchoredPosition", 1);
        _rtSize = Il2Cpp.Method(_rtClass, "set_sizeDelta", 1);
        _spriteClass = Il2Cpp.Class(Core, "UnityEngine", "Sprite");

        _canvasType = Il2Cpp.TypeObject(Il2Cpp.Class("UnityEngine.UIModule", "UnityEngine", "Canvas"));
        _scalerType = Il2Cpp.TypeObject(Il2Cpp.Class(UI, "UnityEngine.UI", "CanvasScaler"));
        _imageType = Il2Cpp.TypeObject(Il2Cpp.Class(UI, "UnityEngine.UI", "Image"));
        _tmpClass = Il2Cpp.Class("Unity.TextMeshPro", "TMPro", "TextMeshProUGUI");
        _tmpType = Il2Cpp.TypeObject(_tmpClass);
        var graphic = Il2Cpp.Class(UI, "UnityEngine.UI", "Graphic");
        _graphicSetColor = Il2Cpp.Method(graphic, "set_color", 1);
        _graphicSetRaycast = Il2Cpp.Method(graphic, "set_raycastTarget", 1);
        var tmpText = Il2Cpp.Class("Unity.TextMeshPro", "TMPro", "TMP_Text");
        _tmpSetText = Il2Cpp.Method(tmpText, "set_text", 1);
        _tmpSetSize = Il2Cpp.Method(tmpText, "set_fontSize", 1);
        _tmpSetAlign = Il2Cpp.Method(tmpText, "set_alignment", 1);
        _tmpSetFont = Il2Cpp.Method(tmpText, "set_font", 1);
        _tmpGetFont = Il2Cpp.Method(tmpText, "get_font", 0);
        _tmpSetWrap = Il2Cpp.Method(tmpText, "set_textWrappingMode", 1);
        _tmpSetStyle = Il2Cpp.Method(tmpText, "set_fontStyle", 1);

        var button = Il2Cpp.Class(UI, "UnityEngine.UI", "Button");
        _setOnClick = Il2Cpp.Method(button, "set_onClick", 1);
        _clickedEvent = Il2Cpp.Nested(button, "ButtonClickedEvent");
        _clickedEventCtor = Il2Cpp.Method(_clickedEvent, ".ctor", 0);
        _optionData = Il2Cpp.Nested(Il2Cpp.Class("Unity.TextMeshPro", "TMPro", "TMP_Dropdown"), "OptionData");
        _optionDataCtor = Il2Cpp.Method(_optionData, ".ctor", "System.String");
        _layOut = Il2Cpp.Method(Il2Cpp.Class(UI, "UnityEngine.UI", "LayoutRebuilder"), "ForceRebuildLayoutImmediate", 1);
        _manager = Il2Cpp.Class("TryMyGames.UIManager", "TryMyGames.UI", "UIManager");
        _tabScreenClass = Il2Cpp.Class("TryMyGames.UIManager", "TryMyGames.UI", "TabScreen");

        _menuScreenClass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots.UI", "MenuScreen");
        _fontsClass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots.UI", "LocalizedFonts");
        _localeCodeOff = Il2Cpp.FieldOffset(_fontsClass, "_localeCode");
        var pause = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots.UI", "PauseScreen");
        _pauseOnMenu = Il2Cpp.Method(pause, "OnMenuButton", 0);

        _pauseOpensOrig = Hooks.Install(Il2Cpp.Method(pause, "TryMyGames.UI.IScreenComponent.OnAddToStack", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&PauseOpensHook, "PauseScreen.OnAddToStack");
        _pauseClosesOrig = Hooks.Install(Il2Cpp.Method(pause, "TryMyGames.UI.IScreenComponent.OnRemoveFromStack", 0),
            (nint)(delegate* unmanaged<nint, nint, void>)&PauseClosesHook, "PauseScreen.OnRemoveFromStack");
        _clickOrig = Hooks.Install(Il2Cpp.Method(button, "OnPointerClick", 1),
            (nint)(delegate* unmanaged<nint, nint, nint, void>)&OnPointerClickHook, "Button.OnPointerClick");
        _submitOrig = Hooks.Install(Il2Cpp.Method(button, "OnSubmit", 1), // keyboard and controller
            (nint)(delegate* unmanaged<nint, nint, nint, void>)&OnSubmitHook, "Button.OnSubmit");
    }

    [UnmanagedCallersOnly]
    private static void OnPointerClickHook(nint self, nint eventData, nint method)
    {
        if (!Pressed(self)) ((delegate* unmanaged<nint, nint, nint, void>)_clickOrig)(self, eventData, method);
    }

    [UnmanagedCallersOnly]
    private static void OnSubmitHook(nint self, nint eventData, nint method)
    {
        if (!Pressed(self, key: true)) ((delegate* unmanaged<nint, nint, nint, void>)_submitOrig)(self, eventData, method);
    }

    [UnmanagedCallersOnly]
    private static void PauseOpensHook(nint self, nint method)
    {
        Replace(ref _pauseMenu, self);
        ((delegate* unmanaged<nint, nint, void>)_pauseOpensOrig)(self, method);
    }

    [UnmanagedCallersOnly]
    private static void PauseClosesHook(nint self, nint method)
    {
        Il2Cpp.Free(_pauseMenu);
        _pauseMenu = 0;
        ((delegate* unmanaged<nint, nint, void>)_pauseClosesOrig)(self, method);
    }

    /// <summary>The game's pause menu while it is open, also with another screen over it, else 0. It goes with its world too.</summary>
    private static nint PauseMenu => Il2Cpp.Target(_pauseMenu) is var p && Unity.Alive(p) ? p : 0;

    /// <summary>If it's one of our buttons: does what it's for.</summary>
    private static bool Pressed(nint button, bool key = false)
    {
        try
        {
            if (Array.Find(_keyLines, k => button == Il2Cpp.Target(k.Button)) is { } ours)
            {
                Emotes.Listen(ours.Point);
                _lastCheckFrame = 0;
                return true;
            }
            var mine = _widgets[(int)_tab];
            int i = mine.FindIndex(w => w.Kind == Kind.Button && Il2Cpp.Target(w.Control) == button);
            if (i < 0) return false;
            // The Enter that ends typing an address isn't also a press of the selected button.
            if (key && (Chat.FieldOpen || Environment.TickCount64 - _typedMs < 400)) return true;
            if (i < _rows.Count && _rows[i].Kind == Kind.Button) Do(_rows[i], 0);
            return true;
        }
        catch (Exception e) { Log.Error("menu click", e); return true; }
    }

    // ---------------------------------------------------------------- the screen

    private static nint Call(nint obj, string method, params ReadOnlySpan<nint> args) =>
        Il2Cpp.Invoke(Il2Cpp.Virtual(obj, Il2Cpp.Method(Il2Cpp.ObjectClass(obj), method, args.Length)), obj, args);

    private static bool ScreenShown =>
        Unity.Alive(Il2Cpp.Target(_screen)) && Il2Cpp.UnboxValue<byte>(Call(Il2Cpp.Target(_screen), "get_IsShown")) != 0;

    public static void Open() => Open(_tab);

    private static void Open(Tab tab)
    {
        if (!Unity.Alive(Il2Cpp.Target(_screen))) return;
        if (!ScreenShown) Il2Cpp.Invoke(Il2Cpp.Method(_manager, "Show", "System.String"), 0, Il2Cpp.NewString(ScreenId));
        GoTo(tab);
    }

    private static void CloseScreen()
    {
        if (ScreenShown) Il2Cpp.Invoke(Il2Cpp.Method(_manager, "Hide", "System.String"), 0, Il2Cpp.NewString(ScreenId));
        if (_view != View.Main) Back();
    }

    private static void GoTo(Tab tab)
    {
        _tab = tab;
        _lastCheckFrame = 0;
        int index = (int)tab;
        if (ScreenShown) Call(Il2Cpp.Target(_tabScreen), "SetIndex", (nint)(&index));
    }

    /// <summary>What the player did on the screen since the last look.</summary>
    private static void ReadScreen()
    {
        if (!ScreenShown)
        {
            if (_view != View.Main) Back(); // left with Esc
            _wasShown = false;
            return;
        }
        if (!_wasShown)
        {
            // The first time, the game marks the tab before its button has woken up, so it doesn't show.
            _wasShown = true;
            if (Call(Il2Cpp.Target(_tabScreen), "get_ActiveButton") is var active && active != 0)
                foreach (byte on in (byte[])[0, 1])
                {
                    byte selected = on, now = 1;
                    Call(active, "SetIsSelected", (nint)(&selected), (nint)(&now));
                }
        }
        int shown = *(int*)(Il2Cpp.Target(_tabScreen) + Il2Cpp.FieldOffset(_tabScreenClass, "_pageIndex"));
        // The game's tab keys (Q, E) can be part of an address.
        if (Chat.FieldOpen && shown != (int)Tab.Play) { GoTo(Tab.Play); return; }
        if (shown != (int)_tab)
        {
            if (Enum.IsDefined((Tab)shown)) _tab = (Tab)shown;
            return;
        }
        var widgets = _widgets[(int)_tab];
        for (int i = 0; i < widgets.Count && i < _rows.Count; i++)
        {
            var w = widgets[i];
            var row = _rows[i];
            if (w.Kind == Kind.Button || w.Kind != row.Kind) continue;
            int now = Value(w);
            if (now == w.Value) continue;
            w.Value = now;
            if (now >= 0 && now < row.Choices.Length) Do(row, now);
        }
    }

    private static int Value(Widget w) => w.Kind == Kind.Switch
        ? Il2Cpp.UnboxValue<byte>(Call(Il2Cpp.Target(w.Control), "get_isOn"))
        : Il2Cpp.UnboxValue<int>(Call(Il2Cpp.Target(w.Control), "get_value"));

    /// <summary>Makes the open tab show _status and _rows.</summary>
    private static void ShowRows()
    {
        if (!ScreenShown) return;
        int tab = (int)_tab;
        var content = Il2Cpp.Target(_contents[tab]);
        if (ShowDrawn(content) is not { } moved) return; // in a moment, without it
        bool taller = moved || _statusShown[tab] != _status;
        SetText(_statusTexts[tab], ref _statusShown[tab], _status);

        var widgets = _widgets[tab];
        int same = 0;
        while (same < widgets.Count && same < _rows.Count && widgets[same].Kind == _rows[same].Kind && widgets[same].Spot == _rows[same].Spot) same++;
        bool changed = same < widgets.Count || same < _rows.Count;
        for (int i = widgets.Count - 1; i >= same; i--)
        {
            Il2Cpp.Invoke(_destroyNow, 0, Il2Cpp.Target(widgets[i].Go));
            Il2Cpp.Free(widgets[i].Go); Il2Cpp.Free(widgets[i].Control); Il2Cpp.Free(widgets[i].Label); Il2Cpp.Free(widgets[i].Ring);
            widgets.RemoveAt(i);
        }
        for (int i = same; i < _rows.Count; i++) widgets.Add(NewWidget(_rows[i].Kind, i, content, _rows[i].Spot));

        for (int i = 0; i < _rows.Count; i++)
        {
            var (w, row) = (widgets[i], _rows[i]);
            SetText(w.Label, ref w.Text, row.Looks ?? row.Label);
            if (w.Ring != 0 && w.Value != row.Value) Unity.SetActive(Unity.ComponentGameObject(Il2Cpp.Target(w.Ring)), (w.Value = row.Value) != 0);
            if (row.Kind == Kind.Button) continue;
            var control = Il2Cpp.Target(w.Control);
            var choices = string.Join('\n', row.Choices);
            if (row.Kind == Kind.Choice && w.Choices != choices)
            {
                w.Choices = choices;
                var list = Call(control, "get_options");
                Call(list, "Clear");
                foreach (var choice in row.Choices)
                {
                    var data = Il2Cpp.New(_optionData);
                    Il2Cpp.Invoke(_optionDataCtor, data, Il2Cpp.NewString(choice));
                    Call(list, "Add", data);
                }
                Size(Call(control, "get_template"), new Vec2(0, 67 * Math.Min(row.Choices.Length, 5))); // made for two
                w.Value = -1;
            }
            if (w.Value == row.Value) continue;
            w.Value = row.Value; // first: what we set isn't something the player did
            int value = row.Value;
            Call(control, row.Kind == Kind.Switch ? "set_isOn" : "set_value", (nint)(&value));
            if (row.Kind == Kind.Choice)
            {
                Call(control, "RefreshShownValue");
                Call(Component(Unity.ComponentGameObject(control), "DropdownNavigationChanger"), "RefreshArrows"); // for a list that changed
            }
        }
        if (taller || changed)
        {
            // The text sets its own height, and the list only sees that when it's laid out again afterwards.
            Il2Cpp.Invoke(_layOut, 0, ComponentRt(Il2Cpp.Target(_statusTexts[tab])));
            Il2Cpp.Invoke(_layOut, 0, content);
        }
        int focus = _rows.FindIndex(r => r.Focus);
        if ((changed || _refocus) && widgets.Count > 0)
        {
            // For the keyboard and a controller, like the game's own tabs. The old selection went with its line.
            var first = Il2Cpp.Target(widgets[Math.Max(focus, 0)].Control);
            first = Unity.ComponentGameObject(first);
            var panel = Il2Cpp.Target(_panels[tab]);
            foreach (var c in Components(panel, false))
                if (Il2Cpp.ClassName(Il2Cpp.ObjectClass(c)) == "SelectionHandler") Call(c, "set_DefaultSelection", first);
            if (same == 0 || _refocus) Il2Cpp.Invoke(Il2Cpp.Method(_manager, "SetSelection", "UnityEngine.GameObject"), 0, first);
        }
        _refocus = false;
    }

    // ---------------------------------------------------------------- building

    private static IEnumerable<nint> Components(nint go, bool children) =>
        Il2Cpp.HeldItems(Probe.GetComponents(go, _componentType, recursive: children)).Where(c => c != 0);

    private static nint Component(nint go, string kind, bool children = false) =>
        Components(go, children).FirstOrDefault(c => Il2Cpp.ClassName(Il2Cpp.ObjectClass(c)) == kind) is var c && c != 0 ? c
            : throw new InvalidOperationException($"no {kind} on {Probe.Name(go)}");

    private static nint Child(nint transform, string path) => Unity.Find(transform, path) is var t && t != 0 ? t
        : throw new InvalidOperationException($"no {path} in {Probe.Name(transform)}");

    // The parts of the game's own logic that must not run in a copy: what they show is ours to say.
    private static readonly HashSet<string> GameLogic = ["SettingsScreen", "SettingsPanel", "SettingsResetAction", "FsrSettingsUI",
        "SettingsTabButton", "ToggleSettingUI", "DropdownSettingUI", "GameObjectLocalizer", "ShowScreenButton", "HandheldTextAutoSize"];

    /// <summary>A copy that hasn't woken up yet (its parent is inactive), without the game's logic.</summary>
    private static nint Copy(nint go, string name)
    {
        byte stay = 0;
        var copy = Il2Cpp.Invoke(_instantiate, 0, go, Unity.GameObjectTransform(Il2Cpp.Target(_workshop)), (nint)(&stay));
        Il2Cpp.Invoke(_setName, copy, Il2Cpp.NewString(name));
        foreach (var c in Components(copy, true))
            if (GameLogic.Contains(Il2Cpp.ClassName(Il2Cpp.ObjectClass(c)))) Il2Cpp.Invoke(_destroyNow, 0, c);
        return copy;
    }

    /// <summary>Takes the translation off a copied text, so it can say something else.</summary>
    private static nint OwnText(nint label)
    {
        var go = Unity.ComponentGameObject(label);
        foreach (var c in Components(go, false))
            if (Il2Cpp.ClassName(Il2Cpp.ObjectClass(c)) == "LocalizeStringEvent") Il2Cpp.Invoke(_destroyNow, 0, c);
        return Component(go, "TextMeshProUGUI");
    }

    private static void Say(nint tmp, string text) => Il2Cpp.Invoke(Il2Cpp.Virtual(tmp, _tmpSetText), tmp, Il2Cpp.NewString(text));

    private static readonly List<(nint handle, string english)> Said = [];
    private static int _saidRevision, _localeCodeOff;
    private static nint _fontsClass, _fonts;

    /// <summary>For a text that is written once: written again when the language changes.</summary>
    private static void SayTr(nint tmp, string english)
    {
        Say(tmp, Tr(english));
        ForgetGone();
        Said.Add((Il2Cpp.Pin(tmp), english));
    }

    /// <summary>Follows the game's language.</summary>
    private static void LanguageTick()
    {
        // The game's own object that brings the letters each language needs. It stays for good.
        if (!Unity.Alive(Il2Cpp.Target(_fonts)) && Unity.FindAny(_fontsClass) is not 0 and var found) Replace(ref _fonts, found);
        var fonts = Il2Cpp.Target(_fonts);
        if (Unity.Alive(fonts) && Il2Cpp.ReadString(*(nint*)(fonts + _localeCodeOff)) is { Length: > 0 } code) Lang.Use(code);
        if (_saidRevision == Lang.Revision) return;
        _saidRevision = Lang.Revision;
        Log.Info($"menu: language {Lang.Code}");
        ForgetGone();
        foreach (var (handle, english) in Said) Say(Il2Cpp.Target(handle), Tr(english));
    }

    /// <summary>For the tests.</summary>
    public static void SetLocale(string code)
    {
        var settings = Il2Cpp.Class("Unity.Localization", "UnityEngine.Localization.Settings", "LocalizationSettings");
        var locales = Il2Cpp.Invoke(Il2Cpp.Method(settings, "get_AvailableLocales", 0), 0);
        var locale = Il2Cpp.ListItems(Call(locales, "get_Locales")).First(l => Il2Cpp.ReadString(Il2Cpp.UnboxValue<nint>(Call(l, "get_Identifier"))) == code);
        Il2Cpp.Invoke(Il2Cpp.Method(settings, "set_SelectedLocale", 1), 0, locale);
        LanguageTick(); // also in a game, without the menu
    }

    /// <summary>For the tests: the letters of a text that the game's font and its helpers haven't got.</summary>
    public static string MissingLetters(string text)
    {
        var font = Call(Il2Cpp.Target(_statusTexts[0]), "get_font");
        var has = Il2Cpp.Method(Il2Cpp.ObjectClass(font), "HasCharacter", 3); // letter, look in the helpers, add it if it can be
        byte yes = 1;
        var missing = "";
        foreach (char letter in text)
        {
            char c = letter;
            if (Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(has, font, (nint)(&c), (nint)(&yes), (nint)(&yes))) == 0) missing += c;
        }
        return missing;
    }

    private static void ForgetGone() => Said.RemoveAll(s =>
    {
        if (Unity.Alive(Il2Cpp.Target(s.handle))) return false;
        Il2Cpp.Free(s.handle);
        return true;
    });

    private static nint NoClicks(nint button)
    {
        var nothing = Il2Cpp.New(_clickedEvent);
        Il2Cpp.Invoke(_clickedEventCtor, nothing);
        Il2Cpp.Invoke(_setOnClick, button, nothing);
        return button;
    }

    private static void Replace(ref nint handle, nint obj)
    {
        Il2Cpp.Free(handle);
        handle = Il2Cpp.Pin(obj);
    }

    /// <summary>Builds the screen the first time, and puts our button above Settings in the main menu (0) or the pause
    /// menu (1).</summary>
    private static void PrepareScreen(int which, nint menu)
    {
        if (!Unity.Alive(Il2Cpp.Target(_screen)))
            try { BuildScreen(menu); }
            catch (InvalidOperationException) when (++_buildTries < 60) { return; } // the game is still filling Settings
        if (!Unity.Alive(Il2Cpp.Target(_screen)) || Unity.Alive(Il2Cpp.Target(_entries[which]))) return;
        var settings = Child(menu, "Buttons/Settings");
        var opens = Component(Unity.ComponentGameObject(settings), "ShowScreenButton");
        // Copied by hand: this one keeps the game's ShowScreenButton, which opens our screen by its name.
        byte stay = 0;
        var go = Il2Cpp.Invoke(_instantiate, 0, Unity.ComponentGameObject(settings),
            Unity.GameObjectTransform(Il2Cpp.Target(_workshop)), (nint)(&stay));
        Il2Cpp.Invoke(_setName, go, Il2Cpp.NewString("QCMP_Open"));
        Il2Cpp.SetRef(Component(go, "ShowScreenButton"), Il2Cpp.FieldOffset(Il2Cpp.ObjectClass(opens), "_screenName"), Il2Cpp.NewString(ScreenId));
        NoClicks(Component(go, "Button"));
        var t = Unity.GameObjectTransform(go);
        SayTr(OwnText(Child(t, "Label")), "Multiplayer");
        int index = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_getSibling, settings));
        Unity.SetParent(t, Child(menu, "Buttons"), false);
        Il2Cpp.Invoke(_setSibling, t, (nint)(&index));
        Replace(ref _entries[which], go);
    }

    private static void BuildScreen(nint menu)
    {
        Log.Info("menu: building the multiplayer screen");
        var workshop = NewGo("QCMP_Parts");
        Il2Cpp.Invoke(_dontDestroy, 0, workshop);
        Unity.SetActive(workshop, false);
        Replace(ref _workshop, workshop);

        var settings = Probe.AllLoaded(_tabScreenClass).FirstOrDefault(s => s != 0 && Probe.Name(s) == "Settings");
        if (settings == 0) throw new InvalidOperationException("the game's Settings screen isn't loaded");
        var original = Unity.ComponentTransform(settings);
        const string lines = "Scroll View/Viewport/Content";
        Replace(ref _switchSample, Unity.ComponentGameObject(Child(original, "Content/TabPanels/Game/" + lines + "/InvertX")));
        Replace(ref _choiceSample, Unity.ComponentGameObject(Child(original, "Content/TabPanels/Game/" + lines + "/ToggleTools")));
        Replace(ref _buttonSample, Unity.ComponentGameObject(Child(menu, "Buttons/Settings")));

        var go = Copy(Unity.ComponentGameObject(settings), ScreenId);
        Unity.SetActive(go, false);
        var t = Unity.GameObjectTransform(go);
        foreach (var (parent, keep) in new[] { ("Content/TabButtons", "PromptTab"), ("Content/TabPanels", "-") })
        {
            var p = Child(t, parent);
            for (int i = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_childCount, p)) - 1; i >= 0; i--)
            {
                var child = Il2Cpp.Invoke(_getChild, p, (nint)(&i));
                var name = Probe.Name(child);
                if (!GameTabs.Contains(name) && !name.StartsWith(keep)) Il2Cpp.Invoke(_destroyNow, 0, Unity.ComponentGameObject(child));
            }
        }
        for (int tab = 0; tab < GameTabs.Length; tab++)
        {
            SayTr(OwnText(Child(t, $"Content/TabButtons/{GameTabs[tab]}/Label")), ((Tab)tab).ToString());
            var panel = Child(t, "Content/TabPanels/" + GameTabs[tab]);
            var content = Child(panel, lines);
            for (int i = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_childCount, content)) - 1; i >= 0; i--)
                Il2Cpp.Invoke(_destroyNow, 0, Unity.ComponentGameObject(Il2Cpp.Invoke(_getChild, content, (nint)(&i))));
            var panelGo = Unity.ComponentGameObject(panel);
            // The bar at the bottom: select, move and back, but not Settings' apply and reset.
            var prompts = Component(panelGo, "ScreenInputPrompts");
            var actions = *(nint*)(prompts + Il2Cpp.FieldOffset(Il2Cpp.ObjectClass(prompts), "_actions"));
            Il2Cpp.CutArray(actions, 3); // the copy's own
            Replace(ref _panels[tab], panelGo);
            Replace(ref _contents[tab], content);
            var status = Text("Status", content, 36, false, 513 /* Left */);
            SetColor(status, Dark);
            var margin = new Unity.Color(100, 10, 100, 24); // a Vector4: left, top, right, bottom
            Call(status, "set_margin", (nint)(&margin));
            var fitter = Add(Unity.ComponentGameObject(status), Il2Cpp.TypeObject(Il2Cpp.Class(UI, "UnityEngine.UI", "ContentSizeFitter")));
            int preferred = 2;
            Call(fitter, "set_verticalFit", (nint)(&preferred));
            Replace(ref _statusTexts[tab], status);
            _statusShown[tab] = "";
            _widgets[tab].Clear();
        }
        ForgetDrawn(Child(t, $"Content/TabPanels/{GameTabs[(int)Tab.Play]}/Scroll View"));
        try { BuildPreview(Unity.GameObjectTransform(Il2Cpp.Target(_panels[(int)Tab.Character]))); }
        catch (Exception e) { _previewBroken = true; Log.Error("character preview (left out)", e); }
        var canvas = Il2Cpp.Invoke(Il2Cpp.Method(_rtClass, "get_parent", 0), original);
        Unity.SetParent(t, canvas, false);
        int order = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_getSibling, original)) + 1;
        Il2Cpp.Invoke(_setSibling, t, (nint)(&order));
        var screen = Component(go, "UIScreen");
        Replace(ref _tabScreen, Component(go, "TabScreen"));
        Il2Cpp.Invoke(Il2Cpp.Method(_manager, "Register", "TryMyGames.UI.UIScreen"), 0, screen);
        Replace(ref _screen, screen);
    }

    private static bool _noScrolling;

    /// <summary>With the keyboard or a controller, the list moves to the button they are on. The game's own lines have this already.</summary>
    private static void BringIntoView(nint button)
    {
        if (_noScrolling) return;
        try { Add(button, Il2Cpp.TypeObject(Il2Cpp.Class("TryMyGames.UIManager", "TryMyGames.UI", "AutoScrollChild"))); }
        catch (Exception e) { _noScrolling = true; Log.Error("menu: the list doesn't follow the selection", e); }
    }

    private static Widget NewWidget(Kind kind, int line, nint content, Spot? spot)
    {
        nint ring = 0;
        var sample = Il2Cpp.Target(kind switch { Kind.Switch => _switchSample, Kind.Choice => _choiceSample, _ => _buttonSample });
        var go = Copy(sample, $"QCMP_{kind}{line}");
        var self = go;
        Unity.SetActive(go, true);
        var t = Unity.GameObjectTransform(go);
        var label = OwnText(Child(t, "Label"));
        var control = Component(go, kind switch { Kind.Switch => "Toggle", Kind.Choice => "Dropdown", _ => "Button" });
        if (kind == Kind.Button)
        {
            NoClicks(control);
            if (spot is { On: On.SideCard })
            {
                Unity.SetParent(t, Il2Cpp.Target(_sideButtons), false);
                At(t, spot.X, spot.Y, spot.W, spot.H);
            }
            else if (spot is { On: On.SameLine })
            {
                Unity.SetParent(t, Call(ComponentRt(Il2Cpp.Target(_widgets[(int)_tab][^1].Control)), "get_parent"), false);
                Middle(t, spot.X, spot.Y, spot.W, spot.H);
            }
            else
            {
                // The list makes its lines as wide as it is: a button goes in the middle of an empty line.
                var row = NewGo("QCMP_Line");
                var empty = Add(row, _imageType);
                SetColor(empty, new Unity.Color(0, 0, 0, 0));
                SetRaycast(empty, false);
                var rowT = Unity.GameObjectTransform(row);
                Unity.SetParent(rowT, content, false);
                Size(rowT, new Vec2(0, (spot?.H ?? 100) + (spot is { List: true } ? 8 : 16)));
                if (spot is { List: true })
                {
                    const float rim = 5;
                    ring = NewRound("Ring", rowT, Amber, spot.H / 2 + rim);
                    Middle(ComponentRt(ring), spot.X, spot.Y, spot.W + 2 * rim, spot.H + 2 * rim);
                    Unity.SetActive(Unity.ComponentGameObject(ring), false);
                    byte yes = 1;
                    Call(Component(go, "HorizontalLayoutGroup"), "set_childForceExpandWidth", (nint)(&yes)); // the text is as wide as the button
                    int left = AtLeft;
                    float size = 40;
                    byte no = 0;
                    Il2Cpp.Invoke(_tmpSetAlign, label, (nint)(&left));
                    Call(label, "set_enableAutoSizing", (nint)(&no));
                    Il2Cpp.Invoke(_tmpSetSize, label, (nint)(&size));
                }
                Unity.SetParent(t, rowT, false);
                Middle(t, spot?.X ?? 0, spot?.Y ?? 0, spot?.W ?? 1000, spot?.H ?? 100);
                go = row;
            }
        }
        else Unity.SetParent(t, content, false);
        if (kind == Kind.Button && spot is not { On: On.SideCard }) BringIntoView(self);
        if (kind == Kind.Choice) // the list's own font is a placeholder
            Il2Cpp.Invoke(_tmpSetFont, Component(Unity.ComponentGameObject(Child(Call(control, "get_template"), "Viewport/Content/Item/Item Label")), "TextMeshProUGUI"),
                Il2Cpp.Invoke(_tmpGetFont, label));
        return new Widget { Kind = kind, Spot = spot, Go = Il2Cpp.Pin(go), Control = Il2Cpp.Pin(control), Label = Il2Cpp.Pin(label), Ring = ring == 0 ? 0 : Il2Cpp.Pin(ring) };
    }

    /// <summary>Screen-space centre of a line's button (for a real mouse click), or null.</summary>
    public static (float x, float y)? ButtonCenter(string label)
    {
        int i = _rows.FindIndex(r => r.Shown == label);
        if (i < 0 || !ScreenShown || i >= _widgets[(int)_tab].Count) return null;
        var world = Unity.GetPosition(ComponentRt(Il2Cpp.Target(_widgets[(int)_tab][i].Control)));
        return (world.X, world.Y);
    }

    // ---------------------------------------------------------------- shared with the chat

    /// <summary>A new GameObject. UI children get their RectTransform from the Graphic added next, then a parent.</summary>
    private static nint NewGo(string name)
    {
        var go = Il2Cpp.New(_goClass);
        Il2Cpp.Invoke(_goCtor, go, Il2Cpp.NewString(name));
        return go;
    }

    private static nint Add(nint go, nint type) => Il2Cpp.Invoke(_addComponent, go, type);

    private static nint ComponentRt(nint component) => component == 0 ? 0 : Unity.ComponentTransform(component);

    private static void Size(nint rt, Vec2 size) => Il2Cpp.Invoke(_rtSize, rt, (nint)(&size));

    private static void SetColor(nint graphic, Unity.Color c) => Il2Cpp.Invoke(Il2Cpp.Virtual(graphic, _graphicSetColor), graphic, (nint)(&c));

    private static void SetRaycast(nint graphic, bool on)
    {
        byte b = on ? (byte)1 : (byte)0;
        Il2Cpp.Invoke(Il2Cpp.Virtual(graphic, _graphicSetRaycast), graphic, (nint)(&b));
    }

    private static void SetText(nint handle, ref string current, string text)
    {
        if (current == text) return;
        current = text;
        var tmp = Il2Cpp.Target(handle);
        Il2Cpp.Invoke(Il2Cpp.Virtual(tmp, _tmpSetText), tmp, Il2Cpp.NewString(text));
    }

    private static nint _font;

    private static nint Text(string name, nint parent, float size, bool bold, int align)
    {
        var go = NewGo(name);
        var tmp = Add(go, _tmpType);
        Unity.SetParent(Unity.GameObjectTransform(go), parent, false);
        if (_font != 0) Il2Cpp.Invoke(_tmpSetFont, tmp, Il2Cpp.Target(_font));
        Il2Cpp.Invoke(_tmpSetSize, tmp, (nint)(&size));
        Il2Cpp.Invoke(_tmpSetAlign, tmp, (nint)(&align));
        int wrap = 1; // Normal
        Il2Cpp.Invoke(_tmpSetWrap, tmp, (nint)(&wrap));
        int style = bold ? 1 : 0;
        Il2Cpp.Invoke(_tmpSetStyle, tmp, (nint)(&style));
        SetColor(tmp, new Unity.Color(1f, 0.97f, 0.9f));
        SetRaycast(tmp, false);
        return tmp;
    }

    private static nint GameSprite(string name) => Probe.AllLoaded(_spriteClass).FirstOrDefault(s => s != 0 && Probe.Name(s) == name);

    /// <summary>Gives an image the look of the game's popups, for Dark text.</summary>
    private static void MakeCard(nint image)
    {
        var card = GameSprite("Popup");
        if (card != 0)
        {
            Call(image, "set_sprite", card);
            int sliced = 1;
            Call(image, "set_type", (nint)(&sliced));
        }
        SetColor(image, card != 0 ? new Unity.Color(1, 1, 1) : new Unity.Color(0.98f, 0.96f, 0.9f));
    }
}
