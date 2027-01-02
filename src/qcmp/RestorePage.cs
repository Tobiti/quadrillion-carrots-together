using System.Globalization;
using System.Text.Json;

namespace Qcmp;

// A copy of the world taken back from the Multiplayer screen: what Restore.cs can't do without the game. The game read World.bin when it
// came to its main menu, and Continue loads what it has in memory since then, not the file. It also refuses to save over a file that isn't
// the one it read. So once the copy is in its place the game has to read it, and until it has, nobody may start anything in the menu: the
// old world, loaded now and saved later, would be over the one that was taken back.

/// <summary>At the main menu, for a player who neither hosts nor joined.</summary>
internal static partial class Session
{
    private static IEnumerator<bool>? _restore; // a copy is being taken back: what is left to do, one step a frame
    private static Restore.Copy? _takingBack;
    private static bool _menuHeld;              // the main menu is there, and its buttons do nothing
    private static Task? _settled;              // what a crash left is looked through, once after the game started
    private static Task<bool>? _anyCopy;        // null: not looked since the player came to the main menu
    private static Task<(Restore.Copy?, List<Restore.Copy>)>? _lookCopies;
    private static long _copiesLookedMs;
    private static readonly Restore.Known KnownWorlds = []; // only used by the thread of _lookCopies

    public static bool Restoring => _restore != null;
    /// <summary>The copy that is the player's world now, until they look at the list again.</summary>
    public static Restore.Copy? TakenBack;
    /// <summary>The player's own world and the copies; null until they are looked through.</summary>
    public static (Restore.Copy? Own, List<Restore.Copy> All)? Copies { get; private set; }

    private static string WorldCopiesDir => Path.Combine(Mod.PlayerDataDir, "world-copies");
    private static string ReplacedDir => Path.Combine(WorldCopiesDir, WorldCopies.Replaced);

    /// <summary>At the main menu. While somebody is joined, hosts, or opens a friend's world, the saves are another's or in use.</summary>
    public static bool CanTakeBack => State == Phase.Idle && Net == null && PendingLobby == 0 && !_clientWorld && !_opening && !Restoring && !Groups.Restore.Off
        && _settled is { IsCompleted: true }
        && Updates.Now is not (Updates.Step.Downloading or Updates.Step.Ready or Updates.Step.Starting or Updates.Step.Close);

    /// <summary>Is there something to take back? Asked once each time the player comes to the main menu.</summary>
    public static bool AnyCopy
    {
        get
        {
            var copies = WorldCopiesDir;
            return CanTakeBack && (_anyCopy ??= Task.Run(() => Restore.Any(copies))) is { IsCompletedSuccessfully: true, Result: true };
        }
    }

    /// <summary>While the page is open: now and then.</summary>
    public static void LookForCopies()
    {
        if (_lookCopies is { IsCompleted: true } done)
        {
            if (done.IsCompletedSuccessfully) Copies = done.Result;
            else Log.Error("looking for copies of the world", done.Exception!.InnerException!);
            _lookCopies = null;
        }
        if (_lookCopies != null || Copies != null && Environment.TickCount64 - _copiesLookedMs < 5000) return;
        _copiesLookedMs = Environment.TickCount64;
        var (copies, world) = (WorldCopiesDir, WorldCopies.WorldIn(OwnFolder));
        int newest = -1;
        Safely(() => (newest = Sync.SaveVersion) >= 0);
        _lookCopies = Task.Run(() => (Restore.Own(world, KnownWorlds), Restore.All(copies, newest, KnownWorlds)));
    }

    public static void TakeBack(Restore.Copy copy)
    {
        if (!CanTakeBack || Mod.Scene != "Menu" || Sync.Busy(atMenu: true)) return;
        LastError = "";
        Log.Info($"restore: {copy.Folder} ({copy.World.Seconds:0} s played) is taken back");
        WorldCopies.GiveUp();
        (_restore, _takingBack) = (TakingBack(copy.Folder, Sync.SaveVersion).GetEnumerator(), copy);
    }

    private static void RestoreTick(string scene)
    {
        if (scene != "Menu") (_anyCopy, Copies) = (null, null);
        else if (_settled == null)
        {
            var (world, replaced) = (WorldCopies.WorldIn(OwnFolder), ReplacedDir);
            _settled = Task.Run(() =>
            {
                try { Restore.Settle(world, replaced, DateTime.Now); }
                catch (Exception e) { Log.Error("restore: what was left the last time", e); } // it stays, until the next try
            });
        }
        if (_restore == null) return;
        bool goesOn = false;
        try
        {
            _menuHeld = scene == "Menu" && Safely(Sync.HoldMenu);
            goesOn = _restore.MoveNext();
        }
        catch (Exception e)
        {
            Log.Error("restore", e);
            LastError = Why(e);
        }
        if (goesOn) return;
        Safely(Sync.FreeMenu);
        (_restore, _takingBack, _menuHeld) = (null, null, false);
        (_anyCopy, Copies, _copiesLookedMs, _worlds) = (null, null, 0, null); // with the friends' worlds there is what the player has of them
    }

    private static bool Safely(Func<bool> what)
    {
        try { return what(); }
        catch (Exception e) { Mod.LogOnce("restore", e); return false; }
    }

    /// <summary>Everything that can take a while is done on another thread. _menuHeld: nothing can start in the menu meanwhile. It is over if
    /// a world is loaded all the same: the game asked before whether to begin a new one, and the player says yes only now.</summary>
    private static IEnumerable<bool> TakingBack(string copy, int newest)
    {
        if (!_menuHeld) yield break;
        var (world, replaced) = (WorldCopies.WorldIn(OwnFolder), ReplacedDir);
        var swap = Task.Run(() => Restore.Swap(world, copy, replaced, newest, DateTime.Now));
        while (!swap.IsCompleted) yield return true;

        Restore.Way? way = null;
        if (swap.IsCompletedSuccessfully)
        {
            way = swap.Result;
            Log.Info($"restore: the copy is in its place, and what was there is in '{way.Kept}'");
            bool reads = _menuHeld && Safely(Sync.ReadWorld);
            while (reads && _menuHeld && Safely(Sync.ReadsWorld)) yield return true;
            // Not in the menu any more, after the game read the copy or began to: then a new game replaces the copy as it would have replaced the old world.
            bool has = reads && (!_menuHeld || Safely(() => Sync.HasWorld(way.World)));
            var end = Task.Run(has ? way.Finish : way.Undo);
            while (!end.IsCompleted) yield return true;
            if (has)
            {
                if (end.Exception is { } e) Log.Error("restore: what is beside the world", e.InnerException!); // that does no harm
                Log.Info("restore: the game has read the copy");
                TakenBack = _takingBack;
                yield break;
            }
            Log.Warn("restore: the game didn't take the copy, " + (end.IsCompletedSuccessfully ? "what was there is back" : "and what was there couldn't be put back: " + end.Exception!.InnerException!.Message));
            LastError = end.IsCompletedSuccessfully ? Tr("The game couldn't read that copy. Your world is as it was before.") : NotBack(end.Exception!.InnerException!, way.Kept);
        }
        else
        {
            var e = swap.Exception!.InnerException!;
            Log.Error("restore", e);
            LastError = e is Restore.NotBack { Kept: var kept } ? NotBack(e, kept) : Trf($"The copy couldn't be taken back ({Why(e)}) Your world is as it was before.");
            if (e is not Restore.NotBack) yield break; // the game has in memory what is there
        }
        // Whatever is there now: the game has to know it, or it wouldn't save over it.
        if (!_menuHeld || !Safely(Sync.ReadWorld)) yield break;
        while (_menuHeld && Safely(Sync.ReadsWorld)) yield return true;
    }

    private static string NotBack(Exception why, string kept) =>
        Trf($"The copy couldn't be taken back, and the world you had couldn't be put back in its place either ({Why(why)}) Nothing of it is lost: it is in {Path.Combine("QCMP\\world-copies\\replaced", Path.GetFileName(kept))}.");

    private static void WriteRestore(Utf8JsonWriter w)
    {
        w.WriteBoolean("restoring", Restoring);
        w.WriteString("taken_back", TakenBack is { } taken ? Path.GetFileName(taken.Folder) : "");
        w.WriteStartArray("copies"); // while their page is open, in its order
        foreach (var copy in Copies?.All ?? []) w.WriteStringValue((copy.Replaced ? "replaced\\" : "") + Path.GetFileName(copy.Folder));
        w.WriteEndArray();
    }
}

/// <summary>Its page on the Play tab: the copies at the left, and at the right what it means to take back the chosen one.</summary>
internal static unsafe partial class Menu
{
    private static Restore.Copy? _chosen, _chosenLast;
    private static bool _hadWorld; // when a copy was taken back there was one that can be taken back, too

    private static void CopiesRow(List<(string label, Action action)> items)
    {
        if (Session.AnyCopy) items.Add((Tr("Copies of your world"), () => { (_chosen, _chosenLast, Session.TakenBack) = (null, null, null); _view = View.Copies; }));
    }

    private static string CopiesPage(List<(string label, Action action)> items)
    {
        _title = Tr("Copies of your world");
        if (Session.Restoring) return Tr("Your world is copied first, then the copy takes its place. This can take a while, and the buttons do nothing meanwhile.");
        if (Session.TakenBack is { } taken)
        {
            items.Add((Tr("Back"), Back));
            return Trf($"The copy is your world now: {Described(taken)}. Press Continue in the main menu.") + (_hadWorld ? "\n" + Tr("The one you had is on the list of copies now.") : "");
        }
        Session.LookForCopies();
        if (Session.Copies is not { } found)
        {
            items.Add((Tr("Back"), Back));
            return ErrorLine + Tr("Looking at the copies...");
        }
        if (_chosen != null && !found.All.Exists(c => c.Folder == _chosen.Folder)) Choose(null); // it turned out to be damaged, or somebody deleted it
        if (found.All.Count == 0)
        {
            items.Add((Tr("Back"), Back));
            return ErrorLine + Tr("None of the copies can be loaded.") + Yours(found.Own);
        }

        // Without the second card: first the list, then the question.
        var status = ErrorLine + Tr("The mod copies your world before friends come in, and before another one takes its place.");
        if (_plain)
        {
            if (_chosen == null) foreach (var c in found.All) items.Add((Described(c), () => Choose(c)));
            else AddTakeBack(_chosen, found.Own, null, null);
            items.Add((Tr("Back"), () => { if (_chosen == null) Back(); else Choose(null); }));
            return status + (_chosen is { } copy ? $"\n{Tr("Take this copy back?")}\n{Described(copy)}\n{TakingBackMeans(copy, found.Own)}" : "\n" + Tr("Choose a copy to see what happens if you take it back.")) + Yours(found.Own);
        }

        float wide = MathF.Min(1130 * MenuUnit, CanvasSize.X - SideW - 3 * SideGap);
        _listAt = (-(SideW + SideGap) / 2, wide);
        var spot = new Spot(On.Line, 0, 0, wide - 110, 112, List: true); // two lines of text
        foreach (var c in found.All)
            _rows.Add(new(Kind.Button, Described(c), [], c == _chosen ? 1 : 0, _ => Choose(c)) { Spot = spot, Looks = OnList(c), Focus = _chosen == null && c == _chosenLast });
        AddButton(Tr("Back"), Back);
        float scale = MathF.Min(1, ListHigh / (1060 * MenuUnit)) * MenuUnit; // everything in the game can be set to larger
        _side = new($"{Lang.Revision}|{DateTime.Now.Date}|{scale:0.000}|{found.Own}|{_chosen}", 1060 * scale, scale, on => DrawCopy(on, _chosen, found.Own));
        if (_chosen != null)
        {
            Spot At(float y) => new(On.SideCard, (SideW - 660 * scale) / 2, y * scale, 660 * scale, 90 * scale);
            AddTakeBack(_chosen, found.Own, At(818), At(926));
        }
        return status;
    }

    /// <summary>Who only looks presses the second one first.</summary>
    private static void AddTakeBack(Restore.Copy copy, Restore.Copy? own, Spot? take, Spot? cancel)
    {
        _rows.Add(new(Kind.Button, Tr("Take this copy back"), [], 0, _ => { _hadWorld = own != null; Session.TakeBack(copy); }) { Spot = take });
        if (cancel != null) _rows.Add(new(Kind.Button, Tr("Cancel"), [], 0, _ => Choose(null)) { Spot = cancel, Focus = true });
    }

    private static void Choose(Restore.Copy? copy)
    {
        _chosenLast = copy ?? _chosen;
        (_chosen, _refocus) = (copy, true);
    }

    private static string Yours(Restore.Copy? own) => own is { } now ? "\n" + Trf($"Yours: {Played(now.World.Seconds) + ", " + SavedAt(now.Made)}") : "";

    /// <summary>What becomes of the world there is now. Nothing more than is so: what friends have in their own games stays theirs.</summary>
    private static string TakingBackMeans(Restore.Copy copy, Restore.Copy? own)
    {
        var means = new List<string>();
        if (own is { } now && now.World.Run != copy.World.Run) means.Add(Tr("It is another world than the one you have now."));
        else if (own != null && copy.World.Seconds >= 0 && own.World.Seconds - copy.World.Seconds >= 60) means.Add(Trf($"You go back {HoursMinutes(own.World.Seconds - copy.World.Seconds)} of playing."));
        if (own != null) means.Add(Tr("The world you have now is copied first and is on this list then: you can take it back the same way."));
        means.Add(Tr("Your friends keep what they have collected since."));
        return string.Join('\n', means);
    }

    private static void DrawCopy(nint on, Restore.Copy? copy, Restore.Copy? own)
    {
        const float edge = 56, wide = 870 - 2 * edge;
        float y = 40;
        void Box(string head, Restore.Copy world, bool chosen)
        {
            if (chosen) At(ComponentRt(NewRound("Box", on, Peach, 34)), edge, y, wide, 120);
            else NewRimmed(on, OwnLine, OwnRim, 34, 2, edge, y, wide, 120);
            Label(on, head, 31, chosen ? Dark : Soft, AtLeft, edge + 28, y + 14, wide - 56, 38);
            Label(on, Day(world.Made), 40, Dark, AtLeft, edge + 28, y + 54, 430, 50, least: 28);
            if (world.World.Seconds >= 0) Label(on, HoursMinutes(world.World.Seconds), 40, Dark, AtRight, edge + wide - 28 - 280, y + 54, 280, 50, least: 24);
            y += 120;
        }
        nint Words(string text, float size, float high)
        {
            var words = Label(on, text, size, Soft, 257 /* TopLeft */, edge + 4, y, wide - 8, high, bold: false, least: 22);
            int wrap = 1;
            Il2Cpp.Invoke(_tmpSetWrap, words, (nint)(&wrap));
            return words;
        }
        if (copy != null)
        {
            Label(on, Tr("Take this copy back?"), 56, Dark, AtLeft, edge + 4, y, wide - 8, 66, least: 32);
            y += 66 + 22;
        }
        if (own != null)
        {
            Box(Tr("Your world now"), own, chosen: false);
            y += copy == null ? 28 : 16;
        }
        if (copy == null) { Words(Tr("Choose a copy to see what happens if you take it back."), 36, 300); return; }
        Box(Tr("This copy"), copy, chosen: true);
        y += 28;
        var lines = TakingBackMeans(copy, own).Split('\n');
        Words($"<color=#395D3F><b>{lines[0]}</b></color>" + string.Concat(lines.Skip(1).Select(l => $"\n<line-height=35%>\n<line-height=100%>{l}")), 34, 800 - y);
    }

    /// <summary>A line of the list: when it was made and why, and at the right how long had been played.</summary>
    private static string OnList(Restore.Copy copy) =>
        $"<b>{Day(copy.Made)}</b>{(copy.World.Seconds < 0 ? "" : $"<line-height=0>\n<align=right><b>{HoursMinutes(copy.World.Seconds)}</b><line-height=90%>")}\n<align=left><size=75%>" +
        $"{(copy.Replaced ? Tr("before another one took its place") : Tr("before friends came in"))}</size>";

    private static string Day(DateTime when)
    {
        string time = when.ToString("HH:mm", CultureInfo.InvariantCulture);
        return (DateTime.Now.Date - when.Date).Days switch { 0 => Trf($"Today, {time}"), 1 => Trf($"Yesterday, {time}"), _ => when.ToString("yyyy-MM-dd, HH:mm", CultureInfo.InvariantCulture) };
    }

    private static string HoursMinutes(double seconds) => Trf($"{(int)(seconds / 3600)} h {(int)(seconds / 60) % 60} min");

    private static string Described(Restore.Copy copy)
    {
        var (when, played) = (copy.Made.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), Played(copy.World.Seconds));
        return copy.Replaced ? Trf($"{when}, {played} (replaced then)") : $"{when}, {played}";
    }
}

/// <summary>The game's side of it.</summary>
internal static unsafe partial class Sync
{
    private static nint _fileIsLocked, _fileFromBackup, _menuShowButtons;
    private static int _worldReadFailedOff, _fileSettingsOff, _saveVersionOff;
    private static long _worldReadMs, _worldInUseMs;
    private static nint _heldMenu; // kept: a gchandle of the menu whose buttons do nothing, until FreeMenu. Without that it would stay so

    private static void InitRestore()
    {
        const string asm = "TryMyGames.Platform";
        var file = Il2Cpp.Class(asm, asm, "StorageFile");
        _fileIsLocked = Il2Cpp.Method(file, "get_IsLocked", 0);
        _fileFromBackup = Il2Cpp.Method(file, "get_RecoveredFromBackup", 0);
        _fileSettingsOff = Il2Cpp.FieldOffset(file, "_settings");
        _saveVersionOff = Il2Cpp.FieldOffset(Il2Cpp.Class(asm, asm, "StorageSettings"), "SaveVersion");
        _worldReadFailedOff = Il2Cpp.FieldOffset(Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "SaveService"), "_worldReadFailed");
        _menuShowButtons = Il2Cpp.Method(Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots.UI", "MenuScreen"), "TryMyGames.UI.IScreenComponent.OnRegister", 0);
    }

    private static nint SaveService() => Il2Cpp.Invoke(_gameGetSave, 0) is not 0 and var save ? save : throw new InvalidOperationException("the game has no saves now");
    private static nint WorldFile() => Il2Cpp.Invoke(_saveGetWorld, SaveService()) is not 0 and var file ? file : throw new InvalidOperationException("the game has no world file");

    /// <summary>How this game saves worlds. It reads those with a lower number too, but none with a higher one.</summary>
    internal static int SaveVersion => *(int*)(*(nint*)(WorldFile() + _fileSettingsOff) + _saveVersionOff);

    /// <summary>Every frame at the main menu: its buttons do nothing, as while the game looks for saves itself. False if the menu isn't there,
    /// or is on its way into a world.</summary>
    internal static bool HoldMenu()
    {
        if (Unity.FindAny(_menuScreenClass) is not (not 0 and var menu)) return false;
        if (menu != Il2Cpp.Target(_heldMenu))
        {
            FreeMenu();
            _heldMenu = Il2Cpp.Pin(menu);
        }
        *(byte*)(menu + _checkingSavesOff) = 1;
        return GameState() is not 0 and var state && !Il2Cpp.Flag(_stateIsTransitioning, state);
    }

    /// <summary>They work again, and are as the saves are now. That very menu, also if it doesn't show now or another scene is there:
    /// nobody else would ever do it.</summary>
    internal static bool FreeMenu()
    {
        var menu = Il2Cpp.Target(_heldMenu);
        if (menu == 0) return false;
        *(byte*)(menu + _checkingSavesOff) = 0;
        Il2Cpp.Free(_heldMenu);
        _heldMenu = 0;
        if (Unity.Alive(menu)) Il2Cpp.Invoke(_menuShowButtons, menu);
        return true;
    }

    /// <summary>The game reads the world anew, as when it starts. It does so on a thread of its own.</summary>
    internal static bool ReadWorld()
    {
        var save = SaveService();
        byte must = File.Exists(Mod.WorldSavePath) ? (byte)1 : (byte)0;
        *(byte*)(save + _worldReadFailedOff) = 1; // until it says that it could
        _worldReadMs = _worldInUseMs = NowMs;
        Il2Cpp.Invoke(_saveTryReadWorld, save, (nint)(&must));
        return true;
    }

    /// <summary>Is it still at it? It says so when it could read it. That it couldn't only shows in that the file isn't in use any more,
    /// as before it began.</summary>
    internal static bool ReadsWorld()
    {
        if (*(byte*)(SaveService() + _worldReadFailedOff) == 0) return false;
        if (Il2Cpp.Flag(_fileIsLocked, WorldFile())) _worldInUseMs = NowMs;
        return NowMs - _worldInUseMs < 3000 && NowMs - _worldReadMs < 120_000;
    }

    /// <summary>It has read this very world, and not put one of its own older states in its place.</summary>
    internal static bool HasWorld(WorldCheck.About world) => *(byte*)(SaveService() + _worldReadFailedOff) == 0 && !Il2Cpp.Flag(_fileFromBackup, WorldFile())
        && CurrentWorldSave() is not 0 and var has && RunIdOf(has) == world.Run.ToString("N") && (world.Seconds < 0 || PlaySeconds(has) == world.Seconds);
}
