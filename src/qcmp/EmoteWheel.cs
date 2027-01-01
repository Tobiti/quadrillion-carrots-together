namespace Qcmp;

/// <summary>
/// The emote wheel on screen (Emotes.cs has what it does), and the lines for its key and for the one that points at a place in the
/// game's own Settings, on the Controls tab. That tab only shows the game's keys; ours can be changed there.
/// </summary>
internal static unsafe partial class Menu
{
    private const float WheelSize = 760;                       // on a 1920 x 1080 screen
    private const int WheelPixels = 1024;
    private const float WheelInner = 0.40f, WheelOuter = 0.98f; // of its radius
    private static readonly (int R, int G, int B) Cream = (255, 248, 230), Leaf = (221, 232, 196), Orange = (255, 140, 0), Rim = (57, 93, 63);

    // gchandles: its object, the lit slice's image, the text in the middle, and the pictures of the ring and of the lit slice.
    private static nint _wheel, _wheelPointer, _wheelText, _wheelRing, _wheelSlice;
    private static readonly nint[] _wheelNames = new nint[Emotes.PerPage];
    private static (int page, int revision, int slices, long kinds) _wheelDrawn; // kinds: two bits a slice
    private static bool _wheelShown;
    private static int _wheelLit = -2;
    private static byte? _wheelOther;
    private static string _wheelSaid = "";

    /// <summary>Every frame, once the chat's canvas is there.</summary>
    private static void WheelTick()
    {
        bool show = Emotes.WheelOpen;
        if (show && !Unity.Alive(Il2Cpp.Target(_wheel))) BuildWheel(Unity.GameObjectTransform(Il2Cpp.Target(_chatRoot)));
        if (!Unity.Alive(Il2Cpp.Target(_wheel))) return;
        if (show != _wheelShown) Unity.SetActive(Il2Cpp.Target(_wheel), _wheelShown = show);
        if (!show) return;
        DrawPage();
        SetText(_wheelText, ref _wheelSaid, Emotes.WheelText());
        int lit = Emotes.Pointed;
        var other = Emotes.InFront();
        if (lit == _wheelLit && other == _wheelOther) return;
        (_wheelLit, _wheelOther) = (lit, other);
        var pointer = Il2Cpp.Target(_wheelPointer);
        Unity.SetActive(Unity.ComponentGameObject(pointer), lit >= 0);
        if (lit >= 0) Unity.SetLocalRotation(ComponentRt(pointer), Unity.Euler(0, 0, -360f * lit / Emotes.Slices));
        var emotes = Emotes.OnPage;
        for (int i = 0; i < emotes.Length; i++)
        {
            bool can = other != null || !Emotes.WithOther(emotes[i]);
            SetColor(Il2Cpp.Target(_wheelNames[i]), i == lit ? new Unity.Color(1, 1, 1) : new Unity.Color(Dark.R, Dark.G, Dark.B, can ? 1 : 0.55f));
        }
    }

    /// <summary>What is on the page that is shown, if that has changed. Its picture only when it isn't the same.</summary>
    private static void DrawPage()
    {
        var emotes = Emotes.OnPage;
        int slices = Emotes.Slices;
        long kinds = 0;
        for (int i = 0; i < slices; i++) kinds |= (i >= emotes.Length ? 2L : Emotes.WithOther(emotes[i]) ? 1L : 0) << (2 * i);
        var now = (Emotes.Page, Lang.Revision, slices, kinds);
        if (now == _wheelDrawn) return;
        if (slices != _wheelDrawn.slices) Paint(Il2Cpp.Target(_wheelSlice), WheelPicture(slices, kinds, lit: true));
        if ((slices, kinds) != (_wheelDrawn.slices, _wheelDrawn.kinds)) Paint(Il2Cpp.Target(_wheelRing), WheelPicture(slices, kinds, lit: false));
        for (int i = 0; i < _wheelNames.Length; i++)
        {
            var name = Il2Cpp.Target(_wheelNames[i]);
            Unity.SetActive(Unity.ComponentGameObject(name), i < emotes.Length);
            if (i >= emotes.Length) continue;
            var (sin, cos) = MathF.SinCos(MathF.Tau * i / slices);
            const float at = (WheelInner + WheelOuter) / 2 * WheelSize / 2;
            Middle(ComponentRt(name), sin * at, cos * at, 130, 80);
            Say(name, Emotes.NameOf(emotes[i]));
        }
        (_wheelDrawn, _wheelLit) = (now, -3); // the colours again too
    }

    private static void BuildWheel(nint canvas)
    {
        var go = NewGo("QCMP_Wheel");
        var ring = Picture(go, ref _wheelRing);
        var t = ComponentRt(ring);
        Unity.SetParent(t, canvas, false);
        Middle(t, 0, 0, WheelSize, WheelSize);

        var pointerGo = NewGo("Pointer");
        var pointer = Picture(pointerGo, ref _wheelSlice);
        Unity.SetParent(ComponentRt(pointer), t, false);
        Middle(ComponentRt(pointer), 0, 0, WheelSize, WheelSize);
        Replace(ref _wheelPointer, pointer);

        for (int i = 0; i < _wheelNames.Length; i++)
        {
            var name = Text("Name", t, 27, true, 514 /* Center */);
            Fit(name);
            Replace(ref _wheelNames[i], name);
        }
        var middle = Text("Middle", t, 27, false, 514);
        Fit(middle);
        SetColor(middle, Dark);
        Middle(ComponentRt(middle), 0, 0, WheelInner * WheelSize - 60, WheelInner * WheelSize - 60);
        Replace(ref _wheelText, middle);
        Replace(ref _wheel, go);
        (_wheelShown, _wheelDrawn, _wheelSaid) = (true, default, "");
    }

    /// <summary>Smaller letters rather than a word cut in two.</summary>
    private static void Fit(nint text)
    {
        float least = 15, most = 27;
        byte yes = 1;
        Call(text, "set_fontSizeMin", (nint)(&least));
        Call(text, "set_fontSizeMax", (nint)(&most));
        Call(text, "set_enableAutoSizing", (nint)(&yes));
    }

    private static void Middle(nint rt, float x, float y, float w, float h)
    {
        Vec2 middle = new(0.5f, 0.5f), at = new(x, y);
        Il2Cpp.Invoke(_rtAnchorMin, rt, (nint)(&middle));
        Il2Cpp.Invoke(_rtAnchorMax, rt, (nint)(&middle));
        Il2Cpp.Invoke(_rtPivot, rt, (nint)(&middle));
        Il2Cpp.Invoke(_rtPos, rt, (nint)(&at));
        Size(rt, new Vec2(w, h));
    }

    private static nint Picture(nint go, ref nint keep)
    {
        Replace(ref keep, NewTexture(WheelPixels));
        return RawImage(go, Il2Cpp.Target(keep));
    }

    /// <summary>A square one, for Paint.</summary>
    private static nint NewTexture(int size)
    {
        var klass = Il2Cpp.Class(Core, "UnityEngine", "Texture2D");
        var texture = Il2Cpp.New(klass);
        int rgba32 = 4;
        byte mipmaps = 1;
        Il2Cpp.Invoke(Il2Cpp.Method(klass, ".ctor", "System.Int32", "System.Int32", "UnityEngine.TextureFormat", "System.Boolean"),
            texture, (nint)(&size), (nint)(&size), (nint)(&rgba32), (nint)(&mipmaps));
        return texture;
    }

    private static nint RawImage(nint go, nint texture)
    {
        var raw = Add(go, Il2Cpp.TypeObject(Il2Cpp.Class(UI, "UnityEngine.UI", "RawImage")));
        Call(raw, "set_texture", texture);
        SetRaycast(raw, false);
        return raw;
    }

    private static void Paint(nint texture, byte[] pixels)
    {
        var klass = Il2Cpp.Class(Core, "UnityEngine", "Texture2D");
        byte yes = 1, no = 0;
        Il2Cpp.Invoke(Il2Cpp.Method(klass, "LoadRawTextureData", "System.Byte[]"), texture, Il2Cpp.NewArray(Il2Cpp.Class("mscorlib", "System", "Byte"), pixels.Length, pixels));
        Il2Cpp.Invoke(Il2Cpp.Method(klass, "Apply", "System.Boolean", "System.Boolean"), texture, (nint)(&yes), (nint)(&no));
    }

    /// <summary>The wheel, or (lit) the slice at the top as it is when pointed at. With room for the smaller sizes, which Apply works out.</summary>
    private static byte[] WheelPicture(int count, long kinds, bool lit)
    {
        var pixels = new byte[(WheelPixels * WheelPixels * 4 * 4 - 4) / 3];
        const float half = WheelPixels / 2f;
        Parallel.For(0, WheelPixels, y =>
        {
            for (int x = 0; x < WheelPixels; x++)
            {
                float dx = (x + 0.5f - half) / half, dy = (y + 0.5f - half) / half, r = MathF.Sqrt(dx * dx + dy * dy); // up is up
                float turn = MathF.Atan2(dx, dy) / MathF.Tau * count; // in slices, from the top, clockwise
                int slice = ((int)MathF.Round(turn) % count + count) % count;
                float side = (0.5f - MathF.Abs(turn - MathF.Round(turn))) / count * MathF.Tau * r; // to the slice's edge
                float edge = MathF.Min(side - 0.008f, MathF.Min(r - WheelInner, WheelOuter - r)), disc = WheelInner - 0.025f - r;
                long kind = lit ? 0 : kinds >> (2 * slice) & 3;
                var (red, green, blue) = lit ? Orange : kind == 1 ? Leaf : Cream;
                if (!lit && disc > 0) (edge, red, green, blue, kind) = (disc, Cream.R, Cream.G, Cream.B, 0);
                if (lit && slice != 0) edge = -1;
                float alpha = Math.Clamp(edge * half + 0.5f, 0, 1), rim = lit ? 0 : Math.Clamp((0.008f - edge) * half + 0.5f, 0, 1);
                int at = (y * WheelPixels + x) * 4;
                pixels[at] = (byte)(red + (Rim.R - red) * rim);
                pixels[at + 1] = (byte)(green + (Rim.G - green) * rim);
                pixels[at + 2] = (byte)(blue + (Rim.B - blue) * rim);
                pixels[at + 3] = (byte)(alpha * (kind == 2 ? 110 : 247)); // without an emote: paler
            }
        });
        return pixels;
    }

    // ---------------------------------------------------------------- our keys, in the game's Settings

    /// <summary>point: the one that points at a place, else the wheel's.</summary>
    private sealed class KeyLine(bool point)
    {
        public readonly bool Point = point;
        public nint Line, Button, Label; // gchandles
        public string Shown = "";
    }

    private static readonly KeyLine[] _keyLines = [new(point: false), new(point: true)];
    private static bool _keyBroken;

    /// <summary>While the main or the pause menu is there.</summary>
    private static void KeyLineTick()
    {
        if (_keyBroken) return;
        try
        {
            foreach (var key in _keyLines)
                if (!Unity.Alive(Il2Cpp.Target(key.Line))) BuildKeyLine(key);
            var line = Il2Cpp.Target(_keyLines[0].Line);
            if (!Unity.Alive(line)) return;
            if (Emotes.Listening && Il2Cpp.UnboxValue<byte>(Call(line, "get_activeInHierarchy")) == 0) Emotes.StopListening();
            Emotes.TakeKey();
            foreach (var key in _keyLines) SetText(key.Label, ref key.Shown, Emotes.KeyText(key.Point));
        }
        catch (Exception e)
        {
            _keyBroken = true;
            Emotes.StopListening();
            Log.Error("our keys in Settings (left out; emote_key and ping_key in qcmp.ini still work)", e);
        }
    }

    /// <summary>For the tests: shows the game's Controls tab, with our lines at the bottom of it, and presses the button of one.</summary>
    public static void PressKeyButton(bool point)
    {
        var button = Il2Cpp.Target(_keyLines[point ? 1 : 0].Button);
        if (!Unity.Alive(button)) throw new InvalidOperationException("our keys aren't in Settings");
        var settings = Probe.AllLoaded(_tabScreenClass).First(s => s != 0 && Probe.Name(s) == "Settings");
        int controls = 4;
        Call(settings, "SetIndex", (nint)(&controls));
        Il2Cpp.Invoke(Il2Cpp.Method(_manager, "SetSelection", "UnityEngine.GameObject"), 0, Unity.ComponentGameObject(button));
        Pressed(button);
    }

    private static void BuildKeyLine(KeyLine key)
    {
        if (!Unity.Alive(Il2Cpp.Target(_screen))) return; // the samples come with it
        var settings = Probe.AllLoaded(_tabScreenClass).FirstOrDefault(s => s != 0 && Probe.Name(s) == "Settings");
        if (settings == 0) return;
        var list = Child(Unity.ComponentTransform(settings), "Content/TabPanels/Controls/Scroll View/Viewport/Content");
        var line = Copy(Unity.ComponentGameObject(Child(list, "Map")), key.Point ? "QCMP_PingKey" : "QCMP_EmoteKey");
        var t = Unity.GameObjectTransform(line);
        if (key.Point) SayTr(OwnText(Child(t, "Label")), "Point here");
        else SayTr(OwnText(Child(t, "Label")), "Emotes");
        // Its button is what gets selected, not the line; and it shows our key, not the map's.
        foreach (var c in Components(line, false))
            if (Il2Cpp.ClassName(Il2Cpp.ObjectClass(c)) is "SelectableAnimator" or "SelectableAudio" or "AutoScrollChild") Il2Cpp.Invoke(_destroyNow, 0, c);
        Il2Cpp.Invoke(_destroyNow, 0, Component(line, "Selectable"));
        var place = Child(t, "Content");
        Il2Cpp.Invoke(_destroyNow, 0, Unity.ComponentGameObject(Child(place, "PromptIcon")));
        var button = Copy(Il2Cpp.Target(_buttonSample), "Key");
        var buttonT = Unity.GameObjectTransform(button);
        var control = NoClicks(Component(button, "Button"));
        var label = OwnText(Child(buttonT, "Label"));
        Unity.SetParent(buttonT, place, false);
        Middle(buttonT, 0, 0, 420, 72);
        Unity.SetActive(button, true);
        Unity.SetActive(line, true);
        Unity.SetParent(t, list, false);
        Replace(ref key.Button, control);
        Replace(ref key.Label, label);
        Replace(ref key.Line, line);
        key.Shown = "";
    }
}
