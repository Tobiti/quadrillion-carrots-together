namespace Qcmp;

/// <summary>
/// What a controller's buttons mean for the emote wheel, frame by frame. Pressed shortly, its button leaves the wheel open: a
/// stick points, then one button chooses and another closes. Held, it chooses when it's let go, as the key does. Knows nothing
/// of the game (emotecheck tests it): Controller.cs reads the buttons, Emotes.cs does what comes out.
/// </summary>
internal sealed class PadWheel
{
    [Flags]
    public enum Keys { None = 0, Open = 1, Choose = 2, Close = 4, Before = 8, Next = 16, All = 31 }

    public enum Act { None, Open, Choose, LetGo, Close, Before, Next }

    public const int HoldMs = 300, MaxWaitMs = 1000;
    private const float Pointing = 0.5f, Rest = 0.3f; // how far a stick is pushed

    private Keys _was = Keys.All;
    private bool _held;
    private long _openedMs, _usedMs;

    /// <summary>Nobody looked: whatever is down when somebody looks again was pressed for something else.</summary>
    public void Forget() => (_was, _held) = (Keys.All, false);

    /// <summary>open: the wheel is there. down: the buttons now; while it isn't there only Open counts.</summary>
    public Act Step(bool open, Keys down, long now)
    {
        var (pressed, released) = (down & ~_was, _was & ~down);
        _was = down;
        if (open) _usedMs = now;
        if (!open)
        {
            _held = false;
            if ((pressed & Keys.Open) == 0) return Act.None;
            // The other buttons can be down for the game.
            (_was, _held, _openedMs, _usedMs) = (Keys.All, true, now, now);
            return Act.Open;
        }
        if ((released & Keys.Open) != 0 && _held)
        {
            _held = false;
            if (now - _openedMs > HoldMs) return Act.LetGo;
        }
        if ((pressed & (Keys.Close | Keys.Open)) != 0) return Act.Close;
        if ((pressed & Keys.Choose) != 0) return Act.Choose;
        if ((pressed & Keys.Before) != 0) return Act.Before;
        return (pressed & Keys.Next) != 0 ? Act.Next : Act.None;
    }

    /// <summary>The wheel has closed: whether the game may have the controller back. Not with the button or the stick still as they
    /// were for the wheel: the view would turn with it. Who holds on gets it back all the same.</summary>
    public bool Done(Keys down, float x, float y, long now) =>
        down == Keys.None && x * x + y * y < Rest * Rest || now - _usedMs > MaxWaitMs;

    /// <summary>The slice a stick points at, or null: it's in the middle, or on its way back there. What it pointed at last stays.</summary>
    public static int? Slice(float x, float y, int slices) => x * x + y * y < Pointing * Pointing ? null : At(x, y, slices);

    /// <summary>The slice in that direction: 0 is at the top, then clockwise.</summary>
    public static int At(float x, float y, int slices) => ((int)MathF.Round(MathF.Atan2(x, y) / MathF.Tau * slices) + slices) % slices;
}
