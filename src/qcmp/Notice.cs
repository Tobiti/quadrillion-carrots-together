using System.Runtime.InteropServices;

namespace Qcmp;

/// <summary>
/// A message for when the mod's own screens don't exist: a Windows message box. It has a thread of its own, so the game goes
/// on starting behind it. It doesn't belong to the game's window either, which would be dead until someone has found and
/// closed the box. Instead it is above all other windows. proxy.c has the same for when this DLL can't be loaded.
/// </summary>
internal static unsafe class Notice
{
    private const string Title = "Quadrillion Carrots Together";

    /// <summary>ifYes: the text is a question, and this is what to do if the answer is yes.</summary>
    public static void Show(string text, Action? ifYes = null) =>
        new Thread(() =>
        {
            SetTimer(0, 0, 1000, &OnTop); // it runs while the box is open
            const int yes = 6;
            if (MessageBoxW(0, text, Title, 0x50040u | (ifYes != null ? 4u : 0)) != yes) return; // information, in front, above all others; 4: Yes and No
            AllowSetForegroundWindow(-1); // what starts now opens a window, which would stay behind the game
            try { ifYes!(); }
            catch (Exception e) { Log.Error("notice: yes", e); }
        }) { IsBackground = true, Name = "qcmp-notice" }.Start();

    /// <summary>In exclusive full screen the game's window is above all others too, and covers the box when it comes later.
    /// Back on top, but the game keeps the keyboard: in that mode it may minimise itself when it loses that.</summary>
    [UnmanagedCallersOnly]
    private static void OnTop(nint window, uint message, nuint timer, uint time) =>
        SetWindowPos(FindWindowW("#32770", Title), -1, 0, 0, 0, 0, 0x13); // topmost; not moved, sized or activated

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int MessageBoxW(nint window, string text, string title, uint type);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string klass, string title);
    [DllImport("user32")] private static extern int SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32")] private static extern int AllowSetForegroundWindow(int process);
    [DllImport("user32")] private static extern nuint SetTimer(nint window, nuint id, uint ms, delegate* unmanaged<nint, uint, nuint, uint, void> proc);
}
