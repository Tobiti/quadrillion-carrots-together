using System.Text;
using System.Text.Json;

namespace Qcmp;

/// <summary>The harvest contest on screen: the time left and the ranking at the right edge, and the page on which the host starts it.</summary>
internal static unsafe partial class Menu
{
    // Below the game's coins, keys and prompts, above its sign that it saves, and right of the emote wheel.
    private const float ContestW = 420, ContestRight = 30, ContestTop = 390, ContestPad = 14, ContestRow = 30;
    private const int ContestName = 18; // letters

    private static nint _contestRoot, _contestBg, _contestNames, _contestSums;
    private static string _contestNamesText = "", _contestSumsText = "";
    private static (ContestNode.Phase Phase, int Revision, int Seconds, int Language) _contestDrawn;
    private static bool _contestShown, _contestBroken, _contestWalks;
    private static long _contestLookedMs;

    /// <summary>Every frame.</summary>
    public static void ContestTick()
    {
        if (_contestBroken || Groups.Menu.Off) return;
        try
        {
            var node = Contest.Node;
            var phase = node.Shown;
            bool there = phase != ContestNode.Phase.None && Mod.InGameplay && !_visible;
            if (there && Environment.TickCount64 - _contestLookedMs >= 100) (_contestLookedMs, _contestWalks) = (Environment.TickCount64, Controller.PlayerWalks());
            bool show = there && _contestWalks; // not over the pause menu, the map and other screens
            if (!show && !_contestShown) return;
            var root = Il2Cpp.Target(_contestRoot);
            if (show && !Unity.Alive(root)) { BuildContest(); root = Il2Cpp.Target(_contestRoot); }
            if (show != _contestShown && Unity.Alive(root)) Unity.SetActive(root, show);
            _contestShown = show;
            if (!show) return;
            var now = (phase, node.Revision, node.StartsIn > 0 ? -node.StartsIn : node.Left, Lang.Revision);
            if (now == _contestDrawn) return;
            _contestDrawn = now;
            DrawContest(node, phase);
        }
        catch (Exception e)
        {
            _contestBroken = true;
            Log.Error("contest display (hidden)", e);
        }
    }

    private static void DrawContest(ContestNode node, ContestNode.Phase phase)
    {
        // Two texts with the same lines: the names at the left, the numbers at the right.
        string lines = $"<line-height={ContestRow}><b>"; // or a Chinese name would push down its own side only
        var names = new StringBuilder(lines).Append(Tr("Harvest contest")).Append("</b>");
        var sums = new StringBuilder(lines);
        int rows = 1;
        void Line(string left, string right) { names.Append('\n').Append(left); sums.Append('\n').Append(right); rows++; }

        int wait = node.StartsIn;
        if (phase == ContestNode.Phase.On && wait == 0) sums.Append($"{node.Left / 60}:{node.Left % 60:00}");
        sums.Append("</b>");
        if (phase == ContestNode.Phase.On && wait > 0) Line($"<b><color=#FFD24A>{Trf($"It begins in {wait} s")}</color></b>", "");
        else
        {
            if (phase == ContestNode.Phase.Over)
            {
                var first = node.Winners.Take(2).ToList();
                Line("<b><color=#FFD24A>" + first.Count switch
                {
                    0 => Tr("Nobody harvested a carrot."),
                    1 => Plain(Trf($"{ContestNode.Fit(first[0].Name, ContestName)} wins!")),
                    _ => Tr("It's a tie!"),
                } + "</color></b>", "");
            }
            byte me = Session.Net?.MyId ?? 0;
            foreach (var e in node.ToShow())
            {
                string name = $"{e.Place}. {Plain(ContestNode.Fit(e.Name, ContestName))}", sum = e.Sum.ToString();
                // Grey: not here any more, or not heard of just now.
                string color = e.Here ? PlayerColors.Hex(e.Id) : "#8F8A80";
                if (e.Id == me) (name, sum) = ($"<b>{name}</b>", $"<b>{sum}</b>");
                Line($"<color={color}>{name}</color>", $"<color={color}>{sum}</color>");
            }
        }

        SetText(_contestNames, ref _contestNamesText, names.ToString());
        SetText(_contestSums, ref _contestSumsText, sums.ToString());
        float h = rows * ContestRow + 2 * ContestPad, scale = CanvasScale();
        float x = Unity.ScreenWidth / scale - ContestRight - ContestW, y = Unity.ScreenHeight / scale - ContestTop - h;
        Place(ComponentRt(Il2Cpp.Target(_contestBg)), x, y, ContestW, h);
        foreach (var text in new[] { _contestNames, _contestSums })
            Place(ComponentRt(Il2Cpp.Target(text)), x + ContestPad, y + ContestPad, ContestW - 2 * ContestPad, h - 2 * ContestPad);
    }

    private static void BuildContest()
    {
        Log.Info("menu: building the contest's ranking");
        TextFont();
        var root = NewCanvas("QCMP_Contest");
        var rootT = Unity.GameObjectTransform(root);
        var go = NewGo("Bg");
        var bg = Add(go, _imageType);
        Unity.SetParent(Unity.GameObjectTransform(go), rootT, false);
        SetColor(bg, new Unity.Color(0.08f, 0.06f, 0.05f, 0.55f)); // like the chat's
        SetRaycast(bg, false);
        nint Column(string name, int align)
        {
            var text = Text(name, rootT, 24, false, align);
            int wrap = 0; // a name that is too wide must not move the lines below it
            Il2Cpp.Invoke(_tmpSetWrap, text, (nint)(&wrap));
            return text;
        }
        Replace(ref _contestBg, bg);
        Replace(ref _contestNames, Column("Names", 257 /* TopLeft */));
        Replace(ref _contestSums, Column("Sums", 260 /* TopRight */));
        Replace(ref _contestRoot, root);
        _contestNamesText = _contestSumsText = "";
        _contestDrawn = default;
        _contestShown = true;
    }

    /// <summary>For the tests: what is on the screen.</summary>
    public static void WriteContest(Utf8JsonWriter w)
    {
        w.WriteBoolean("on_screen", _contestShown && !_contestBroken);
        w.WriteString("names", _contestNamesText);
        w.WriteString("sums", _contestSumsText);
    }

    // ---------------------------------------------------------------- on the Play tab

    /// <summary>The line that leads to the page, or ends the contest that runs. For everyone: that one is about to begin, as it can't be
    /// seen behind the menu.</summary>
    private static string ContestRows(List<(string label, Action action)> items)
    {
        var node = Contest.Node;
        if (node.Running) items.Add((Tr("Stop the harvest contest"), node.Stop));
        else if (node.CanStart) items.Add((Tr("Harvest contest"), () => _view = View.Contest));
        return node is { Shown: ContestNode.Phase.On, StartsIn: > 0 and var wait } ? "\n" + Trf($"The harvest contest begins in {wait} s: close this menu.") : "";
    }

    private static string ContestPage(List<(string label, Action action)> items)
    {
        foreach (int minutes in new[] { 3, 5, 10 }) items.Add((Trf($"{minutes} minutes"), () => { Back(); Contest.Node.Start(minutes * 60_000); }));
        items.Add((Tr("Back"), Back));
        return Tr("Whoever gets the most carrots out of the ground in that time wins. It's only for fun: there are no prizes. Choose how long it goes on, then close the menu: it begins 5 seconds later.");
    }
}
