// The hooks for game.cpp, compiled ahead of time like qcmp.dll and set by the mod's own Hooks.Install.
using System.Runtime.InteropServices;
using Qcmp;

unsafe static class Check
{
    struct Big { public fixed double X[6]; }

    static delegate* unmanaged<byte, void> _trace;
    static nint _game, _mixed, _big, _float, _many, _inner, _outer, _catches, _cross, _std, _thread, _crash, _quick;

    /// <summary>What every hook does after the original: allocates, and collects garbage while the game's error waits.</summary>
    static void End(char c)
    {
        var some = new object[20];
        for (int i = 0; i < some.Length; i++) some[i] = new byte[500];
        if (Random.Shared.Next(8) == 0 || c == 'I' && Environment.CurrentManagedThreadId == _main) GC.Collect();
        GC.KeepAlive(some);
        _trace((byte)c);
    }

    static int Run(nint original, int x, char end)
    {
        int r = ((delegate* unmanaged<int, int>)original)(x);
        End(end);
        return r;
    }

    static int _main;
    static nint Hook(string name, nint detour) => Hooks.Install(NativeLibrary.GetExport(_game, "game_" + name), detour, name);

    [UnmanagedCallersOnly(EntryPoint = "hook_all")]
    static int HookAll(HostApi* api, nint game, nint trace)
    {
        try
        {
            Hooks.Api = *api;
            _trace = (delegate* unmanaged<byte, void>)trace;
            (_game, _main) = (game, Environment.CurrentManagedThreadId);
            Hooks.Collect(); // all live in one step, as at the mod's start
            _mixed = Hook("mixed", (nint)(delegate* unmanaged<nint, int, float, double, long, byte, float, double, short, float, nint, double>)&Mixed);
            _big = Hook("big", (nint)(delegate* unmanaged<Big*, nint, float, Big*>)&GetBig);
            _float = Hook("float", (nint)(delegate* unmanaged<nint, float, float>)&Float);
            _many = Hook("many", (nint)(delegate* unmanaged<int, float, int, float, int, float, int, float, int, float, int, float, int, float, int, float, int, float,
                int, float, int, float, int, float, int, float, int, float, int, float, int, float, long, long>)&Many);
            _inner = Hook("inner", (nint)(delegate* unmanaged<int, int>)&Inner);
            _outer = Hook("outer", (nint)(delegate* unmanaged<int, int>)&Outer);
            _catches = Hook("catches", (nint)(delegate* unmanaged<int, int>)&Catches);
            _cross = Hook("cross", (nint)(delegate* unmanaged<int, int>)&Cross);
            _std = Hook("std", (nint)(delegate* unmanaged<int, int>)&Std);
            _thread = Hook("thread", (nint)(delegate* unmanaged<nint, uint>)&ThreadStart);
            _crash = Hook("crash", (nint)(delegate* unmanaged<nint, int>)&Crash);
            _quick = Hook("quick", (nint)(delegate* unmanaged<int, int>)&Quick);
            Hooks.GoLive();
            return 0;
        }
        catch (Exception e) { Console.WriteLine("FAIL " + e); return 1; }
    }

    /// <summary>When hooks go live, and which ones. stuck: code that Windows lets nobody change.</summary>
    [UnmanagedCallersOnly(EntryPoint = "hook_steps")]
    static int Steps(delegate* unmanaged<int, int> stuck, delegate* unmanaged<byte, byte*, void> isOk)
    {
        void Is(bool ok, string what) { fixed (byte* s = System.Text.Encoding.UTF8.GetBytes(what + "\0")) isOk(ok ? (byte)1 : (byte)0, s); }
        int Call(string name) => ((delegate* unmanaged<int, int>)NativeLibrary.GetExport(_game, "game_" + name))(5); // 5 from the game, 105 with a hook
        void Add(string name) => _step[name] = Hook(name, Detours[name]);
        try
        {
            Hooks.Collect();
            Add("one"); Add("two");
            Is(Call("one") == 5 && Call("two") == 5, "collected hooks wait");
            Is(Hooks.GoLive() && Call("one") == 105 && Call("two") == 105, "and go live together");
            Hooks.Collect();
            Add("three");
            Hooks.TurnOff([NativeLibrary.GetExport(_game, "game_three")]);
            Is(Hooks.GoLive() && Call("three") == 5, "the hook of a mod that failed never goes live");
            Hooks.Collect();
            Add("four");
            Is(Hooks.GoLive() && Call("four") == 105 && Call("three") == 5 && Call("one") == 105, "nor with those of the next one");
            Hooks.Collect();
            Add("five");
            Hooks.InstallAt((nint)stuck, Detours["five"], "stuck");
            Is(!Hooks.GoLive() && Call("five") == 105 && stuck(5) == 15, "one that can't go live: it is told, the other one works");
            Is(Hooks.AllOff() && Detours.Keys.All(n => Call(n) == 5), "all off: the game runs as without the mod");
            Hooks.Api.EnableHook(NativeLibrary.GetExport(_game, "game_crash")); // for the last check
            return 0;
        }
        catch (Exception e) { Console.WriteLine("FAIL " + e); return 1; }
    }

    static readonly Dictionary<string, nint> _step = [], Detours = new()
    {
        ["one"] = (nint)(delegate* unmanaged<int, int>)&One, ["two"] = (nint)(delegate* unmanaged<int, int>)&Two, ["three"] = (nint)(delegate* unmanaged<int, int>)&Three,
        ["four"] = (nint)(delegate* unmanaged<int, int>)&Four, ["five"] = (nint)(delegate* unmanaged<int, int>)&Five,
    };
    static int Step(string name, int x) => ((delegate* unmanaged<int, int>)_step[name])(x) + 100;
    [UnmanagedCallersOnly] static int One(int x) => Step("one", x);
    [UnmanagedCallersOnly] static int Two(int x) => Step("two", x);
    [UnmanagedCallersOnly] static int Three(int x) => Step("three", x);
    [UnmanagedCallersOnly] static int Four(int x) => Step("four", x);
    [UnmanagedCallersOnly] static int Five(int x) => Step("five", x);

    [UnmanagedCallersOnly(EntryPoint = "collections")] static int Collections() => GC.CollectionCount(0);

    [UnmanagedCallersOnly]
    static double Mixed(nint self, int a, float b, double c, long d, byte e, float f, double g, short h, float i, nint method) =>
        ((delegate* unmanaged<nint, int, float, double, long, byte, float, double, short, float, nint, double>)_mixed)(self, a, b, c, d, e, f, g, h, i, method);

    [UnmanagedCallersOnly] static Big* GetBig(Big* ret, nint self, float x) => ((delegate* unmanaged<Big*, nint, float, Big*>)_big)(ret, self, x);
    [UnmanagedCallersOnly] static float Float(nint self, float x) => ((delegate* unmanaged<nint, float, float>)_float)(self, x);
    [UnmanagedCallersOnly] static uint ThreadStart(nint x) => ((delegate* unmanaged<nint, uint>)_thread)(x);
    [UnmanagedCallersOnly] static int Quick(int x) => ((delegate* unmanaged<int, int>)_quick)(x);
    [UnmanagedCallersOnly] static int Std(int kind) => Run(_std, kind, 'S');
    [UnmanagedCallersOnly] static int Outer(int x) => Run(_outer, x, 'O');
    [UnmanagedCallersOnly] static int Catches(int x) => Run(_catches, x, 'K');
    [UnmanagedCallersOnly] static int Crash(nint p) { int r = ((delegate* unmanaged<nint, int>)_crash)(p); End('!'); return r; }

    [UnmanagedCallersOnly]
    static long Many(int a0, float a1, int a2, float a3, int a4, float a5, int a6, float a7, int a8, float a9, int a10, float a11, int a12, float a13, int a14, float a15,
        int a16, float a17, int a18, float a19, int a20, float a21, int a22, float a23, int a24, float a25, int a26, float a27, int a28, float a29, int a30, float a31, long a32) =>
        ((delegate* unmanaged<int, float, int, float, int, float, int, float, int, float, int, float, int, float, int, float, int, float,
            int, float, int, float, int, float, int, float, int, float, int, float, int, float, long, long>)_many)(a0, a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12,
            a13, a14, a15, a16, a17, a18, a19, a20, a21, a22, a23, a24, a25, a26, a27, a28, a29, a30, a31, a32);

    [UnmanagedCallersOnly]
    static int Inner(int x)
    {
        try { return ((delegate* unmanaged<int, int>)_inner)(x); }
        finally { End('I'); }
    }

    [UnmanagedCallersOnly]
    static int Cross(int mode)
    {
        var inner = (delegate* unmanaged<int, int>)_inner;
        if (mode is 1 or 4) inner(-1);
        if (mode == 2) // like Il2Cpp.Invoke
        {
            nint error;
            ((delegate* unmanaged<nint, int, nint*, int>)NativeLibrary.GetExport(_game, "game_invoke"))(NativeLibrary.GetExport(_game, "game_inner"), -1, &error);
            if (error != 0x1234) _trace((byte)'?');
        }
        if (mode == 3) { inner(-2); inner(-1); }
        if (mode == 4)
            try { throw new InvalidOperationException(); }
            catch (InvalidOperationException) { GC.Collect(); }
        return Run(_cross, mode, 'R');
    }

    // ---- the game's own code ----
    static nint _parse;
    static delegate* unmanaged<nint, nint> _newString;
    static delegate* unmanaged<int, void> _collect;

    [UnmanagedCallersOnly(EntryPoint = "hook_real")]
    static int HookReal(nint parse, nint newString, nint collect)
    {
        _newString = (delegate* unmanaged<nint, nint>)newString;
        _collect = (delegate* unmanaged<int, void>)collect;
        try { _parse = Hooks.InstallAt(parse, (nint)(delegate* unmanaged<nint, nint, int>)&Parse, "Int32.Parse"); return 0; }
        catch (Exception e) { Console.WriteLine("FAIL " + e); return 1; }
    }

    [UnmanagedCallersOnly]
    static int Parse(nint text, nint method)
    {
        int r = ((delegate* unmanaged<nint, nint, int>)_parse)(text, method);
        _collect(2);
        fixed (byte* other = "something else in the memory that was free"u8) for (int i = 0; i < 2000; i++) _newString((nint)other);
        _collect(2);
        return r;
    }
}

namespace Qcmp // what Hooks.cs of the mod needs
{
    internal static class Log
    {
        public static void Info(string s) { }
        public static void Warn(string s) => Console.WriteLine(s);
        public static void Error(string s) => Console.WriteLine(s);
    }
    internal static unsafe class Il2Cpp { public static nint MethodPointer(nint method) => method; }
}
