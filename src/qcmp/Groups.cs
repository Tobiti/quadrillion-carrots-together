namespace Qcmp;

/// <summary>A part of the mod that it can do without.</summary>
internal sealed class Group(string key, string name = "", By? by = null)
{
    /// <summary>What the log and the other players' mods call it.</summary>
    public readonly string Key = key;
    /// <summary>What the player misses, "" if there is nothing to tell.</summary>
    public readonly string Name = name;
    /// <summary>The file that applies what the players tell each other about it. null: it is only this player's own.</summary>
    public readonly By? By = by;
    /// <summary>Why it is off, "" if it isn't.</summary>
    public string Problem = "";
    public bool Off => Problem.Length > 0;
}

/// <summary>
/// The parts of the mod that may be missing. After an update of the game it can be that one name isn't found again, or that the game keeps
/// something in another way. Then the part that needs it is off as a whole and the rest runs as ever: none of its hooks are there, this mod
/// doesn't know its messages (Messages.Without), its ticks do nothing, and the log and the Multiplayer menu say so. Only players
/// whose mods have the same parts play together (Mods.SetHash). Few, and only what all else works without:
///   - The boss rests while others are here (HoldBoss), or each game would have a fight of its own. Alone it is the game's own.
///   - Elevators: everybody rides their own, and opens the hatches with the same lever.
///   - Propellers and the beacon: everybody has their own. Robots go by the host's.
///   - What everyone did (Tally.cs): nothing in the world goes by it. Without it there is no harvest contest either.
///   - Grenades of the others: one only sees them go off.
///   - Seeing the others' drones: what those collect is gone all the same.
///   - What is heard and seen of the others' tools (ToolEffects).
///   - Their boomerangs and the planes of their air strikes: one sees what they do.
/// Nothing else may be missing: creatures, robots, loose carrots, rafts and the like change what is saved, and would go apart from world
/// to world. If one of their names isn't there the mod doesn't start. In doubt a new part belongs to those.
/// </summary>
internal static class Groups
{
    public static readonly Group
        Boss = new("boss", "The boss (it rests while friends are here)", By.Boss),
        Elevators = new("elevators", "Shared elevators", By.Elevators),
        Propellers = new("propellers", "Shared propellers", By.Propellers),
        Beacon = new("beacon", "The shared beacon", By.Beacons),
        Tally = new("tally", "What everyone did this evening", By.Tally),
        Shots = new("shots", "Seeing friends' grenades fly", By.Shots),
        Throws = new("throws", "Seeing friends' boomerangs and air strikes", By.Throws),
        Intro = new("intro", "Skipping the intro"),
        OwnBody = new("own_body", "See your own body"),
        Map = new("map", "Friends on the map"),
        Pings = new("pings", "Pointing at places"), // a mark changes nothing in the world: without them this player just doesn't see any
        Drones = new("drones"),
        ToolEffects = new("tool_effects"), // the others' tools are as quiet as they were before 1.0.2.6
        Restore = new("restore", "Taking back a copy of your world"),
        Goodbye = new("goodbye"), // the others wait for a timeout then
        Menu = new("menu"); // only without Steam: with it there is no playing together without the menu

    public static readonly Group[] All = [Boss, Elevators, Propellers, Beacon, Tally, Shots, Throws, Intro, OwnBody, Map, Pings, Drones, ToolEffects, Restore, Goodbye, Menu];

    /// <summary>Starts one of them: with all of its hooks or, if anything fails, with none. False: it is off.</summary>
    public static bool Start(Group group, Action init)
    {
        try { Hooks.AllOrNone(init); return true; }
        catch (Exception e)
        {
            group.Problem = e.Message;
            if (group.By is { } by) Messages.Without(by);
            Log.Error($"{group.Key}: off, the rest of the mod runs without it", e);
            return false;
        }
    }

    /// <summary>Those that are off and that players need to have alike.</summary>
    public static IEnumerable<string> Missing => All.Where(g => g.Off && g.By != null).Select(g => g.Key);

    /// <summary>For the player. One that only another version has is called what that version calls it.</summary>
    public static string Names(IEnumerable<string> keys) => string.Join(", ", keys.Select(k => All.FirstOrDefault(g => g.Key == k) is { } g ? Tr(g.Name) : k));

    /// <summary>For the menu, "" if all is there.</summary>
    public static string Told => string.Join(", ", All.Where(g => g.Off && g.Name.Length > 0).Select(g => Tr(g.Name)));
}
