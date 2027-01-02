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
    // The player's own mark has the size 24 and the priority 100, which puts it above all others. Robots: 12 and 0. Ours have a light rim around
    // them, and without it they are as large as that one.
    private const float OwnSize = 24, FriendSize = 36, PlaceSize = 26, NameGap = 3;
    private const int OwnPriority = 100, FriendPriority = 90, PlacePriority = 80, Pixels = 64, ArrowPixels = 128;

    [StructLayout(LayoutKind.Sequential)] private struct Point(float x, float y) { public float X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect(float w, float h) { public float X = 0, Y = 0, W = w, H = h; }

    private sealed class Friend(byte id, nint mark)
    {
        public readonly byte Id = id;
        public nint Mark = mark;
        public nint Label, Pill; // the name, and what it is written on
        public string Name = "";
        public float Wide, High; // half of it
        public Point Anchor, At; // as the pill has them
        public Point Where; // in this frame
        public bool Shown, Seen;
    }

    private static readonly List<Friend> Friends = []; // those whose figure is gone fall out by themselves: DropGone
    /// <summary>The player of this PC: the game's mark for them is as green as the third player's, so it says who it is, too.</summary>
    private static readonly Friend Self = new(0, 0);
    private static nint _markerClass, _screenClass, _updateOrig, _activeSelf, _getAnchorMin, _setAnchorMin, _setAnchorMax, _setAt, _getRect, _textureClass, _newTexture, _loadPixels, _apply, _newSprite, _setHideFlags;
    private static int _iconOff, _colorOff, _wavesOff, _sizeOff, _priorityOff, _turnsOff, _mapOff, _imagesOff;
    private static readonly nint[] _arrows = new nint[PlayerColors.Palette.Length]; // gchandles, as the next two
    private static nint _dot, _ring;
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
        var rt = Il2Cpp.Class(Core, "UnityEngine", "RectTransform");
        _getAnchorMin = Il2Cpp.Method(rt, "get_anchorMin", 0);
        _setAnchorMin = Il2Cpp.Method(rt, "set_anchorMin", 1);
        _setAnchorMax = Il2Cpp.Method(rt, "set_anchorMax", 1);
        _setAt = Il2Cpp.Method(rt, "set_anchoredPosition", 1);
        _getRect = Il2Cpp.Method(rt, "get_rect", 0);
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
    public static void Put(nint gameObject, Unity.Color color, bool pulse) => Mark(gameObject, color, pulse);

    /// <summary>A friend's figure: a mark like this player's own, in the friend's colour and with the name.</summary>
    public static void Add(byte id, nint gameObject)
    {
        DropGone(); // whoever never opens the map collects none either
        if (Mark(gameObject, PlayerColors.For(id), pulse: false, PlayerColors.Index(id)) is not 0 and var mark) Friends.Add(new(id, Il2Cpp.Pin(mark)));
    }

    /// <summary>arrow: for a friend, which of the players' colours it has.</summary>
    private static nint Mark(nint go, Unity.Color color, bool pulse, int arrow = -1)
    {
        bool friend = arrow >= 0;
        if (_broken || _markerClass == 0) return 0; // 0: this part of the mod is off
        try
        {
            // Pictures of our own: the map multiplies them with the colour, and the game's one for the player is green already. A friend's has
            // its colours in it, as its rim has another one; a place's is white, because its waves have the mark's colour.
            var icon = friend ? Icon(ref _arrows[arrow], ArrowPixels, size => Pictures.Arrow(size, new(color.R, color.G, color.B)))
                : Icon(ref _dot, Pixels, size => Pictures.Paint(size, Dot));
            if (pulse && _ring == 0) _ring = Keep(Picture(Pixels, size => Pictures.Paint(size, Ring)));
            var mark = Unity.GetComponent(go, _markerClass);
            if (mark == 0) mark = Unity.AddComponent(go, _markerClass);
            Il2Cpp.SetRef(mark, _iconOff, icon);
            Il2Cpp.SetRef(mark, _wavesOff, pulse ? Il2Cpp.Target(_ring) : 0); // the waves without a picture of their own are always orange
            *(Unity.Color*)(mark + _colorOff) = friend ? new(1, 1, 1) : color;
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
            try { foreach (var f in Friends.Append(Self)) Show(f, false); } catch (Exception again) { Log.Error("names on the map", again); }
        }
    }

    private static void ShowNames(nint screen)
    {
        DropGone();
        var map = *(nint*)(screen + _mapOff);
        var size = Il2Cpp.UnboxValue<Rect>(Il2Cpp.Invoke(_getRect, map));
        var images = Il2Cpp.Table<nint, nint>(*(nint*)(screen + _imagesOff));
        // First all the marks, then the names, where none of them covers a mark or another name.
        Span<Pictures.Box> taken = stackalloc Pictures.Box[2 * Friends.Count + 2];
        int n = 0;
        foreach (var f in Friends)
        {
            nint mark = Il2Cpp.Target(f.Mark), image = 0;
            foreach (ref readonly var e in images)
                if (e.Used && e.Key == mark) { image = e.Value; break; }
            if (See(f, image, size)) taken[n++] = new(f.Where.X, f.Where.Y, FriendSize / 2, FriendSize / 2);
        }
        nint own = 0;
        if (n > 0) // alone on this layer nobody is taken for somebody else
            foreach (ref readonly var e in images)
                if (e.Used && Unity.Alive(e.Key) && *(int*)(e.Key + _priorityOff) == OwnPriority) { own = e.Value; break; }
        if (See(Self, own, size)) taken[n++] = new(Self.Where.X, Self.Where.Y, OwnSize / 2, OwnSize / 2);
        foreach (var f in Friends)
            if (f.Seen) ShowName(f, map, taken, ref n, size, FriendSize / 2, Session.Net is { } net && net.Peers.TryGetValue(f.Id, out var peer) && peer.Name.Length > 0 ? peer.Name : null);
        if (Self.Seen) ShowName(Self, map, taken, ref n, size, OwnSize / 2, Tr("You"));
    }

    /// <summary>Is its mark to be seen, and where? The image belongs to the game, which uses it for something else next. So the name isn't a part of it.</summary>
    private static bool See(Friend f, nint image, Rect map)
    {
        f.Seen = image != 0 && Il2Cpp.Flag(_activeSelf, Unity.ComponentGameObject(image));
        if (!f.Seen) { Show(f, false); return false; }
        var at = Il2Cpp.UnboxValue<Point>(Il2Cpp.Invoke(_getAnchorMin, Unity.ComponentTransform(image)));
        f.Where = new(at.X * map.W, at.Y * map.H);
        return true;
    }

    private static void ShowName(Friend f, nint map, Span<Pictures.Box> taken, ref int n, Rect size, float mark, string? name)
    {
        name ??= Trf($"Player {f.Id}");
        if (name != f.Name || !Unity.Alive(Il2Cpp.Target(f.Pill))) Write(f, map, name); // gone with the world before, for example
        Show(f, true);
        var place = taken[n] = Pictures.Beside(taken[..n], f.Where.X, f.Where.Y, f.Wide, f.High, mark + NameGap);
        n++;
        var (anchor, at) = (new Point(f.Where.X / size.W, f.Where.Y / size.H), new Point(place.X - f.Where.X, place.Y - f.Where.Y));
        var pill = Il2Cpp.Target(f.Pill);
        if (anchor.X != f.Anchor.X || anchor.Y != f.Anchor.Y)
        {
            Il2Cpp.Invoke(_setAnchorMin, pill, (nint)(&anchor));
            Il2Cpp.Invoke(_setAnchorMax, pill, (nint)(&anchor));
            f.Anchor = anchor;
        }
        if (MathF.Abs(at.X - f.At.X) + MathF.Abs(at.Y - f.At.Y) < 0.01f) return;
        Il2Cpp.Invoke(_setAt, pill, (nint)(&at));
        f.At = at;
    }

    private static void Write(Friend f, nint map, string name)
    {
        Erase(f);
        var (pill, label, wide, high) = Menu.MapName(map, name);
        (f.Pill, f.Label, f.Name, f.Shown, f.Anchor, f.At) = (Il2Cpp.Pin(pill), Il2Cpp.Pin(label), name, true, new(-1, -1), default);
        (f.Wide, f.High) = (wide / 2, high / 2);
    }

    private static void Erase(Friend f)
    {
        if (Il2Cpp.Target(f.Pill) is var pill && Unity.Alive(pill)) Unity.Destroy(Unity.ComponentGameObject(pill));
        Il2Cpp.Free(f.Pill);
        Il2Cpp.Free(f.Label);
        f.Pill = f.Label = 0;
    }

    private static void Show(Friend f, bool shown)
    {
        if (f.Shown == shown) return;
        f.Shown = shown;
        if (Il2Cpp.Target(f.Pill) is var pill && Unity.Alive(pill)) Unity.SetActive(Unity.ComponentGameObject(pill), shown);
    }

    private static void DropGone()
    {
        for (int i = Friends.Count - 1; i >= 0; i--)
        {
            var f = Friends[i];
            if (Unity.Alive(Il2Cpp.Target(f.Mark))) continue;
            Erase(f);
            Il2Cpp.Free(f.Mark);
            Friends.RemoveAt(i);
        }
    }

    // ---------------------------------------------------------------- the pictures

    private static nint Icon(ref nint kept, int pixels, Func<int, byte[]> draw)
    {
        if (kept != 0) return Il2Cpp.Target(kept);
        var picture = Picture(pixels, draw);
        Keep(picture);
        var all = new Rect(pixels, pixels);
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

    private static nint Picture(int size, Func<int, byte[]> draw)
    {
        var texture = Il2Cpp.New(_textureClass);
        int rgba32 = 4;
        byte yes = 1, no = 0; // with smaller sizes, or the small marks flicker when they move
        Il2Cpp.Invoke(_newTexture, texture, (nint)(&size), (nint)(&size), (nint)(&rgba32), (nint)(&yes));
        var pixels = draw(size);
        Il2Cpp.Invoke(_loadPixels, texture, Il2Cpp.NewArray(Il2Cpp.Class("mscorlib", "System", "Byte"), pixels.Length, pixels));
        Il2Cpp.Invoke(_apply, texture, (nint)(&yes), (nint)(&no));
        return texture;
    }

    /// <summary>A white spot in a dark ring, and around that a white one: on grass, sand and water one of them can be seen.</summary>
    private static Pictures.Ink Dot(float x, float y)
    {
        float inside = 0.95f - MathF.Sqrt(x * x + y * y);
        float Within(float far) => Math.Clamp((inside - far) * (Pixels / 2f) + 0.5f, 0, 1);
        float light = 1 - 0.6f * (Within(0.2f) - Within(0.42f));
        return new(light, light, light, Within(0));
    }

    /// <summary>A wave: nothing in the middle, and up to its edge more and more.</summary>
    private static Pictures.Ink Ring(float x, float y)
    {
        float r = MathF.Sqrt(x * x + y * y), rise = Math.Clamp((r - 0.35f) / 0.6f, 0, 1);
        return new(1, 1, 1, rise * rise * Math.Clamp((0.96f - r) * (Pixels / 2f) + 0.5f, 0, 1));
    }

    // ---------------------------------------------------------------- for the tests

    private static readonly List<nint> Tried = [];

    /// <summary>
    /// {"cmd":"map"}: what the game's map shows: if it is open, its layer with the part of the world on it (x, z, width, depth), and every
    /// mark that has an image, those with waves too. "size": of the map, in the units of "name_off" and "name_size" (half of it). "put":[x,y,z] with "color":[r,g,b] and "pulse" puts one there, "clear" takes these away.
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
        List("size", Numbers(Ask(Of("_mapRect"), "get_rect"), 4)[2..]);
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
            var color = Numbers(Ask(e.Value, "get_color"), 4);
            var icon = Ask(e.Value, "get_sprite");
            if (Array.FindIndex(_arrows, a => a != 0 && Il2Cpp.Target(a) == icon) is >= 0 and var which && PlayerColors.Palette[which] is var painted)
                (color[0], color[1], color[2]) = (color[0] * painted.R, color[1] * painted.G, color[2] * painted.B); // it has its colour in it
            List("color", color);
            w.WriteNumber("order", Order(e.Value));
            bool pulses = false;
            foreach (ref readonly var p in waves) pulses |= p.Used && p.Key == e.Key;
            w.WriteBoolean("waves", pulses);
            bool self = *(int*)(e.Key + _priorityOff) == OwnPriority;
            foreach (var f in Friends.Append(Self))
            {
                if (f == Self ? !self : Il2Cpp.Target(f.Mark) != e.Key) continue;
                if (f != Self) w.WriteNumber("friend", f.Id);
                if (f.Shown && Il2Cpp.Target(f.Label) is var label && Unity.Alive(label))
                {
                    w.WriteString("name", Il2Cpp.ReadString(Ask(label, "get_text")));
                    List("name_at", Numbers(Ask(Il2Cpp.Target(f.Pill), "get_anchorMin"), 2));
                    List("name_off", [f.At.X, f.At.Y]); // from the mark to the middle of the name
                    List("name_size", [f.Wide, f.High]);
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
    /// <summary>A name for the game's map (MapMarks), dark on a light pill. It is put where its middle is to be.</summary>
    public static (nint Pill, nint Label, float Wide, float High) MapName(nint map, string name)
    {
        const float high = 42, edge = 16;
        var pill = Holder("QCMP_MapName", map);
        string text = Plain(name);
        Middle(pill, 0, 0, 0, high);
        var (rim, paper) = (NewRound("Rim", pill, PillRim, high / 2), NewRound("In", pill, PillIn, high / 2 - 2));
        var label = Label(pill, "", 31, Dark, AtMiddle);
        float wide = MathF.Max(high, WidthOf(label, text) + 2 + 2 * edge);
        Say(label, text);
        Size(pill, new Vec2(wide, high));
        At(ComponentRt(rim), 0, 0, wide, high);
        At(ComponentRt(paper), 2, 2, wide - 4, high - 4);
        At(ComponentRt(label), 0, -10, wide, high + 20); // a Chinese line is higher
        int layer = Il2Cpp.UnboxValue<int>(Call(Unity.ComponentGameObject(map), "get_layer"));
        foreach (var part in new[] { pill, rim, paper, label }) Call(Unity.ComponentGameObject(part), "set_layer", (nint)(&layer));
        return (pill, label, wide, high);
    }
}
