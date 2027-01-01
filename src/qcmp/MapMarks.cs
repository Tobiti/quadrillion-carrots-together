using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Marks on the game's own map, which draws one for every WorldMapMarker there is in the world. It does nearly all of it by itself: it finds
/// the place, shows a mark only on the layer that the thing is in (surface, cave, island), and takes it away when the thing is switched
/// off or gone. So a friend's mark comes and goes with their figure: there is none while they are away, load or sit in the menu. Only
/// the names are drawn here, and only while the map is open.
/// </summary>
internal static unsafe class MapMarks
{
    private const string Core = "UnityEngine.CoreModule", Game = "Assembly-CSharp", UI = "QuadrillionCarrots.UI";
    // The player's own mark has the size 24 and the priority 100, which puts it above all others. Robots: 12 and 0.
    private const float FriendSize = 24, PlaceSize = 16, NameHeight = 19;
    private const int FriendPriority = 90, PlacePriority = 80, Pixels = 64;

    [StructLayout(LayoutKind.Sequential)] private struct Point(float x, float y) { public float X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential)] private struct Box(float w, float h) { public float X = 0, Y = 0, W = w, H = h; }

    private sealed class Friend(byte id, nint mark)
    {
        public readonly byte Id = id;
        public readonly nint Mark = mark;
        public nint Label;
        public string Name = "";
        public float HalfWidth;
        public Point Anchor, At; // as the label has them
        public bool Shown;
    }

    private static readonly List<Friend> Friends = []; // those whose figure is gone fall out by themselves: DropGone
    private static nint _markerClass, _screenClass, _updateOrig, _activeSelf, _getLayer, _setLayer, _getAnchorMin, _setAnchorMin, _setAnchorMax, _setAt, _getRect,
        _setOutline, _getWidth, _textureClass, _newTexture, _loadPixels, _apply, _newSprite, _setHideFlags;
    private static int _iconOff, _colorOff, _wavesOff, _sizeOff, _priorityOff, _turnsOff, _mapOff, _imagesOff;
    private static nint _arrow, _dot, _ring;
    private static bool _broken, _namesBroken;

    public static void Init()
    {
        var marker = Il2Cpp.Class(Game, UI, "WorldMapMarker");
        _iconOff = Il2Cpp.FieldOffset(marker, "_icon");
        _colorOff = Il2Cpp.FieldOffset(marker, "_color");
        _wavesOff = Il2Cpp.FieldOffset(marker, "_pulseTexture");
        _sizeOff = Il2Cpp.FieldOffset(marker, "_size");
        _priorityOff = Il2Cpp.FieldOffset(marker, "_priority");
        _turnsOff = Il2Cpp.FieldOffset(marker, "_rotateWithObject");
        _screenClass = Il2Cpp.Class(Game, UI, "WorldMapScreen");
        _mapOff = Il2Cpp.FieldOffset(_screenClass, "_mapRect");
        _imagesOff = Il2Cpp.TableField<nint, nint>(_screenClass, "_markers");
        var go = Il2Cpp.Class(Core, "UnityEngine", "GameObject");
        _activeSelf = Il2Cpp.Method(go, "get_activeSelf", 0);
        _getLayer = Il2Cpp.Method(go, "get_layer", 0);
        _setLayer = Il2Cpp.Method(go, "set_layer", 1);
        var rt = Il2Cpp.Class(Core, "UnityEngine", "RectTransform");
        _getAnchorMin = Il2Cpp.Method(rt, "get_anchorMin", 0);
        _setAnchorMin = Il2Cpp.Method(rt, "set_anchorMin", 1);
        _setAnchorMax = Il2Cpp.Method(rt, "set_anchorMax", 1);
        _setAt = Il2Cpp.Method(rt, "set_anchoredPosition", 1);
        _getRect = Il2Cpp.Method(rt, "get_rect", 0);
        var text = Il2Cpp.Class("Unity.TextMeshPro", "TMPro", "TMP_Text");
        _setOutline = Il2Cpp.Method(text, "set_outlineWidth", 1);
        _getWidth = Il2Cpp.Method(text, "get_preferredWidth", 0);
        _textureClass = Il2Cpp.Class(Core, "UnityEngine", "Texture2D");
        _newTexture = Il2Cpp.Method(_textureClass, ".ctor", "System.Int32", "System.Int32", "UnityEngine.TextureFormat", "System.Boolean");
        _loadPixels = Il2Cpp.Method(_textureClass, "LoadRawTextureData", "System.Byte[]");
        _apply = Il2Cpp.Method(_textureClass, "Apply", "System.Boolean", "System.Boolean");
        _newSprite = Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "Sprite"), "Create", "UnityEngine.Texture2D", "UnityEngine.Rect", "UnityEngine.Vector2", "System.Single");
        _setHideFlags = Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "Object"), "set_hideFlags", 1);
        _updateOrig = Hooks.Install(Il2Cpp.Method(_screenClass, "UpdateMarkers", 0), (nint)(delegate* unmanaged<nint, nint, void>)&UpdateMarkersHook,
            "WorldMapScreen.UpdateMarkers");
        _markerClass = marker; // all is there
    }

    /// <summary>Puts a mark on the map that goes where this object goes, and is gone when that is. Pulse: with the waves the game draws
    /// around something that is new. Once more for the same object changes its mark. The map leaves out what isn't in the scene of the
    /// world, such as objects that stay from world to world (DontDestroyOnLoad).</summary>
    public static void Put(nint gameObject, Unity.Color color, bool pulse) => Mark(gameObject, color, pulse, friend: false);

    /// <summary>A friend's figure: a mark like this player's own, in the friend's colour and with the name.</summary>
    public static void Add(byte id, nint gameObject)
    {
        DropGone(); // whoever never opens the map collects none either
        if (Mark(gameObject, PlayerColors.For(id), pulse: false, friend: true) is not 0 and var mark) Friends.Add(new(id, Il2Cpp.Pin(mark)));
    }

    private static nint Mark(nint go, Unity.Color color, bool pulse, bool friend)
    {
        if (_broken || _markerClass == 0) return 0; // 0: this part of the mod is off
        try
        {
            // White pictures of our own: the map multiplies them with the colour, and the game's one for the player is green already.
            var icon = friend ? Icon(ref _arrow, Arrow) : Icon(ref _dot, Dot);
            if (pulse && _ring == 0) _ring = Keep(Picture(Ring));
            var mark = Unity.GetComponent(go, _markerClass);
            if (mark == 0) mark = Unity.AddComponent(go, _markerClass);
            Il2Cpp.SetRef(mark, _iconOff, icon);
            Il2Cpp.SetRef(mark, _wavesOff, pulse ? Il2Cpp.Target(_ring) : 0); // the waves without a picture of their own are always orange
            *(Unity.Color*)(mark + _colorOff) = color;
            *(float*)(mark + _sizeOff) = friend ? FriendSize : PlaceSize;
            *(int*)(mark + _priorityOff) = friend ? FriendPriority : PlacePriority;
            *(byte*)(mark + _turnsOff) = friend ? (byte)1 : (byte)0;
            return mark;
        }
        catch (Exception e)
        {
            _broken = true;
            Log.Error("marks on the map (left out)", e);
            return 0;
        }
    }

    // ---------------------------------------------------------------- the friends' names

    /// <summary>Once per frame while the map is open, and only then.</summary>
    [UnmanagedCallersOnly]
    private static void UpdateMarkersHook(nint self, nint method)
    {
        ((delegate* unmanaged<nint, nint, void>)_updateOrig)(self, method);
        if (_namesBroken || Friends.Count == 0 || Groups.Menu.Off) return; // the menu makes the letters
        try { ShowNames(self); }
        catch (Exception e)
        {
            _namesBroken = true;
            Log.Error("names on the map (left out)", e);
            try { foreach (var f in Friends) Show(f, false); } catch (Exception again) { Log.Error("names on the map", again); }
        }
    }

    private static void ShowNames(nint screen)
    {
        DropGone();
        var map = *(nint*)(screen + _mapOff);
        var size = Il2Cpp.UnboxValue<Box>(Il2Cpp.Invoke(_getRect, map));
        var images = Il2Cpp.Table<nint, nint>(*(nint*)(screen + _imagesOff));
        Span<(float X, float Y, float HalfWidth)> others = stackalloc (float, float, float)[Friends.Count];
        int n = 0;
        foreach (var f in Friends)
        {
            nint mark = Il2Cpp.Target(f.Mark), image = 0;
            foreach (ref readonly var e in images)
                if (e.Used && e.Key == mark) { image = e.Value; break; }
            // The image belongs to the game, which uses it for something else next. So the label isn't a part of it.
            if (image == 0 || !Il2Cpp.Flag(_activeSelf, Unity.ComponentGameObject(image))) { Show(f, false); continue; }
            var name = Session.Net is { } net && net.Peers.TryGetValue(f.Id, out var peer) ? peer.Name : "";
            if (name != f.Name || !Unity.Alive(Il2Cpp.Target(f.Label))) Write(f, map, name); // gone with the world before, for example
            Show(f, true);
            var anchor = Il2Cpp.UnboxValue<Point>(Il2Cpp.Invoke(_getAnchorMin, Unity.ComponentTransform(image)));
            // Below the mark, and where friends are close together one name below the other.
            float x = anchor.X * size.W, middle = anchor.Y * size.H, y = middle - FriendSize / 2;
            for (int i = 0; i < n; i++)
                if (MathF.Abs(x - others[i].X) < f.HalfWidth + others[i].HalfWidth && MathF.Abs(y - others[i].Y) < NameHeight - 1)
                    (y, i) = (others[i].Y - NameHeight, -1); // from the first one again: always further down, so it ends
            others[n++] = (x, y, f.HalfWidth);
            var at = new Point(0, y - middle);
            var label = Unity.ComponentTransform(Il2Cpp.Target(f.Label));
            if (anchor.X != f.Anchor.X || anchor.Y != f.Anchor.Y)
            {
                Il2Cpp.Invoke(_setAnchorMin, label, (nint)(&anchor));
                Il2Cpp.Invoke(_setAnchorMax, label, (nint)(&anchor));
                f.Anchor = anchor;
            }
            if (MathF.Abs(at.Y - f.At.Y) < 0.01f) continue;
            Il2Cpp.Invoke(_setAt, label, (nint)(&at));
            f.At = at;
        }
    }

    private static void Write(Friend f, nint map, string name)
    {
        var old = Il2Cpp.Target(f.Label);
        if (Unity.Alive(old)) Unity.Destroy(Unity.ComponentGameObject(old));
        Il2Cpp.Free(f.Label);
        f.Label = 0;
        var shown = name.Length > 0 ? name : Trf($"Player {f.Id}");
        var label = Menu.MapName(map, $"<color={PlayerColors.Hex(f.Id)}>{Menu.Plain(shown)}</color>");
        (f.Label, f.Name, f.Shown, f.Anchor, f.At) = (Il2Cpp.Pin(label), name, true, new(-1, -1), default);
        int layer = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_getLayer, Unity.ComponentGameObject(map)));
        Il2Cpp.Invoke(_setLayer, Unity.ComponentGameObject(label), (nint)(&layer));
        float outline = 0.25f; // dark, as over the players' heads: readable on grass and water
        Il2Cpp.Invoke(_setOutline, label, (nint)(&outline));
        f.HalfWidth = Il2Cpp.UnboxValue<float>(Il2Cpp.Invoke(Il2Cpp.Virtual(label, _getWidth), label)) / 2;
    }

    private static void Show(Friend f, bool shown)
    {
        if (f.Shown == shown) return;
        f.Shown = shown;
        if (Il2Cpp.Target(f.Label) is var label && Unity.Alive(label)) Unity.SetActive(Unity.ComponentGameObject(label), shown);
    }

    private static void DropGone()
    {
        for (int i = Friends.Count - 1; i >= 0; i--)
        {
            var f = Friends[i];
            if (Unity.Alive(Il2Cpp.Target(f.Mark))) continue;
            if (Il2Cpp.Target(f.Label) is var label && Unity.Alive(label)) Unity.Destroy(Unity.ComponentGameObject(label));
            Il2Cpp.Free(f.Mark);
            Il2Cpp.Free(f.Label);
            Friends.RemoveAt(i);
        }
    }

    // ---------------------------------------------------------------- the pictures

    private static nint Icon(ref nint kept, Func<float, float, (float, float)> look)
    {
        if (kept != 0) return Il2Cpp.Target(kept);
        var picture = Picture(look);
        Keep(picture);
        var all = new Box(Pixels, Pixels);
        var middle = new Point(0.5f, 0.5f);
        float perUnit = 100;
        var icon = Il2Cpp.Invoke(_newSprite, 0, picture, (nint)(&all), (nint)(&middle), (nint)(&perUnit));
        kept = Keep(icon);
        return icon;
    }

    /// <summary>For good, also when a world is left and the game throws out what no scene uses.</summary>
    private static nint Keep(nint asset)
    {
        int dontUnload = 32;
        Il2Cpp.Invoke(_setHideFlags, asset, (nint)(&dontUnload));
        return Il2Cpp.Pin(asset);
    }

    private static nint Picture(Func<float, float, (float, float)> look)
    {
        var texture = Il2Cpp.New(_textureClass);
        int size = Pixels, rgba32 = 4;
        byte yes = 1, no = 0; // with smaller sizes, or the small marks flicker when they move
        Il2Cpp.Invoke(_newTexture, texture, (nint)(&size), (nint)(&size), (nint)(&rgba32), (nint)(&yes));
        var pixels = Paint(look);
        Il2Cpp.Invoke(_loadPixels, texture, Il2Cpp.NewArray(Il2Cpp.Class("mscorlib", "System", "Byte"), pixels.Length, pixels));
        Il2Cpp.Invoke(_apply, texture, (nint)(&yes), (nint)(&no));
        return texture;
    }

    /// <summary>From the lower left. look: how light and how solid it is at a place, from -1 to 1 to the right and up. Behind the picture is
    /// room for its smaller sizes, which Apply works out.</summary>
    private static byte[] Paint(Func<float, float, (float Light, float Solid)> look)
    {
        var pixels = new byte[(Pixels * Pixels * 4 * 4 - 4) / 3];
        const float half = Pixels / 2f;
        for (int i = 0; i < Pixels * Pixels; i++)
        {
            var (light, solid) = look((i % Pixels + 0.5f) / half - 1, (i / Pixels + 0.5f) / half - 1);
            pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = (byte)(255 * light);
            pixels[i * 4 + 3] = (byte)(255 * solid);
        }
        return pixels;
    }

    /// <summary>A white shape with a darker rim, as the game's marks have. inside: how far it is to the edge, less than 0 outside.</summary>
    private static (float, float) Shape(float inside)
    {
        const float half = Pixels / 2f, rim = 0.16f;
        return (0.5f + 0.5f * Math.Clamp((inside - rim) * half + 0.5f, 0, 1), Math.Clamp(inside * half + 0.5f, 0, 1));
    }

    private static (float, float) Dot(float x, float y) => Shape(0.9f - MathF.Sqrt(x * x + y * y));

    /// <summary>A triangle that points up, where the friend looks, with round corners: all that is near enough to a smaller one.</summary>
    private static (float, float) Arrow(float x, float y)
    {
        const float round = 0.24f, top = 0.64f, bottom = -0.6f, side = 0.6f;
        x = MathF.Abs(x);
        // To its lower edge, and to the one from the lower corner to the top.
        float dx = side, dy = bottom - top, along = Math.Clamp((x * dx + (y - top) * dy) / (dx * dx + dy * dy), 0, 1);
        float toSide = Far(x - along * dx, y - top - along * dy), toBottom = Far(MathF.Max(x - side, 0), y - bottom);
        bool within = y > bottom && x * -dy + (y - top) * dx < 0;
        float near = MathF.Min(toSide, toBottom);
        return Shape(round + (within ? near : -near));
        static float Far(float a, float b) => MathF.Sqrt(a * a + b * b);
    }

    /// <summary>A wave: nothing in the middle, and up to its edge more and more.</summary>
    private static (float, float) Ring(float x, float y)
    {
        float r = MathF.Sqrt(x * x + y * y), rise = Math.Clamp((r - 0.35f) / 0.6f, 0, 1);
        return (1, rise * rise * Math.Clamp((0.96f - r) * (Pixels / 2f) + 0.5f, 0, 1));
    }

    // ---------------------------------------------------------------- for the tests

    private static readonly List<nint> Tried = [];

    /// <summary>
    /// {"cmd":"map"}: what the game's map shows: if it is open, its layer with the part of the world on it (x, z, width, depth), and every
    /// mark that has an image, those with waves too. "put":[x,y,z] with "color":[r,g,b] and "pulse" puts one there, "clear" takes these away.
    /// </summary>
    public static bool HandleCommand(JsonElement req, Utf8JsonWriter w)
    {
        if (req.TryGetProperty("put", out var place))
        {
            var go = Unity.NewGameObject("QCMP_TestPlace");
            Unity.SetPosition(Unity.GameObjectTransform(go), place.ReadVec());
            var c = req.GetProperty("color").ReadVec();
            Put(go, new(c.X, c.Y, c.Z), req.GetProperty("pulse").GetBoolean());
            Tried.Add(Il2Cpp.Pin(go));
        }
        if (req.TryGetProperty("clear", out _))
        {
            foreach (var handle in Tried)
            {
                if (Il2Cpp.Target(handle) is var go && Unity.Alive(go)) Unity.Destroy(go);
                Il2Cpp.Free(handle);
            }
            Tried.Clear();
        }

        nint Ask(nint o, string what) => Il2Cpp.Invoke(Il2Cpp.Virtual(o, Il2Cpp.Method(Il2Cpp.ObjectClass(o), what, 0)), o);
        float[] Numbers(nint boxed, int count) => new Span<float>(Il2Cpp.Unbox(boxed), count).ToArray();
        void List(string name, float[] numbers)
        {
            w.WriteStartArray(name);
            foreach (var x in numbers) w.WriteNumberValue(Math.Round(x, 4));
            w.WriteEndArray();
        }
        int Order(nint component) => Il2Cpp.UnboxValue<int>(Ask(Unity.ComponentTransform(component), "GetSiblingIndex"));

        w.WriteStartArray("friends"); // all there are, also where no layer that is shown has them
        foreach (var f in Friends)
        {
            var mark = Il2Cpp.Target(f.Mark);
            if (!Unity.Alive(mark)) continue;
            w.WriteStartObject();
            w.WriteNumber("id", f.Id);
            w.WriteBoolean("on", Il2Cpp.Flag(Il2Cpp.Method(_markerClass, "get_isActiveAndEnabled", 0), mark));
            var scene = Ask(Unity.ComponentGameObject(mark), "get_scene");
            w.WriteString("scene", Il2Cpp.ReadString(Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(scene), "get_name", 0), (nint)Il2Cpp.Unbox(scene))));
            w.WriteEndObject();
        }
        w.WriteEndArray();

        var screen = _screenClass != 0 ? Unity.FindAny(_screenClass) : 0;
        nint Of(string field) => *(nint*)(screen + Il2Cpp.FieldOffset(_screenClass, field));
        bool open = screen != 0 && Of("_tab") is not 0 and var tab && Il2Cpp.UnboxValue<byte>(Ask(tab, "get_IsVisible")) != 0;
        w.WriteBoolean("open", open);
        if (!open) return true;
        if (Of("_data") is not 0 and var layer)
        {
            w.WriteString("layer", Il2Cpp.ReadString(Ask(layer, "get_LayerName")));
            List("world", Numbers(Ask(layer, "get_WorldBounds"), 4));
        }
        var waves = Il2Cpp.Table<nint, (nint, nint)>(*(nint*)(screen + Il2Cpp.TableField<nint, (nint, nint)>(_screenClass, "_markerPulses")));
        w.WriteStartArray("marks");
        foreach (ref readonly var e in Il2Cpp.Table<nint, nint>(Of("_markers")))
        {
            if (!e.Used || !Unity.Alive(e.Key) || !Unity.Alive(e.Value)) continue;
            w.WriteStartObject();
            w.WriteString("of", Il2Cpp.ReadString(Ask(e.Key, "get_name")));
            w.WriteVec("pos", Unity.GetPosition(Unity.ComponentTransform(e.Key)));
            w.WriteNumber("priority", *(int*)(e.Key + _priorityOff));
            w.WriteBoolean("shown", Il2Cpp.Flag(_activeSelf, Unity.ComponentGameObject(e.Value)));
            List("at", Numbers(Ask(Unity.ComponentTransform(e.Value), "get_anchorMin"), 2));
            List("color", Numbers(Ask(e.Value, "get_color"), 4));
            w.WriteNumber("order", Order(e.Value));
            bool pulses = false;
            foreach (ref readonly var p in waves) pulses |= p.Used && p.Key == e.Key;
            w.WriteBoolean("waves", pulses);
            foreach (var f in Friends)
            {
                if (Il2Cpp.Target(f.Mark) != e.Key) continue;
                w.WriteNumber("friend", f.Id);
                if (f.Shown && Il2Cpp.Target(f.Label) is var label && Unity.Alive(label))
                {
                    w.WriteString("name", Il2Cpp.ReadString(Ask(label, "get_text")));
                    List("name_at", Numbers(Ask(Unity.ComponentTransform(label), "get_anchorMin"), 2));
                    w.WriteNumber("name_down", f.At.Y);
                }
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
        return true;
    }
}

internal static unsafe partial class Menu
{
    /// <summary>A name for the game's map (MapMarks), as large as the names of its zones. Its top is where it is put.</summary>
    public static nint MapName(nint map, string text)
    {
        TextFont();
        var label = Text("QCMP_MapName", map, 18, true, 258 /* Top, in the middle */);
        int noWrap = 0;
        Il2Cpp.Invoke(_tmpSetWrap, label, (nint)(&noWrap));
        var top = new Vec2(0.5f, 1);
        Il2Cpp.Invoke(_rtPivot, ComponentRt(label), (nint)(&top));
        Size(ComponentRt(label), new Vec2(300, 24));
        Say(label, text);
        return label;
    }
}
