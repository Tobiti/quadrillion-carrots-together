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
        const int most = 32; // 17 can be here
        Span<PingMark.Spot> spots = stackalloc PingMark.Spot[most];
        Span<long> ages = stackalloc long[most];
        Span<PingMark.Among> among = stackalloc PingMark.Among[most];
        int n = 0;
        foreach (var (player, mark) in Marks)
            if (!mark.Is.Shown || n == most) Menu.HidePing(player);
            else (spots[n], ages[n++]) = (PingMark.Where(mark.Is.At, eye, look, fov, aspect), mark.Is.Age(now));
        PingMark.Together(spots[..n], ages[..n], aspect, among);
        int i = 0;
        foreach (var (player, mark) in Marks)
            if (mark.Is.Shown && i < n) Menu.DrawPing(player, mark.Name, mark.Is, spots[i], among[i], spots[among[i++].First], aspect, Vector3.Distance(mark.Is.At, eye), now);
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

/// <summary>The marks on the screen: a pin in the player's colour with the first letter of their name, its tip at the place, and the name and the
/// distance above it. Several at the same place stand around it like a fan, and their names are above each other, the newest lowest. They are
/// drawn over the world, so they can be seen through everything and from afar, and under all that the game itself has on the screen.</summary>
internal static unsafe partial class Menu
{
    // In the units of Ui.cs.
    private const float PinHigh = 115, PillHigh = 62, PillGap = 8, PillEdge = 24, PillMark = 44, PingHigh = 1440;
    private const int RingMs = 900;

    private sealed class PingLook
    {
        public nint Object, Rt, Group, PinRt, Pill; // gchandles; they stay, as the canvas does
        public required Part Pin, Letter, Ring, Rim, In, Mark, MarkLetter, Text;
        public bool Shown = true, Stacked;
        public int Metres = -1;
        public long TextMs, Age = long.MaxValue;
        public string Name = "", Said = "", Bare = "", Laid = ""; // Said: with the distance; Laid: what is on it now
        public int Language = -1;
        public float Turn = float.NaN, Alpha = -1, Scale = -1, Wide, PillX = float.NaN, PillY;
        public PingMark.Spot Spot;
    }

    private static readonly Dictionary<byte, PingLook> _pingLooks = new(); // by player: a few stay for the next time
    private static nint _pings, _groupType, _groupAlpha; // gchandle: the canvas
    public static bool PingsShown { get; private set; }

    /// <summary>Everything that isn't looked up for the menu anyway.</summary>
    internal static void InitPings()
    {
        var group = Il2Cpp.Class("UnityEngine.UIModule", "UnityEngine", "CanvasGroup");
        _groupType = Il2Cpp.TypeObject(group);
        _groupAlpha = Il2Cpp.Method(group, "set_alpha", 1);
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
        Replace(ref _pings, NewCanvas("QCMP_Pings", -101, PingHigh));
    }

    private static string PinName(byte player) => $"pin{PlayerColors.Index(player)}";
    private static byte[] Pin(byte player, int size) => PlayerColors.For(player) is var c ? Pictures.Pin(size, new(c.R, c.G, c.B)) : [];
    /// <summary>This player may point at something from now on.</summary>
    public static void DrawPinAhead(byte player) => DrawAhead(PinName(player), 256, size => Pin(player, size));

    private static PingLook BuildPing(byte player)
    {
        var t = Holder("Ping", Unity.GameObjectTransform(Il2Cpp.Target(_pings)));
        var go = Unity.ComponentGameObject(t);
        var group = Add(go, _groupType);
        Middle(t, 0, 0, 0, 0);
        var color = PlayerColors.For(player);
        var ring = NewPicture("Ring", t, OwnPicture("ring", 128, size => Pictures.Ring(size, 0.1f)), color);
        var pin = NewPicture("Pin", t, OwnPicture(PinName(player), 256, size => Pin(player, size)), White);
        var pinT = ComponentRt(pin);
        Middle(pinT, 0, 0, PinHigh, PinHigh); // the picture is square
        Pivot(pinT, 0.5f, 0);
        var letter = Label(t, "", 45, Darkest, AtMiddle);
        Middle(ComponentRt(letter), 0, 0, 100, 80);

        var pill = Holder("Name", t);
        Middle(pill, 0, 0, 0, PillHigh);
        return new()
        {
            Object = Il2Cpp.Pin(go), Rt = Il2Cpp.Pin(t), Group = Il2Cpp.Pin(group), PinRt = Il2Cpp.Pin(pinT), Pill = Il2Cpp.Pin(pill), Pin = new(pin), Letter = new(letter), Ring = new(ring),
            Rim = new(NewRound("Rim", pill, PillRim, PillHigh / 2)), In = new(NewRound("In", pill, PillIn, PillHigh / 2 - 3)),
            Mark = new(NewPicture("Mark", pill, MarkPicture, color)), MarkLetter = new(Label(pill, "", PillMark * 0.62f, Darkest, AtMiddle)),
            Text = new(Label(pill, "", 36, Dark, AtLeft, bold: false)),
        };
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

    /// <summary>Every frame for each mark: only what has changed is told to the game. among: the others at the same place; first: where the newest
    /// of them is. aspect: of the screen, width by height.</summary>
    public static void DrawPing(byte player, string name, PingMark mark, PingMark.Spot spot, PingMark.Among among, PingMark.Spot first, float aspect, float metres, long now)
    {
        if (!_pingLooks.TryGetValue(player, out var look)) _pingLooks[player] = look = BuildPing(player);
        if (!look.Shown) Unity.SetActive(Il2Cpp.Target(look.Object), look.Shown = true);
        look.Spot = spot;
        var t = Il2Cpp.Target(look.Rt);
        var at = new Vec2(spot.X, spot.Y);
        Il2Cpp.Invoke(_rtAnchorMin, t, (nint)(&at));
        Il2Cpp.Invoke(_rtAnchorMax, t, (nint)(&at));

        long age = mark.Age(now);
        if (age < look.Age) Call(t, "SetAsLastSibling"); // the newest in front
        look.Age = age;
        float alpha = PingMark.Alpha(age, metres), scale = PingMark.Scale(age);
        if (MathF.Abs(alpha - look.Alpha) > 0.01f) { look.Alpha = alpha; Il2Cpp.Invoke(_groupAlpha, Il2Cpp.Target(look.Group), (nint)(&alpha)); }
        if (scale != look.Scale) Unity.SetLocalScale(t, new Vec3(look.Scale = scale, scale, 1));

        // A ring on the ground that gets wider, while it is new.
        bool ring = age < RingMs && !spot.Edge;
        look.Ring.Show(ring);
        if (ring)
        {
            float part = age / (float)RingMs, wide = 70 + 190 * part, high = wide * 0.31f;
            look.Ring.At(-wide / 2, -high / 2, wide, high).Color(PlayerColors.For(player) with { A = 1 - part * part });
        }

        bool pinned = among.Level < PingMark.Fan;
        look.Pin.Show(pinned);
        look.Letter.Show(pinned);
        float turn = spot.Turn + (spot.Edge ? 0 : PingMark.FanTurn(among));
        if (!(MathF.Abs(turn - look.Turn) < 0.5f))
        {
            look.Turn = turn;
            var (sin, cos) = MathF.SinCos(turn * MathF.PI / -360); // half of the angle: it is a quaternion
            Unity.SetLocalRotation(Il2Cpp.Target(look.PinRt), new Quat(0, 0, sin, cos));
            (sin, cos) = MathF.SinCos(turn * MathF.PI / 180); // the letter stays upright
            var head = new Vec2(sin * PinHigh * Pictures.PinHead, cos * PinHigh * Pictures.PinHead);
            Il2Cpp.Invoke(_rtPos, ComponentRt(look.Letter.Target), (nint)(&head));
        }

        int whole = (int)metres;
        bool stacked = among.Count > 1;
        if (name != look.Name || look.Language != Lang.Revision)
        {
            look.Letter.Say(Plain(Pictures.Letter(name)));
            look.MarkLetter.Say(Plain(Pictures.Letter(name)));
            (look.Name, look.Language, look.Bare, look.Metres) = (name, Lang.Revision, $"<b>{Plain(name)}</b>", -1);
        }
        if (stacked != look.Stacked) (look.Stacked, look.Laid) = (stacked, "");
        if (whole != look.Metres && (look.Metres < 0 || now - look.TextMs >= 200))
        {
            (look.Metres, look.TextMs) = (whole, now);
            look.Said = $"{look.Bare}   {SoftTag}{Trf($"{whole} m")}";
        }
        string said = among.Level == 0 ? look.Said : look.Bare; // the others at the same place are as far
        if (!ReferenceEquals(said, look.Laid)) LayPill(look, look.Laid = said);

        float half = look.Wide / 2, screen = PingHigh * aspect, x, y;
        int side = PingMark.Side(spot.Turn);
        float away = PinHigh + 12, level = among.Level * (PillHigh + PillGap);
        if (side == 0 && first.Y * PingHigh + away + among.Count * (PillHigh + PillGap) > PingHigh) side = 2; // no room above it
        (x, y) = side switch { 0 => (0f, away + PillHigh / 2 + level), 1 => (away + half, level), 2 => (0f, -(spot.Edge ? away : 30) - PillHigh / 2 - level), _ => (-away - half, level) };
        x = Math.Clamp(first.X * screen + x, half + 8, MathF.Max(half + 8, screen - half - 8)) - spot.X * screen;
        y += (first.Y - spot.Y) * PingHigh;
        if (!(MathF.Abs(x - look.PillX) + MathF.Abs(y - look.PillY) < 0.3f))
        {
            (look.PillX, look.PillY) = (x, y);
            var to = new Vec2(x, y);
            Il2Cpp.Invoke(_rtPos, Il2Cpp.Target(look.Pill), (nint)(&to));
        }
    }

    private static void LayPill(PingLook look, string text)
    {
        look.Text.Say(text);
        float left = look.Stacked ? 9 + PillMark + 12 : PillEdge, wide = WidthOf(look.Text.Target, text) + 2, all = look.Wide = left + wide + PillEdge;
        Size(Il2Cpp.Target(look.Pill), new Vec2(all, PillHigh));
        look.Rim.At(0, 0, all, PillHigh);
        look.In.At(3, 3, all - 6, PillHigh - 6);
        look.Text.At(left, 0, wide, PillHigh);
        look.Mark.Show(look.Stacked).At(9, 9, PillMark, PillMark);
        look.MarkLetter.Show(look.Stacked).At(9, 9, PillMark, PillMark);
    }

    /// <summary>For the tests: what is on the screen.</summary>
    public static void WritePing(byte player, System.Text.Json.Utf8JsonWriter w)
    {
        if (!_pingLooks.TryGetValue(player, out var look)) return;
        w.WriteString("text", look.Said);
        w.WriteNumber("x", look.Spot.X);
        w.WriteNumber("y", look.Spot.Y);
        w.WriteNumber("turn", look.Spot.Turn);
        w.WriteNumber("pin_turn", look.Turn);
        w.WriteBoolean("edge", look.Spot.Edge);
        w.WriteNumber("alpha", look.Alpha);
        w.WriteBoolean("stacked", look.Stacked);
        w.WriteString("color", PlayerColors.Hex(player));
    }
}
