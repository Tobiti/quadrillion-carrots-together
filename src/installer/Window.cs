using System.Runtime.InteropServices;

namespace QcmpSetup;

/// <summary>
/// The setup's window: what is installed, the newest version, the game folder, and one main button that installs, updates or
/// repairs. Plain Windows controls (they work with the keyboard and screen readers), painted here; on the right, pictures that glide past.
/// </summary>
internal static unsafe class Window
{
    private const int Width = 960, Height = 628, Panel = 420, Edge = 40, Pictures = 4, FolderTop = 240, Bar = 396; // at 96 dpi
    private const int Primary = 100, Remove = 101, Change = 102, Status = 110, Folder = 111, Versions = 112, Brand = 113, Name = 114, Tagline = 115, FolderLabel = 116, Latest = 117,
        Support = 120, Source = 121, Language = 122, Unofficial = 123, Languages = 200; // and one more for each of Spoken
    private const uint Cream = 0xFFF8E9, Ink = 0x2F3B2A, Muted = 0x5F6B55, InkHot = 0x4A5B43, Orange = 0xD9620B, OrangeHot = 0xEE7416, Green = 0xD5E5C3, GreenHot = 0xC3DAAB,
        Off = 0xE4DFD0, OffInk = 0x7D8274, White = 0xFFFFFF, Red = 0xB3261E, Done = 0x2E7D32; // 0xRRGGBB
    private const uint AppDone = 0x8001;
    private const string Store = "https://store.steampowered.com/app/" + Program.AppId + "/";
    private static readonly string Origin = Program.Fork == null ? "GitHub" : "GitHub: " + Program.Publisher;
    private static readonly (string Code, string Name)[] Spoken = // those of ../qcmp/lang
    [
        ("en", "English"), ("fr", "Français"), ("de", "Deutsch"), ("es", "Español"), ("it", "Italiano"), ("pt", "Português"), ("pl", "Polski"),
        ("tr", "Türkçe"), ("ru", "Русский"), ("uk", "Українська"), ("ja", "日本語"), ("ko", "한국어"), ("zh", "简体中文"),
    ];

    private static nint _window, _hot, _panelBrush, _whiteBrush, _panelDc, _gdip;
    private static readonly nint[] Slides = new nint[Pictures];
    private static nint _view, _veil; // what shows of them, put together before it is painted; how they fade into the left side
    private static readonly Dictionary<int, nint> Controls = new();
    private static readonly Dictionary<int, int> FontOf = new();
    private static nint[] _fonts = [];
    private static float _scale = 1;
    private static int _wide, _w, _h; // _wide: of a picture
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static bool _animate = true;

    private static string? _dir, _installed;
    private static Releases.Found? _newest;
    private static bool _looking = true, _busy;
    private static volatile float _progress = -1;
    private static uint _statusColor = Muted;
    private static readonly Queue<Action> Later = new(); // for the window's thread

    /// <summary>The version on GitHub, if it is newer than this setup's: then the main button installs that one.</summary>
    private static Releases.Found? Newer => _newest is { } found && Releases.Newer(found.Version, Program.Version) ? found : null;
    private static string Target => Newer?.Version ?? Program.Version;
    private static uint TargetBuild => Newer?.Build ?? Program.Build;

    public static int Show(string? dir)
    {
        CoInitializeEx(0, 2);
        _dir = dir != null && File.Exists(Path.Combine(dir, Program.ExeName)) ? dir : null;
        _scale = Math.Min(GetDpiForSystem() / 96f, GetSystemMetrics(17) / (float)Height); // all of it above the taskbar
        var start = new GdiplusStartupInput { Version = 1 };
        GdiplusStartup(out _gdip, &start, 0);
        int on = 1;
        if (SystemParametersInfoW(0x1042, 0, &on, 0)) _animate = on != 0; // "Show animations in Windows"
        _panelBrush = CreateSolidBrush(Bgr(Cream));
        _whiteBrush = CreateSolidBrush(Bgr(White));

        var module = GetModuleHandleW(null);
        fixed (char* cls = "QcmpSetup")
        {
            var wc = new WndClass { Size = (uint)sizeof(WndClass), Proc = &Proc, Instance = module, ClassName = cls, Cursor = LoadCursorW(0, 32512),
                Icon = LoadImageW(module, 32512, 1, GetSystemMetrics(11), GetSystemMetrics(12), 0), SmallIcon = LoadImageW(module, 32512, 1, GetSystemMetrics(49), GetSystemMetrics(50), 0) };
            RegisterClassExW(&wc);
        }
        const uint style = 0x00CA0000 | 0x02000000; // caption, close and minimize; children aren't painted over
        var r = new Rect { Right = S(Width), Bottom = S(Height) };
        AdjustWindowRectEx(&r, style, false, 0);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        _window = CreateWindowExW(0, "QcmpSetup", Program.Title, style, Math.Max(0, (GetSystemMetrics(0) - w) / 2), Math.Max(0, (GetSystemMetrics(1) - h) / 2), w, h, 0, 0, module, 0);
        if (_window == 0) throw new InvalidOperationException("no window: " + Marshal.GetLastPInvokeError());
        uint caption = Bgr(Cream), text = Bgr(Ink);
        DwmSetWindowAttribute(_window, 35, &caption, 4); // Windows 11; older ones keep their own colours
        DwmSetWindowAttribute(_window, 36, &text, 4);
        GetClientRect(_window, &r);
        (_w, _h) = (r.Right, r.Bottom);
        MakePictures();

        const uint left = 0x50000080, path = 0x50008280, button = 0x5801000B; // SS_NOPREFIX, also SS_PATHELLIPSIS and centred, BS_OWNERDRAW with a tab stop and disabled until Refresh
        const int x = 36, wide = Panel - 72;
        const int big = 0, bold = 1, normal = 2, small = 3, tiny = 4, link = 5; // of _fonts
        Add(Brand, "STATIC", left, 104, 32, 300, 34, big);
        Add(Name, "STATIC", left, 104, 64, 300, 34, big);
        Add(Tagline, "STATIC", left, x, 112, wide, 36, normal);
        Add(Versions, "STATIC", left, x, 150, wide, 22, bold);
        Add(Latest, "STATIC", left, x, 172, wide, 40, normal);
        Add(FolderLabel, "STATIC", left, x, 218, wide, 20, small);
        Add(Folder, "STATIC", path, x + 12, FolderTop, wide - 24 - 108, 34, normal);
        Add(Change, "BUTTON", button, x + wide - 100, FolderTop, 100, 34, small);
        Add(Primary, "BUTTON", button, x, 290, wide, 50, bold);
        Add(Remove, "BUTTON", button, x, 350, wide, 36, normal);
        Add(Status, "STATIC", left, x, 412, wide, 98, normal);
        Add(Support, "BUTTON", button, x, 514, wide, 36, normal);
        Add(Unofficial, "STATIC", left, x, 556, wide, 32, tiny);
        Add(Source, "BUTTON", button, x, 592, Program.Fork == null ? 80 : 220, 24, link);
        Add(Language, "BUTTON", button, x + wide - 120, 592, 120, 24, small);
        Words();

        ShowWindow(_window, 5);
        SetForegroundWindow(_window);
        SetFocus(Controls[_dir == null ? Change : Primary]);
        SetTimer(_window, 1, 16, 0);
        _ = Task.Run(() =>
        {
            var found = Release.Look().GetAwaiter().GetResult();
            Post(() => { _newest = found; _looking = false; Refresh(); SayIfItFits(); });
        });

        Msg m;
        while (GetMessageW(&m, 0, 0, 0) > 0)
            if (!IsDialogMessageW(_window, &m)) { TranslateMessage(&m); DispatchMessageW(&m); }
        return 0;
    }

    private static int S(int at96) => (int)MathF.Round(at96 * _scale);

    private static void Add(int id, string kind, uint style, int x, int y, int w, int h, int font)
    {
        var c = CreateWindowExW(0, kind, "", style, S(x), S(y), S(w), S(h), _window, id, 0, 0);
        FontOf[id] = font;
        if (kind == "BUTTON") SetWindowSubclass(c, &ButtonProc, 1, 0);
        Controls[id] = c;
    }

    // Segoe UI has no letters for these, and what Windows picks instead is made of pixels.
    private static string FaceName => Code.Split('-')[0] switch { "ja" => "Yu Gothic UI", "ko" => "Malgun Gothic", "zh" => "Microsoft YaHei UI", _ => "Segoe UI" };

    private static nint Font(int px, int weight, uint underline = 0) => CreateFontW(-S(px), 0, 0, 0, weight, 0, underline, 0, 1, 0, 0, 5, 0, FaceName);

    private static void Post(Action a)
    {
        lock (Later) Later.Enqueue(a);
        PostMessageW(_window, AppDone, 0, 0);
    }

    // ---------------------------------------------------------------- what the player sees and does

    /// <summary>Everything in the language it is in now.</summary>
    private static void Words()
    {
        var old = _fonts;
        _fonts = [Font(25, 700), Font(15, 600), Font(14, 400), Font(13, 400), Font(12, 400), Font(13, 400, 1)];
        foreach (var (id, c) in Controls) SendMessageW(c, 0x30, _fonts[FontOf[id]], 1);
        foreach (var font in old) DeleteObject(font);
        Text(Brand, "Quadrillion Carrots");
        Text(Name, "Together");
        Text(Tagline, Tr("Play Quadrillion Carrots with your friends"));
        Text(FolderLabel, Tr("Game folder"));
        Text(Change, Tr("Change"));
        Text(Remove, Tr("Uninstall"));
        Text(Support, Tr("Support the creators: get the game on Steam"));
        Text(Unofficial, Tr("Unofficial fan mod, not affiliated with the makers of Quadrillion Carrots."));
        Text(Source, Origin);
        Text(Language, Spoken[Current].Name + " \u25BE");
        Refresh();
        if (_dir == null) Say(Tr("The game wasn't found. Choose the folder with Quadrillion_Carrots.exe."), Red);
        else SayIfItFits();
    }

    /// <summary>After an update of the game: whether there is a version of the mod for it yet.</summary>
    private static void SayIfItFits() => Say(Misfit() ?? "", Red);

    /// <summary>What to tell the player if the mod stays off in their game, whatever they install now; null = it doesn't.</summary>
    private static string? Misfit()
    {
        if (_looking || _dir == null) return null;
        uint build = TargetBuild, game = Program.OtherBuild(_dir, build);
        return game == 0 ? null
            : game < build ? Tr("The newest version of the mod is for a newer version of the game. Let Steam update the game first.")
            : _newest == null ? Trf($"Version {Target} isn't for your version of the game. Check your internet connection and start this setup again: there may be a newer one.")
            : Tr("There is no version of the mod for your version of the game yet. Until there is one, the game runs without the mod. Look again in a few days.");
    }

    private static int Current => Math.Max(0, Array.FindIndex(Spoken, s => s.Code == Code.Split('-')[0].ToLowerInvariant()));

    /// <summary>The list of languages, over its button; what is picked comes back as a command.</summary>
    private static void PickLanguage()
    {
        var menu = CreatePopupMenu();
        for (int i = 0; i < Spoken.Length; i++) AppendMenuW(menu, i == Current ? 8u : 0, Languages + i, Spoken[i].Name);
        Rect r;
        GetWindowRect(Controls[Language], &r);
        TrackPopupMenuEx(menu, 0x28, r.Right, r.Top, _window, 0); // its lower right corner there
        DestroyMenu(menu);
    }

    private static void Open(string page)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) { Program.Log($"can't open {page}: {e.Message}"); Say(page); } // no browser: at least the address
    }

    private static void Refresh()
    {
        _installed = _dir != null ? Program.InstalledVersion(_dir) : null;
        Text(Versions, _installed == null ? Tr("Not installed") : Trf($"Installed: {(_installed == "" ? "?" : _installed)}"));
        Text(Latest, (_looking ? Tr("Looking for a newer version...") : _newest != null ? Trf($"Latest version: {Target}")
            : Trf($"Couldn't reach GitHub. This setup contains version {Program.Version}.")));
        Text(Folder, _dir ?? "-");
        bool any = _installed is { Length: > 0 }, older = any && Releases.Newer(Target, _installed!);
        Text(Primary, older ? Trf($"Update to version {Target}") : !any || Releases.Newer(_installed!, Target) ? Trf($"Install version {Target}") : Tr("Repair"));
        Enable(Primary, !_busy && !_looking && _dir != null);
        Enable(Remove, !_busy && _installed != null);
        Enable(Change, !_busy);
        Enable(Language, !_busy);
        Enable(Support, true);
        Enable(Source, true);
    }

    private static void Say(string text, uint color = Muted)
    {
        _statusColor = color;
        Text(Status, text);
    }

    private static void Text(int id, string text)
    {
        SetWindowTextW(Controls[id], text);
        InvalidateRect(Controls[id], null, true);
    }

    private static void Enable(int id, bool on)
    {
        var c = Controls[id];
        if (IsWindowEnabled(c) == on) return;
        bool focused = GetFocus() == c;
        EnableWindow(c, on);
        if (!on && focused) SetFocus(_window); // a disabled control keeps the keys to itself
        if (on && id == Primary && GetFocus() == _window) SetFocus(c);
        InvalidateRect(c, null, true);
    }

    private static void Click(int id)
    {
        if (id == Support) Open(Store);
        if (id == Source) Open("https://github.com/" + Program.Repository);
        if (_busy || id is Support or Source) return;
        if (id >= Languages)
        {
            Use(Spoken[id - Languages].Code);
            Words();
            return;
        }
        if (!IsWindowEnabled(Controls[id])) return;
        if (id == Language) { PickLanguage(); return; }
        if (id == Change)
        {
            if (PickFolder() is not string picked) return;
            if (!File.Exists(Path.Combine(picked, Program.ExeName))) { Say(Trf($"There's no {Program.ExeName} in\n{picked}"), Red); return; }
            _dir = picked;
            SayIfItFits();
            Refresh();
            return;
        }
        var dir = _dir!;
        if (id == Remove ? !Program.AskUninstall(_window, dir) || !Program.GameClosed(dir, _window) : !Program.GameClosed(dir, _window)) return;
        _busy = true;
        Refresh();
        var newest = Newer;
        Say(id == Remove ? "" : newest != null ? Trf($"Downloading version {Target}...") : Tr("Installing..."));
        _ = Task.Run(() =>
        {
            string said;
            uint color = Done;
            try
            {
                if (id == Remove) said = Program.Uninstall(dir);
                else
                {
                    var package = newest != null ? Release.Download(newest, p => _progress = p).GetAwaiter().GetResult() : Program.Bundled();
                    Program.Install(dir, package);
                    said = Tr("Done! Start the game through Steam and press Multiplayer in the main menu.");
                    if (Misfit() is { } no) (said, color) = (no, Red);
                }
            }
            catch (Exception e) { Program.Log("ERROR: " + e); (said, color) = (Program.Explain(e), Red); }
            Post(() => { _busy = false; _progress = -1; InvalidateRect(_window, null, false); Refresh(); Say(said, color); });
        });
    }

    /// <summary>The folder dialog of Windows.</summary>
    private static string? PickFolder()
    {
        Guid cls = new("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7"), iid = new("d57c7288-d4ad-4768-be02-9d969532d960");
        nint* dialog;
        if (CoCreateInstance(&cls, 0, 1, &iid, &dialog) < 0) return null;
        var v = *(nint**)dialog;
        nint* item = null;
        try
        {
            uint options;
            ((delegate* unmanaged<nint*, uint*, int>)v[10])(dialog, &options);
            ((delegate* unmanaged<nint*, uint, int>)v[9])(dialog, options | 0x20 | 0x40); // folders, of the file system
            fixed (char* title = Tr("Pick the Quadrillion Carrots folder (with Quadrillion_Carrots.exe)"))
                ((delegate* unmanaged<nint*, char*, int>)v[17])(dialog, title);
            if (((delegate* unmanaged<nint*, nint, int>)v[3])(dialog, _window) < 0) return null; // also when cancelled
            if (((delegate* unmanaged<nint*, nint**, int>)v[20])(dialog, &item) < 0) return null;
            char* path;
            if (((delegate* unmanaged<nint*, uint, char**, int>)(*(nint**)item)[5])(item, 0x80058000, &path) < 0) return null;
            var res = new string(path);
            CoTaskMemFree(path);
            return res;
        }
        finally
        {
            if (item != null) ((delegate* unmanaged<nint*, uint>)(*(nint**)item)[2])(item);
            ((delegate* unmanaged<nint*, uint>)v[2])(dialog);
        }
    }

    // ---------------------------------------------------------------- painting

    /// <summary>The left side with the logo, and the pictures, once: later painting only copies.</summary>
    private static void MakePictures()
    {
        int panel = S(Panel);
        _panelDc = Canvas(panel, _h, out _);
        var all = new Rect { Right = panel, Bottom = _h };
        FillRect(_panelDc, &all, _panelBrush);
        Draw(_panelDc, "logo.png", S(36), S(32), S(56), S(56));
        Round(_panelDc, S(36), S(FolderTop), S(Panel - 72), S(34), S(8), White);
        _wide = _h * 1770 / 896; // as they are cut
        for (int i = 0; i < Pictures; i++)
        {
            Slides[i] = Canvas(_wide, _h, out _);
            Draw(Slides[i], $"{i + 1}.jpg", 0, 0, _wide, _h);
        }
        _view = Canvas(_w - panel, _h, out _);
        int edge = S(Edge);
        _veil = Canvas(edge, _h, out var bits);
        for (int x = 0; x < edge; x++)
        {
            float t = 1 - Smooth((x + 0.5f) / edge);
            uint veil = (uint)(255 * t) << 24;
            for (int shift = 0; shift < 24; shift += 8) veil |= (uint)((Cream >> shift & 255) * t) << shift;
            for (int y = 0; y < _h; y++) bits[y * edge + x] = veil;
        }
    }

    private static float Smooth(float t) => (t = Math.Clamp(t, 0, 1)) * t * (3 - 2 * t);

    private static nint Canvas(int w, int h, out uint* bits)
    {
        var info = new BitmapInfo { Size = 40, Width = w, Height = -h, Planes = 1, BitCount = 32 };
        var dc = CreateCompatibleDC(0);
        nint b;
        SelectObject(dc, CreateDIBSection(0, &info, 0, &b, 0, 0));
        bits = (uint*)b;
        return dc;
    }

    private static void Draw(nint dc, string picture, int x, int y, int w, int h)
    {
        var data = Program.Resource(picture);
        fixed (byte* p = data)
        {
            var stream = SHCreateMemStream(p, (uint)data.Length);
            GdipCreateBitmapFromStream(stream, out var image);
            GdipCreateFromHDC(dc, out var g);
            GdipSetInterpolationMode(g, 7);
            GdipSetPixelOffsetMode(g, 2);
            GdipDrawImageRectI(g, image, x, y, w, h);
            GdipDeleteGraphics(g);
            GdipDisposeImage(image);
            Marshal.Release(stream);
        }
    }

    private static void Round(nint dc, int x, int y, int w, int h, int radius, uint color)
    {
        GdipCreateFromHDC(dc, out var g);
        GdipSetSmoothingMode(g, 4);
        GdipSetPixelOffsetMode(g, 2);
        GdipCreatePath(0, out var path);
        int d = Math.Min(radius * 2, Math.Min(w, h));
        GdipAddPathArcI(path, x, y, d, d, 180, 90);
        GdipAddPathArcI(path, x + w - d, y, d, d, 270, 90);
        GdipAddPathArcI(path, x + w - d, y + h - d, d, d, 0, 90);
        GdipAddPathArcI(path, x, y + h - d, d, d, 90, 90);
        GdipClosePathFigure(path);
        GdipCreateSolidFill(0xFF000000 | color, out var brush);
        GdipFillPath(g, brush, path);
        GdipDeleteBrush(brush);
        GdipDeletePath(path);
        GdipDeleteGraphics(g);
    }

    // Along a row of players and back along the next: all rows were photographed from the same spot, so at each end only the players change.
    private const float Glide = 15, Fade = 1.2f; // seconds

    private static void Paint(nint dc)
    {
        int panel = S(Panel), w = _w - panel;
        BitBlt(dc, 0, 0, panel, _h, _panelDc, 0, 0, 0xCC0020);
        if (_progress >= 0)
        {
            int x = S(36), y = S(Bar), wide = S(Panel - 72), h = S(6);
            Round(dc, x, y, wide, h, h / 2, Green);
            Round(dc, x, y, Math.Max(h, (int)(wide * _progress)), h, h / 2, Orange);
        }
        double time = Clock.Elapsed.TotalSeconds;
        int row = (int)(time / Glide), alpha;
        float t = (float)(time - row * (double)Glide), there = Smooth(t / (Glide - Fade));
        if (_animate) alpha = (int)(255 * Smooth((t - Glide + Fade) / Fade));
        else (there, alpha) = (t < Glide / 2 ? 0 : 1, 0); // one end, then the other
        int from = (int)MathF.Round((_wide - w) * (row % 2 == 0 ? there : 1 - there));
        BitBlt(_view, 0, 0, w, _h, Slides[row % Pictures], from, 0, 0xCC0020);
        if (alpha > 0) GdiAlphaBlend(_view, 0, 0, w, _h, Slides[(row + 1) % Pictures], from, 0, w, _h, (uint)alpha << 16);
        int edge = S(Edge);
        GdiAlphaBlend(_view, 0, 0, edge, _h, _veil, 0, 0, edge, _h, 0x01FF0000);
        BitBlt(dc, panel, 0, w, _h, _view, 0, 0, 0xCC0020);
    }

    private static void Tick()
    {
        if (_progress >= 0)
        {
            var bar = new Rect { Left = 0, Top = S(Bar - 4), Right = S(Panel), Bottom = S(Bar + 10) };
            InvalidateRect(_window, &bar, false);
        }
        var r = new Rect { Left = S(Panel), Right = _w, Bottom = _h };
        InvalidateRect(_window, &r, false);
    }

    private static void DrawButton(DrawItem* d)
    {
        int id = (int)d->Id, w = d->Rect.Right, h = d->Rect.Bottom;
        bool off = (d->State & 4) != 0, hot = _hot == d->Item && !off, focus = (d->State & 0x10) != 0 && (d->State & 0x200) == 0;
        var back = d->Rect;
        FillRect(d->Dc, &back, id == Change ? _whiteBrush : _panelBrush);
        int ring = focus ? S(2) : 0;
        if (focus) Round(d->Dc, 0, 0, w, h, S(id == Primary ? 12 : 9), Ink);
        if (focus) Round(d->Dc, ring, ring, w - 2 * ring, h - 2 * ring, S(id == Primary ? 11 : 8), Cream);
        int gap = focus ? 2 * ring : 0;
        uint fill = off ? Off : id switch { Primary => hot ? OrangeHot : Orange, Support => hot ? InkHot : Ink, Source => Cream, _ => hot ? GreenHot : Green };
        Round(d->Dc, gap, gap, w - 2 * gap, h - 2 * gap, S(id == Primary ? 10 : 7), fill);
        var text = stackalloc char[256];
        int n = GetWindowTextW(d->Item, text, 256);
        SetBkMode(d->Dc, 1);
        SetTextColor(d->Dc, Bgr(off ? OffInk : id is Primary or Support ? White : id == Source && hot ? Orange : Ink));
        SelectObject(d->Dc, SendMessageW(d->Item, 0x31, 0, 0));
        var r = d->Rect;
        DrawTextW(d->Dc, text, n, &r, id == Source ? 0x8824u : 0x8825); // centred but for the link, one line, no prefix, ends in "..." if too long
    }

    private static uint Bgr(uint rgb) => rgb >> 16 | rgb & 0xFF00 | (rgb & 0xFF) << 16;

    // ---------------------------------------------------------------- messages

    [UnmanagedCallersOnly]
    private static nint Proc(nint window, uint msg, nint w, nint l)
    {
        try
        {
            switch (msg)
            {
                case 0x0F: // paint
                    PaintStruct ps;
                    var dc = BeginPaint(window, &ps);
                    Paint(dc);
                    EndPaint(window, &ps);
                    return 0;
                case 0x14: return 1; // painting covers everything
                case 0x2B: DrawButton((DrawItem*)l); return 1;
                case 0x138: // the colours of a text
                    int id = GetDlgCtrlID(l);
                    SetBkMode(w, 1);
                    SetTextColor(w, Bgr(id switch { Status => _statusColor, Name => Orange, Tagline or FolderLabel or Latest or Unofficial => Muted, _ => Ink }));
                    return id == Folder ? _whiteBrush : _panelBrush;
                case 0x111: // clicked; Enter and Esc come as 1 and 2
                    int what = (int)(w & 0xFFFF);
                    if (what == 1) what = GetFocus() is not 0 and var f && Controls.ContainsValue(f) ? GetDlgCtrlID(f) : Primary;
                    if (what == 2) PostMessageW(window, 0x10, 0, 0);
                    else if (w >> 16 == 0 && (Controls.ContainsKey(what) || what >= Languages && what < Languages + Spoken.Length)) Click(what);
                    return 0;
                case 0x113: Tick(); return 0;
                case AppDone:
                    while (true)
                    {
                        Action a;
                        lock (Later) if (!Later.TryDequeue(out a!)) break;
                        a();
                    }
                    return 0;
                case 0x10: if (_busy) return 0; break; // not halfway through
                case 2: PostQuitMessage(0); return 0;
            }
        }
        catch (Exception e) { Program.Log("window: " + e); }
        return DefWindowProcW(window, msg, w, l);
    }

    [UnmanagedCallersOnly]
    private static nint ButtonProc(nint window, uint msg, nint w, nint l, nuint id, nuint data)
    {
        if (msg == 0x200 && _hot != window)
        {
            _hot = window;
            InvalidateRect(window, null, false);
            var track = new TrackMouse { Size = (uint)sizeof(TrackMouse), Flags = 2, Window = window };
            TrackMouseEvent(&track);
        }
        else if (msg == 0x2A3) { _hot = 0; InvalidateRect(window, null, false); }
        else if (msg == 0x14) return 1;
        return DefSubclassProc(window, msg, w, l);
    }

    // ---------------------------------------------------------------- Windows

    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Msg { public nint Window; public uint Id; public nint W, L; public uint Time; public int X, Y; public uint Private; }
    [StructLayout(LayoutKind.Sequential)] private struct DrawItem { public uint Type, Id, Index, Action, State; public nint Item, Dc; public Rect Rect; public nint Data; }
    [StructLayout(LayoutKind.Sequential)] private struct PaintStruct { public nint Dc; public int Erase; public Rect Rect; public int Restore, Update; public fixed byte Rest[32]; }
    [StructLayout(LayoutKind.Sequential)] private struct TrackMouse { public uint Size, Flags; public nint Window; public uint Hover; }
    [StructLayout(LayoutKind.Sequential)] private struct GdiplusStartupInput { public uint Version; public nint Debug; public int NoThread, NoCodecs; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo { public uint Size; public int Width, Height; public ushort Planes, BitCount; public uint Compression, SizeImage; public int XPels, YPels; public uint Used, Important, Colors; }
    [StructLayout(LayoutKind.Sequential)]
    private struct WndClass
    {
        public uint Size, Style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> Proc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public char* MenuName, ClassName;
        public nint SmallIcon;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32")] private static extern uint GetDpiForSystem();
    [DllImport("user32")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32")] private static extern bool SystemParametersInfoW(uint action, uint w, void* value, uint flags);
    [DllImport("user32")] private static extern nint LoadCursorW(nint module, nint name);
    [DllImport("user32")] private static extern nint LoadImageW(nint module, nint name, uint type, int w, int h, uint flags);
    [DllImport("user32")] private static extern ushort RegisterClassExW(WndClass* wc);
    [DllImport("user32")] private static extern bool AdjustWindowRectEx(Rect* r, uint style, bool menu, uint ex);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint ex, string cls, string text, uint style, int x, int y, int w, int h, nint parent, nint menu, nint module, nint data);
    [DllImport("user32")] private static extern bool GetClientRect(nint w, Rect* r);
    [DllImport("user32")] private static extern bool GetWindowRect(nint w, Rect* r);
    [DllImport("user32")] private static extern nint CreatePopupMenu();
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, nint id, string text);
    [DllImport("user32")] private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint w, nint limits);
    [DllImport("user32")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32")] private static extern bool ShowWindow(nint w, int how);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint w);
    [DllImport("user32")] private static extern nint SetFocus(nint w);
    [DllImport("user32")] private static extern nint GetFocus();
    [DllImport("user32")] private static extern bool EnableWindow(nint w, bool on);
    [DllImport("user32")] private static extern bool IsWindowEnabled(nint w);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(nint w, string text);
    [DllImport("user32")] private static extern int GetWindowTextW(nint w, char* text, int max);
    [DllImport("user32")] private static extern int GetDlgCtrlID(nint w);
    [DllImport("user32")] private static extern bool InvalidateRect(nint w, Rect* r, bool erase);
    [DllImport("user32")] private static extern nuint SetTimer(nint w, nuint id, uint ms, nint proc);
    [DllImport("user32")] private static extern int GetMessageW(Msg* m, nint w, uint from, uint to);
    [DllImport("user32")] private static extern bool IsDialogMessageW(nint w, Msg* m);
    [DllImport("user32")] private static extern bool TranslateMessage(Msg* m);
    [DllImport("user32")] private static extern nint DispatchMessageW(Msg* m);
    [DllImport("user32")] private static extern nint DefWindowProcW(nint w, uint msg, nint a, nint b);
    [DllImport("user32")] private static extern nint SendMessageW(nint w, uint msg, nint a, nint b);
    [DllImport("user32")] private static extern bool PostMessageW(nint w, uint msg, nint a, nint b);
    [DllImport("user32")] private static extern void PostQuitMessage(int code);
    [DllImport("user32")] private static extern nint BeginPaint(nint w, PaintStruct* ps);
    [DllImport("user32")] private static extern bool EndPaint(nint w, PaintStruct* ps);
    [DllImport("user32")] private static extern int FillRect(nint dc, Rect* r, nint brush);
    [DllImport("user32")] private static extern int DrawTextW(nint dc, char* text, int n, Rect* r, uint how);
    [DllImport("user32")] private static extern bool TrackMouseEvent(TrackMouse* t);
    [DllImport("comctl32")] private static extern bool SetWindowSubclass(nint w, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> proc, nuint id, nuint data);
    [DllImport("comctl32")] private static extern nint DefSubclassProc(nint w, uint msg, nint a, nint b);
    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint w, uint what, void* value, uint size);
    [DllImport("gdi32")] private static extern nint CreateSolidBrush(uint bgr);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] private static extern nint CreateDIBSection(nint dc, BitmapInfo* info, uint usage, nint* bits, nint section, uint offset);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc, nint o);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint o);
    [DllImport("gdi32")] private static extern bool BitBlt(nint to, int x, int y, int w, int h, nint from, int fx, int fy, uint op);
    [DllImport("gdi32")] private static extern bool GdiAlphaBlend(nint to, int x, int y, int w, int h, nint from, int fx, int fy, int fw, int fh, uint blend);
    [DllImport("gdi32")] private static extern int SetBkMode(nint dc, int mode);
    [DllImport("gdi32")] private static extern uint SetTextColor(nint dc, uint bgr);
    [DllImport("gdi32", CharSet = CharSet.Unicode)]
    private static extern nint CreateFontW(int h, int w, int esc, int orient, int weight, uint italic, uint underline, uint strike, uint charset, uint precision, uint clip, uint quality, uint pitch, string face);
    [DllImport("shlwapi")] private static extern nint SHCreateMemStream(byte* data, uint n);
    [DllImport("ole32")] private static extern int CoInitializeEx(nint reserved, uint kind);
    [DllImport("ole32")] private static extern int CoCreateInstance(Guid* cls, nint outer, uint context, Guid* iid, nint** result);
    [DllImport("ole32")] private static extern void CoTaskMemFree(void* p);
    [DllImport("gdiplus")] private static extern int GdiplusStartup(out nint token, GdiplusStartupInput* input, nint output);
    [DllImport("gdiplus")] private static extern int GdipCreateBitmapFromStream(nint stream, out nint image);
    [DllImport("gdiplus")] private static extern int GdipDisposeImage(nint image);
    [DllImport("gdiplus")] private static extern int GdipCreateFromHDC(nint dc, out nint g);
    [DllImport("gdiplus")] private static extern int GdipDeleteGraphics(nint g);
    [DllImport("gdiplus")] private static extern int GdipSetInterpolationMode(nint g, int mode);
    [DllImport("gdiplus")] private static extern int GdipSetPixelOffsetMode(nint g, int mode);
    [DllImport("gdiplus")] private static extern int GdipSetSmoothingMode(nint g, int mode);
    [DllImport("gdiplus")] private static extern int GdipDrawImageRectI(nint g, nint image, int x, int y, int w, int h);
    [DllImport("gdiplus")] private static extern int GdipCreatePath(int fill, out nint path);
    [DllImport("gdiplus")] private static extern int GdipDeletePath(nint path);
    [DllImport("gdiplus")] private static extern int GdipAddPathArcI(nint path, int x, int y, int w, int h, float start, float sweep);
    [DllImport("gdiplus")] private static extern int GdipClosePathFigure(nint path);
    [DllImport("gdiplus")] private static extern int GdipCreateSolidFill(uint argb, out nint brush);
    [DllImport("gdiplus")] private static extern int GdipDeleteBrush(nint brush);
    [DllImport("gdiplus")] private static extern int GdipFillPath(nint g, nint brush, nint path);
}
