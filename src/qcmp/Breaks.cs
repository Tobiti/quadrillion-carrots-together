namespace Qcmp;

/// <summary>How often a connection was away for longer than 15 seconds, for the log: so long that it was noticed, whatever timeout
/// says. Whoever says goodbye isn't away, and a host that starts again is another matter.</summary>
internal sealed class Breaks
{
    public const int LongMs = 15_000;

    private readonly Dictionary<ulong, (string who, long heardMs)> _away = []; // by person
    private long _longestMs;

    public int Count { get; private set; }

    /// <summary>Somebody is heard again that much after the last time.</summary>
    public void Heard(string who, long afterMs)
    {
        if (afterMs <= LongMs) return;
        Count++;
        _longestMs = Math.Max(_longestMs, afterMs);
        Log.Info($"net: the connection to {who} was away for {afterMs / 1000} s (more than {LongMs / 1000} s: {Count} so far in this session)");
    }

    /// <summary>Not heard for too long: given up, or its place is kept (Net.HoldMs). Who was given up comes back as a
    /// new player to Net, so it's the person that counts.</summary>
    public void GivenUp(ulong person, string who, long heardMs) => _away[person] = (who, heardMs);

    public void Back(ulong person, long nowMs)
    {
        if (_away.Remove(person, out var a)) Heard(a.who, nowMs - a.heardMs);
    }

    /// <summary>At the end of a session. host: it was away then, too.</summary>
    public void Sum(bool hostAway)
    {
        int never = _away.Count + (hostAway ? 1 : 0);
        Log.Info($"net: connections that were away for more than {LongMs / 1000} s in this session: {Count}" +
                 (Count > 0 ? $", the longest for {_longestMs / 1000} s" : "") + (never > 0 ? $"; {never} never came back" : ""));
    }
}
