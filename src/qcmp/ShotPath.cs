namespace Qcmp;

/// <summary>
/// The way of another player's grenade (Shots.cs), worked out from where it started and how fast: nothing slows or steers the game's own until
/// it goes off at the first thing that it touches. No game calls in here: harness/linkcheck compares it with steps like those of the game.
/// </summary>
internal sealed class ShotPath(byte by, Vec3 from, Vec3 speed, Vec3 aside, float since, int body)
{
    /// <summary>s. The game's own are gone after 8.</summary>
    public const float Longest = 9;
    /// <summary>s. It leaves the launcher in the figure's hands, and its player fires from in front of their eyes: by then it is on its real way.</summary>
    private const float Joins = 0.35f;
    /// <summary>s between two steps of the game's physics. Each moves a thing with the speed it has at the end of the step.</summary>
    public const float Step = 0.02f;
    /// <summary>m. An explosion can have been on its way for longer or shorter than the shot, and the copy flies on meanwhile.</summary>
    public const float Near = 6;

    /// <summary>Whose it is.</summary>
    public readonly byte By = by;
    /// <summary>The number of what is seen of it.</summary>
    public readonly int Body = body;
    /// <summary>When it is gone without having been told to go off.</summary>
    public float Ends = since + Longest;
    /// <summary>It lies where the real one must have gone off.</summary>
    public bool Stopped;
    /// <summary>Where the real one is. Seen it can be a little beside that (Shown).</summary>
    public Vec3 At = from;

    private readonly Vec3 _from = from;

    public Vec3 Where(float now, Vec3 gravity)
    {
        float t = now - since, fall = t * (t + Step) / 2;
        return new(_from.X + speed.X * t + gravity.X * fall, _from.Y + speed.Y * t + gravity.Y * fall, _from.Z + speed.Z * t + gravity.Z * fall);
    }

    public Vec3 Shown(float now)
    {
        float left = Math.Max(0, 1 - (now - since) / Joins);
        left *= left;
        return new(At.X + aside.X * left, At.Y + aside.Y * left, At.Z + aside.Z * left);
    }

    /// <summary>Which of them went off there: the nearest of that player's. -1: none, as it started while this game was still loading, or it
    /// was a bomb of an air strike.</summary>
    public static int WentOff(List<ShotPath> flying, byte by, Vec3 place)
    {
        int nearest = -1;
        float best = Near;
        for (int i = 0; i < flying.Count; i++)
            if (flying[i].By == by && flying[i].At.DistanceTo(place) is var far && far < best) (nearest, best) = (i, far);
        return nearest;
    }
}
