// Proves the mod loader without the game: real zips, real DLLs, a fake IL2CPP and hook API.
// Usage: modcheck <testmod.dll> <HelloCarrots.zip> <scratch dir, emptied first>
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Qcmp;

unsafe static class Check
{
    static int _bad;
    static string _dir = "", _mods = "";
    static byte[] _dll = [];

    static void Is(bool ok, string what) { Console.WriteLine((ok ? "ok   " : "FAIL ") + what); if (!ok) _bad++; }

    [UnmanagedCallersOnly] static int Double(int x) => x * 2;
    static readonly HashSet<nint> Hooked = new();
    static readonly List<nint> Removed = new();
    static readonly SortedSet<nint> Live = new(), WereLive = new();
    static int _steps; // how often hooks went live
    [UnmanagedCallersOnly] static int Create(nint target, nint detour, nint* original)
    {
        if (!Hooked.Add(target)) return 3;
        *original = target;
        return 0;
    }
    [UnmanagedCallersOnly] static int Enable(nint target) // 0: all there are, also those turned off before, as MinHook does
    {
        _steps++;
        foreach (var t in target == 0 ? [.. Hooked] : new[] { target })
        {
            if (t == Il2Cpp.LateUpdate && Environment.GetEnvironmentVariable("QCMOD_TEST") == "stuck") return 10; // MH_ERROR_MEMORY_PROTECT
            Live.Add(t);
            WereLive.Add(t);
        }
        return 0;
    }
    [UnmanagedCallersOnly] static int Remove(nint target) { Removed.Add(target); Hooked.Remove(target); Live.Remove(target); return 0; }
    static string Names(IEnumerable<nint> targets) => string.Join(",", targets.Select(t => t == Il2Cpp.Code ? "Update" : Il2Cpp.Methods.First(m => m.Value == t).Key).Order());

    static string Manifest(string name, string version = "1.0.0") =>
        $$"""{"name":"{{name}}","version_number":"{{version}}","description":"","website_url":"","dependencies":[]}""";

    static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

    static void Zip(string file, params (string name, byte[] data)[] entries)
    {
        using var z = ZipFile.Open(Path.Combine(_mods, file), ZipArchiveMode.Create);
        foreach (var (name, data) in entries)
        {
            using var s = z.CreateEntry(name, CompressionLevel.Fastest).Open();
            s.Write(data);
        }
    }

    static List<(string label, Action action)> _items = new();
    static string Page(int buttons = 100) { _items = new(); return Mods.Page(_items, buttons); }
    static void Press(string start) => _items.First(i => i.label.StartsWith(start)).action();
    static bool Has(string start) => _items.Any(i => i.label.StartsWith(start));

    /// <summary>A game start in a new process, as loading can't be undone. Returns its exit code and output.</summary>
    static (int code, string text) Run(string what, string mode = "")
    {
        var p = new ProcessStartInfo(Environment.ProcessPath!, ["--child", what, _dir]) { RedirectStandardOutput = true, RedirectStandardError = true };
        p.Environment["QCMOD_TEST"] = mode;
        using var c = Process.Start(p)!;
        var err = c.StandardError.ReadToEndAsync();
        var text = c.StandardOutput.ReadToEnd();
        c.WaitForExit();
        return (c.ExitCode, text);
    }

    static void Start(string dir)
    {
        _dir = dir;
        _mods = Path.Combine(dir, "mods");
        Hooks.Api = new HostApi { Version = 2, CreateHook = &Create, EnableHook = &Enable, RemoveHook = &Remove };
        Il2Cpp.Code = (nint)(delegate* unmanaged<int, int>)&Double;
        Environment.SetEnvironmentVariable("QCMP_LOG_DIR", Path.Combine(dir, "logs"));
        Log.Init(dir, "check");
        Mods.UseContent = p => { _given = p; return true; };
        Mods.LoadEnabled(dir);
    }

    static ContentFiles.Pack _given = new();

    /// <summary>Puts the pictures in the game as Content does, which dies at the one that QCMOD_TEST names ("all": after them).</summary>
    static void PutIn()
    {
        var mode = Environment.GetEnvironmentVariable("QCMOD_TEST");
        void At(string name) { if (name == mode) { Process.GetCurrentProcess().Kill(); Thread.Sleep(-1); } }
        foreach (var (name, file) in _given.Textures) { Mods.Trying(file); At(name); }
        Mods.Trying(null);
        At("all");
        Mods.Tried();
    }

    static int Child(string what)
    {
        var text = Page();
        switch (what)
        {
            case "enable-all": // turn on everything that can be
                foreach (var i in _items.Where(i => i.label.StartsWith("[OFF]")).ToList()) i.action();
                text = Page();
                break;
            case "off-on":
                Press("[ON] HelloCarrots");
                Console.WriteLine($"off: restart {Page().Contains("Restart the game")}, loaded {Mods.Loaded.Count}");
                Press("[OFF] HelloCarrots");
                Console.WriteLine($"on: restart {Page().Contains("Restart the game")}, loaded {Mods.Loaded.Count}");
                break;
            case "content":
                // What the game would be given, after each press.
                ContentFiles.Pack now = new();
                Mods.UseContent = p => { now = p; return true; };
                foreach (var button in new[] { "[OFF] Second", "[OFF] Paint", "[ON] Paint", "[OFF] Paint", "[ON] Second" })
                {
                    Press(button);
                    text = Page();
                    Console.WriteLine($"{button}: {Mods.Loaded.Count} loaded, {now.Count} files, A is {now.Textures.GetValueOrDefault("A")?.Length}, restart {text.Contains("Restart the game")}, taken {text.Contains("already replaces")}");
                }
                break;
            case "put-in":
                PutIn();
                break;
            case "put-in-two": // another copy of the game is at it
                using (new FileStream(Path.Combine(_mods, ".loading"), FileMode.Create, FileAccess.Write, FileShare.None)) PutIn();
                Console.WriteLine($"the other's marker is there: {File.Exists(Path.Combine(_mods, ".loading"))}");
                File.Delete(Path.Combine(_mods, ".loading"));
                break;
            case "locked":
                var on = _items.First(i => i.label.StartsWith("[ON]"));
                Mods.Locked = true;
                text = Page();
                on.action();
                int left = _items.Count;
                Mods.Locked = false;
                Page();
                Console.WriteLine($"items {left}, still on {Has("[ON]")}");
                break;
            case "emotes":
                Console.WriteLine($"emotes: {string.Join(", ", ModEmotes.Ids.Select(i => $"{i} {ModEmotes.Get(i)!.Key} {ModEmotes.Get(i)!.Sound != null}"))}");
                break;
            case "talk":
                var net = Session.Net!;
                Mods.Tick();
                Console.WriteLine($"to 1: {net.Out.Count(m => m.to == 1)}, to 2: {net.Out.Count(m => m.to == 2)}, first {Convert.ToHexString(net.Out[0].data)}");
                net.Out.Clear();
                Mods.Receive(1, [92, 7, 255, 0, .. Text("all")]);  // whoever it says it is from: 1
                Mods.Receive(1, [92, 1, 2, 0, .. Text("private")]); // for 2: passed on, not read
                Mods.Receive(2, [92, 2, 0, 0]);
                foreach (var m in new byte[][] { [92], [92, 1, 0], [92, 1, 0, 9, 1], [92, 1, 77, 0, 1] }) Mods.Receive(1, m);
                Console.WriteLine($"passed on: {string.Join(" ", net.Out.Select(m => $"{m.to}<{m.data[1]}:{Encoding.UTF8.GetString(m.data[4..])}"))}");
                net.Out.Clear();
                for (int i = 0; i < 5000; i++) Mods.Receive(1, [92, 1, 2, 0]);
                Console.WriteLine($"of 5000 in one moment: {net.Out.Count}");
                Console.WriteLine($"chat: {Mods.ChatTaken(1, "hello")} {Mods.ChatTaken(0, "/fly")}");
                Mods.EmotePlayed(1, 1, 255);
                Mods.EmotePlayed(1, 10, 2);
                foreach (var (key, down, free) in new[] { (71, true, false), (71, false, true), (71, true, true), (71, true, true), (72, true, true), (71, false, false) }) Mods.Key(key, down, free);
                net.Peers.Remove(2);
                Mods.Tick();
                net.IsHost = false;
                Mods.Receive(1, [92, 0, 255, 0, .. Text("not from the host")]);
                Mods.Receive(0, [92, 1, 255, 0, .. Text("by the host")]);
                break;
            case "frames":
                for (int i = 0; i < 1200; i++) Mods.Tick();
                break;
        }
        Console.WriteLine(text);
        foreach (var i in _items) Console.WriteLine(i.label);
        Console.WriteLine($"LOADED {string.Join(",", Mods.Loaded.Select(z => z.Name))} REMOVED {Removed.Count}");
        Console.WriteLine($"HOOKS {Names(Live)} EVER {Names(WereLive)} STEPS {_steps}");
        return 0;
    }

    static string Logs()
    {
        var sb = new StringBuilder();
        foreach (var f in Directory.GetFiles(Path.Combine(_dir, "logs")))
        {
            using var r = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            sb.Append(r.ReadToEnd());
        }
        return sb.ToString();
    }

    static int Main(string[] a)
    {
        if (a[0] == "--child") { Start(a[2]); return Child(a[1]); }
        _dll = File.ReadAllBytes(a[0]);
        var root = Path.GetFullPath(a[2]);
        if (Directory.Exists(root)) Directory.Delete(root, true);
        void Fresh(string name) { _dir = Path.Combine(root, name); _mods = Path.Combine(_dir, "mods"); Directory.CreateDirectory(_mods); }

        // ---- unusable zips
        Fresh("invalid");
        var exe = _dll;
        void Bad(string file, string reason, params (string, byte[])[] entries)
        {
            Zip(file, entries);
            var (_, text) = Run("list");
            Is(text.Contains($"{file}: {reason}") && text.Contains($"[!] {file}") && text.Contains("LOADED  "), $"{file}: {reason}");
            File.Delete(Path.Combine(_mods, file));
        }
        var m = ("manifest.json", Text(Manifest("Bad")));
        Bad("nomanifest.zip", "no manifest.json", ("a.dll", exe));
        Bad("nodll.zip", "no DLL", m);
        Bad("twodlls.zip", "several DLLs", m, ("a.dll", exe), ("plugins/b.dll", exe));
        Bad("deep.zip", "its DLL must be", m, ("other/a.dll", exe));
        Bad("dotdot.zip", "unsafe file name", m, ("../../evil.dll", exe));
        Bad("dotdot2.zip", "unsafe file name", m, ("plugins\\..\\..\\evil.dll", exe));
        Bad("rooted.zip", "unsafe file name", m, ("/evil.dll", exe));
        Bad("drive.zip", "unsafe file name", m, ("C:\\evil.dll", exe));
        Bad("stream.zip", "unsafe file name", m, ("a.dll:x", exe), ("a.dll", exe));
        Bad("device.zip", "unsafe file name", m, ("plugins/NUL.dll", exe));
        Bad("device2.zip", "unsafe file name", m, ("a.dll", exe), ("com1.txt", exe));
        Bad("badname.zip", "bad name", ("manifest.json", Text(Manifest("<size=900>"))), ("a.dll", exe));
        Bad("badversion.zip", "bad version_number", ("manifest.json", Text(Manifest("Bad", "1.0"))), ("a.dll", exe));
        Bad("badjson.zip", "manifest.json can't be read", ("manifest.json", Text("[1")), ("a.dll", exe));
        Bad("arrayjson.zip", "manifest.json can't be read", ("manifest.json", Text("[]")), ("a.dll", exe));
        Bad("bigmanifest.zip", "manifest.json is too large", ("manifest.json", new byte[70000]), ("a.dll", exe));
        Bad("bigdll.zip", "its DLL is larger", m, ("a.dll", new byte[Mods.MaxDll + 1]));
        Bad("bigtotal.zip", "larger than 256 MB", m, ("a.dll", exe), ("1", new byte[Mods.MaxTotal / 2]), ("2", new byte[Mods.MaxTotal / 2]));
        Bad("many.zip", "more than 1000", [m, ("a.dll", exe), .. Enumerable.Range(0, 1000).Select(i => ($"f{i}", new byte[1]))]);
        File.WriteAllText(Path.Combine(_mods, "junk.zip"), "not a zip");
        Is(Run("list").text.Contains("junk.zip: not a readable zip file"), "junk.zip: not a readable zip file");
        File.Delete(Path.Combine(_mods, "junk.zip"));
        using (var f = File.Create(Path.Combine(_mods, "huge.zip"))) f.SetLength(Mods.MaxZip + 1);
        Is(Run("list").text.Contains("huge.zip: larger than 64 MB"), "huge.zip: larger than 64 MB");
        File.Delete(Path.Combine(_mods, "huge.zip"));

        // A zip whose directory claims a small manifest: what comes out counts, not what it says.
        Zip("liar.zip", ("manifest.json", new byte[70000]), ("a.dll", exe));
        var liar = File.ReadAllBytes(Path.Combine(_mods, "liar.zip"));
        for (int i = 0; i + 4 < liar.Length; i++)
            if (BitConverter.ToInt32(liar, i) == 70000) BitConverter.GetBytes(100).CopyTo(liar, i);
        File.WriteAllBytes(Path.Combine(_mods, "liar.zip"), liar);
        Is(Run("list").text.Contains("[!] liar.zip"), "liar.zip: wrong size in the zip's directory is refused");
        Is(!Directory.Exists(Path.Combine(_mods, ".cache")) && Directory.GetFiles(root, "*evil*", SearchOption.AllDirectories).Length == 0,
            "listing extracts nothing");

        // ---- the example mod: off at first, on, loaded at the next start
        Fresh("good");
        File.Copy(a[1], Path.Combine(_mods, "HelloCarrots.zip"));
        var t = Run("list").text;
        Is(t.Contains("[OFF] HelloCarrots 1.0.0") && t.Contains("LOADED  "), "a new mod is off");
        t = Run("enable-all").text;
        Is(t.Contains("[ON] HelloCarrots 1.0.0") && !t.Contains("Restart the game") && t.Contains("LOADED HelloCarrots "), "turned on: loaded at once");
        Is(Logs().Contains("[HelloCarrots] hello from a mod"), "and it ran");
        t = Run("off-on").text;
        Is(t.Contains("off: restart True, loaded 1") && t.Contains("on: restart False, loaded 1"), "turned off: runs until a restart; on again: nothing to do");
        t = Run("locked").text;
        Is(t.Contains("only be changed in the main menu") && t.Contains("HelloCarrots 1.0.0") && t.Contains("items 0, still on True"), "in a game: listed, and can't be changed");
        t = Run("frames").text;
        Is(t.Contains("LOADED HelloCarrots ") && !t.Contains("Restart the game"), "the next start loads the example");
        Is(Logs().Contains("[HelloCarrots] hello from a mod") && Logs().Contains("[HelloCarrots] 1200 frames"), "the example logs and counts frames");
        Is(!File.Exists(Path.Combine(_mods, ".loading")), "no marker left behind");

        // ---- a tampered copy in the cache is replaced
        var cached = Directory.GetFiles(Path.Combine(_mods, ".cache"), "mod.dll", SearchOption.AllDirectories).Single();
        Is(Directory.GetFiles(Path.GetDirectoryName(cached)!).Length == 2, "only the manifest and the DLL are extracted");
        var original = File.ReadAllBytes(cached);
        File.WriteAllBytes(cached, _dll);
        Is(Run("list").text.Contains("LOADED HelloCarrots ") && File.ReadAllBytes(cached).SequenceEqual(original), "a changed extracted DLL is replaced");

        // ---- a changed zip goes back to off, and its old copy goes away
        using (var z = ZipFile.Open(Path.Combine(_mods, "HelloCarrots.zip"), ZipArchiveMode.Update)) z.CreateEntry("note.txt");
        t = Run("list").text;
        Is(t.Contains("[OFF] HelloCarrots") && t.Contains("the file has changed") && t.Contains("LOADED  "), "a changed zip is off again");
        Is(!File.Exists(cached), "the old extracted copy is removed");
        Is(Run("list").text.Contains("[OFF] HelloCarrots"), "and stays off");

        // ---- API, failure, crash, duplicates
        Fresh("api");
        Zip("Test.zip", ("manifest.json", [0xEF, 0xBB, 0xBF, .. Text(Manifest("Test", "1.2.0"))]), ("plugins\\Test\\Test.dll", _dll), ("icon.png", [1]),
            ("files\\hello.txt", Text("hello")), ("files/a.wav", Wav(1, 1, 8000, 16, [0, 0x40])));
        Run("enable-all");
        t = Run("frames").text;
        Is(t.Contains("LOADED Test REMOVED 0"), "every API function (BOM manifest, backslash names): " + t.ReplaceLineEndings(" | "));
        Is(Logs().Contains("[Test] testmod frame"), "frame callback");
        t = Run("talk").text;
        Is(t.Contains("to 1: 100, to 2: 99, first 5C000100") && Logs().Contains("sent 99 more") && !Logs().Contains("send is wrong"), "messages: to one, to all, no more than 100 a second: " + t.ReplaceLineEndings(" | "));
        Is(t.Contains("passed on: 2<1:all 2<1:private") && t.Contains("of 5000 in one moment: 1"), "the host passes them on, with who really sent them, and not without end");
        var said = Logs();
        int came = said.IndexOf("[Test] player 2 came", StringComparison.Ordinal);
        Is(said.Contains("[Test] player 1 came") && came > 0 && said.IndexOf("[Test] player 2 left", StringComparison.Ordinal) > came, "who comes and goes");
        Is(said.Contains("message from 1: all") && said.Contains("message from 2: ") && !said.Contains(": private") && !said.Contains("message from 7") && !said.Contains("not from the host") && said.Contains("message from 1: by the host"), "a mod only gets what is for it");
        Is(t.Contains("chat: False True") && said.Contains("chat 1 hello") && said.Contains("chat 0 /fly"), "chat, and a command that isn't sent");
        Is(said.Contains("emote 1 wave -1") && said.Contains("emote 1 hug 2") && said.Split("key 71 down").Length == 2 && said.Split("key 71 up").Length == 2 && !said.Contains("key 72"), "emotes, and a key once however long it's held");
        Zip("A-Test.zip", ("manifest.json", Text(Manifest("test", "9.0.0"))), ("a.dll", _dll));
        t = Run("list").text;
        Is(t.Contains("A-Test.zip: another zip here is the same mod") && t.Contains("LOADED Test "), "duplicate name: the one that's on stays");
        File.Delete(Path.Combine(_mods, "A-Test.zip"));

        t = Run("frames", "fail").text;
        Is(t.Contains("it reported error 7") && t.Contains("LOADED  REMOVED 2"), "failed init: named, not loaded, its hooks are off");
        Zip("Hello2.zip", ("manifest.json", Text(Manifest("Zed"))), ("z.dll", original));
        Run("enable-all", "fail");
        var (code, _) = Run("list", "crash");
        Is(code != 0 && File.Exists(Path.Combine(_mods, ".loading")), $"a crashing mod takes the process down (exit {code:X}) and leaves the marker");
        t = Run("list", "crash").text;
        Is(t.Contains("Test 1.2.0 crashed the game") && t.Contains("[OFF] Test") && t.Contains("LOADED Zed "), "next start: it's off and named, the other mod loads");
        Is(!Run("list", "crash").text.Contains("crashed the game"), "the start after that is clean");
        using (new FileStream(Path.Combine(_mods, ".loading"), FileMode.Create, FileAccess.Write, FileShare.None))
            Is(Run("list").text.Contains("another copy of the game") , "a marker held by a running game isn't a crash");
        File.Delete(Path.Combine(_mods, ".loading"));

        // ---- hooks: all of a mod in one step, and none of one that fails
        Fresh("hooks");
        Zip("Test.zip", ("manifest.json", Text(Manifest("Test"))), ("a.dll", _dll), ("files/hello.txt", Text("hello")), ("files/a.wav", Wav(1, 1, 8000, 16, [0, 0x40])));
        Zip("ZSecond.zip", ("manifest.json", Text(Manifest("ZSecond"))), ("a.dll", _dll));
        Run("enable-all");
        t = Run("list").text;
        Is(t.Contains("LOADED Test,ZSecond ") && t.Contains("HOOKS LateUpdate,Other,Update EVER LateUpdate,Other,Update STEPS 2"), "three hooks of two mods: one step each");
        t = Run("frames").text;
        Is(t.Contains("HOOKS LateUpdate,Later,Other,Update EVER") && t.Contains("STEPS 3"), "a hook made later is live at once");
        t = Run("list", "fail").text;
        Is(t.Contains("LOADED ZSecond ") && t.Contains("HOOKS Other EVER Other STEPS"), "a mod that fails: its hooks never go live, not with the next mod's either");
        t = Run("list", "stuck").text;
        Is(t.Contains("Test 1.0.0: couldn't be loaded") && t.Contains("LOADED ZSecond ") && t.Contains("HOOKS Other EVER"), "one of its hooks can't go live: that mod is off, the other one runs");

        Fresh("dlls");
        Zip("NoExport.zip", ("manifest.json", Text(Manifest("NoExport"))), ("a.dll", File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "version.dll"))));
        Zip("NotDll.zip", ("manifest.json", Text(Manifest("NotDll"))), ("a.dll", Text("hello")));
        Run("enable-all");
        t = Run("list").text;
        Is(t.Contains("NoExport 1.0.0: not a mod for this loader") && t.Contains("NotDll 1.0.0: its DLL isn't") && t.Contains("LOADED  "), "no export, not a DLL");

        // ---- the panel page
        Fresh("page");
        for (int i = 0; i < 7; i++) Zip($"P{i}.zip", ("manifest.json", Text(Manifest($"P{i}"))), ("textures/a.png", Png(4, 4)));
        Start(_dir);
        Page(5);
        Is(_items.Count == 5 && Has("[OFF] P0") && Has("[OFF] P1") && Has("More mods (1/4)") && Has("Open mods folder") && Has("Refresh"), "paging: 2 of 7 in 5 buttons");
        for (int i = 0; i < 3; i++) { Press("More"); Page(5); }
        Is(_items.Count == 4 && Has("[OFF] P6") && Has("More mods (4/4)"), "last page");
        Press("More"); Page(5);
        Is(Has("[OFF] P0"), "back to the first page");
        Press("[OFF] P0"); Is(!Page(5).Contains("Restart the game") && Has("[ON] P0") && Mods.Loaded.Count == 1, "turning on is saved: " + File.ReadAllText(Path.Combine(_mods, "enabled.txt")).Trim());
        Press("[ON] P0"); Is(!Page(5).Contains("Restart the game") && Mods.Loaded.Count == 0 && File.ReadAllText(Path.Combine(_mods, "enabled.txt")).Length == 0, "and off again");
        using (new FileStream(Path.Combine(_mods, "enabled.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
        { Press("[OFF] P0"); Is(Page(5).Contains("Couldn't save") && Has("[OFF] P0"), "a failed save changes nothing and says so"); }

        Content(Fresh);
        Match();
        Console.WriteLine(_bad == 0 ? "all good" : $"{_bad} FAILED");
        return _bad;
    }

    // ---------------------------------------------------------------- pictures, models and sounds

    static byte[] Png(int w, int h)
    {
        byte[] d = [0x89, .. Text("PNG\r\n\x1a\n"), 0, 0, 0, 13, .. Text("IHDR"), .. new byte[20]];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(d.AsSpan(16), w);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(d.AsSpan(20), h);
        return d;
    }

    static byte[] Wav(int format, int channels, int rate, int bits, byte[] data, int claims = -1) =>
        [.. Text("RIFF"), .. new byte[4], .. Text("WAVEfmt "), 16, 0, 0, 0, (byte)format, 0, (byte)channels, 0, .. BitConverter.GetBytes(rate), .. new byte[6], (byte)bits, 0,
         .. Text("LIST"), 3, 0, 0, 0, 1, 2, 3, 0, .. Text("data"), .. BitConverter.GetBytes(claims < 0 ? data.Length : claims), .. data];

    static void Content(Action<string> fresh)
    {
        const string triangle = "v 1 0 0\nv 0 2 0\nv 0 0 3\nf 1 2 3\n";
        fresh("content");
        var m = ("manifest.json", Text(Manifest("Paint")));
        Zip("Paint.zip", m, ("textures/A.png", Png(4, 4)), ("Models/B.obj", Text(triangle)), ("sounds/C.wav", Wav(1, 1, 8000, 16, [0, 0x40])));
        var t = Run("list").text;
        Is(t.Contains("[OFF] Paint 1.0.0") && t.Contains("has no code"), "a mod without a DLL is allowed, and off at first");
        Run("enable-all");
        Is(Run("list").text.Contains("LOADED Paint ") && !Directory.Exists(Path.Combine(_mods, ".cache")), "it loads and nothing is extracted");
        Zip("Second.zip", ("manifest.json", Text(Manifest("Second"))), ("textures/A.jpg", [.. Png(4, 4), 0]));
        File.Delete(Path.Combine(_mods, "enabled.txt"));
        t = Run("content").text;
        Is(t.Contains("[OFF] Second: 1 loaded, 1 files, A is 37, restart False, taken False") && t.Contains("[OFF] Paint: 2 loaded, 3 files, A is 36, restart False, taken True") &&
           t.Contains("[ON] Paint: 1 loaded, 1 files, A is 37, restart False, taken False") && t.Contains("[ON] Second: 1 loaded, 3 files, A is 36, restart False, taken False"),
            "content goes on and off without a restart, whatever the order: " + t.ReplaceLineEndings(" | "));
        Run("enable-all");
        t = Run("list").text;
        Is(t.Contains("LOADED Paint,Second ") && t.Contains("another mod already replaces A"), "two mods for the same picture: the first one counts, and the page says so");

        // ---- one that takes the game down once its files are put in it
        fresh("content-crash");
        var marker = Path.Combine(_mods, ".loading");
        Zip("Paint.zip", m, ("textures/A.png", Png(4, 4)));
        Zip("Second.zip", ("manifest.json", Text(Manifest("Second"))), ("textures/B.png", Png(4, 4)), ("textures/C.png", Png(4, 4)));
        Zip("Third.zip", ("manifest.json", Text(Manifest("Third"))), ("emotes/a.json", Text("""{"name":"Z"}""")));
        Run("enable-all");
        t = Run("put-in").text;
        Is(t.Contains("LOADED Paint,Second,Third ") && !File.Exists(marker), "content that does no harm leaves no marker");
        t = Run("put-in-two").text;
        Is(t.Contains("the other's marker is there: True") && t.Contains("LOADED Paint,Second,Third "), "two copies of the game at once: the content still goes in: " + t.ReplaceLineEndings(" | "));
        Is(Run("put-in", "C").code != 0 && File.Exists(marker), "a picture that crashes the game leaves the marker");
        t = Run("list").text;
        Is(t.Contains("Second 1.0.0 crashed the game") && !t.Contains("Paint 1.0.0 crashed") && t.Contains("[OFF] Second") && t.Contains("LOADED Paint,Third "), "next start: the mod it is from is off and named, the others load");
        t = Run("enable-all").text;
        Is(!t.Contains("crashed the game") && t.Contains("LOADED Paint,Third,Second ") && !File.Exists(marker), "it can be turned on again");
        Is(Run("put-in", "all").code != 0 && File.Exists(marker), "a crash once all of them are in");
        t = Run("list").text;
        Is(t.Contains("Paint 1.0.0, Second 1.0.0 crashed the game") && t.Contains("LOADED Third "), "next start: all that brought something are off: " + t.ReplaceLineEndings(" | "));
        fresh("emotes");
        string bow = """{"name":"Bow","sound":"b.wav"}""";
        Zip("B.zip", ("manifest.json", Text(Manifest("B"))), ("emotes/b.json", Text(bow)), ("emotes/a.json", Text("""{"name":"Ask","with":"ask"}""")), ("emotes/b.wav", Wav(1, 1, 8000, 16, [0, 0x40])));
        Zip("0.zip", ("manifest.json", Text(Manifest("A"))), ("Emotes/z.json", Text("""{"name":"Z"}""")));
        Run("enable-all");
        t = Run("emotes").text;
        Is(t.Contains("emotes: 13 A/z False, 14 B/a False, 16 B/b True") && t.Contains("LOADED A,B "), "emotes: numbered by mod, then by file: " + t.ReplaceLineEndings(" | "));
        foreach (var (what, file, data, why) in new (string, string, byte[], string)[]
        {
            ("an emote that isn't one", "emotes/a.json", Text("{}"), "emotes/a.json: it has no \"name\""),
            ("an emote without its sound", "emotes/a.json", Text(bow), "there is no emotes/b.wav"),
            ("another type in emotes", "emotes/a.mp3", Text("ID3"), "only .json files"),
            ("no picture", "textures/A.png", Text("hello"), "not a PNG or JPEG"),
            ("a huge picture", "textures/A.png", Png(100000, 100000), "4096 pixels"),
            ("another type", "sounds/A.ogg", Text("OggS"), ".wav sounds can be used"),
            ("no model", "models/A.obj", Text("# empty"), "no model in it"),
            ("a point that isn't there", "models/A.obj", Text(triangle + "f 1 2 9"), "the face on line 5"),
            ("a compressed sound", "sounds/A.wav", Wav(2, 1, 44100, 4, new byte[64]), "16-bit PCM"),
        })
        {
            fresh("bad");
            foreach (var f in Directory.GetFiles(_mods)) File.Delete(f);
            Zip("Bad.zip", ("manifest.json", Text(Manifest("Bad"))), ("textures/fine.png", Png(4, 4)), (file, data));
            Run("enable-all");
            t = Run("list").text;
            Is(t.Contains(why) && t.Contains("LOADED  "), $"{what}: refused");
        }

        var o = ContentFiles.Obj(Text(triangle));
        Is(o.Vertices.SequenceEqual([-1f, 0, 0, 0, 2, 0, 0, 0, 3]) && o.Parts[0].SequenceEqual([0, 2, 1]) && o.Colours == null, "OBJ: x and the winding are mirrored");
        Is(o.Normals[0] < 0 && o.Normals[1] > 0 && o.Normals[2] > 0, "OBJ: missing normals point out of the face");
        o = ContentFiles.Obj(Text("v 0 0 0 0.5 0 1\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvt 0 0\nvt 1 1\nusemtl a\nf 1/1 2/1 3/2 4/2\nusemtl b\nf -4/1 -3/1 -2/2\nusemtl a\nf 1/2 2/2 3/2\n"));
        Is(o.Parts.Length == 2 && o.Parts[0].Length == 9 && o.Parts[1].Length == 3 && o.Vertices.Length == 18 && o.Colours!.AsSpan(0, 8).SequenceEqual([0.5f, 0, 1, 1, 1, 1, 1, 1]), "OBJ: quads, materials, shared corners, colours, counting from the end");
        var s = ContentFiles.Wav(Wav(1, 2, 44100, 24, [0, 0, 0x40, 0, 0, 0x80, 9], claims: 1 << 30));
        Is(s.Channels == 2 && s.Rate == 44100 && s.Samples.SequenceEqual([0.5f, -1f]), "WAV: 24 bits, stereo, a wrong size and a cut end");
        Is(ContentFiles.Wav(Wav(1, 1, 8000, 8, [128, 255, 0])).Samples is [0, > 0.99f, -1], "WAV: 8 bits");
        Is(ContentFiles.Wav(Wav(3, 1, 8000, 32, [0, 0, 0xC0, 0x7F, 0, 0, 0, 0x3F])).Samples.SequenceEqual([0f, 0.5f]), "WAV: float, not-a-number is silence");

        // Damaged files may only ever be refused.
        var rnd = new Random(1);
        byte[][] good = [Png(4, 4), [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xC0, 0, 11, 8, 0, 4, 0, 4, 1, 1, 0x11, 0], Wav(1, 2, 44100, 16, new byte[40]), Text("v 1 2 3 1 1 1\nv 1 0 0\nv 0 1 0\nvt 0 1\nvn 0 0 1\nusemtl x\nf 1/1/1 2//1 -1/1\n")];
        int read = 0;
        string? wrong = null;
        for (int i = 0; i < 200000 && wrong == null; i++)
        {
            var d = (byte[])good[i % 4].Clone();
            for (int k = rnd.Next(4); k >= 0; k--) d[rnd.Next(d.Length)] = (byte)rnd.Next(256);
            if (rnd.Next(3) == 0) d = d[..rnd.Next(d.Length)];
            try { if (i % 4 < 2) ContentFiles.Picture(d); else if (i % 4 == 2) ContentFiles.Wav(d); else ContentFiles.Obj(d); read++; }
            catch (ContentFiles.BadFile) { }
            catch (Exception e) { wrong = $"{e.GetType().Name} for {Convert.ToHexString(d)}"; }
        }
        Is(wrong == null, $"200000 damaged files: read ({read}) or refused {wrong}");
    }

    // ---------------------------------------------------------------- the same mods as the host

    static Mods.Zip Mod(string name, string version = "1.0.0", char sha = 'a') => new() { File = name + ".zip", Name = name, Version = version, Sha = new string(sha, 64) };
    static void Set(params Mods.Zip[] mods) { Mods.Loaded.Clear(); Mods.Loaded.AddRange(mods); }

    static byte[] List(int header = 0)
    {
        var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(new byte[header]);
        Mods.WriteHostList(w);
        w.Flush();
        return ms.ToArray()[header..];
    }
    static string Parse(byte[] data) => Mods.ParseMismatch(new BinaryReader(new MemoryStream(data)));

    /// <summary>The text a client with these loaded mods gets from a host with those.</summary>
    static string Differ(Mods.Zip[] host, Mods.Zip[] client)
    {
        Set(host); var list = List(); var hash = Mods.SetHash();
        Set(client);
        return hash.SequenceEqual(Mods.SetHash()) ? "same" : Parse(list);
    }

    static void Match()
    {
        // The seven zips of the page test (P0..P6) are installed here and off.
        _dir = Path.Combine(Path.GetDirectoryName(_dir)!, "page"); _mods = Path.Combine(_dir, "mods");
        Is(Differ([], []) == "same", "no mods on either side");
        Set(); Is(Convert.ToHexString(Mods.SetHash()) == "DF3F619804A92FDB4057192DC43DD748EA778ADC52BC498CE80524C014B81119", "the empty set's hash is fixed");
        Is(Differ([Mod("A"), Mod("B", sha: 'b')], [Mod("A"), Mod("B", sha: 'b')]) == "same", "same set");
        Is(Differ([Mod("A"), Mod("B", sha: 'b')], [Mod("B", sha: 'b'), Mod("A")]) == "same", "order doesn't matter");
        void Says(string what, string text, params string[] parts) => Is(parts.All(text.Contains), $"{what}: {text.ReplaceLineEndings(" | ")}");
        Says("missing", Differ([Mod("A")], []), "A 1.0.0: missing here");
        Says("extra", Differ([], [Mod("A")]), "A 1.0.0: turned off here, but only gone after a game restart");
        Says("version", Differ([Mod("A", "1.2.0")], [Mod("A", "1.1.0", 'b')]), "A 1.2.0: you have 1.1.0");
        Says("same version, other file", Differ([Mod("A")], [Mod("A", sha: 'b')]), "A 1.0.0: your file is different");

        Page(100);
        var p0 = Mod("P0");
        p0.Sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(_mods, "P0.zip"))));
        Says("disabled", Differ([p0], []), "P0 1.0.0: turned off here");
        Press("[OFF] P0");
        Says("turned on, not loaded yet", Differ([p0], []), "P0 1.0.0: needs a game restart here");
        Says("extra, on", Differ([], [p0]), "P0 1.0.0: not on the host");
        Says("installed with another file", Differ([Mod("P1")], []), "P1 1.0.0: your file is different");

        Says("many: all of them", Differ([.. Enumerable.Range(0, 30).Select(i => Mod($"SomeMod{i}"))], []), [.. Enumerable.Range(0, 30).Select(i => $"SomeMod{i} 1.0.0: missing here")]);

        // Parts of the mod itself that are off (Groups.cs).
        string Parts(Group[] offThere, Group[] offHere, Mods.Zip[] there, Mods.Zip[] here)
        {
            void Off(Group[] these) { foreach (var g in Groups.All) g.Problem = these.Contains(g) ? "not found" : ""; }
            Off(offThere); Set(there); var list = List(); var hash = Mods.SetHash();
            Off(offHere); Set(here);
            var text = hash.SequenceEqual(Mods.SetHash()) ? "same" : Parse(list);
            Off([]);
            return text;
        }
        const string Same = "You and the host need the same version of the game and of the multiplayer mod.";
        Is(Parts([Groups.Boss], [Groups.Boss], [], []) == "same" && Parts([Groups.Intro, Groups.OwnBody, Groups.Map, Groups.Pings, Groups.Goodbye, Groups.Menu], [], [], []) == "same", "parts that are off: the same for both, or only the player's own");
        Is(Parts([], [Groups.Boss, Groups.Elevators], [], []) == $"The host's multiplayer mod can do this, yours can't: The boss (it rests while friends are here), Shared elevators\n{Same}", "two are off here");
        Is(Parts([Groups.Beacon, Groups.Boss], [Groups.Boss], [], []) == $"Your multiplayer mod can do this, the host's can't: The shared beacon\n{Same}", "one is off on the host");
        Says("one on each side, and another mod", Parts([Groups.Boss], [Groups.Propellers], [Mod("A")], []), "yours can't: Shared propellers\n", "the host's can't: The boss", Same + "\nYour mods don't match", "A 1.0.0: missing here");
        Is(Parse([0, 0, 0, 1, 5, .. Text("later")]) == $"Your multiplayer mod can do this, the host's can't: later\n{Same}", "one that only a later version has");
        Is(Parse([0, 0, 0, 2, 5, .. Text("later")]).Contains("can't be read"), "a list of parts that is cut short");

        Mods.Zip[] big = [.. Enumerable.Range(0, 100).Select(i => Mod($"{i:000}" + new string('x', 125), "10000.10000.1000"))];
        Set(big);
        var list = List(header: 20);
        Is(list.Length + 20 <= ReliableLink.MaxDatagram && list[0] > 10 && list[0] + BitConverter.ToUInt16(list, 1) == 100, $"100 long names: {list.Length + 20} bytes, {list[0]} listed");
        foreach (var g in Groups.All) g.Problem = "not found";
        var withParts = List(header: 20);
        foreach (var g in Groups.All) g.Problem = "";
        Is(withParts.Length + 20 <= ReliableLink.MaxDatagram && withParts[0] + BitConverter.ToUInt16(withParts, 1) == 100, $"and with all parts off: {withParts.Length + 20} bytes");
        Set(Mod("Mine"));
        Says("too long a list", Parse(list), $"The host has {100 - list[0]} more mods");
        Is(!Parse(list).Contains("Mine"), "and nothing is called extra when the list is incomplete");
        Set(big); Is(!Parse(list).Contains("xxx"), "cut names still match");

        Set(Mod("A"), Mod("B")); list = List();
        Set();
        Is(Enumerable.Range(0, list.Length).All(n => Parse(list[..n]).Contains("can't be read")), "cut short anywhere");
        Is(Parse([255, 0, 0]).Contains("can't be read") && Parse([1, 0, 0, 255, .. new byte[300]]).Contains("can't be read"), "counts and lengths over the limit");
        byte[] evil = [1, 0, 0, 24, .. Text("<size=900>\n\0\u001b[1m</a>Ev\x7Fil"), 5, .. Text("1.0.0"), .. new byte[8]];
        evil[3] = (byte)(evil.Length - 3 - 1 - 6 - 8);
        var shown = Parse(evil);
        Is(shown.Contains("size9001maEvil 1.0.0: missing here") && !shown.Any(c => c is '<' or '>' or '\0' or '\u001b' or '\x7f'), "tags and control characters are stripped");
        var rnd = new Random(1);
        for (int i = 0; i < 200000; i++) { var b = new byte[rnd.Next(64)]; rnd.NextBytes(b); if (b.Length > 0) b[0] &= 3; Parse(b); }
        Is(true, "200000 random packets: no exception");
    }
}

// ---------------------------------------------------------------- the fake game
namespace Qcmp
{
    internal static class Il2Cpp
    {
        public static nint Code; // the "native code" of Update
        public static nint Class(string image, string ns, string name) => name == "Known" ? 0x100 : throw new InvalidOperationException("class not found");
        public const nint LateUpdate = 0x201;
        public static readonly Dictionary<string, nint> Methods = new() { ["Update"] = 0x200, ["LateUpdate"] = LateUpdate, ["Other"] = 0x202, ["Later"] = 0x203 };
        public static nint Method(nint klass, string name, int argc) => Methods.TryGetValue(name, out var m) ? m : throw new InvalidOperationException("method not found");
        public static int FieldOffset(nint klass, string name) => name == "_speed" ? 24 : throw new InvalidOperationException("field not found");
        public static nint MethodPointer(nint method) => method == Methods["Update"] ? Code : method;
    }
    internal enum MsgType : byte { Event = 6 } // for Reliable.cs
    internal struct Vec3(float x, float y, float z) { public float X = x, Y = y, Z = z; }
    internal sealed class Peer(string name) { public string Name = name; }
    internal sealed class Net
    {
        public bool IsHost = true;
        public bool Connected => true;
        public byte MyId => 0;
        public string MyName => "Me";
        public readonly Dictionary<byte, Peer> Peers = new() { [1] = new("Zo\u00e9"), [2] = new("Two") };
        public readonly List<(byte to, byte[] data)> Out = [];
        public void ModsChanged() { }
        public bool Late => false;
        public void SendEvent(byte[] payload) => Out.Add((0, payload));
        public void SendEventTo(byte peer, byte[] payload) => Out.Add((peer, payload));
    }
    internal static class Mod { public static bool InGameplay => true; public static nint PlayerObject(int id) => 0; }
    internal static class Chat { public static string Clean(string s) => s; public static void Notice(string s) { } }
    internal static class Emote
    {
        public const byte None = 0, Nobody = 255;
        public static bool Alone(byte e) => e < 8;
        public static byte ByKey(string key) => key switch { "wave" => 1, "hug" => 10, _ => 0 };
        public static string KeyOf(byte e) => e == 1 ? "wave" : "hug";
    }
    internal sealed class Node { public void Do(byte emote, byte other = 255) { } public string NameOf(byte id) => id == 1 ? "Z\u00e9\u00e9" : "Two"; }
    internal static class Emotes { public static Node Node = new(); public static (Vec3, float)? Place(int id) => id == 1 ? (new Vec3(1, 2, 3), 90) : null; }
    internal static class ModSounds { public const int Code = -2; public static bool Play(string name, ContentFiles.Sound s, float volume, bool loop, Vec3? at, int owner) => true; }
    internal static class Session { public static Net? Net = new(); }
}
