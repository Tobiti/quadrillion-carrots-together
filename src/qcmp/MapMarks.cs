namespace Qcmp;

/// <summary>Marks on the game's own map, which draws one for every WorldMapMarker there is in the world.</summary>
internal static class MapMarks
{
    /// <summary>Puts a mark on the map that goes where this object goes, and is gone when that is. Pulse: with the waves the game draws
    /// around something that is new.</summary>
    public static void Put(nint gameObject, Unity.Color color, bool pulse) { }
}
