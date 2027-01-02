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
            var (world, replaced) = (WorldCopies.WorldIn(OwnFolder), Path.Combine(WorldCopiesDir, "replaced"));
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
        var (world, replaced) = (WorldCopies.WorldIn(OwnFolder), Path.Combine(WorldCopiesDir, "replaced"));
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

/// <summary>Its page on the Play tab.</summary>
internal static unsafe partial class Menu
{
    private static Restore.Copy? _chosen;

    private static void CopiesRow(List<(string label, Action action)> items)
    {
        if (Session.AnyCopy) items.Add((Tr("Copies of your world"), () => { (_chosen, Session.TakenBack) = (null, null); _view = View.Copies; }));
    }

    private static string CopiesPage(List<(string label, Action action)> items)
    {
        if (Session.Restoring) return Tr("Your world is copied first, then the copy takes its place. This takes a moment...");
        if (Session.TakenBack is { } taken)
        {
            items.Add((Tr("Back"), Back));
            return Trf($"The copy is your world now: {Described(taken)}. Press Continue in the main menu.") + "\n" + Tr("The one you had is on the list of copies, at the top.");
        }
        Session.LookForCopies();
        if (Session.Copies is not { } found)
        {
            items.Add((Tr("Back"), Back));
            return ErrorLine + Tr("Looking at the copies...");
        }
        var yours = found.Own is { } own ? "\n" + Trf($"Yours: {Played(own.World.Seconds) + ", " + SavedAt(own.Made)}") : "";
        if (_chosen is { } copy)
        {
            items.Add((Tr("Take this copy back"), () => Session.TakeBack(copy)));
            items.Add((Tr("Back"), () => _chosen = null));
            return ErrorLine + Tr("This copy takes the place of the world you have now, with what everyone had in it then. The world you have now is copied to QCMP\\world-copies\\replaced first. Then it is on this list too, and can be taken back the same way.") +
                   yours + "\n" + Trf($"This one: {Described(copy)}") + (found.Own is { } now && now.World.Run != copy.World.Run ? "\n" + Tr("It is another world than the one you have now.") : "");
        }
        foreach (var c in found.All) items.Add((Described(c), () => _chosen = c));
        items.Add((Tr("Back"), Back));
        return ErrorLine + (found.All.Count > 0 ? Tr("The mod copies your world before friends come in, and before another one takes its place. Choose a copy to see what happens if you take it back.")
            : Tr("None of the copies can be loaded.")) + yours;
    }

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
