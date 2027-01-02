using System.Text;

namespace Qcmp;

/// <summary>The chat on screen: recent lines at the bottom left (they fade after a while), and the line being typed.</summary>
internal static unsafe partial class Menu
{
    private const float ChatW = 760, ChatX = 30, ChatY = 280, ChatPad = 12, InputH = 40;
    private const int ChatShowMs = 12000, ChatFadeMs = 2000, ChatOpenLines = 12, ChatClosedLines = 6;

    private const float EmoteW = 1300;

    private static nint _chatRoot, _chatBg, _chatLog, _chatInputBg, _chatInput, _emoteBg, _emoteBox;
    private static string _chatLogText = "", _chatInputText = "", _emoteText = "", _emoteDrawn = "";
    private static int _chatRevision = -1;
    private static long _chatNextRedraw;
    private static bool _chatShown, _chatBroken;
    /// <summary>For the control port: the typing line is on screen.</summary>
    public static bool ChatInputShown => _chatShown && Chat.IsOpen && !_chatBroken;
    /// <summary>The chat and the emote wheel can't be drawn any more.</summary>
    public static bool ChatBroken => _chatBroken;
    public static string ChatInputText => _chatInputText;

    /// <summary>Every frame.</summary>
    public static void ChatTick()
    {
        Chat.Tick(_visible && !_broken);
        if (_chatBroken) return;
        try
        {
            long now = Environment.TickCount64;
            bool show = (Session.Net != null || Mods.Notices) && Mod.InGameplay && !_visible; // not over the pause menu
            var visible = show ? VisibleLines(now) : new List<Chat.Line>();
            var emotes = show ? Emotes.BoxText() : "";
            if (emotes != _emoteText) { _emoteText = emotes; _chatRevision = -1; }
            bool want = show && (Chat.IsOpen || visible.Count > 0 || emotes.Length > 0 || Emotes.WheelOpen);
            if (want && !Unity.Alive(Il2Cpp.Target(_chatRoot))) BuildChat();
            if (_chatRoot == 0) return;
            var root = Il2Cpp.Target(_chatRoot);
            if (!Unity.Alive(root)) return;
            if (want != _chatShown) { Unity.SetActive(root, want); _chatShown = want; }
            WheelTick();
            if (!want || (Chat.Revision == _chatRevision && now < _chatNextRedraw)) return;
            _chatRevision = Chat.Revision;
            _chatNextRedraw = now + 250; // fading
            DrawChat(visible, now);
        }
        catch (Exception e)
        {
            _chatBroken = true;
            Log.Error("chat display (chat hidden)", e);
        }
    }

    private static List<Chat.Line> VisibleLines(long now)
    {
        if (Chat.IsOpen) return Chat.Lines.TakeLast(ChatOpenLines).ToList();
        return Chat.Lines.Where(l => now - l.AtMs < ChatShowMs).TakeLast(ChatClosedLines).ToList();
    }

    private static void DrawChat(List<Chat.Line> lines, long now)
    {
        var sb = new StringBuilder();
        int rows = 0;
        foreach (var l in lines)
        {
            if (sb.Length > 0) sb.Append('\n');
            long age = now - l.AtMs;
            if (!Chat.IsOpen && age > ChatShowMs - ChatFadeMs)
                sb.Append($"<alpha=#{(int)Math.Clamp(255f * (ChatShowMs - age) / ChatFadeMs, 0, 255):X2}>");
            if (l.System) sb.Append("<color=#C9BFAE><i>").Append(Plain(l.Text)).Append("</i></color>");
            else sb.Append("<color=").Append(PlayerColors.Hex(l.Id)).Append("><b>").Append(Plain(l.Who)).Append("</b></color>: ").Append(Plain(l.Text));
            rows += 1 + (l.Who.Length + l.Text.Length + 2) / 56;
        }
        float logH = Math.Max(1, rows) * 30 + 2 * ChatPad;
        if (lines.Count == 0) logH = 0;
        // The log sits in the same place whether the line is open or not, so sending doesn't make it jump.
        const float logY = ChatY + InputH + ChatPad;

        SetText(_chatLog, ref _chatLogText, sb.ToString());
        Unity.SetActive(Unity.ComponentGameObject(Il2Cpp.Target(_chatBg)), lines.Count > 0);
        Place(ComponentRt(Il2Cpp.Target(_chatBg)), ChatX, logY, ChatW, logH);
        Place(ComponentRt(Il2Cpp.Target(_chatLog)), ChatX + ChatPad, logY + ChatPad, ChatW - 2 * ChatPad, logH - 2 * ChatPad);

        // The typing line and its backdrop come and go together: the text used to stay behind after sending.
        Unity.SetActive(Unity.ComponentGameObject(Il2Cpp.Target(_chatInputBg)), Chat.IsOpen);
        Unity.SetActive(Unity.ComponentGameObject(Il2Cpp.Target(_chatInput)), Chat.IsOpen);
        if (!Chat.IsOpen) SetText(_chatInput, ref _chatInputText, "");
        else
        {
            var draft = Chat.Draft;
            var net = Session.Net;
            var color = net != null ? PlayerColors.Hex(net.MyId) : "#FFA040";
            SetText(_chatInput, ref _chatInputText, $"<color={color}>Say:</color> {Plain(draft)}<alpha=#AA>_");
            Place(ComponentRt(Il2Cpp.Target(_chatInputBg)), ChatX, ChatY, ChatW, InputH);
            Place(ComponentRt(Il2Cpp.Target(_chatInput)), ChatX + ChatPad, ChatY, ChatW - 2 * ChatPad, InputH);
        }

        // A line about an emote or an interaction, in the middle.
        Unity.SetActive(Unity.ComponentGameObject(Il2Cpp.Target(_emoteBg)), _emoteText.Length > 0);
        Unity.SetActive(Unity.ComponentGameObject(Il2Cpp.Target(_emoteBox)), _emoteText.Length > 0);
        SetText(_emoteBox, ref _emoteDrawn, _emoteText);
        if (_emoteText.Length > 0)
        {
            // Above the middle: clear of the crosshair, the chat and the game's own things at the bottom.
            float x = (Unity.ScreenWidth / CanvasScale() - EmoteW) / 2, y = Unity.ScreenHeight / CanvasScale() * 0.7f, h = 30 * (1 + _emoteText.Count(c => c == '\n')) + 2 * ChatPad;
            Place(ComponentRt(Il2Cpp.Target(_emoteBg)), x - CardEdge, y - CardEdge, EmoteW + 2 * CardEdge, h + 2 * CardEdge);
            Place(ComponentRt(Il2Cpp.Target(_emoteBox)), x + ChatPad, y + ChatPad, EmoteW - 2 * ChatPad, h - 2 * ChatPad);
        }
    }

    /// <summary>The game's TextMeshPro font (for the names above other players), or 0 before any of its text exists.</summary>
    public static nint TextFont()
    {
        if (_font == 0 && _tmpClass != 0)
        {
            var anyText = Unity.FindAny(_tmpClass);
            var f = anyText != 0 ? Il2Cpp.Invoke(_tmpGetFont, anyText) : 0;
            if (f != 0) _font = Il2Cpp.Pin(f);
        }
        return _font != 0 ? Il2Cpp.Target(_font) : 0;
    }

    /// <summary>Player text shown as typed: a '&lt;' can't start a TextMeshPro tag.</summary>
    public static string Plain(string s) => s.Replace("<", "<​");

    /// <summary>Bottom-left anchored rectangle on the chat canvas.</summary>
    private static void Place(nint rt, float x, float y, float w, float h)
    {
        if (rt == 0) return;
        var a = new Vec2(0, 0);
        Il2Cpp.Invoke(_rtAnchorMin, rt, (nint)(&a));
        Il2Cpp.Invoke(_rtAnchorMax, rt, (nint)(&a));
        Il2Cpp.Invoke(_rtPivot, rt, (nint)(&a));
        var pos = new Vec2(x, y);
        Il2Cpp.Invoke(_rtPos, rt, (nint)(&pos));
        Size(rt, new Vec2(w, h));
    }

    private static float CanvasScale()
    {
        float sw = Unity.ScreenWidth, sh = Unity.ScreenHeight;
        return MathF.Pow(2, (MathF.Log2(sw / 1920f) + MathF.Log2(sh / 1080f)) / 2);
    }

    /// <summary>For what is shown while the player walks around: as if the screen had 1920x1080, or was so high, and as wide as it then is, like
    /// the game's own. No raycaster, so it never catches clicks. It stays from world to world. order: the game's HUD is below 29000, and our
    /// panel above it.</summary>
    private static nint NewCanvas(string name, int order = 29000, float high = 0)
    {
        var root = NewGo(name);
        Il2Cpp.Invoke(_dontDestroy, 0, root);
        var canvas = Add(root, _canvasType);
        var canvasClass = Il2Cpp.ObjectClass(canvas);
        int mode = 0; // ScreenSpaceOverlay
        Il2Cpp.Invoke(Il2Cpp.Method(canvasClass, "set_renderMode", 1), canvas, (nint)(&mode));
        Il2Cpp.Invoke(Il2Cpp.Method(canvasClass, "set_sortingOrder", 1), canvas, (nint)(&order));
        var scaler = Add(root, _scalerType);
        var scalerClass = Il2Cpp.ObjectClass(scaler);
        int scaleMode = 1; // ScaleWithScreenSize
        Il2Cpp.Invoke(Il2Cpp.Method(scalerClass, "set_uiScaleMode", 1), scaler, (nint)(&scaleMode));
        var refRes = high > 0 ? new Vec2(high * 16 / 9, high) : new Vec2(1920, 1080);
        Il2Cpp.Invoke(Il2Cpp.Method(scalerClass, "set_referenceResolution", 1), scaler, (nint)(&refRes));
        float match = high > 0 ? 1 : 0.5f;
        Il2Cpp.Invoke(Il2Cpp.Method(scalerClass, "set_matchWidthOrHeight", 1), scaler, (nint)(&match));
        return root;
    }

    private static void BuildChat()
    {
        Log.Info("menu: building the chat");
        if (_font == 0)
        {
            var anyText = Unity.FindAny(_tmpClass);
            var f = anyText != 0 ? Il2Cpp.Invoke(_tmpGetFont, anyText) : 0;
            if (f != 0) _font = Il2Cpp.Pin(f);
        }
        var root = NewCanvas("QCMP_Chat");
        var rootT = Unity.GameObjectTransform(root);

        nint Panel(string name, Unity.Color c)
        {
            var go = NewGo(name);
            var img = Add(go, _imageType);
            Unity.SetParent(Unity.GameObjectTransform(go), rootT, false);
            SetColor(img, c);
            SetRaycast(img, false);
            return Il2Cpp.Pin(img);
        }

        Il2Cpp.Free(_chatBg); Il2Cpp.Free(_chatInputBg); Il2Cpp.Free(_chatLog); Il2Cpp.Free(_chatInput); Il2Cpp.Free(_emoteBg); Il2Cpp.Free(_emoteBox);
        _chatBg = Panel("LogBg", new Unity.Color(0.08f, 0.06f, 0.05f, 0.55f));
        _chatInputBg = Panel("InputBg", new Unity.Color(0.08f, 0.06f, 0.05f, 0.86f));
        _chatLog = Il2Cpp.Pin(Text("Log", rootT, 24, false, 1025 /* BottomLeft */));
        _chatInput = Il2Cpp.Pin(Text("Input", rootT, 24, false, 4097 /* MidlineLeft */));
        _emoteBg = Panel("EmoteBg", new Unity.Color(0.08f, 0.06f, 0.05f, 0.86f));
        MakeCard(Il2Cpp.Target(_emoteBg));
        var emotes = Text("Emotes", rootT, 24, false, 514 /* Center */);
        SetColor(emotes, Dark);
        _emoteBox = Il2Cpp.Pin(emotes);
        _chatLogText = _chatInputText = _emoteDrawn = "";
        _chatRevision = -1;
        Il2Cpp.Free(_chatRoot);
        _chatRoot = Il2Cpp.Pin(root);
        _chatShown = true;
    }
}
