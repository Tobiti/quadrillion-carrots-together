using System.Text;
using System.Text.Json;

namespace Qcmp;

/// <summary>The harvest contest on screen: a card at the right edge with the time left and the ranking, a twin of the game's own card of the
/// field at the left edge, and the page on which the host starts it.</summary>
internal static unsafe partial class Menu
{
    // In the units of Ui.cs. Its lower edge stays above the game's sign that it saves, and it grows upwards, below the game's bonuses, or beside
    // them for the result, which is higher.
    private const float ContestW = 520, ContestResultW = 600, ContestRight = 36, ContestBottom = 290, ContestHead = 104, ContestLastHead = 150, ContestResultHead = 236,
        ContestRow = 54, ContestGap = 12, ContestFoot = 34;
    private const int ContestName = 18, ContestLast = 10; // letters, and the seconds that are counted down large

    private enum ContestLooks { None, Countdown, Running, Last, Result }

    private sealed class ContestLine { public required Part Own, Place, Mark, Letter, Name, Sum; }

    /// <summary>The card as it is now: built anew for other looks or another number of lines, else only its texts change.</summary>
    private sealed class ContestCard
    {
        public Part? Head, HeadShadow, Time, TimeShadow, Bar;
        public nint Beats; // gchandle of what comes in large
        public readonly List<ContestLine> Lines = [];
        public IEnumerable<Part> Parts => new[] { Head, HeadShadow, Time, TimeShadow, Bar }.OfType<Part>().Concat(Lines.SelectMany(l => new[] { l.Own, l.Place, l.Mark, l.Letter, l.Name, l.Sum }));
    }

    private static nint _contestRoot, _contestOn; // gchandles: the canvas, and what is on it
    private static ContestCard _contest = new();
    private static (ContestLooks Looks, bool Won, int Lines, int Gap, int Language, float Aside, float Low) _contestBuilt;
    private static (ContestNode.Phase Phase, int Revision, int Seconds, int Language, int Room) _contestDrawn;
    private static string _contestNamesText = "", _contestSumsText = ""; // what is on it, for the tests
    private static bool _contestShown, _contestBroken, _contestWalks, _contestStill, _bonusBroken;
    private static long _contestLookedMs, _contestBeatMs, _bonusLookedMs;
    private static (float Low, float Wide) _bonuses; // how far down the game's bonuses go at the right edge, and from there to their left end; 0: none
    private static nint _bonusPanel;                 // gchandle
    private static float _hudScale = 0.9f;           // as the player has the size of everything in the game
    private static float ContestLow => ContestBottom * MathF.Max(1, _hudScale);

    /// <summary>Every frame.</summary>
    public static void ContestTick()
    {
        if (_contestBroken || Groups.Menu.Off) return;
        try
        {
            var node = Contest.Node;
            var phase = node.Shown;
            bool there = phase != ContestNode.Phase.None && Mod.InGameplay && !_visible;
            long ms = Environment.TickCount64;
            if (there && ms - _contestLookedMs >= 100) (_contestLookedMs, _contestWalks) = (ms, Controller.PlayerWalks());
            bool show = there && _contestWalks; // not over the pause menu, the map and other screens
            if (!show && !_contestShown) return;
            var root = Il2Cpp.Target(_contestRoot);
            if (show && !Unity.Alive(root)) { BuildContest(); root = Il2Cpp.Target(_contestRoot); }
            if (show != _contestShown && Unity.Alive(root)) Unity.SetActive(root, show);
            _contestShown = show;
            if (!show) return;
            if (ms - _bonusLookedMs >= 500) { _bonusLookedMs = ms; _bonuses = Bonuses(); }
            var now = (phase, node.Revision, node.StartsIn > 0 ? -node.StartsIn : node.Left, Lang.Revision, (int)_bonuses.Low);
            if (now != _contestDrawn)
            {
                bool beat = now.Item1 != _contestDrawn.Phase || now.Item3 != _contestDrawn.Seconds;
                _contestDrawn = now;
                DrawContest(node, phase, beat);
            }
            Beat(ms);
        }
        catch (Exception e)
        {
            _contestBroken = true;
            try { if (Il2Cpp.Target(_contestRoot) is var root && Unity.Alive(root)) Unity.SetActive(root, false); } catch { /* it stays as it is */ }
            Log.Error("contest display (hidden)", e);
        }
    }

    /// <summary>What counts down large comes in larger each second and settles; so does the winner's rosette, once.</summary>
    private static void Beat(long ms)
    {
        if (_contest.Beats == 0 || _contestStill) return;
        float t = (ms - _contestBeatMs) / 250f;
        _contestStill = t >= 1;
        float more = _contestStill ? 0 : (1 - t) * (1 - t) * 0.3f;
        Unity.SetLocalScale(Il2Cpp.Target(_contest.Beats), new Vec3(1 + more, 1 + more, 1));
    }

    /// <summary>Those of the game's bonuses that show, at the right edge below its coins and keys: they come and go while playing.</summary>
    private static (float Low, float Wide) Bonuses()
    {
        if (_bonusBroken) return default;
        try
        {
            var klass = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots.UI", "BonusPanel");
            if (!Unity.Alive(Il2Cpp.Target(_bonusPanel)))
            {
                if (Unity.FindAny(klass) is not (not 0 and var panel)) return default;
                Replace(ref _bonusPanel, panel);
            }
            var list = *(nint*)(Il2Cpp.Target(_bonusPanel) + Il2Cpp.FieldOffset(klass, "_content"));
            if (!Unity.Alive(list)) return default;
            var (size, scale, at, pivot) = (RectSize(list), Il2Cpp.UnboxValue<Vec3>(Call(list, "get_lossyScale")), Unity.GetPosition(list), Il2Cpp.UnboxValue<Vec2>(Call(list, "get_pivot")));
            float unit = 1440f / Unity.ScreenHeight; // where things are is in pixels, from the lower left corner
            _hudScale = scale.Y * unit;
            return size.Y < 10 ? default : (1440 - (at.Y - pivot.Y * size.Y * scale.Y) * unit, (Unity.ScreenWidth - at.X + pivot.X * size.X * scale.X) * unit);
        }
        catch (Exception e)
        {
            _bonusBroken = true;
            Log.Warn($"menu: the game's bonuses at the right edge can't be seen: the contest's ranking stays short ({e.Message})");
            return default;
        }
    }

    private static void DrawContest(ContestNode node, ContestNode.Phase phase, bool beat)
    {
        int wait = node.StartsIn;
        var looks = phase == ContestNode.Phase.Over ? ContestLooks.Result : wait > 0 ? ContestLooks.Countdown : node.Left is > 0 and <= ContestLast ? ContestLooks.Last : ContestLooks.Running;
        byte me = Session.Net?.MyId ?? 0;
        var ranking = node.Ranking;

        // As many lines as there is room for, always with this player's own. The result is beside the bonuses and has room for all.
        int most = ContestNode.Top + 1;
        if (looks != ContestLooks.Result && _bonusBroken) most = 4;
        else if (looks != ContestLooks.Result && _bonuses.Low > 0)
            most = Math.Clamp((int)((1440 - ContestLow - _bonuses.Low - 12 - ContestLastHead - ContestGap - ContestFoot) / ContestRow), 2, most);
        var lines = looks == ContestLooks.Countdown ? [] : node.ToShow(Math.Min(most, ContestNode.Top)).ToList();
        if (lines.Count > most) lines.RemoveAt(lines.Count - 2);
        int gap = lines.Count > 1 && lines[^2] != ranking[IndexOf(ranking, lines[^1]) - 1] ? lines.Count - 1 : -1;
        bool won = looks == ContestLooks.Result && node.Winners.Any();
        float aside = looks == ContestLooks.Result && _bonuses.Low > 0 ? MathF.Max(0, _bonuses.Wide + 16 - ContestRight) : 0;

        var built = (looks, won, lines.Count, gap, Lang.Revision, aside, ContestLow);
        if (built != _contestBuilt)
        {
            BuildCard(looks, won, lines.Count, gap, aside);
            _contestBuilt = built;
            beat = true;
        }
        if (beat) (_contestBeatMs, _contestStill) = (Environment.TickCount64, false);

        string head = Tr("Harvest contest"), time = "", more = "";
        switch (looks)
        {
            case ContestLooks.Countdown: (more, time) = (head, $"{wait}"); head = Tr("It begins in"); break;
            case ContestLooks.Last: time = $"{node.Left}"; break;
            case ContestLooks.Running: time = $"{node.Left / 60}:{node.Left % 60:00}"; break;
            default:
                var first = node.Winners.Take(2).ToList();
                head = first.Count switch
                {
                    0 => Tr("Nobody harvested a carrot."),
                    1 => Plain(Trf($"{ContestNode.Fit(first[0].Name, ContestName)} wins!")),
                    _ => Tr("It's a tie!"),
                };
                break;
        }
        _contest.Head?.Say(head);
        _contest.HeadShadow?.Say(head);
        _contest.Time?.Say(time);
        _contest.TimeShadow?.Say(time);
        _contest.Bar?.At(18, 80, MathF.Max(12, (ContestW - 36) * node.LeftPart), 12);

        var names = new StringBuilder($"{head} {more}".TrimEnd());
        var sums = new StringBuilder(time);
        for (int i = 0; i < lines.Count; i++)
        {
            var (line, e) = (_contest.Lines[i], lines[i]);
            string name = Plain(ContestNode.Fit(e.Name, ContestName)), sum = $"{e.Sum}";
            bool own = e.Id == me;
            var color = e.Here ? Dark : Soft; // not here any more, or not heard of just now
            line.Own.Show(own);
            line.Place.Say($"{e.Place}.").Color(own ? Dark : Soft);
            line.Mark.Picture(e.Here ? MarkPicture : GonePicture).Color(e.Here ? PlayerColors.For(e.Id) : GoneRing);
            line.Letter.Say(Plain(Pictures.Letter(e.Name))).Color(e.Here ? Darkest : Soft);
            line.Name.Say(name).Color(color);
            line.Sum.Say(sum).Color(color);
            names.Append($"\n{e.Place}. {name}");
            sums.Append('\n').Append(sum);
        }
        (_contestNamesText, _contestSumsText) = (names.ToString(), sums.ToString());
    }

    private static int IndexOf(IReadOnlyList<ContestNode.Entry> all, ContestNode.Entry one)
    {
        for (int i = 0; i < all.Count; i++)
            if (all[i] == one) return i;
        return -1;
    }

    private static void BuildContest()
    {
        Log.Info("menu: building the contest's ranking");
        Replace(ref _contestRoot, NewCanvas("QCMP_Contest", high: 1440));
        (_contestBuilt, _contestDrawn) = (default, default);
        _contestShown = true;
        DrawAhead("winner", 512, WinnersRosette);
    }

    private static byte[] WinnersRosette(int size) => Pictures.Rosette(size, ribbons: true);

    private static void BuildCard(ContestLooks looks, bool won, int lines, int gap, float aside)
    {
        foreach (var part in _contest.Parts) part.Free();
        Il2Cpp.Free(_contest.Beats);
        _contest = new();
        if (Il2Cpp.Target(_contestOn) is var old && Unity.Alive(old)) Il2Cpp.Invoke(_destroyNow, 0, old);

        bool result = looks == ContestLooks.Result, orange = looks is ContestLooks.Countdown or ContestLooks.Last;
        float wide = result ? ContestResultW : ContestW, head = result ? won ? ContestResultHead : 110 : orange ? ContestLastHead : ContestHead;
        float high = head + (looks == ContestLooks.Countdown ? 56 : lines * ContestRow + (gap >= 0 ? ContestGap : 0) + ContestFoot);
        var on = Holder("Card", Unity.GameObjectTransform(Il2Cpp.Target(_contestRoot)));
        Replace(ref _contestOn, Unity.ComponentGameObject(on));
        Hang(on, 1, 0, -ContestRight - aside, ContestLow, wide, high);
        At(ComponentRt(NewCard(on, small: true)), 0, 0, wide, high);
        if (orange)
        {
            // What is going on right now, in the game's orange; round at the top, and its lower edge is straight.
            At(ComponentRt(NewRound("Rim", on, Gold, 30)), 0, 0, wide, 170);
            At(ComponentRt(NewRound("Head", on, Amber, 30)), 0, 4, wide, 166);
            At(ComponentRt(NewImage("Below", on, 0, Rgb(0xFFF7E7))), 0, 138, wide, 32);
            var shade = Rgb(0xD86F00);
            float size = looks == ContestLooks.Last ? 36 : 50;
            var beats = Holder("Number", on);
            Around(beats, 1, 0.5f, 320, 0, wide - 320 - 28, 138);
            _contest.HeadShadow = new(Label(on, "", size, shade, AtLeft, 26, 2, 320, 138, least: 24));
            _contest.Head = new(Label(on, "", size, White, AtLeft, 26, 0, 320, 138, least: 24));
            _contest.TimeShadow = new(Label(beats, "", 140, shade, AtRight, 0, 9, wide - 320 - 28, 138));
            _contest.Time = new(Label(beats, "", 140, White, AtRight, 0, 4, wide - 320 - 28, 138));
            _contest.Beats = Il2Cpp.Pin(beats);
            if (looks == ContestLooks.Countdown) Label(on, Tr("Harvest contest"), 36, Dark, AtLeft, 26, head, wide - 52, 44, least: 24);
        }
        else if (result)
        {
            if (won)
            {
                var beats = Holder("Rosette", on);
                const float across = 206, size = across * 154 / 120; // the picture has the ribbons below the rosette, too
                Around(beats, 0.5f, 0.5f, (wide - size) / 2, -118, size, size);
                At(ComponentRt(NewPicture("Ribbons", beats, OwnPicture("winner", 512, WinnersRosette), White)), 0, 0, size, size);
                float icon = across * 52 / 120;
                NewIcon(beats, "Carrot", White, (size - icon) / 2, (across - icon) / 2, icon);
                _contest.Beats = Il2Cpp.Pin(beats);
            }
            _contest.Head = new(Label(on, "", 64, Dark, AtMiddle, 22, won ? 142 : 24, wide - 44, 76, least: 30));
        }
        else
        {
            _contest.Head = new(Label(on, "", 36, Dark, AtLeft, 18, 10, 330, 70, least: 24));
            _contest.Time = new(Label(on, "", 60, Dark, AtRight, wide - 18 - 150, 10, 150, 70));
            At(ComponentRt(NewRound("Track", on, Track, 6)), 18, 80, wide - 36, 12);
            _contest.Bar = new(NewRound("Bar", on, Forest, 6));
        }

        float edge = result ? 22 : 18, y = head;
        for (int i = 0; i < lines; i++, y += ContestRow)
        {
            if (i == gap)
            {
                for (int dot = 0; dot < 3; dot++) At(ComponentRt(NewRound("Dot", on, Rgb(0xA9B596), 3)), edge + 20 + 14 * dot, y + 3, 6, 6);
                y += ContestGap;
            }
            var own = Holder("Own", on);
            At(own, 0, 0, 0, 0);
            NewRimmed(own, OwnLine, OwnRim, 20, 2, edge - 10, y, wide - 2 * edge + 20, ContestRow);
            const float mark = 42, sum = 160;
            var picture = NewPicture("Mark", on, MarkPicture, White);
            At(ComponentRt(picture), edge + 50, y + (ContestRow - mark) / 2, mark, mark);
            float name = edge + 50 + mark + 12;
            _contest.Lines.Add(new()
            {
                Own = new(own), Mark = new(picture),
                Place = new(Label(on, "", 32, Soft, AtRight, edge - 8, y, 46, ContestRow, least: 20)),
                Letter = new(Label(on, "", mark * 0.62f, Darkest, AtMiddle, edge + 50, y, mark, ContestRow)),
                Name = new(Label(on, "", 36, Dark, AtLeft, name, y, wide - edge - sum - name, ContestRow)),
                Sum = new(Label(on, "", 36, Dark, AtRight, wide - edge - sum, y, sum, ContestRow, least: 20)),
            });
        }
    }

    /// <summary>For the tests: what is on the screen.</summary>
    public static void WriteContest(Utf8JsonWriter w)
    {
        w.WriteBoolean("on_screen", _contestShown && !_contestBroken);
        w.WriteString("names", _contestNamesText);
        w.WriteString("sums", _contestSumsText);
        w.WriteNumber("bonuses_low", _bonuses.Low);
        w.WriteNumber("bonuses_wide", _bonuses.Wide);
        w.WriteNumber("lines", _contest.Lines.Count);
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
        _title = Tr("Harvest contest");
        int[] choices = [3, 5, 10];
        for (int i = 0; i < choices.Length; i++) // side by side
        {
            int minutes = choices[i];
            _rows.Add(new(Kind.Button, Trf($"{minutes} minutes"), [], 0, _ => { Back(); Contest.Node.Start(minutes * 60_000); })
                { Spot = _plain ? null : new(i == 0 ? On.Line : On.SameLine, (i - 1) * 522, 0, 478, 100) });
        }
        items.Add((Tr("Back"), Back));
        return Tr("Whoever gets the most carrots out of the ground in that time wins. It's only for fun: there are no prizes. Choose how long it goes on, then close the menu: it begins 5 seconds later.");
    }
}
