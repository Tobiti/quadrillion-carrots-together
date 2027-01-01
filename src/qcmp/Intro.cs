using System.Runtime.InteropServices;

namespace Qcmp;

/// <summary>
/// Skips the intro of a new game (skip_intro = 1), the way a player does: any key brings up the hint, the key in the hint
/// skips. While a cutscene plays, the game looks every frame at an input object that remembers which of them was pressed.
/// In the intro both always are, also when the window is in the background. Other cutscenes, such as the ending, play as always.
/// </summary>
internal static unsafe class Intro
{
    private static nint _isBlockedOrig;
    private static int _buttonPressedOff, _skipPressedOff;
    private static bool _told;
    /// <summary>For the tests ("tune"): one of them wants to see it.</summary>
    public static bool Skip = true;

    public static void Init()
    {
        // The class and its methods are scrambled; the names used here are ours (names.txt). The method that answers whether to
        // skip is compiled into the one that plays the intro, so it can't be hooked, but it asks this one first.
        var input = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "CutsceneSkipInput");
        _buttonPressedOff = Il2Cpp.FieldOffset(input, "_buttonPressed");
        _skipPressedOff = Il2Cpp.FieldOffset(input, "_skipPressed");
        _isBlockedOrig = Hooks.Install(Il2Cpp.Method(input, "IsBlocked", 0), (nint)(delegate* unmanaged<nint, nint, byte>)&IsBlockedHook, "CutsceneSkipInput.IsBlocked");
    }

    [UnmanagedCallersOnly]
    private static byte IsBlockedHook(nint self, nint method)
    {
        try
        {
            if (Skip && Unity.ActiveSceneName() == "Intro")
            {
                if (!_told) Log.Info("skipping the intro (skip_intro)");
                _told = true;
                *(byte*)(self + _buttonPressedOff) = *(byte*)(self + _skipPressedOff) = 1; // looked at in the next frame
                return 0;
            }
        }
        catch (Exception e) { Mod.LogOnce("skipping the intro", e); }
        return ((delegate* unmanaged<nint, nint, byte>)_isBlockedOrig)(self, method);
    }
}
