namespace Qcmp;

/// <summary>
/// What a page of the Play tab has apart from a text and lines with buttons: something drawn in place of the text (TallyUi.cs), and a second card
/// beside the list (RestorePage.cs). If that goes wrong once, pages are as plain as the others from then on: their text is there as well.
/// </summary>
internal static unsafe partial class Menu
{
    /// <summary>It is made anew when Key changes. High: in the units of the game's menus. Make: gets what it goes on, and draws in the units of
    /// Ui.cs, Scale times as large as those of the menus. Fill: each time the page is looked at.</summary>
    private sealed record Drawn(string Key, float High, float Scale, Action<nint> Make, Action? Fill = null);

    /// <summary>Where that is, and what is on it now.</summary>
    private sealed class Board { public nint Go; public string Key = ""; } // Go: gchandle

    private static Drawn? _drawn, _side;          // what the page wants: made anew each time, like _rows
    private static (float X, float W) _listAt, _listUsual, _listIs;
    private static readonly Board _drawnBoard = new(), _sideBoard = new();
    private static nint _sideCard, _sideButtons;  // gchandles
    private static bool _plain;

    /// <summary>The side card: how wide it is, how far from the list, and from its edge to what is on it. How high: Drawn.High.</summary>
    private const float SideW = 870 * MenuUnit, SideGap = 28 * MenuUnit, SideTop = -27;

    /// <summary>A line of the list with a button is so high; above the first line and below the last one the card has that much room.</summary>
    private const float LineHigh = 116, ListEdge = 50;

    /// <summary>How large the game's menus are altogether: the same height on every screen, unless the player changed the size of everything.</summary>
    private static Vec2 CanvasSize => RectSize(Call(ComponentRt(Il2Cpp.Target(_screen)), "get_parent"));
    /// <summary>How much of the list can be seen at once.</summary>
    private static float ListHigh => RectSize(Child(Unity.GameObjectTransform(Il2Cpp.Target(_panels[(int)Tab.Play])), "Scroll View/Viewport")).Y;

    /// <summary>The screen was built anew, and what was drawn went with the old one.</summary>
    private static void ForgetDrawn(nint list)
    {
        _listUsual = _listIs = (Il2Cpp.UnboxValue<Vec2>(Call(list, "get_anchoredPosition")).X, Il2Cpp.UnboxValue<Vec2>(Call(list, "get_sizeDelta")).X);
        _drawnBoard.Key = _sideBoard.Key = "";
        Il2Cpp.Free(_sideCard);
        _sideCard = 0;
    }

    /// <summary>Before the lines. Says if the list has to be laid out again; null: it went wrong.</summary>
    private static bool? ShowDrawn(nint content)
    {
        if (_tab != Tab.Play) return false;
        try
        {
            bool moved = _listAt != _listIs;
            if (moved)
            {
                var list = Child(Unity.GameObjectTransform(Il2Cpp.Target(_panels[(int)Tab.Play])), "Scroll View");
                Vec2 at = Il2Cpp.UnboxValue<Vec2>(Call(list, "get_anchoredPosition")), size = Il2Cpp.UnboxValue<Vec2>(Call(list, "get_sizeDelta"));
                (at.X, size.X) = _listAt;
                Il2Cpp.Invoke(_rtPos, list, (nint)(&at));
                Size(list, size);
                _listIs = _listAt;
            }
            if (Renew(_drawnBoard, _drawn, () => content))
            {
                moved = true;
                // In place of the text, which is the first line.
                Unity.SetActive(Unity.ComponentGameObject(Il2Cpp.Target(_statusTexts[(int)Tab.Play])), _drawn == null);
                int second = 1;
                if (_drawn != null) Il2Cpp.Invoke(_setSibling, Unity.GameObjectTransform(Il2Cpp.Target(_drawnBoard.Go)), (nint)(&second));
            }
            if (_side != null) PlaceSideCard(_side.High);
            else if (Unity.Alive(Il2Cpp.Target(_sideCard))) Unity.SetActive(Il2Cpp.Target(_sideCard), false);
            Renew(_sideBoard, _side, () => Unity.GameObjectTransform(Il2Cpp.Target(_sideCard)));
            return moved;
        }
        catch (Exception e)
        {
            Log.Error("a drawn page (from now on plain)", e);
            _plain = true;
            (_drawn, _side, _listAt) = (null, null, _listUsual);
            Unity.SetActive(Unity.ComponentGameObject(Il2Cpp.Target(_statusTexts[(int)Tab.Play])), true);
            foreach (var board in new[] { _drawnBoard, _sideBoard })
                if (Unity.Alive(Il2Cpp.Target(board.Go))) Unity.SetActive(Il2Cpp.Target(board.Go), false);
            if (Unity.Alive(Il2Cpp.Target(_sideCard))) Unity.SetActive(Il2Cpp.Target(_sideCard), false);
            _drawnBoard.Key = _sideBoard.Key = "";
            _lastCheckFrame = 0;
            return null;
        }
    }

    private static bool Renew(Board board, Drawn? want, Func<nint> parent)
    {
        bool other = board.Key != (want?.Key ?? "");
        if (other)
        {
            if (Il2Cpp.Target(board.Go) is var old && Unity.Alive(old)) Il2Cpp.Invoke(_destroyNow, 0, old);
            board.Key = ""; // until it is there
            if (want != null)
            {
                var line = Holder("QCMP_Drawn", parent());
                Replace(ref board.Go, Unity.ComponentGameObject(line));
                At(line, 0, 0, 0, want.High);
                var on = Holder("On", line);
                At(on, 0, 0, 0, 0);
                var scale = new Vec3(want.Scale, want.Scale, 1);
                Call(on, "set_localScale", (nint)(&scale));
                want.Make(on);
                board.Key = want.Key;
            }
        }
        want?.Fill?.Invoke();
        return other;
    }

    /// <summary>To the right of the list, as the Character tab has its picture.</summary>
    private static void PlaceSideCard(float high)
    {
        if (!Unity.Alive(Il2Cpp.Target(_sideCard)))
        {
            var panel = Unity.GameObjectTransform(Il2Cpp.Target(_panels[(int)Tab.Play]));
            var image = NewCard(panel, small: false);
            Replace(ref _sideCard, Unity.ComponentGameObject(image));
            Replace(ref _sideButtons, Holder("Buttons", ComponentRt(image)));
            At(Il2Cpp.Target(_sideButtons), 0, 0, SideW, 0);
        }
        var card = Il2Cpp.Target(_sideCard);
        Unity.SetActive(card, true);
        var rt = Unity.GameObjectTransform(card);
        Vec2 top = new(0.5f, 1), corner = new(0, 1), at = new(_listAt.X + _listAt.W / 2 + SideGap, SideTop);
        Il2Cpp.Invoke(_rtAnchorMin, rt, (nint)(&top));
        Il2Cpp.Invoke(_rtAnchorMax, rt, (nint)(&top));
        Il2Cpp.Invoke(_rtPivot, rt, (nint)(&corner));
        Il2Cpp.Invoke(_rtPos, rt, (nint)(&at));
        Size(rt, new Vec2(SideW, high));
    }
}
