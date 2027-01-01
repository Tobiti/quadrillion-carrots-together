using System.Collections.Concurrent;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace Qcmp;

/// <summary>
/// Version 2 of what a mod can call: the other players and messages to them, chat, emotes, keys, sounds and files. Each
/// takes the mod's own QcModApi first: in a hook, nothing else says whose call it is.
/// </summary>
internal static unsafe partial class Mods
{
    /// <summary>Between two players' copies of a mod (Ev.Mods): [from][to, or this][which mod, in SortedLoaded][data]. The host passes them on.</summary>
    private const byte Everyone = 255;
    private const int MaxMessage = 32 * 1024, PerSecond = 100, BytesPerSecond = 256 * 1024;

    /// <summary>At most so much a second; no more is said to the caller, or dropped.</summary>
    private sealed class Flow
    {
        private long _since;
        private int _count, _bytes;

        public bool Take(int bytes, int times)
        {
            long now = Environment.TickCount64;
            if (now - _since >= 1000) (_since, _count, _bytes) = (now, 0, 0);
            if (_count >= PerSecond * times || _bytes + bytes > BytesPerSecond * times) return false;
            (_count, _bytes) = (_count + 1, _bytes + bytes);
            return true;
        }
    }

    private static readonly Dictionary<nint, Zip> _apis = new(); // each mod's QcModApi -> the mod
    private static readonly Dictionary<Zip, Flow> _sent = new();
    private static readonly Dictionary<byte, Flow> _received = new();
    private static readonly HashSet<byte> _players = new();      // those the mods were told of
    private static Net? _playersOf;
    private static readonly Dictionary<(Zip, string), ContentFiles.Sound> _sounds = new();
    private static nint _language;
    private static string _languageIs = "";

    /// <summary>A mod has something to say on screen: the lines are shown without a session too.</summary>
    public static bool Notices { get; private set; }

    private static Zip Caller(nint api) => _apis.TryGetValue(api, out var z) ? z : throw new InvalidOperationException("the first argument isn't the mod's QcModApi");

    /// <summary>For a call that answers with a QCMOD_ code: no exception may cross into the mod.</summary>
    private static int Do(nint api, string what, Func<Zip, int> act)
    {
        if (Environment.CurrentManagedThreadId != _mainThread) return WrongThread;
        try { return act(Caller(api)); }
        catch (Exception e)
        {
            Log.Warn($"[{(_apis.TryGetValue(api, out var z) ? z.Name : Who)}] {what}: {e.Message}");
            return BadArgument;
        }
    }

    private static int Listen(nint api, Hear on, nint callback, int key = 0) => Do(api, on.ToString(), z =>
    {
        if (callback == 0) return BadArgument;
        _callbacks.Add(new(z.Name, on, callback, key));
        return Ok;
    });

    /// <summary>One that is added meanwhile is called from the next time on.</summary>
    private static void Each(Hear on, Func<Callback, bool> which, Action<nint> call)
    {
        var before = _current;
        for (int i = 0, n = _callbacks.Count; i < n && i < _callbacks.Count; i++)
        {
            var c = _callbacks[i];
            if (c.On != on || !which(c)) continue;
            _current = c.Who;
            call(c.Code);
        }
        _current = before;
    }

    // ---------------------------------------------------------------- the players

    /// <summary>Tells the mods who came and went. sure: this one is here, also if its name isn't known yet.</summary>
    private static void PlayersTick(byte sure = Everyone)
    {
        var net = Session.Net;
        if (!_callbacks.Exists(c => c.On == Hear.Player)) return;
        bool here = net is { Connected: true };
        foreach (var id in _players.Where(id => !here || net != _playersOf || !net!.Peers.ContainsKey(id)).ToList())
        {
            _players.Remove(id);
            Tell(id, 0);
        }
        _playersOf = net;
        if (!here) return;
        foreach (var (id, p) in net!.Peers.ToList())
            if ((p.Name.Length > 0 || id == sure) && _players.Add(id)) Tell(id, 1);

        static void Tell(byte id, int joined) => Each(Hear.Player, _ => true, f => ((delegate* unmanaged<int, int, void>)f)(id, joined));
    }

    [UnmanagedCallersOnly] private static int ApiMyId() => Session.Net is { Connected: true } net ? net.MyId : -1;

    [UnmanagedCallersOnly]
    private static int ApiPlayers(int* ids, int max)
    {
        if (Session.Net is not { Connected: true } net || Environment.CurrentManagedThreadId != _mainThread) return 0;
        int n = 0;
        foreach (var id in net.Peers.Keys)
        {
            if (ids != null && n < max) ids[n] = id;
            n++;
        }
        return n;
    }

    [UnmanagedCallersOnly]
    private static int ApiPlayerName(int id, byte* buffer, int size)
    {
        if (buffer == null || size < 1) return BadArgument;
        buffer[0] = 0;
        if (Environment.CurrentManagedThreadId != _mainThread) return WrongThread;
        if (Session.Net is not { Connected: true } net || !(id == net.MyId || net.Peers.ContainsKey((byte)id) && id is >= 0 and < 255)) return NotNow;
        Copy(id == net.MyId ? net.MyName : Emotes.Node.NameOf((byte)id), buffer, size);
        return Ok;
    }

    /// <summary>As much of a text as fits, never cut inside a letter.</summary>
    private static void Copy(string text, byte* buffer, int size)
    {
        Encoding.UTF8.GetEncoder().Convert(text, new Span<byte>(buffer, size - 1), flush: true, out _, out int used, out _);
        buffer[used] = 0;
    }

    [UnmanagedCallersOnly]
    private static int ApiPlayerPosition(int id, float* position, float* yaw)
    {
        if (position == null) return BadArgument;
        if (Environment.CurrentManagedThreadId != _mainThread) return WrongThread;
        try
        {
            if (Emotes.Place(id) is not var (at, turn)) return NotNow;
            (position[0], position[1], position[2]) = (at.X, at.Y, at.Z);
            if (yaw != null) *yaw = turn;
            return Ok;
        }
        catch (Exception e) { Log.Warn($"[{Who}] player_position: {e.Message}"); return NotNow; }
    }

    [UnmanagedCallersOnly] private static nint ApiPlayerObject(int id) => Ask("player_object", 0, () => Mod.PlayerObject(id));
    [UnmanagedCallersOnly] private static int ApiInWorld() => (int)Ask("in_world", 0, () => Mod.InGameplay ? 1 : 0);
    [UnmanagedCallersOnly] private static int ApiOnPlayer(nint api, nint callback) => Listen(api, Hear.Player, callback);

    // ---------------------------------------------------------------- messages

    [UnmanagedCallersOnly]
    private static int ApiSend(nint api, int to, byte* data, int size)
    {
        if (size is < 0 or > MaxMessage || size > 0 && data == null) return BadArgument;
        return Do(api, "send", z =>
        {
            if (Session.Net is not { Connected: true } net || to != -1 && (to is < 0 or >= Everyone || !net.Peers.ContainsKey((byte)to))) return NotNow;
            int mod = SortedLoaded.IndexOf(z);
            if (mod < 0) return NotNow; // still in its qcmod_init
            if (!_sent.TryGetValue(z, out var flow)) _sent[z] = flow = new();
            if (!flow.Take(size, 1)) return TooMuch;
            var payload = new byte[4 + size];
            (payload[0], payload[1], payload[2], payload[3]) = ((byte)Ev.Mods, net.MyId, to == -1 ? Everyone : (byte)to, (byte)mod);
            new ReadOnlySpan<byte>(data, size).CopyTo(payload.AsSpan(4));
            if (net.IsHost) PassOn(net, payload); else net.SendEvent(payload);
            return Ok;
        });
    }

    private static void PassOn(Net net, byte[] payload)
    {
        foreach (var id in net.Peers.Keys)
            if (id != payload[1] && payload[2] is var to && (to == Everyone || to == id)) net.SendEventTo(id, payload);
    }

    /// <summary>A message from another player: on the host for whom it is meant, on a client always from the host.</summary>
    public static void Receive(byte origin, byte[] payload)
    {
        if (payload.Length is < 4 or > 4 + MaxMessage || Session.Net is not { } net) return;
        if (net.IsHost)
        {
            if (!_received.TryGetValue(origin, out var flow)) _received[origin] = flow = new();
            // Twice what one mod may send in a second, as they can arrive closer together, for each mod. All at once after a break.
            if (!flow.Take(payload.Length - 4, 2 * Math.Max(1, Loaded.Count)) && !net.JustBack(origin)) return;
            payload[1] = origin; // whatever it says
            PassOn(net, payload);
            if (payload[2] is not (0 or Everyone)) return;
        }
        else if (origin != 0 || payload[1] == net.MyId || !net.Peers.ContainsKey(payload[1])) return;
        if (SortedLoaded.ElementAtOrDefault(payload[3]) is not { } mod) return;
        PlayersTick(payload[1]);
        fixed (byte* data = payload)
        {
            var from = data + 4; // also for an empty one: the array is longer
            Each(Hear.Message, c => c.Who == mod.Name, f => ((delegate* unmanaged<int, byte*, int, void>)f)(payload[1], from, payload.Length - 4));
        }
    }

    [UnmanagedCallersOnly] private static int ApiOnMessage(nint api, nint callback) => Listen(api, Hear.Message, callback);

    // ---------------------------------------------------------------- chat, emotes, keys

    /// <summary>A line of chat. True: a mod has taken it, it isn't sent or shown.</summary>
    public static bool ChatTaken(byte from, string text)
    {
        if (!_callbacks.Exists(c => c.On == Hear.Chat)) return false;
        nint utf8 = Marshal.StringToCoTaskMemUTF8(text);
        int taken = 0;
        try { Each(Hear.Chat, _ => true, f => taken |= ((delegate* unmanaged<int, nint, int>)f)(from, utf8)); }
        finally { Marshal.FreeCoTaskMem(utf8); }
        return taken != 0;
    }

    /// <summary>other: Emote.Nobody if it's done alone.</summary>
    public static void EmotePlayed(byte player, byte emote, byte other)
    {
        if (!_callbacks.Exists(c => c.On == Hear.Emote)) return;
        nint name = Marshal.StringToCoTaskMemUTF8(Emote.KeyOf(emote));
        try { Each(Hear.Emote, _ => true, f => ((delegate* unmanaged<int, nint, int, void>)f)(player, name, other == Emote.Nobody ? -1 : other)); }
        finally { Marshal.FreeCoTaskMem(name); }
    }

    private static readonly ConcurrentQueue<int> _keys = new(); // pressed; below 0: let go
    private static readonly HashSet<int> _down = new();         // of the keys mods want; the window's thread only

    /// <summary>From the game window: a key goes down (often, while it's held) or up. free: the player is walking around, not typing.</summary>
    public static void Key(int key, bool down, bool free)
    {
        if (down ? !free || !_down.Add(key) : !_down.Remove(key)) return;
        if (_keys.Count < 100) _keys.Enqueue(down ? key : -key);
    }

    private static void KeysTick()
    {
        while (_keys.TryDequeue(out int key)) Each(Hear.Key, c => c.Key == Math.Abs(key), f => ((delegate* unmanaged<int, int, void>)f)(Math.Abs(key), key > 0 ? 1 : 0));
    }

    [UnmanagedCallersOnly] private static int ApiOnChat(nint api, nint callback) => Listen(api, Hear.Chat, callback);
    [UnmanagedCallersOnly] private static int ApiOnEmote(nint api, nint callback) => Listen(api, Hear.Emote, callback);
    [UnmanagedCallersOnly] private static int ApiOnKey(nint api, int key, nint callback) => key is < 8 or > 254 ? BadArgument : Listen(api, Hear.Key, callback, key);

    [UnmanagedCallersOnly]
    private static int ApiShowText(nint api, nint text) => Do(api, "show_text", _ =>
    {
        var line = Chat.Clean(Str(text));
        if (line.Length == 0) return BadArgument;
        Notices = true;
        Chat.Notice(line);
        return Ok;
    });

    [UnmanagedCallersOnly]
    private static int ApiPlayEmote(nint api, nint name, int other) => Do(api, "play_emote", _ =>
    {
        string key = Str(name);
        byte emote = Emote.ByKey(key);
        if (emote == Emote.None && key.Length > 0) return BadArgument; // "" ends the one that goes on
        if (Session.Net is not { Connected: true } net || !Mod.InGameplay) return NotNow;
        if (emote == Emote.None || Emote.Alone(emote)) { Emotes.Node.Do(emote); return Ok; }
        if (other is < 0 or > 254 || !net.Peers.ContainsKey((byte)other)) return NotNow;
        Emotes.Node.Do(emote, (byte)other);
        return Ok;
    });

    // ---------------------------------------------------------------- the mod's own files

    /// <summary>A file of the mod's zip, unpacked in memory. Null: there is none.</summary>
    private static byte[]? FileOf(Zip z, string path)
    {
        using var s = Open(Path.Combine(_dir, z.File));
        if (Hash(s) != z.Sha) throw new InvalidOperationException($"{z.File} has changed since the mod was loaded");
        using var zip = new ZipArchive(s, ZipArchiveMode.Read);
        path = path.Replace('\\', '/');
        var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase));
        return entry == null ? null : ReadCapped(entry, MaxDll);
    }

    /// <summary>The file's size, or -1. It is only copied if there is room for all of it.</summary>
    [UnmanagedCallersOnly]
    private static int ApiReadFile(nint api, nint path, byte* buffer, int size)
    {
        int length = -1;
        Do(api, "read_file", z =>
        {
            if (FileOf(z, Str(path)) is not { } data) return NotNow;
            length = data.Length;
            if (buffer != null && size >= length) data.CopyTo(new Span<byte>(buffer, size));
            return Ok;
        });
        return length;
    }

    [UnmanagedCallersOnly]
    private static int ApiPlaySound(nint api, nint path, float volume, float* position)
    {
        Vec3? at = position == null ? null : new Vec3(position[0], position[1], position[2]);
        return Do(api, "play_sound", z =>
        {
            string file = Str(path);
            if (!(volume is >= 0 and <= 1) || at is { } p && !(float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z))) return BadArgument;
            if (!_sounds.TryGetValue((z, file), out var sound))
            {
                if (FileOf(z, file) is not { } data) throw new InvalidOperationException($"no {file} in the zip");
                _sounds[(z, file)] = sound = ContentFiles.Wav(data);
            }
            return ModSounds.Play($"{z.Name}/{file}", sound, volume, false, at, ModSounds.Code) ? Ok : NotNow;
        });
    }

    /// <summary>For the mod to keep: not used again when the language changes, so never freed.</summary>
    [UnmanagedCallersOnly]
    private static nint ApiLanguage()
    {
        if (Environment.CurrentManagedThreadId == _mainThread && (_language == 0 || _languageIs != Lang.Code))
            (_language, _languageIs) = (Marshal.StringToCoTaskMemUTF8(Lang.Code), Lang.Code);
        return _language;
    }
}
