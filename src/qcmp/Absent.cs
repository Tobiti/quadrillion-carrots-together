namespace Qcmp;

/// <summary>
/// What players who aren't here have in this world (Players.cs keeps it for them). If one of them never comes back, their
/// carrots, and the keys for gates, would be missing: whoever hosts the world can take them over in the Multiplayer screen.
/// </summary>
internal static unsafe partial class Sync
{
    /// <summary>In one's own world: the players who aren't here and have something in it, and what that is.</summary>
    public static List<(string Id, string Name, string Things)> Absent()
    {
        var res = new List<(string, string, string)>();
        if (_net is { IsHost: false } || !Mod.InGameplay || _loadingDepth > 0) return res;
        if (_net != null && _net.Peers.Values.Any(p => p.Id != _net.MyId && !p.HasState)) return res; // it may be one of them who is just coming back
        var here = _net == null ? [] : _net.Peers.Values.SelectMany(p => p.PlayerId is { } own ? [own, Token(own)] : Array.Empty<string>()).ToHashSet();
        foreach (var (id, p) in _players)
        {
            if (here.Contains(id)) continue;
            (int count, string what)[] all = [(p.Carrots, Tr("Carrots")), (p.Keys, Tr("Keys")), (p.Mandragoras, Tr("Mandragoras")), (p.Ultimate, Tr("Ultimate points"))];
            var things = string.Join(", ", all.Where(t => t.count > 0).Select(t => $"{t.what}: {t.count}"));
            if (things.Length > 0) res.Add((id, Log.Private(Chat.Clean(p.Name)), things));
        }
        return res;
    }

    /// <summary>Everything a player who isn't here has goes to this game's own player. False if that can't be now.</summary>
    public static bool TakeOver(string id)
    {
        var (found, name, things) = Absent().Find(a => a.Id == id);
        if (found == null || CaptureInv() is not { } own) return false;
        var p = _players[id];
        if (!ApplyInv(own.WithAllOf(p))) return false; // more carrots than there is room for: no new ones until some are sold
        // A new one: the old one belongs to the last save of the world. With the next save this player's inventory and the empty
        // one are written together, so after a crash before that everything is as it was.
        var empty = _players[id] = new PlayerInv { Rev = p.Rev, Name = p.Name, Gifts = p.Gifts, InWorld = true };
        empty.Outrank(); // the copy on their own PC still has everything
        Log.Info($"players: took over what {name} ({id}) had: {things}");
        Chat.Notice(Trf($"You now have what {name} had: {things}."));
        return true;
    }
}
