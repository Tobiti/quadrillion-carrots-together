using System.Runtime.InteropServices;

namespace Qcmp;

/// <summary>
/// The game has one player, and its creatures and its boss look for them with Character.GetPosition. While one of them
/// thinks on the host, the answer can be where another of us stands: that is how they notice, chase and flee everybody.
/// </summary>
internal static unsafe partial class Sync
{
    /// <summary>Where the game finds the player here; null (always, outside such a step): where they really are.</summary>
    private static Vec3? PlayerSeemsAt; // kept: set within one call
    private static nint _characterPosOrig, _characterPos;
    private static int _othersFrame = -1;
    private static readonly List<(byte id, Vec3 pos)> Others = []; // kept: of this frame

    private static void InitPlayerPlace()
    {
        _characterPos = Il2Cpp.Method(Il2Cpp.Class("ECM2", "ECM2", "Character"), "get_position", 0);
        _characterPosOrig = Hooks.Install(_characterPos,
            (nint)(delegate* unmanaged<Vec3*, nint, nint, Vec3*>)&CharacterPosHook, "Character.get_position");
    }

    [UnmanagedCallersOnly]
    private static Vec3* CharacterPosHook(Vec3* ret, nint self, nint method)
    {
        if (PlayerSeemsAt is { } at) { *ret = at; return ret; } // the player is the game's only Character
        return ((delegate* unmanaged<Vec3*, nint, nint, Vec3*>)_characterPosOrig)(ret, self, method);
    }

    private static Vec3 PlayerPosition(nint player) => Il2Cpp.UnboxValue<Vec3>(Il2Cpp.Invoke(_characterPos, player));

    /// <summary>The other players walking around in this world, looked up once a frame.</summary>
    private static List<(byte id, Vec3 pos)> OtherPlayers()
    {
        int frame = Unity.FrameCount;
        if (frame == _othersFrame) return Others;
        _othersFrame = frame;
        Others.Clear();
        if (_net != null)
            foreach (var p in _net.Peers.Values)
                if (p.HasState && (p.Last.Flags & 1) != 0 && p.Id != _net.MyId) Others.Add((p.Id, p.Last.Pos));
        return Others;
    }
}
