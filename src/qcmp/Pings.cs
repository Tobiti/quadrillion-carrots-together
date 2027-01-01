using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Pointing at a place: whoever presses ping_key, or chooses "Point here" on the emote wheel, marks what is in their crosshair for everyone,
/// for 8 seconds. There is one mark for each player. It stays where it was put, whatever becomes of what was there, and changes nothing in
/// the world. It is no emote: with those turned off it still works, as the players who turn them off want to be left alone, and this is for
/// playing together. Main thread, except Key. PingMark.cs has what needs no game.
/// </summary>
internal static unsafe class Pings
{
    private const string Sound = "Confirmation"; // the game's own, by the name of its SoundEffect
    private const int SoundGapMs = 250;          // however many players point at once

    private sealed class Mark
    {
        public readonly PingMark Is = new();
        public string Name = "";
        public nint Object; // gchandle: what the map's mark goes with
    }

    [StructLayout(LayoutKind.Sequential)] private struct Ray { public Vec3 From, Ahead; }

    private static readonly Dictionary<byte, Mark> Marks = new(); // by player
    private static bool _ready, _broken, _any, _mapBroken, _soundBroken;
    private static long _sentMs, _soundMs, _lookedMs;
    private static bool _walks;
    private static nint _camera, _ray, _audio, _play, _place, _nameToLayer;
    // Straight through their code: each is asked in every frame with a mark, and a result of il2cpp_runtime_invoke is a new object each time.
    private static delegate* unmanaged<nint, nint, float> _fov, _aspect;
    private static int _sent, _heard, _shown, _sounds; // for the tests

    public static void Init()
    {
        if (Groups.Menu.Off) throw new InvalidOperationException("no marks without the menu: it makes their texts");
        const string core = "UnityEngine.CoreModule", game = "Assembly-CSharp", ns = "QuadrillionCarrots";
        var main = Il2Cpp.Class(game, ns, "Game");
        _camera = Il2Cpp.Method(main, "get_Camera", 0);
        _audio = Il2Cpp.Method(main, "get_Audio", 0);
        _play = Il2Cpp.Method(Il2Cpp.Class(game, ns, "AudioService"), "PlaySfx", "System.String", "System.Boolean");
        _ray = Il2Cpp.Method(Il2Cpp.Class(game, ns, "PlayerAim"), "GetRay", "UnityEngine.Camera");
        var camera = Il2Cpp.Class(core, "UnityEngine", "Camera");
        _fov = (delegate* unmanaged<nint, nint, float>)Il2Cpp.MethodPointer(Il2Cpp.Method(camera, "get_fieldOfView", 0));
        _aspect = (delegate* unmanaged<nint, nint, float>)Il2Cpp.MethodPointer(Il2Cpp.Method(camera, "get_aspect", 0));
        _place = Il2Cpp.Method(Il2Cpp.Class(core, "UnityEngine", "Transform"), "GetPositionAndRotation", 2);
        _nameToLayer = Il2Cpp.Method(Il2Cpp.Class(core, "UnityEngine", "LayerMask"), "NameToLayer", 1);
        Menu.InitPings();
        _ready = true;
    }

    /// <summary>Another world is loaded, or the session is over.</summary>
    public static void Forget()
    {
        foreach (var m in Marks.Values) TakeOffMap(m);
        Marks.Clear();
        _any = _pressed = false;
        if (_ready && !_broken) Guarded(() => Menu.ShowPings(false));
    }

    private static void Guarded(Action what)
    {
        try { what(); }
        catch (Exception e)
        {
            _broken = true;
            Log.Error("pointing at places (left out)", e);
            try { Menu.ShowPings(false); } catch { }
        }
    }

    // ---------------------------------------------------------------- pointing

    /// <summary>ping_key in qcmp.ini, as a virtual-key code: a key that Config.KeyOf knows, or a mouse button.</summary>
    public static int PointKey = PingMark.MiddleButton;
    private static volatile bool _free, _held, _pressed;

    /// <summary>Every frame, from Chat.Tick: the player walks around in a game with others, without a chat line, wheel or menu.</summary>
    public static void SetFree(bool free) { _free = free; if (!free) _held = false; } // whoever types or has the wheel open gets the key

    public static void LostFocus() => _held = false; // it is let go in another window, and nobody tells this one

    /// <summary>A message of the game window. True when it's ours (the game doesn't see it). The mouse's always get through: the game does
    /// nothing with these buttons while the player walks around, and Unity counts which are down.</summary>
    public static bool Key(uint msg, int wParam)
    {
        if (PingMark.Pressed(msg, wParam) is not var (key, down) || key != PointKey) return false;
        if (!down) { _held = false; return false; }
        if (!_free || _held) return false;
        _held = _pressed = true; // a key repeats while it's down
        return msg == 0x100;
    }

    /// <summary>Marks what the player looks at, for everyone. Nothing happens in a menu or on the map, alone, when there is only sky, or
    /// if the last time was just now.</summary>
    public static void Point()
    {
        if (!_ready || _broken) return;
        Guarded(() =>
        {
            long now = Environment.TickCount64;
            if (Session.Net is not { Connected: true } net || net.Peers.Count == 0 || now - _sentMs < PingMark.SendGapMs
                || !Mod.InGameplay || !Sync.InHostsWorld || !Controller.PlayerWalks() || Aimed() is not { } at) return;
            _sentMs = now;
            Send(net, at);
            Want(net.MyId, at);
        });
    }

    private static void Send(Net net, Vec3 at)
    {
        var ms = new MemoryStream(16);
        using (var w = new BinaryWriter(ms))
        {
            w.Write((byte)Ev.Ping);
            w.WriteVec(at);
        }
        net.SendEvent(ms.ToArray());
        _sent++;
    }

    /// <summary>What is in the crosshair, as the game itself finds what the player can use, or null.</summary>
    private static Vec3? Aimed()
    {
        var camera = Il2Cpp.Invoke(_camera, 0);
        if (!Unity.Alive(camera)) return null;
        var ray = Il2Cpp.UnboxValue<Ray>(Il2Cpp.Invoke(_ray, 0, camera));
        var (seen, things) = Layers();
        var at = Unity.Hit(ray.From, ray.Ahead, PingMark.Reach, seen, triggers: false);
        // Robots and a propeller that lies around can be walked through: they are triggers.
        return Unity.Hit(ray.From, ray.Ahead, at?.DistanceTo(ray.From) ?? PingMark.Reach, things, triggers: true) ?? at;
    }

    private static (int Seen, int Things)? _layers;

    /// <summary>What a player can point at: not the walls that nobody sees, nor themselves, nor what flies by.</summary>
    private static (int Seen, int Things) Layers()
    {
        if (_layers is { } known) return known;
        int seen = ~(Of("Ignore Raycast") | Of("UI") | Of("Player") | Of("First Person") | Of("Invisible Wall") | Of("Invisible Wall Temporary")
            | Of("Projectile") | Of("Airstrike Projectiles"));
        _layers = (seen, Of("Robots") | Of("Carrot Box"));
        return _layers.Value;

        static int Of(string layer) => Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_nameToLayer, 0, Il2Cpp.NewString(layer))) is >= 0 and var n ? 1 << n : 0;
    }

    /// <summary>Another player points at something. Whatever comes, only the last place is kept for each player, and Tick looks how often it changes.</summary>
    public static void Receive(byte origin, BinaryReader r)
    {
        var at = r.ReadVec();
        _heard++;
        // In another world than the host's, or while this one loads, the place means nothing.
        if (!_ready || _broken || Session.Net is not { } net || origin == net.MyId || !net.Peers.ContainsKey(origin) || !Mod.InGameplay || !Sync.InHostsWorld) return;
        Want(origin, at);
    }

    private static void Want(byte player, Vec3 at)
    {
        var place = new Vector3(at.X, at.Y, at.Z);
        if (!PingMark.Fits(place)) return;
        if (!Marks.TryGetValue(player, out var mark)) Marks[player] = mark = new();
        mark.Is.Want(place);
        _any = true;
    }

    // ---------------------------------------------------------------- the marks

    /// <summary>Every frame of a session.</summary>
    public static void Tick()
    {
        if (_pressed) { _pressed = false; Point(); }
        if (_any && !_broken) Guarded(Step);
    }

    private static void Step()
    {
        long now = Environment.TickCount64;
        if (now - _lookedMs >= 100) (_lookedMs, _walks) = (now, Controller.PlayerWalks());
        var net = Session.Net;
        _any = false;
        foreach (var (player, mark) in Marks)
        {
            if (net == null || player != net.MyId && !net.Peers.ContainsKey(player)) { Gone(player, mark); return; } // the next one in the next frame
            bool was = mark.Is.Shown;
            if (mark.Is.Step(now)) Show(net, player, mark, now);
            else if (was && !mark.Is.Shown) TakeOffMap(mark);
            _any |= mark.Is.Shown;
        }
        if (!_any) Menu.ShowPings(false);
        else if (Groups.OwnBody.Off) Place(); // its hook calls AfterCamera; here it's a frame behind
    }

    private static void Gone(byte player, Mark mark)
    {
        TakeOffMap(mark);
        Marks.Remove(player);
        Menu.HidePing(player);
        _any = true;
    }

    private static void Show(Net net, byte player, Mark mark, long now)
    {
        var at = new Vec3(mark.Is.At.X, mark.Is.At.Y, mark.Is.At.Z);
        mark.Name = player == net.MyId ? Chat.Trim(Chat.Clean(net.MyName), 24) : Chat.Trim(Emotes.Node.NameOf(player), 24);
        _shown++;
        PutOnMap(player, mark, at);
        if (now - _soundMs >= SoundGapMs) { _soundMs = now; PlaySound(); }
    }

    private static void PutOnMap(byte player, Mark mark, Vec3 at)
    {
        if (_mapBroken) return;
        try
        {
            TakeOffMap(mark);
            var go = Unity.NewGameObject("QCMP_Ping"); // in the active scene, which is the world: the map leaves out all others
            mark.Object = Il2Cpp.Pin(go);
            Unity.SetPosition(Unity.GameObjectTransform(go), at);
            MapMarks.Put(go, PlayerColors.For(player), pulse: true);
        }
        catch (Exception e) { _mapBroken = true; Log.Error("places others point at, on the map (left out)", e); }
    }

    private static void TakeOffMap(Mark mark)
    {
        var go = Il2Cpp.Target(mark.Object);
        if (Unity.Alive(go)) Unity.Destroy(go); // else it went with its world
        Il2Cpp.Free(mark.Object);
        mark.Object = 0;
    }

    private static void PlaySound()
    {
        if (_soundBroken) return;
        try
        {
            var audio = Il2Cpp.Invoke(_audio, 0);
            byte no = 0;
            if (audio == 0) return;
            Il2Cpp.Invoke(_play, audio, Il2Cpp.NewString(Sound), (nint)(&no));
            _sounds++;
        }
        catch (Exception e) { _soundBroken = true; Log.Error("the sound of a place pointed at (left out)", e); }
    }

    /// <summary>Right after the game has placed the camera (OwnBody.cs has the hook): a mark that is drawn for the last frame's camera
    /// slides over the ground when the player turns.</summary>
    public static void AfterCamera()
    {
        if (_any && !_broken) Guarded(Place);
    }

    private static void Place()
    {
        var camera = _walks && Mod.InGameplay ? Il2Cpp.Invoke(_camera, 0) : 0;
        bool show = Unity.Alive(camera);
        Menu.ShowPings(show);
        if (!show) return;
        Vector3 eye;
        Quaternion look;
        Il2Cpp.Invoke(_place, Unity.ComponentTransform(camera), (nint)(&eye), (nint)(&look));
        float fov = _fov(camera, 0), aspect = _aspect(camera, 0);
        long now = Environment.TickCount64;
        foreach (var (player, mark) in Marks)
            if (!mark.Is.Shown) Menu.HidePing(player);
            else Menu.DrawPing(player, mark.Name, mark.Is, PingMark.Where(mark.Is.At, eye, look, fov, aspect), Vector3.Distance(mark.Is.At, eye), now);
    }

    // ---------------------------------------------------------------- control port

    public static bool HandleCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        switch (cmd)
        {
            case "ping_press":
            {
                // The key or mouse button, down and up again, as the window would send it. {"down":true}: only down. {"key":"mouse_5"}: another one.
                int key = req.TryGetProperty("key", out var name) ? Config.PointKeyOf(name.GetString()!) : PointKey;
                Chat.MessageForTest(PingMark.Message(key, down: true));
                if (!(req.TryGetProperty("down", out var down) && down.GetBoolean())) Chat.MessageForTest(PingMark.Message(key, down: false));
                break;
            }
            case "ping_send":
            {
                // {"cmd":"ping_send","at":[1,2,3],"times":50}: as another PC could send it: any place, any number of times.
                if (Session.Net is not { } net) { w.WriteString("error", "no session"); return true; }
                var at = req.GetProperty("at").ReadVec();
                for (int i = req.TryGetProperty("times", out var times) ? times.GetInt32() : 1; i > 0; i--) Send(net, at);
                break;
            }
            case "ping_listen":
                Menu.PressKeyButton(point: true); // as emote_listen
                break;
            case "ping_state":
                break;
            default:
                return false;
        }
        var camera = _ready && Mod.InGameplay ? Il2Cpp.Invoke(_camera, 0) : 0;
        if (!Unity.Alive(camera)) camera = 0;
        w.WriteString("key", Config.KeyName(PointKey));
        w.WriteString("key_text", Emotes.KeyText(point: true));
        w.WriteBoolean("free", _free);
        w.WriteBoolean("broken", _broken || !_ready);
        w.WriteBoolean("map_broken", _mapBroken);
        w.WriteBoolean("sound_broken", _soundBroken);
        w.WriteNumber("sent", _sent);
        w.WriteNumber("heard", _heard);
        w.WriteNumber("shown", _shown);
        w.WriteNumber("sounds", _sounds);
        w.WriteBoolean("drawn", Menu.PingsShown);
        if (camera != 0 && Aimed() is { } aim) w.WriteVec("aim", aim); else w.WriteNull("aim");
        w.WriteStartArray("marks");
        foreach (var (player, mark) in Marks)
        {
            if (!mark.Is.Shown) continue;
            var at = new Vec3(mark.Is.At.X, mark.Is.At.Y, mark.Is.At.Z);
            w.WriteStartObject();
            w.WriteNumber("player", player);
            w.WriteVec("at", at);
            w.WriteNumber("age", mark.Is.Age(Environment.TickCount64));
            var go = Il2Cpp.Target(mark.Object);
            w.WriteBoolean("object", Unity.Alive(go));
            if (Unity.Alive(go))
            {
                var scene = Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(go), "get_scene", 0), go);
                w.WriteString("scene", Il2Cpp.ReadString(Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(scene), "get_name", 0), (nint)Il2Cpp.Unbox(scene))));
            }
            Menu.WritePing(player, w);
            if (camera != 0)
                // What the game makes of it, to compare with PingMark.Where.
                w.WriteVec("by_game", Il2Cpp.UnboxValue<Vec3>(Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(camera), "WorldToViewportPoint", 1), camera, (nint)(&at))));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        return true;
    }
}

/// <summary>The marks on the screen: a pin in the player's colour with its tip at the place, and the name and the distance beside it. They are
/// drawn over the world, so they can be seen through everything and from afar, and under all that the game itself has on the screen.</summary>
internal static unsafe partial class Menu
{
    private const float PinW = 50, PinH = 64, PingTextW = 420, PingTextH = 64; // on a 1920 x 1080 screen
    private const int PinPixels = 128;

    private sealed class PingLook
    {
        public nint Object, Rt, Group, Pin, PinRt, Text, TextRt; // gchandles; they stay, as the canvas does
        public bool Shown = true;
        public int Metres = -1, Side = -1;
        public long TextMs;
        public string Name = "", Said = "";
        public int Language;
        public float Turn = float.NaN, Alpha = -1, Scale = -1;
        public PingMark.Spot Spot;
    }

    private static readonly Dictionary<byte, PingLook> _pingLooks = new(); // by player: a few stay for the next time
    private static nint _pings, _pinPicture, _groupType, _groupAlpha, _textOutline; // gchandles: the canvas and the picture of all the pins
    public static bool PingsShown { get; private set; }

    /// <summary>Everything that isn't looked up for the menu anyway.</summary>
    internal static void InitPings()
    {
        var group = Il2Cpp.Class("UnityEngine.UIModule", "UnityEngine", "CanvasGroup");
        _groupType = Il2Cpp.TypeObject(group);
        _groupAlpha = Il2Cpp.Method(group, "set_alpha", 1);
        _textOutline = Il2Cpp.Method(Il2Cpp.Class("Unity.TextMeshPro", "TMPro", "TMP_Text"), "set_outlineWidth", 1);
    }

    public static void ShowPings(bool show)
    {
        if (show == PingsShown && (!show || Unity.Alive(Il2Cpp.Target(_pings)))) return;
        if (show && !Unity.Alive(Il2Cpp.Target(_pings))) BuildPings();
        var canvas = Il2Cpp.Target(_pings);
        if (Unity.Alive(canvas)) Unity.SetActive(canvas, show);
        PingsShown = show;
    }

    private static void BuildPings()
    {
        _pingLooks.Clear();
        // Right under what the game has on the screen while the player walks around (-100): its own things, menus and the map stay on top.
        Replace(ref _pings, NewCanvas("QCMP_Pings", -101));
        Replace(ref _pinPicture, NewTexture(PinPixels));
        Paint(Il2Cpp.Target(_pinPicture), PingMark.Picture(PinPixels));
    }

    private static PingLook BuildPing(byte player)
    {
        TextFont(); // so that Text has it
        var look = new PingLook();
        var go = NewGo("Ping");
        var t = Add(go, Il2Cpp.TypeObject(_rtClass)); // it replaces the Transform that every object has
        var group = Add(go, _groupType);
        Unity.SetParent(t, Unity.GameObjectTransform(Il2Cpp.Target(_pings)), false);
        Middle(t, 0, 0, 0, 0);
        var pin = RawImage(NewGo("Pin"), Il2Cpp.Target(_pinPicture));
        var pinT = ComponentRt(pin);
        Unity.SetParent(pinT, t, false);
        Middle(pinT, 0, 0, PinW, PinH);
        Pivot(pinT, 0.5f, 0);
        SetColor(pin, PlayerColors.For(player));
        var text = Text("Name", t, 24, true, 4098 /* Midline */);
        float rim = 0.25f; // dark, as the names above the players have it
        try { Il2Cpp.Invoke(Il2Cpp.Virtual(text, _textOutline), text, (nint)(&rim)); }
        catch (Exception e) { Log.Error("the rim of a mark's name", e); }
        var textT = ComponentRt(text);
        Middle(textT, 0, 0, PingTextW, PingTextH);
        (look.Object, look.Rt, look.Group) = (Il2Cpp.Pin(go), Il2Cpp.Pin(t), Il2Cpp.Pin(group));
        (look.Pin, look.PinRt, look.Text, look.TextRt) = (Il2Cpp.Pin(pin), Il2Cpp.Pin(pinT), Il2Cpp.Pin(text), Il2Cpp.Pin(textT));
        return look;
    }

    private static void Pivot(nint rt, float x, float y)
    {
        var at = new Vec2(x, y);
        Il2Cpp.Invoke(_rtPivot, rt, (nint)(&at));
    }

    public static void HidePing(byte player)
    {
        if (_pingLooks.TryGetValue(player, out var look) && look.Shown && Il2Cpp.Target(look.Object) is var go && Unity.Alive(go))
            Unity.SetActive(go, look.Shown = false);
    }

    /// <summary>Every frame for each mark: only what has changed is told to the game.</summary>
    public static void DrawPing(byte player, string name, PingMark mark, PingMark.Spot spot, float metres, long now)
    {
        if (!_pingLooks.TryGetValue(player, out var look)) _pingLooks[player] = look = BuildPing(player);
        if (!look.Shown) Unity.SetActive(Il2Cpp.Target(look.Object), look.Shown = true);
        look.Spot = spot;
        var t = Il2Cpp.Target(look.Rt);
        var at = new Vec2(spot.X, spot.Y);
        Il2Cpp.Invoke(_rtAnchorMin, t, (nint)(&at));
        Il2Cpp.Invoke(_rtAnchorMax, t, (nint)(&at));

        float alpha = PingMark.Alpha(mark.Age(now), metres), scale = PingMark.Scale(mark.Age(now));
        if (MathF.Abs(alpha - look.Alpha) > 0.01f) { look.Alpha = alpha; Il2Cpp.Invoke(_groupAlpha, Il2Cpp.Target(look.Group), (nint)(&alpha)); }
        if (scale != look.Scale) Unity.SetLocalScale(t, new Vec3(look.Scale = scale, scale, 1));
        if (!(MathF.Abs(spot.Turn - look.Turn) < 0.5f)) 
        {
            var (sin, cos) = MathF.SinCos((look.Turn = spot.Turn) * MathF.PI / -360); // half of the angle: it is a quaternion
            Unity.SetLocalRotation(Il2Cpp.Target(look.PinRt), new Quat(0, 0, sin, cos));
        }

        int side = PingMark.Side(spot.Turn);
        if (side != look.Side)
        {
            look.Side = side;
            var (x, y, align) = side switch { 0 => (0, 1, 4098), 1 => (1, 0, 4097), 2 => (0, -1, 4098), _ => (-1, 0, 4100) }; // Midline: middle, left, right
            var textT = Il2Cpp.Target(look.TextRt);
            Middle(textT, x * (PinH + 10), y * (PinH + 4), PingTextW, PingTextH);
            Pivot(textT, 0.5f - x * 0.5f, 0.5f - y * 0.5f);
            Il2Cpp.Invoke(_tmpSetAlign, Il2Cpp.Target(look.Text), (nint)(&align));
        }
        int whole = (int)metres;
        bool other = name != look.Name || look.Language != Lang.Revision;
        if (!other && (whole == look.Metres || now - look.TextMs < 200)) return;
        (look.Name, look.Metres, look.Language, look.TextMs) = (name, whole, Lang.Revision, now);
        SetText(look.Text, ref look.Said, $"<color={PlayerColors.Hex(player)}>{Plain(name)}</color>\n<size=85%>{Trf($"{whole} m")}</size>");
    }

    /// <summary>For the tests: what is on the screen.</summary>
    public static void WritePing(byte player, System.Text.Json.Utf8JsonWriter w)
    {
        if (!_pingLooks.TryGetValue(player, out var look)) return;
        w.WriteString("text", look.Said);
        w.WriteNumber("x", look.Spot.X);
        w.WriteNumber("y", look.Spot.Y);
        w.WriteNumber("turn", look.Spot.Turn);
        w.WriteBoolean("edge", look.Spot.Edge);
        w.WriteNumber("alpha", look.Alpha);
        w.WriteString("color", PlayerColors.Hex(player));
    }
}
