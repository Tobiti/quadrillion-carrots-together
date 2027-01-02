namespace Qcmp;

/// <summary>
/// The table on the page "This evening". Few players have large rows, more have smaller ones, so that all of it and the button below are seen
/// at once. Each player has their mark, and who leads in something has a rosette for it; the number that earned it is in the same colour.
/// </summary>
internal static unsafe partial class Menu
{
    // In the units of Ui.cs: the card, how far what is on it is from its edge, the names, from the right edge of a column to its numbers, and
    // from the last line to the button.
    private const float EveningW = 2028, EveningEdge = 64, EveningIn = EveningW - 2 * EveningEdge, EveningName = 740, EveningGap = 24, EveningFoot = 14,
        EveningColumn = (EveningIn - EveningName) / TallyBook.Columns;
    private static readonly string[] _evenings = ["Pitchfork", "Inventory", "Luck", "AirStrike", "Mandragora", "Hand", "Sprint"]; // the game's pictures, for each column

    private sealed class Cell { public required Part Number; public Part? Pill; public float X, Y, High; }
    private static readonly List<Cell> _cells = []; // kept: gchandles of the table that is there, until the next one is made
    private static TallyTable? _tableShown;

    private static Drawn EveningDrawing(TallyTable table)
    {
        int n = table.Rows.Count;
        bool robots = table.Robots.Any(r => r > 0), more = table.More > 0;
        // large: 0 with rows as small as they get, 1 as large.
        float High(float large) => Mix(large, 82, 106) + Mix(large, 10, 18) + 2 + n * Mix(large, 44, 104) + (n - 1) * Mix(large, 0, 6) + (more ? 40 : 0) + (robots ? 2 + Mix(large, 48, 88) : 0) + EveningFoot;
        float room = (ListHigh - 2 * ListEdge - LineHigh) / MenuUnit, large = Math.Clamp((room - High(0)) / (High(1) - High(0)), 0, 1);
        // On a narrow screen, or with everything in the game set to larger, all of it gets smaller.
        float fits = MathF.Min(1, MathF.Min(room / High(large), (CanvasSize.X - 2 * SideGap) / MenuUnit / EveningW));
        float scale = MathF.Max(fits, 0.5f) * MenuUnit;
        _listAt = (_listUsual.X, EveningW * scale);
        var key = $"{Lang.Revision}|{large:0.00}|{scale:0.000}|{table.Me}|{table.More}|{robots}|" + string.Join('\n', table.Rows.Select(r => $"{r.Name}\t{r.Here}{r.Title}{r.Player}"));
        return new(key, High(large) * scale, scale, on => DrawEvening(on, table, large, robots), () => FillEvening(table));
    }

    private static float Mix(float part, float least, float most) => least + (most - least) * part;

    private static void DrawEvening(nint on, TallyTable table, float large, bool robots)
    {
        foreach (var cell in _cells) { cell.Number.Free(); cell.Pill?.Free(); }
        _cells.Clear();
        _tableShown = null;
        float S(float least, float most) => Mix(large, least, most);
        const float left = EveningEdge + EveningGap;
        float Right(int column) => EveningEdge + EveningName + (column + 1) * EveningColumn - EveningGap;

        float head = S(82, 106), bottom = head - S(8, 14), icon = S(42, 50), headHigh = 30;
        Label(on, Tr("This evening"), S(56, 64), Dark, AtLeft, left, bottom - 62, EveningName - EveningGap, 62, least: 30);
        for (int i = 0; i < TallyBook.Columns; i++)
        {
            NewIcon(on, _evenings[i], _evenings[i] == "Mandragora" ? White : Dark, Right(i) - icon, bottom - headHigh - S(2, 6) - icon, icon); // that one has its own colours
            Label(on, TallyPage.Head((Counted)i), 27, Soft, AtRight, Right(i) - EveningColumn + 8, bottom - headHigh, EveningColumn - 8, headHigh, least: 16);
        }
        void Line(float at) => At(ComponentRt(NewImage("Rule", on, 0, Rule)), EveningEdge + 20, at, EveningIn - 40, 2);
        Line(head);

        float y = head + 2 + S(5, 8), high = S(44, 104), mark = S(36, 60), size = S(31, 42), tag = S(34, 48), rosette = S(50, 76);
        float name = left + mark + S(14, 20);
        for (int r = 0; r < table.Rows.Count; r++, y += high + S(0, 6))
        {
            var row = table.Rows[r];
            bool me = r == table.Me;
            var color = row.Here ? Dark : Soft;
            if (me) NewRimmed(on, OwnLine, OwnRim, S(20, 36), 2, EveningEdge, y, EveningIn, high);
            string called = row.Name.Length > 0 ? row.Name : "?";
            NewMark(on, called, row.Player, row.Here, left, y + (high - mark) / 2, mark);
            var label = Label(on, "", size, color, AtLeft);
            float room = EveningEdge + EveningName - name - 8;
            if (row.Title is { } title)
            {
                var earned = Label(on, TallyPage.Title(title), S(26, 32), Dark, AtLeft);
                float text = WidthOf(earned, TallyPage.Title(title)) + 2, before = S(11, 16) + rosette + S(6, 8), all = before + text + S(14, 20);
                float at = name + PutName(label, called, name, y, high, room - all), pill = at + S(24, 34);
                At(ComponentRt(NewRound("Tag", on, Peach, tag / 2)), pill, y + (high - tag) / 2, at + all - pill, tag);
                NewRosette(on, _evenings[(int)title], at + S(11, 16), y + (high - rosette) / 2, rosette);
                Call(ComponentRt(earned), "SetAsLastSibling"); // over its pill
                At(ComponentRt(earned), at + before, y, text, high);
            }
            else if (!row.Here)
            {
                string gone = Tr("not here any more");
                var said = Label(on, gone, S(25, 28), Soft, AtLeft, bold: false);
                float wide = WidthOf(said, gone) + 2, at = name + PutName(label, called, name, y, high, room - wide - 16);
                At(ComponentRt(said), at + 16, y, wide, high);
            }
            else PutName(label, called, name, y, high, room);

            for (int i = 0; i < TallyBook.Columns; i++)
            {
                bool leads = row.Title == (Counted)i;
                float pill = S(36, 56);
                var under = leads ? new Part(NewRound("Lead", on, Peach, pill / 2)) : null;
                var number = new Part(Label(on, "", size - 2, leads ? Dark : color, AtRight, bold: me || leads));
                _cells.Add(new() { Number = number, Pill = under, X = Right(i), Y = y, High = high });
                number.At(Right(i) - EveningColumn, y, EveningColumn, high);
            }
        }
        y -= S(0, 6);
        if (table.More > 0)
        {
            Label(on, Trf($"and {table.More} more players"), 29, Soft, AtLeft, name, y, EveningName, 40, bold: false);
            y += 40;
        }
        if (!robots) return;
        y += S(5, 10);
        Line(y);
        y += 2;
        high = S(48, 88);
        NewIcon(on, "Robot_Plucker", Dark, left - mark * 0.04f, y + high / 2 - mark * 0.54f, mark * 1.08f);
        Label(on, Tr("All robots"), size, Dark, AtLeft, name, y, EveningName - name, high);
        for (int i = 0; i < table.Robots.Length; i++) // the first three, as the players have them
        {
            var number = new Part(Label(on, "", size - 2, Dark, AtRight, bold: false));
            number.At(Right(i) - EveningColumn, y, EveningColumn, high);
            _cells.Add(new() { Number = number });
        }
    }

    /// <summary>A name with this much room. Says how wide it is.</summary>
    private static float PutName(nint label, string name, float x, float y, float high, float room)
    {
        string text = Plain(name);
        float wide = MathF.Min(WidthOf(label, text) + 2, room);
        Say(label, text);
        At(ComponentRt(label), x, y - 10, wide, high + 20); // a Chinese line is higher than others, and would be left out if it didn't fit
        return wide;
    }

    /// <summary>The numbers, which change every few seconds.</summary>
    private static void FillEvening(TallyTable table)
    {
        if (ReferenceEquals(table, _tableShown)) return;
        _tableShown = table;
        int cell = 0;
        foreach (var row in table.Rows)
            for (int i = 0; i < TallyBook.Columns; i++)
            {
                var at = _cells[cell++];
                long n = row.Counts[i];
                string text = (Counted)i == Counted.Walked ? TallyPage.Distance(n) : TallyPage.Short(n);
                at.Number.Say(text);
                if (at.Pill == null) at.Number.Color((row.Here ? Dark : Soft) with { A = n == 0 ? 0.5f : 1 });
                else
                {
                    float wide = WidthOf(at.Number.Target, text) + 40, high = MathF.Min(56, at.High - 6);
                    at.Pill.At(at.X + 20 - wide, at.Y + (at.High - high) / 2, wide, high);
                }
            }
        foreach (long n in table.Robots)
            if (cell < _cells.Count) _cells[cell++].Number.Say(TallyPage.Short(n));
    }
}
