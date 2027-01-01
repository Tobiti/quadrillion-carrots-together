using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Fields stuck just short of complete. A field completes when every carrot was sold; in a shared game a carrot can be
/// lost on the way (a friend's robot or a friend's world was reset while it held dug carrots, before 1.0.1 robots
/// weren't shared). Then every carrot is out of the ground but the field never reaches its total. The host watches for
/// that: in a field with every carrot pulled and no progress for a while, the missing carrots that nobody has and that
/// lie nowhere count as sold, for everyone. The others are still to be sold.
/// </summary>
internal static unsafe partial class Sync
{
    /// <summary>Seconds without progress before a stuck field is settled (QCMP_FIELD_SETTLE for tests).</summary>
    public static float StuckFieldSeconds =
        float.TryParse(Environment.GetEnvironmentVariable("QCMP_FIELD_SETTLE"), out var s) && s > 0 ? s : 120f; // kept: a setting
    /// <summary>Seconds without progress before a field that lost more than a handful is settled.</summary>
    public static float BigGapSeconds =
        float.TryParse(Environment.GetEnvironmentVariable("QCMP_FIELD_SETTLE_BIG"), out var b) && b > 0 ? b : 300f; // kept: a setting
    private static float _nextFieldCheck, _nextFieldReport;
    private static readonly Dictionary<int, (int pulled, int sold, int lost, float since)> _fieldWatch = new();
    public static int FieldsSettled;
    private static nint _cargoByField, _addLooseByField;
    /// <summary>The last carrots of a field count as lost wherever they are: they can lie where nobody gets at them (in a
    /// wall, under the floor).</summary>
    private const int LastCarrots = 5;

    private static void ForgetFields() => _fieldWatch.Clear(); // nobody looks between two sessions

    private static void InitFields()
    {
        // What the game's own lever for lost carrots counts with.
        _cargoByField = Il2Cpp.Method(_worldServiceClass, "GetCarrotCargoByField", 0);
        _addLooseByField = Il2Cpp.Method(_cmbClass, "AddOutstandingFieldCounts", 1);
    }

    /// <summary>How many carrots a field may have lost and still be settled soon: a handful.</summary>
    private static int SettleLimit(int total) => Math.Max(LastCarrots, total / 200);

    /// <summary>Host: the carrots of each field (by its id) that are still to be sold: lying or flying, in boxes and robots,
    /// and with the players who are here. Who left may never come back, and can sell theirs all the same if they do.</summary>
    private static int[] CarrotsAround()
    {
        var counts = Il2Cpp.Invoke(_cargoByField, Il2Cpp.Invoke(_gameGetWorld, 0)); // a new array: robots, boxes, the host's own
        foreach (var m in Managers()) Il2Cpp.Invoke(_addLooseByField, m, counts);
        var around = Il2Cpp.IntArray(counts) ?? [];
        foreach (var p in _net!.Peers.Values)
            if (InvOf(p) is { } inv)
                for (int f = 0; f < Math.Min(around.Length, inv.ByField.Length); f++) around[f] += Math.Max(0, inv.ByField[f]);
        return around;
    }

    private static void FieldTick()
    {
        if (_net == null || !_net.IsHost) return;
        float now = Unity.RealTime;
        if (now < _nextFieldCheck) return;
        _nextFieldCheck = now + 5f;
        bool report = now >= _nextFieldReport;
        if (report) _nextFieldReport = now + 300f;
        var unfinished = new List<string>();
        int[]? around = null; // a walk over the lying carrots, and rarely needed
        foreach (var f in FindAll(_fieldClass))
        {
            int id = *(int*)(f + _fieldIdOff);
            int total = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_fieldGetTotal, f));
            int pulled = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_fieldGetPulled, f));
            int sold = *(int*)(f + _fieldTargetOff);
            int missing = total - sold;
            if (report && total > 0 && missing > 0 && pulled > 0) unfinished.Add($"{id}:{pulled}/{sold}/{total}");
            int lost = total <= 0 || pulled < total ? 0 : missing;
            if (lost > LastCarrots && id >= 0 && id < (around ??= CarrotsAround()).Length) lost -= around[id];
            if (lost <= 0)
            {
                _fieldWatch.Remove(id);
                continue;
            }
            // A few settle after StuckFieldSeconds, more (carrots a grenade blast threw into the walls or under the floor,
            // mostly underground, before 1.0.6) after BigGapSeconds. A carrot changing hands can look lost for a moment.
            if (!_fieldWatch.TryGetValue(id, out var seen) || (seen.pulled, seen.sold, seen.lost) != (pulled, sold, lost))
            {
                _fieldWatch[id] = (pulled, sold, lost, now);
                continue;
            }
            if (now - seen.since < (lost > SettleLimit(total) ? BigGapSeconds : StuckFieldSeconds)) continue;
            _fieldWatch.Remove(id);
            Log.Info($"field {id}: all {total} carrots pulled but {sold} sold for {now - seen.since:0} s: counting the {lost} lost carrot(s) as sold, {missing - lost} are still around");
            Il2Cpp.Invoke(_fieldAddCollect, f, (nint)(&lost)); // the AddCollect hook tells the others
            FieldsSettled++;
            Chat.Notice(Trf($"Carrots of a field that got lost on the way: {lost}. They count as sold, so the field can finish."));
        }
        if (unfinished.Count > 0) Log.Info($"unfinished fields (id:pulled/sold/total): {string.Join(' ', unfinished)}");
    }

    private static void WriteFieldRepair(Utf8JsonWriter w) => w.WriteNumber("fields_settled", FieldsSettled);

    /// <summary>Of each field: how many carrots are out of the ground, how many of them were sold, lie or fly around here, and
    /// are with this game's player, robots and boxes.</summary>
    private static void WriteCarrotsOut(Utf8JsonWriter w)
    {
        var counts = Il2Cpp.Invoke(_cargoByField, Il2Cpp.Invoke(_gameGetWorld, 0));
        int[] cargo = Il2Cpp.IntArray(counts) ?? [];
        foreach (var m in Managers()) Il2Cpp.Invoke(_addLooseByField, m, counts);
        int[] all = Il2Cpp.IntArray(counts) ?? [];
        w.WriteStartObject("fields");
        foreach (var f in FindAll(_fieldClass))
        {
            int id = *(int*)(f + _fieldIdOff), pulled = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_fieldGetPulled, f));
            if (id < 0 || id >= all.Length || pulled == 0 && all[id] == 0) continue;
            w.WriteStartObject(id.ToString());
            w.WriteNumber("out", pulled);
            w.WriteNumber("sold", *(int*)(f + _fieldTargetOff));
            w.WriteNumber("loose", all[id] - cargo[id]);
            w.WriteNumber("cargo", cargo[id]);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }
}
