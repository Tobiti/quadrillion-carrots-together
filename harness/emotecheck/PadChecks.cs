// The emote wheel with a controller (PadWheel.cs): what comes of buttons and a stick, frame by frame.
using Qcmp;
using static Qcmp.PadWheel;

static class PadChecks
{
    public static void Run(Action<bool, string> check)
    {
        long now = 1000;
        var pad = new PadWheel();
        bool open = false;
        // As in Emotes.PadTick: what comes out of one frame, and the wheel opens or closes with it.
        Act Frame(Keys down)
        {
            now += 16;
            var act = pad.Step(open, down, now);
            open = act == Act.Open || open && act is not (Act.Choose or Act.LetGo or Act.Close);
            return act;
        }
        List<Act> Frames(int n, Keys down) => Enumerable.Range(0, n).Select(_ => Frame(down)).Where(a => a != Act.None).ToList();
        bool Are(List<Act> got, params Act[] want) => got.SequenceEqual(want);

        check(Are(Frames(5, Keys.Open)) && !open, "controller: a button that was down before anybody looked opens nothing");
        check(Are(Frames(3, 0)) && Are(Frames(5, Keys.Open), Act.Open) && Are(Frames(30, 0)) && open, "pressed shortly, the wheel opens once and stays");
        check(Are(Frames(40, Keys.Before), Act.Before) && Are(Frames(2, 0)) && Are(Frames(2, Keys.Next), Act.Next) && open, "a page back and one on, one for each press");
        check(Are(Frames(2, Keys.Choose), Act.Choose) && !open, "one button chooses");
        check(!pad.Done(Keys.Choose, 0, 0, now + 16) && !pad.Done(0, 0.9f, 0, now + 16) && pad.Done(0, 0.1f, 0.1f, now + 16),
              "the game has the controller back once the button and the stick are let go");
        check(pad.Done(Keys.Choose, 1, 0, now + MaxWaitMs + 100), "or after a second, for somebody who holds on");

        Frames(2, 0);
        check(Are(Frames(2, Keys.Open), Act.Open) && Are(Frames(2, 0)) && Are(Frames(2, Keys.Close), Act.Close) && !open, "another closes it");
        Frames(2, 0);
        check(Are(Frames(2, Keys.Open), Act.Open) && Are(Frames(2, 0)) && Are(Frames(30, Keys.Open), Act.Close) && !open, "and so does the one that opened it, which doesn't open it again while it's down");
        Frames(2, 0);
        check(Are(Frames(HoldMs / 16 + 5, Keys.Open), Act.Open) && Are(Frames(3, 0), Act.LetGo) && !open, "held, letting go chooses");

        Frames(2, 0);
        check(Are(Frames(1, Keys.Open), Act.Open) && Are(Frames(3, Keys.Open | Keys.Choose | Keys.Close)) && open
              && Are(Frames(2, 0)) && Are(Frames(1, Keys.Choose), Act.Choose), "what was already down for the game as it opened doesn't count until it's pressed again");
        Frames(2, 0);
        check(Are(Frames(40, Keys.Open), Act.Open), "held again");
        open = false; // a menu came up
        pad.Forget();
        check(Are(Frames(5, Keys.Open)) && Are(Frames(3, 0)) && !open, "closed by something else: letting go then does nothing");

        check(At(0, 1, 12) == 0 && At(1, 0, 12) == 3 && At(0, -1, 12) == 6 && At(-1, 0, 12) == 9 && At(-0.1f, 1, 12) == 0 && At(-0.5f, 0.87f, 12) == 11, "the slices go clockwise from the top");
        check(Slice(0.2f, 0.3f, 12) == null && Slice(0, -0.8f, 12) == 6, "a stick near the middle points at nothing new");
    }
}
