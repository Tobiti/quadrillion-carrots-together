using System.Collections;
using System.Reflection;

/// <summary>Starts the mod as after an update of the game in which one part that may be missing (Groups.cs) lost a name, or something is kept in
/// another way. That part has to be off, with all of its hooks and messages, and nothing else; and two players of whom one has it are told.</summary>
static class Missing
{
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static Assembly _mod = null!;

    /// <summary>The part, its Init, what the mod asks for, and what is there instead.</summary>
    private static readonly (string Group, string Init, string Name, string Other)[] Changes =
    [
        ("Boss", "InitBoss", "HUDScreen.UpdateBossHealth", "Gone"), // nearly the last: most of its hooks are made by then
        ("Boss", "InitBoss", "BossEncounter._arenaField", "Gone"),
        ("Elevators", "InitElevators", "ElevatorHatch.Open", "Gone"),
        ("Elevators", "InitElevators", "WorldService._elevators", "Inventory"), // no Dictionary
        ("Propellers", "InitPropellers", "Robot.TryInstallPropeller", "Gone"),
        ("Propellers", "InitPropellers", "Propeller.<IsCarried>k__BackingField", "Gone"),
        ("Beacon", "InitBeacons", "Beacon.Place", "Gone"),
        ("Beacon", "InitBeacons", "Beacon._robots", "_recallLandings"), // a List, but not of objects
        ("Tally", "InitTally", "WorldService.BeginSale", "Gone"),
        ("Tally", "InitTally", "Tool._type", "Gone"),
        ("Shots", "InitShots", "GrenadeProjectile.Launch", "Gone"),
        ("Throws", "InitThrows", "AirStrikeRun.Initialize", "Gone"), // the last of its hooks
        ("Throws", "InitThrows", "BoomerangProjectile._homingDistance", "Gone"),
    ];

    public static void Check(Assembly mod)
    {
        _mod = mod;
        var groups = (Array)Get("Groups", "All")!;
        var whole = Hooked("Init");
        if (groups.Cast<object>().Any(g => (bool)Of(g, "Off")!)) { Console.WriteLine("     a part is off in this build as it is: what becomes of the others then isn't looked at"); return; }
        var hash = Hash();
        foreach (var (name, init, asked, other) in Changes)
        {
            var group = Get("Groups", name)!;
            var own = Hooked(init);
            Spoil(asked, other);
            X.Removed.Clear();
            var wrong = new List<string>();
            try
            {
                var hooks = Hooked("Init");
                if (!hooks.SetEquals(whole.Except(own))) wrong.Add($"{hooks.Count} hooks of {whole.Count}, of which {own.Count} are its own");
                if (own.Count > 1 && asked.Contains('.') && !asked.Contains('_') && X.Removed.Count == 0) wrong.Add("nothing was hooked before it failed");
            }
            catch (Exception e) { wrong.Add($"the mod doesn't start: {(e.InnerException ?? e).Message}"); }
            var off = groups.Cast<object>().Where(g => (bool)Of(g, "Off")!).ToList();
            if (off.Count != 1 || off[0] != group) wrong.Add($"off: {string.Join(", ", off.Select(g => Of(g, "Key")))}");
            if (Messages("Event", "Events", Of(group, "By")!) + Messages("Stream", "Streams", Of(group, "By")!) is { Length: > 0 } messages) wrong.Add(messages);
            // The list of a host without it, as a player reads who has it, and the other way round.
            var why = Of(group, "Problem")!;
            var (here, list) = (Hash(), List());
            if (here.SequenceEqual(hash)) wrong.Add("the same hash");
            Restore();
            var (says, full) = (Parse(list), List());
            group.GetType().GetField("Problem", Any)!.SetValue(group, why);
            var saysThere = Parse(full);
            Restore();
            var shown = (string)Of(group, "Name")!;
            if (!says.StartsWith($"Your multiplayer mod can do this, the host's can't: {shown}\n")) wrong.Add($"told: {says}");
            if (!saysThere.StartsWith($"The host's multiplayer mod can do this, yours can't: {shown}\n")) wrong.Add($"told: {saysThere}");
            X.Say(wrong.Count == 0, $"without {asked}: only {Of(group, "Key")} is off ({why}){string.Concat(wrong.Select(w => "\n     " + w))}");
        }
        Spoil("Robot.Purchase", "Gone");
        bool stays = false;
        try { Hooked("Init"); } catch (Exception) { stays = true; }
        X.Say(stays, "without a name that all need, the mod still doesn't start");
        Restore();
    }

    /// <summary>The names of the hooks that one of Sync's Init... makes.</summary>
    private static HashSet<string> Hooked(string init)
    {
        Call("Hooks", "Collect");
        Call("Sync", init);
        return ((List<(nint, string)>)Get("Hooks", "_collected")!).Select(h => h.Item2).ToHashSet();
    }

    private static void Spoil(string asked, string other) => ((Dictionary<string, string>)Get("Names", "Spoiled")!)[asked] = other;

    /// <summary>All is there again.</summary>
    private static void Restore()
    {
        ((Dictionary<string, string>)Get("Names", "Spoiled")!).Clear();
        foreach (var g in (Array)Get("Groups", "All")!) g!.GetType().GetField("Problem", Any)!.SetValue(g, "");
        foreach (var what in new[] { "Events", "Streams" }) ((Array)Call("Messages", "ByNumber", Get("Messages", what)!)!).CopyTo((Array)Get("Messages", what + "ByNumber")!, 0);
    }

    /// <summary>What is wrong: each message of that part has to be unknown, and no other.</summary>
    private static string Messages(string ask, string table, object by) => string.Concat(((IEnumerable)Get("Messages", table)!).Cast<object>()
        .Where(m => Call("Messages", ask, Of(m, "Number")!) == null != Of(m, "By")!.Equals(by)).Select(m => $"{ask} {Of(m, "Number")} "));

    private static byte[] Hash() => (byte[])Call("Mods", "SetHash")!;
    private static byte[] List() { var ms = new MemoryStream(); using (var w = new BinaryWriter(ms)) Call("Mods", "WriteHostList", w); return ms.ToArray(); }
    private static string Parse(byte[] list) => (string)Call("Mods", "ParseMismatch", new BinaryReader(new MemoryStream(list)))!;

    private static Type Class(string name) => _mod.GetType("Qcmp." + name)!;
    private static object? Get(string klass, string field) => Class(klass).GetField(field, Any)!.GetValue(null);
    private static object? Call(string klass, string method, params object[] with) => Class(klass).GetMethod(method, Any)!.Invoke(null, with);
    private static object? Of(object o, string name) => o.GetType().GetField(name, Any) is { } f ? f.GetValue(o) : o.GetType().GetProperty(name, Any)!.GetValue(o);
}
