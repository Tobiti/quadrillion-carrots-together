using System.Diagnostics;
using System.Text.Json;

namespace Qcmp;

/// <summary>What the mod takes of the game's frames: {"cmd":"cost"} tells it for those since it was asked last.</summary>
internal static class Cost
{
    /// <summary>Net: all that comes in and goes out, with what the others' messages do here. World: robots, boxes, carrots and the rest.</summary>
    public enum Part { Menu, Net, Players, World, All }

    private static readonly long[] Sum = new long[(int)Part.All + 1], Worst = new long[(int)Part.All + 1];
    private static long _frames;

    /// <summary>What went by since then was this part. Returns the time now, where the next part starts.</summary>
    public static long Lap(Part part, long since)
    {
        long now = Stopwatch.GetTimestamp(), took = now - since;
        Sum[(int)part] += took;
        Worst[(int)part] = Math.Max(Worst[(int)part], took);
        if (part == Part.All) _frames++;
        return now;
    }

    public static void Write(Utf8JsonWriter w)
    {
        w.WriteNumber("frames", _frames);
        foreach (var part in Enum.GetValues<Part>())
        {
            w.WriteStartObject(part.ToString().ToLowerInvariant());
            w.WriteNumber("ms", Math.Round(Sum[(int)part] * 1000.0 / Stopwatch.Frequency / Math.Max(1, _frames), 4));
            w.WriteNumber("worst_ms", Math.Round(Worst[(int)part] * 1000.0 / Stopwatch.Frequency, 2));
            w.WriteEndObject();
        }
        Array.Clear(Sum);
        Array.Clear(Worst);
        _frames = 0;
    }
}
