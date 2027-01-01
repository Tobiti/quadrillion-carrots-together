using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Qcmp;

/// <summary>What a mod can call (examples/qcmod.h), and the check that everyone in a game runs the same mods.</summary>
internal static unsafe partial class Mods
{
    /// <summary>QcModApi in examples/qcmod.h. Only ever add at the end, and raise Version.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct QcModApi
    {
        public uint Size, Version;
        public nint ModDir;
        public delegate* unmanaged<nint, void> Log;
        public delegate* unmanaged<nint, nint, nint, nint> FindClass;
        public delegate* unmanaged<nint, nint, int, nint> FindMethod;
        public delegate* unmanaged<nint, nint, int> FieldOffset;
        public delegate* unmanaged<nint, nint> MethodPointer;
        public delegate* unmanaged<nint, nint, nint*, int> CreateHook;
        public delegate* unmanaged<nint, int> OnFrame;
        public delegate* unmanaged<int> IsHost, IsConnected;
        // version 2 (ModsTalk.cs)
        public nint DataDir;
        public delegate* unmanaged<int> InWorld;
        public delegate* unmanaged<nint> Language;
        public delegate* unmanaged<int> MyId;
        public delegate* unmanaged<int*, int, int> Players;
        public delegate* unmanaged<int, byte*, int, int> PlayerName;
        public delegate* unmanaged<int, float*, float*, int> PlayerPosition;
        public delegate* unmanaged<int, nint> PlayerObject;
        public delegate* unmanaged<nint, nint, int> OnPlayer;
        public delegate* unmanaged<nint, int, byte*, int, int> Send;
        public delegate* unmanaged<nint, nint, int> OnMessage;
        public delegate* unmanaged<nint, nint, int> ShowText, OnChat;
        public delegate* unmanaged<nint, nint, int, int> PlayEmote;
        public delegate* unmanaged<nint, nint, int> OnEmote;
        public delegate* unmanaged<nint, int, nint, int> OnKey;
        public delegate* unmanaged<nint, nint, byte*, int, int> ReadFile;
        public delegate* unmanaged<nint, nint, float, float*, int> PlaySound;
    }

    private const int Ok = 0, BadArgument = 1, HookTaken = 2, HookFailed = 3, WrongThread = 4, NotNow = 5, TooMuch = 6;

    private enum Hear { Frame, Player, Message, Chat, Emote, Key }
    private sealed record Callback(string Who, Hear On, nint Code, int Key = 0);

    private static int _mainThread;
    [ThreadStatic] private static string? _current; // the mod being called, for the log
    private static readonly List<Callback> _callbacks = new();
    private static readonly List<nint> _newHooks = new(); // made by the mod that is loading

    private static string Who => _current ?? "mod";

    /// <summary>The mod may keep the pointer, so this is never freed.</summary>
    private static QcModApi* NewApi(string dir, Zip mod)
    {
        // Next to the zips, so that it stays when the mod gets a new version.
        var data = Path.Combine(_dir, "data", mod.Name);
        Directory.CreateDirectory(data);
        var api = (QcModApi*)NativeMemory.Alloc((nuint)sizeof(QcModApi));
        *api = new QcModApi
        {
            Size = (uint)sizeof(QcModApi), Version = 2, ModDir = Marshal.StringToHGlobalUni(dir),
            Log = &ApiLog, FindClass = &ApiFindClass, FindMethod = &ApiFindMethod, FieldOffset = &ApiFieldOffset,
            MethodPointer = &ApiMethodPointer, CreateHook = &ApiCreateHook, OnFrame = &ApiOnFrame,
            IsHost = &ApiIsHost, IsConnected = &ApiIsConnected,
            DataDir = Marshal.StringToHGlobalUni(data), InWorld = &ApiInWorld, Language = &ApiLanguage,
            MyId = &ApiMyId, Players = &ApiPlayers, PlayerName = &ApiPlayerName, PlayerPosition = &ApiPlayerPosition, PlayerObject = &ApiPlayerObject,
            OnPlayer = &ApiOnPlayer, Send = &ApiSend, OnMessage = &ApiOnMessage, ShowText = &ApiShowText, OnChat = &ApiOnChat,
            PlayEmote = &ApiPlayEmote, OnEmote = &ApiOnEmote, OnKey = &ApiOnKey, ReadFile = &ApiReadFile, PlaySound = &ApiPlaySound,
        };
        _apis[(nint)api] = mod;
        return api;
    }

    /// <summary>Main thread, once per frame.</summary>
    public static void Tick()
    {
        if (_callbacks.Count == 0) return;
        PlayersTick();
        KeysTick();
        Each(Hear.Frame, _ => true, f => ((delegate* unmanaged<void>)f)());
    }

    private static string Str(nint utf8) => Marshal.PtrToStringUTF8(utf8) ?? "";

    /// <summary>A lookup for a mod: no exception may cross into its code.</summary>
    private static nint Ask(string what, nint failed, Func<nint> lookup)
    {
        try
        {
            if (Environment.CurrentManagedThreadId != _mainThread) throw new InvalidOperationException("not on the main thread");
            return lookup();
        }
        catch (Exception e) { Log.Warn($"[{Who}] {what}: {e.Message}"); return failed; }
    }

    private static nint NotNull(nint p) => p != 0 ? p : throw new InvalidOperationException("null pointer");

    [UnmanagedCallersOnly] private static void ApiLog(nint msg) => Log.Info($"[{Who}] {Str(msg)}");

    [UnmanagedCallersOnly]
    private static nint ApiFindClass(nint image, nint ns, nint name) =>
        Ask("find_class", 0, () => Il2Cpp.Class(Str(image), Str(ns), Str(name)));

    [UnmanagedCallersOnly]
    private static nint ApiFindMethod(nint klass, nint name, int argc) =>
        Ask("find_method", 0, () => Il2Cpp.Method(NotNull(klass), Str(name), argc));

    [UnmanagedCallersOnly]
    private static int ApiFieldOffset(nint klass, nint name) =>
        (int)Ask("field_offset", -1, () => Il2Cpp.FieldOffset(NotNull(klass), Str(name)));

    [UnmanagedCallersOnly]
    private static nint ApiMethodPointer(nint method) => Ask("method_pointer", 0, () => Il2Cpp.MethodPointer(NotNull(method)));

    [UnmanagedCallersOnly]
    private static int ApiCreateHook(nint method, nint detour, nint* original)
    {
        if (method == 0 || detour == 0 || original == null) return BadArgument;
        if (Environment.CurrentManagedThreadId != _mainThread) return WrongThread;
        try
        {
            *original = Hooks.Install(method, detour, $"a method for {Who}");
            _newHooks.Add(Il2Cpp.MethodPointer(method));
            return Ok;
        }
        catch (Exception e)
        {
            Log.Warn($"[{Who}] create_hook: {e.Message}");
            // 3 = MH_ERROR_ALREADY_CREATED: this mod, or another one, has the method already.
            return e.Message.StartsWith("MH_CreateHook") && e.Message.EndsWith(" = 3") ? HookTaken : HookFailed;
        }
    }

    [UnmanagedCallersOnly]
    private static int ApiOnFrame(nint callback)
    {
        if (callback == 0) return BadArgument;
        if (Environment.CurrentManagedThreadId != _mainThread) return WrongThread;
        _callbacks.Add(new(Who, Hear.Frame, callback));
        return Ok;
    }

    [UnmanagedCallersOnly] private static int ApiIsHost() => Session.Net is { IsHost: true } ? 1 : 0;
    [UnmanagedCallersOnly] private static int ApiIsConnected() => Session.Net is { Connected: true } ? 1 : 0;

    // ---------------------------------------------------------------- the same mods as the host

    private const int MaxVersion = 16, MaxSentName = 48, MaxListed = 64, ShaSent = 8, MaxGroup = 16;

    private static List<Zip> SortedLoaded => Loaded.OrderBy(z => z.Name, StringComparer.Ordinal).ToList();
    private static string SentName(string name) => name.Length <= MaxSentName ? name : name[..MaxSentName];

    /// <summary>32 bytes that are equal exactly when two players run the same mods (also defined for none) and this mod can do the same
    /// for both (Groups.cs).</summary>
    public static byte[] SetHash()
    {
        var ms = new MemoryStream();
        using var w = new BinaryWriter(ms); // its strings carry their length
        var mods = SortedLoaded;
        w.Write(mods.Count);
        foreach (var z in mods) { w.Write(z.Name); w.Write(z.Version); w.Write(Convert.FromHexString(z.Sha)); }
        foreach (var part in Groups.Missing) w.Write(part);
        w.Flush();
        return SHA256.HashData(ms.ToArray());
    }

    /// <summary>Host: its loaded mods, as many as fit in the rest of the datagram that w is writing, and behind them the parts of this
    /// mod that are off, if any are.</summary>
    public static void WriteHostList(BinaryWriter w)
    {
        var mods = SortedLoaded;
        var missing = Groups.Missing.ToList();
        long room = ReliableLink.MaxDatagram - w.BaseStream.Position - 3 - missing.Sum(part => 1 + part.Length) - Math.Min(1, missing.Count); // 3: the two counts
        int fit = 0;
        while (fit < Math.Min(mods.Count, MaxListed) &&
               (room -= 2 + SentName(mods[fit].Name).Length + mods[fit].Version.Length + ShaSent) >= 0) fit++;
        w.Write((byte)fit);
        w.Write((ushort)(mods.Count - fit));
        foreach (var z in mods.Take(fit))
        {
            w.Write(SentName(z.Name)); // ASCII and short, so the length is one byte
            w.Write(z.Version);
            w.Write(Convert.FromHexString(z.Sha), 0, ShaSent);
        }
        if (missing.Count == 0) return;
        w.Write((byte)missing.Count);
        foreach (var part in missing) w.Write(part);
    }

    /// <summary>Client: what the host's list (WriteHostList) says is different here, for the panel. Never throws.</summary>
    public static string ParseMismatch(BinaryReader r)
    {
        var host = new List<(string name, string version, string sha)>();
        var missingThere = new List<string>();
        int left;
        try
        {
            int count = r.ReadByte();
            left = r.ReadUInt16();
            if (count > MaxListed) throw new InvalidDataException("too many mods");
            for (int i = 0; i < count; i++)
                host.Add((ReadText(r, MaxSentName), ReadText(r, MaxVersion), Convert.ToHexStringLower(ReadExactly(r, ShaSent))));
            for (int n = r.BaseStream.Position < r.BaseStream.Length ? r.ReadByte() : 0; n > 0; n--) missingThere.Add(ReadText(r, MaxGroup));
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            Log.Warn($"mods: bad list from the host: {e.Message}");
            return Tr("Your mods don't match the host's, and its list can't be read. Ask the host which mods it uses.");
        }

        var diffs = new List<string>();
        foreach (var (name, version, sha) in host)
        {
            bool SameName(Zip z) => SentName(z.Name) == name;
            if (Loaded.Any(z => SameName(z) && z.Sha.StartsWith(sha))) continue;
            var here = _zips.Find(z => z.Problem.Length == 0 && SameName(z) && z.Sha.StartsWith(sha));
            var other = Loaded.Find(SameName) ?? _zips.Find(z => z.Problem.Length == 0 && SameName(z));
            diffs.Add($"{name} {version}: " + (
                here != null ? _failed.ContainsKey(here.Sha) ? Tr("didn't load here") : On(here) ? Tr("needs a game restart here") : Tr("turned off here")
                : other == null ? Tr("missing here")
                : other.Version != version ? Trf($"you have {other.Version}")
                : Tr("your file is different")));
        }
        // With an incomplete list, what isn't on it may still be on the host.
        if (left == 0)
            foreach (var z in Loaded)
                if (!host.Any(h => h.name == SentName(z.Name))) diffs.Add($"{SentName(z.Name)} {z.Version}: " + (On(z) ? Tr("not on the host") : Tr("turned off here, but only gone after a game restart")));

        var parts = new List<string>(); // of this mod
        if (Groups.Missing.Except(missingThere).ToList() is { Count: > 0 } notHere) parts.Add(Trf($"The host's multiplayer mod can do this, yours can't: {Groups.Names(notHere)}"));
        if (missingThere.Except(Groups.Missing).ToList() is { Count: > 0 } notThere) parts.Add(Trf($"Your multiplayer mod can do this, the host's can't: {Groups.Names(notThere)}"));
        if (parts.Count > 0) parts.Add(Tr("You and the host need the same version of the game and of the multiplayer mod."));
        if (parts.Count > 0 && diffs.Count == 0 && left == 0) return string.Join('\n', parts);

        var text = new StringBuilder(string.Concat(parts.Select(p => p + "\n"))).Append(Tr("Your mods don't match the host's."));
        foreach (var d in diffs) text.Append('\n').Append(d);
        if (left > 0) text.Append('\n').Append(Trf($"The host has {left} more mods that aren't listed here."));
        return text.Append('\n').Append(Tr("Turn on the same mods as the host in the Mods tab: you join as soon as they match.")).ToString();
    }

    private static byte[] ReadExactly(BinaryReader r, int count)
    {
        var b = r.ReadBytes(count);
        return b.Length == count ? b : throw new EndOfStreamException("cut short");
    }

    /// <summary>Text from another player: only what a mod name or version can have, so no control characters or tags.</summary>
    private static string ReadText(BinaryReader r, int max)
    {
        int length = r.ReadByte();
        if (length > max) throw new InvalidDataException("text too long");
        return new string(Encoding.ASCII.GetString(ReadExactly(r, length))
            .Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.').ToArray());
    }
}
