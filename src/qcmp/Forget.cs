namespace Qcmp;

/// <summary>
/// What is forgotten, and when. Much is kept here from one frame to the next: which carrot is whose, whom a robot follows, what was
/// asked and not answered yet. Left over in another world or session it does harm that is rare and hard to explain. So each file has
/// a method that forgets what is its own, this table says at which moments that is, and whoever brings such a moment about only calls
/// Forget. A field that no moment clears says why at its declaration, after the word "kept:". harness/forgetcheck.py finds those that
/// have neither.
/// When another player goes, or comes back, and the session goes on, it is none of these moments: see ReleaseHeldBy and SettleLate.
/// </summary>
internal static unsafe partial class Sync
{
    [Flags]
    private enum When
    {
        /// <summary>Another world is loaded, or the same one again. Ids repeat from world to world: nothing pending may carry over.</summary>
        WorldLoads = 1,
        /// <summary>After that, once the players who were in the old world are sent away: what they have is read with the new one.</summary>
        InventoriesLoad = 2,
        /// <summary>Host: the lever planted what lay around. The world stays, but carrots followed until now may be in the ground again.</summary>
        CarrotsPlanted = 4,
        /// <summary>A client asks for the host's world.</summary>
        JoinBegins = 8,
        /// <summary>It doesn't wait for that any more.</summary>
        JoinGivenUp = 16,
        /// <summary>This player hosts or joins from now on, maybe while in a world.</summary>
        SessionStarts = 32,
        /// <summary>That is over. The player may go on in the world, also in another host's, save it, and host it next.</summary>
        SessionEnds = 64,
        /// <summary>After that, if there is a world that goes on: what the others ran or carried in it is this game's own again.</summary>
        WorldIsOurs = 128,
    }

    /// <summary>In the order in which it is done.</summary>
    private static readonly (When when, Action forget)[] Forgetting = // kept: a table
    [
        (When.SessionEnds, ForgetJoinSession),
        (When.JoinBegins | When.JoinGivenUp, ForgetJoin),
        (When.JoinBegins, ForgetAssigned),
        (When.WorldLoads | When.SessionStarts, ForgetFields),
        (When.WorldLoads | When.CarrotsPlanted, ForgetLooseCarrots), // Taken.cs, CarrotCheck.cs, Flight.cs, CarrotSales.cs, Loot.cs
        (When.WorldLoads, ForgetManagers),
        (When.WorldLoads, ForgetPropellers),
        (When.WorldLoads, ForgetLifts),
        (When.WorldLoads, ForgetBoss),
        (When.WorldLoads | When.SessionEnds, ForgetShownDrones),
        (When.WorldLoads | When.SessionEnds, ForgetDeeds),
        (When.WorldLoads | When.SessionEnds | When.CarrotsPlanted, ForgetCaught),
        (When.WorldLoads | When.SessionEnds, ForgetBeacons),
        (When.WorldLoads | When.SessionEnds, ForgetShots),
        (When.WorldLoads | When.SessionEnds, ForgetThrows),
        (When.SessionStarts | When.SessionEnds, ForgetLootSession),
        (When.SessionEnds, ForgetFlungElsewhere),
        (When.WorldLoads | When.SessionEnds, Pings.Forget),
        (When.SessionStarts, ForgetOwnShared),
        (When.SessionStarts | When.SessionEnds, ForgetContest),
        (When.SessionStarts, ForgetTally), // not when it ends: the page stays
        (When.InventoriesLoad, ForgetPlayers),
        (When.WorldIsOurs, ReleaseAll),
    ];

    private static void Forget(When now)
    {
        foreach (var (when, forget) in Forgetting)
            if ((when & now) != 0) forget();
    }
}
