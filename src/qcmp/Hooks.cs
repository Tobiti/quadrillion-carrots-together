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
    /// GoLive and need that once.</summary>
    public static void Collect() => _collected = [];

    public static void GoLive()
    {
        if (_collected is not { } hooks) return;
        _collected = null;
        int rc = Api.EnableHook(0); // MH_ALL_HOOKS
        if (rc != 0)
        {
            Log.Warn($"hooks: MH_EnableHook(all) = {rc}, one by one");
            foreach (var (target, label) in hooks)
                if (Api.EnableHook(target) is not (0 or Enabled) and var one) Log.Error($"MH_EnableHook({label}) = {one}");
        }
        Log.Info($"{hooks.Count} hooks are live");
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
        else if ((rc = Api.EnableHook(target)) != 0) throw new InvalidOperationException($"MH_EnableHook({label}) = {rc}");
        Log.Info($"hooked {label} @ 0x{target:X}");
        return original;
    }
}
