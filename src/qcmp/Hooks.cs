using System.Runtime.InteropServices;

namespace Qcmp;

[StructLayout(LayoutKind.Sequential)]
public unsafe struct HostApi
{
    public int Version;
    public delegate* unmanaged<nint, nint, nint*, int> CreateHook;
    public delegate* unmanaged<nint, int> EnableHook;
    public delegate* unmanaged<nint, int> DisableHook;
    public delegate* unmanaged<nint, int> RemoveHook;
    public delegate* unmanaged<nint, nint, int, int> HookBefore;
    public delegate* unmanaged<char*, int> GuardPaths;
    public delegate* unmanaged<char*, int, int> GuardHits;
}

internal static unsafe class Hooks
{
    public static HostApi Api;
    private static List<(nint target, string label)>? _collected;

    /// <summary>Making a hook live stops every thread of the game, for some 40 ms each time. The 130 of the start wait for
    /// GoLive and need that once, and so do those of each player mod.</summary>
    public static void Collect() => _collected = [];

    /// <summary>False if one of them couldn't be made live: the caller turns them all off.</summary>
    public static bool GoLive()
    {
        if (_collected is not { } hooks) return true;
        _collected = null;
        if (hooks.Count == 0) return true;
        int rc = Api.EnableHook(0); // MH_ALL_HOOKS
        if (rc != 0)
        {
            Log.Warn($"hooks: MH_EnableHook(all) = {rc}, one by one");
            foreach (var (target, label) in hooks)
                if (Api.EnableHook(target) is not (0 or Enabled) and var one) { Log.Error($"MH_EnableHook({label}) = {one}"); return false; }
        }
        Log.Info($"{hooks.Count} hooks are live");
        return true;
    }

    /// <summary>Whoever made them couldn't be started. Not just off: the next MH_EnableHook(all) would turn them on.</summary>
    public static void Remove(List<nint> targets)
    {
        _collected = null;
        foreach (var target in targets)
            if (Api.RemoveHook(target) is not 0 and var rc) Log.Error($"MH_RemoveHook(0x{target:X}) = {rc}");
    }

    /// <summary>At the start: all the hooks that init makes wait for GoLive with the others, or, if it fails, none of them.</summary>
    public static void AllOrNone(Action init)
    {
        var all = _collected!;
        var made = _collected = [];
        try { init(); all.AddRange(made); }
        catch { Remove([.. made.Select(h => h.target)]); throw; }
        finally { _collected = all; }
    }

    /// <summary>The game runs as if there were no mod: even the save guard's hooks are off. False if that didn't work.</summary>
    public static bool AllOff()
    {
        _collected = null;
        int rc = Api.DisableHook(0); // MH_ALL_HOOKS
        if (rc != 0) Log.Error($"MH_DisableHook(all) = {rc}");
        return rc == 0;
    }

    private const int Enabled = 5; // MH_ERROR_ENABLED: it is already

    /// <summary>Hooks the native code of an IL2CPP method. Returns the trampoline to the original.</summary>
    public static nint Install(nint methodInfo, nint detour, string label) =>
        InstallAt(Il2Cpp.MethodPointer(methodInfo), detour, label);

    /// <summary>ready gets the trampoline before the hook goes live, for code other threads may be running already.</summary>
    public static nint InstallAt(nint target, nint detour, string label, Action<nint>? ready = null)
    {
        nint original;
        int rc = Api.CreateHook(target, detour, &original);
        if (rc != 0) throw new InvalidOperationException($"MH_CreateHook({label}) = {rc}");
        ready?.Invoke(original);
        if (_collected != null) _collected.Add((target, label));
        else if ((rc = Api.EnableHook(target)) != 0)
        {
            Api.RemoveHook(target); // the caller never gets the original
            throw new InvalidOperationException($"MH_EnableHook({label}) = {rc}");
        }
        Log.Info($"hooked {label} @ 0x{target:X}");
        return original;
    }
}
