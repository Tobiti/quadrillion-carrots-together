using System.Text.Json;

namespace Qcmp;

/// <summary>
/// Per-player inventories. The coin wallet is shared, but carrots, keys, mandragoras and ultimate points belong to
/// each player. A joining client gets the host's World.bin, which holds the *host's* inventory, so after loading
/// it the client swaps in its own:
///   - The client has a stable player id (a GUID in its save folder) and sends it with its world request.
///   - The host keeps every client's inventory in a sidecar next to its world save,
///     Game/qcmp-players-&lt;RunId&gt;.json (RunId is the game's own id for a run, so a New Game starts clean).
///   - After the world file, the host sends the client its stored inventory (InvAssign). The client also keeps
///     its own copy (qcmp-inventory/&lt;RunId&gt;.json in its save folder), in case the host's is lost or too old:
///     if its own has the higher revision, it gets the most of both. A player new to this world starts empty.
///   - While playing, the client reports every change to the host (InvReport, not relayed to other clients).
///   - An inventory goes with one state of the world: the key is spent and the gate is open, or neither. The reports
///     come in one line with the events, so the host's copy fits its running world, and it is written together with
///     the world save. While that world runs on, the host's copy counts, not the client's newer one: the client may
///     have done things that never arrived. After a crash the host loads an older world: what a player used up since
///     then is there again, and what they picked up since then they keep (it's in the world again, too).
///   - A sale takes the carrots out of the bag half a second before it pays. Until then they are reported as still in it,
///     or they would be gone without coins if the connection broke in between.
///   - A host who lets friends go on with the world tells them all of it now and then: CarryOn.cs.
///   - Whatever else changes the inventory is reported in the packet that tells what it was for (InventoryTick). Only carrots
///     aren't, while harvesting there would be too many reports: the host makes up for those (Unreported in Taken.cs).
/// </summary>
internal static unsafe partial class Sync
{
    private sealed class PlayerInv
    {
        public long Rev;
        public string Name = "";
        public int Carrots, Mandragoras, Ultimate, Keys;
        public int[] ByField = [];
        public List<Gift> Gifts = []; // carrots on their way to or from another player (EmoteNode.cs)
        public bool InWorld; // host: reported since the world that runs here was loaded, so it fits that world
        public int LateSeen; // in a report: the last carrot too late (Taken.cs) this goes without

        public bool SameAs(PlayerInv o) => Carrots == o.Carrots && Mandragoras == o.Mandragoras && Ultimate == o.Ultimate
            && Keys == o.Keys && ByField.AsSpan().SequenceEqual(o.ByField)
            && Gifts.Count == o.Gifts.Count && Gifts.Zip(o.Gifts).All(p => p.First.SameAs(p.Second));

        /// <summary>This copy, with whatever the other has more of.</summary>
        public PlayerInv WithMoreOf(PlayerInv o) => Combine(o, Math.Max);

        /// <summary>This copy, with whatever the other has besides.</summary>
        public PlayerInv WithAllOf(PlayerInv o) => Combine(o, (a, b) => a + b);

        private PlayerInv Combine(PlayerInv o, Func<int, int, int> of)
        {
            var fields = new int[Math.Max(ByField.Length, o.ByField.Length)];
            for (int f = 0; f < fields.Length; f++) fields[f] = of(ByField.ElementAtOrDefault(f), o.ByField.ElementAtOrDefault(f));
            return new PlayerInv
            {
                Rev = Math.Max(Rev, o.Rev), Name = Name, ByField = fields, Gifts = Gifts, InWorld = InWorld,
                Carrots = fields.Sum() + of(Carrots - ByField.Sum(), o.Carrots - o.ByField.Sum()), // and those of no field
                Mandragoras = of(Mandragoras, o.Mandragoras), Ultimate = of(Ultimate, o.Ultimate), Keys = of(Keys, o.Keys),
            };
        }

        /// <summary>Takes one carrot of this field out (-1: of none). False if there is none.</summary>
        public bool TakeOut(int field)
        {
            if (field < 0 ? Carrots <= ByField.Sum() : ByField.ElementAtOrDefault(field) <= 0) return false;
            if (field >= 0) ByField[field]--;
            Carrots--;
            return true;
        }

        /// <summary>Puts one carrot of this field in (-1: of none). False if there is no such field.</summary>
        public bool PutIn(int field)
        {
            if (field >= ByField.Length) return false;
            if (field >= 0) ByField[field]++;
            Carrots++;
            return true;
        }

        /// <summary>Makes this copy newer than the player's own. That one counts up by one per change from the last one it was
        /// given: the time in ms is always ahead of that.</summary>
        public void Outrank() => Rev = Math.Max(Rev + 1, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        public void Write(BinaryWriter w)
        {
            w.Write(Rev); w.Write(Name); w.Write(Carrots); w.Write(Mandragoras); w.Write(Ultimate); w.Write(Keys);
            w.Write(ByField.Length);
            foreach (var v in ByField) w.Write(v);
            w.Write((byte)Gifts.Count);
            foreach (var g in Gifts) g.Write(w);
            w.Write(LateSeen);
        }

        public static PlayerInv Read(BinaryReader r)
        {
            var p = new PlayerInv { Rev = r.ReadInt64(), Name = r.ReadString(), Carrots = r.ReadInt32(), Mandragoras = r.ReadInt32(),
                Ultimate = r.ReadInt32(), Keys = r.ReadInt32() };
            int fields = r.ReadInt32();
            if (fields < 0 || fields > (r.BaseStream.Length - r.BaseStream.Position) / 4) throw new InvalidDataException($"inventory with {fields} fields");
            p.ByField = new int[fields];
            for (int i = 0; i < p.ByField.Length; i++) p.ByField[i] = r.ReadInt32();
            for (int n = r.ReadByte(); n > 0; n--) p.Gifts.Add(Gift.Read(r));
            p.LateSeen = r.ReadInt32();
            return p;
        }

        /// <summary>From another PC, for a file of this one: numbers that an inventory can have.</summary>
        public bool IsPossible => Rev is >= 0 and < long.MaxValue / 2 && ByField.Length <= 1000 && Gifts.Count <= Gift.MaxOpen
            && ByField.Append(Carrots).Append(Mandragoras).Append(Ultimate).Append(Keys).All(n => n is >= 0 and <= 1_000_000_000);

        public void WriteJson(Utf8JsonWriter w)
        {
            w.WriteNumber("rev", Rev);
            w.WriteString("name", Name);
            w.WriteNumber("carrots", Carrots);
            w.WriteNumber("keys", Keys);
            w.WriteNumber("mandragoras", Mandragoras);
            w.WriteNumber("ultimate_points", Ultimate);
            w.WriteStartArray("carrots_by_field");
            foreach (var v in ByField) w.WriteNumberValue(v);
            w.WriteEndArray();
            WriteGifts(w, "gifts", Gifts);
        }

        public static PlayerInv FromJson(JsonElement e)
        {
            int Int(string k) => e.TryGetProperty(k, out var v) ? v.GetInt32() : 0;
            return new PlayerInv
            {
                Rev = e.TryGetProperty("rev", out var rev) ? rev.GetInt64() : 0,
                Name = e.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                Carrots = Int("carrots"), Keys = Int("keys"), Mandragoras = Int("mandragoras"), Ultimate = Int("ultimate_points"),
                ByField = e.TryGetProperty("carrots_by_field", out var bf) ? bf.EnumerateArray().Select(x => x.GetInt32()).ToArray() : [],
                Gifts = Gift.ListFrom(e, "gifts"),
            };
        }
    }

    private static nint _invCapture, _invRestore, _worldSaveClass;
    private static int _isCarrotsOff, _isByFieldOff, _isMandragorasOff, _isUltimateOff, _isKeysOff, _isMoneyOff, _runIdOff, _statisticsOff, _playSecondsOff;

    // host
    private static string _runId = "";                                           // kept: every world that is loaded or saved says it
    private static readonly Dictionary<string, PlayerInv> _players = new();      // player id -> inventory
    private static string _playersRunId = "";                                    // the run _players and the gifts belong to; "" until they are read
    private static readonly List<Saved> _saves = [];                             // what went with the last world saves, newest first
    private static double _loadedAt = -1;                                        // Saved.At of the save this world was loaded from
    private static byte[]? _playersFile;                                         // what PlayersPath has in it, null if there is none

    public static long InvReportsStored;

    // client
    private static string? _playerId; // kept: it's this player's for good
    private static string _assignedRunId = ""; // kept: says nothing without _assigned
    private static PlayerInv? _assignedInv;   // the host's stored copy (null: none). kept: says nothing without _assigned
    private static bool _assigned, _invApplied;
    private static PlayerInv? _lastSent; // kept: with every inventory that is applied it is none again
    private static long _invRev, _nextInvCheckMs; // kept: the first is set with every inventory that is applied
    public static string InvSource = "none";  // where the client's inventory came from: local | host | both | fresh. kept: for the tests
    /// <summary>Tests only (control "tune": hold_reports): as if the connection broke just before each report.</summary>
    public static bool HoldReports; // kept: a setting of the tests

    private static void InitPlayers()
    {
        const string asm = "Assembly-CSharp", ns = "QuadrillionCarrots";
        _invCapture = Il2Cpp.Method(_inventoryClass, "Capture", 0);
        _invRestore = Il2Cpp.Method(_inventoryClass, "Restore", 1);
        var isave = Il2Cpp.Class(asm, ns, "InventorySave");
        _isCarrotsOff = Il2Cpp.FieldOffset(isave, "Carrots");
        _isByFieldOff = Il2Cpp.FieldOffset(isave, "CarrotsByField");
        _isMandragorasOff = Il2Cpp.FieldOffset(isave, "Mandragoras");
        _isUltimateOff = Il2Cpp.FieldOffset(isave, "UltimatePoints");
        _isKeysOff = Il2Cpp.FieldOffset(isave, "Keys");
        _isMoneyOff = Il2Cpp.FieldOffset(isave, "Money");
        _wsSalesOff = Il2Cpp.TableField<nint, nint>(_worldServiceClass, "_pendingSales");
        _wsFieldsOff = Il2Cpp.ListField(_worldServiceClass, "<Fields>k__BackingField");
        var sale = Il2Cpp.Class(asm, ns, "PendingSaleSave");
        _saleAmountOff = Il2Cpp.FieldOffset(sale, "Amount");
        _saleFieldsOff = Il2Cpp.TableField<nint, int>(sale, "Fields");
        _worldSaveClass = Il2Cpp.Class(asm, ns, "WorldSave");
        _runIdOff = Il2Cpp.FieldOffset(_worldSaveClass, "RunId");
        _statisticsOff = Il2Cpp.FieldOffset(_worldSaveClass, "Statistics");
        _playSecondsOff = Il2Cpp.FieldOffset(Il2Cpp.Class(asm, ns, "StatisticsSave"), "TotalPlaySeconds");
    }

    // ---------------------------------------------------------------- game inventory <-> PlayerInv

    private static PlayerInv? CaptureInv()
    {
        var inv = Inventory();
        if (inv == 0) return null;
        var s = Il2Cpp.Invoke(_invCapture, inv);
        if (s == 0) return null;
        return new PlayerInv
        {
            Carrots = *(int*)(s + _isCarrotsOff), Mandragoras = *(int*)(s + _isMandragorasOff),
            Ultimate = *(int*)(s + _isUltimateOff), Keys = *(int*)(s + _isKeysOff),
            ByField = Il2Cpp.IntArray(*(nint*)(s + _isByFieldOff)) ?? [],
            Gifts = _net is { IsHost: false } ? [.. Emotes.Node.Gifts] : [], // the host's own are in Saved.Gifts
        };
    }

    private static int _wsSalesOff, _wsFieldsOff, _saleAmountOff, _saleFieldsOff;

    /// <summary>The fields in the order of ByField.</summary>
    private static List<nint> WorldFields(nint world) => Il2Cpp.ListItems(*(nint*)(world + _wsFieldsOff));

    /// <summary>This player's inventory as the others are told it: with the carrots that are being sold but not paid yet, and with what
    /// their drones have collected and not put down yet.</summary>
    private static PlayerInv? CaptureWithSales()
    {
        var p = CaptureInv();
        if (p != null && CargoOfDrones() is { } cargo) p = p.WithAllOf(cargo);
        var world = Il2Cpp.Invoke(_gameGetWorld, 0);
        if (p == null || world == 0 || DictEntries(*(nint*)(world + _wsSalesOff)) is not { Count: > 0 } sales) return p;
        var fields = WorldFields(world).Select(SaveId).ToList();
        var selling = new PlayerInv { ByField = new int[fields.Count] };
        foreach (var (_, sale) in sales)
        {
            selling.Carrots += *(int*)(sale + _saleAmountOff);
            foreach (ref readonly var e in Il2Cpp.Table<nint, int>(*(nint*)(sale + _saleFieldsOff)))
                if (e.Used && fields.IndexOf(Il2Cpp.ReadString(e.Key) ?? "") is >= 0 and var f) selling.ByField[f] += e.Value;
        }
        return p.WithAllOf(selling);
    }

    /// <summary>Puts this player's own stuff into the game's inventory, keeping the shared wallet as it is.</summary>
    private static bool ApplyInv(PlayerInv p)
    {
        var inv = Inventory();
        if (inv == 0) return false;
        var s = Il2Cpp.Invoke(_invCapture, inv); // current values, including Money and the field count
        var cur = Il2Cpp.IntArray(*(nint*)(s + _isByFieldOff)) ?? [];
        var byField = new int[Math.Max(cur.Length, p.ByField.Length)];
        p.ByField.CopyTo(byField, 0);
        *(int*)(s + _isCarrotsOff) = p.Carrots;
        *(int*)(s + _isMandragorasOff) = p.Mandragoras;
        *(int*)(s + _isUltimateOff) = p.Ultimate;
        *(int*)(s + _isKeysOff) = p.Keys;
        Il2Cpp.SetRef(s, _isByFieldOff, Il2Cpp.NewIntArray(byField));
        var was = _applyingRemote;
        _applyingRemote = true; // Restore must not look like local coin activity
        try { Il2Cpp.Invoke(_invRestore, inv, s); }
        finally { _applyingRemote = was; }
        return true;
    }

    // ---------------------------------------------------------------- run id (both sides)

    /// <summary>How long a saved world has been played: tells the saves of a run apart.</summary>
    private static double PlaySeconds(nint worldSave)
    {
        var stats = worldSave == 0 ? 0 : *(nint*)(worldSave + _statisticsOff);
        return stats == 0 ? -1 : *(double*)(stats + _playSecondsOff);
    }

    /// <summary>What the others had in the last world doesn't go with the next one, also when it's the same run: they may have
    /// played on after it was saved. Not when the session ends: a host who plays on saves it with the world.</summary>
    private static void ForgetPlayers()
    {
        _playersRunId = "";
        _players.Clear();
        _saves.Clear();
        _playersFile = null;
        _loadedAt = -1;
        WorldOf = "";
        WorldCopies.Newest = null;
    }

    private static void ForgetAssigned() => _assigned = _invApplied = false;

    /// <summary>A world is being loaded.</summary>
    private static void OnWorldLoading(nint worldSave)
    {
        Forget(When.InventoriesLoad);
        _loadedAt = PlaySeconds(worldSave);
        WorldCopies.Want();
        if (worldSave == 0) return; // a new world: which one is known once it is saved
        _runId = RunIdOf(worldSave);
        if (_net is not { IsHost: false }) LoadPlayers();
        NoteNewest(_loadedAt);
    }

    /// <summary>For the copy of the world, which is made on another thread.</summary>
    private static void NoteNewest(double at) => WorldCopies.Newest = new(Guid.Parse(_runId), at, _playersFile);

    private static string RunIdOf(nint worldSave) => new Guid(new ReadOnlySpan<byte>((void*)(worldSave + _runIdOff), 16)).ToString("N");

    /// <summary>Called for every world capture (save). Remembers the run id and, on the host, keeps what the others have
    /// together with the save.</summary>
    private static void OnWorldCaptured(nint worldSave)
    {
        if (worldSave == 0) return;
        var id = RunIdOf(worldSave);
        if (id != _runId) Log.Info($"players: world run id {id}");
        _runId = id;
        // While playing alone too: what the others have goes with this save as well. A client has that only to go on hosting (CarryOn.cs).
        if (_net is { IsHost: false } && WorldOf.Length == 0) return;
        if (_playersRunId != id) LoadPlayers();
        _saves.Insert(0, new Saved
        {
            At = PlaySeconds(worldSave), Players = new(_players), Gifts = [.. Emotes.Node.Gifts],
            Deals = Emotes.Node.Deals.Select(d => d.Copy()).ToList(),
        });
        if (_saves.Count > KeptSaves) _saves.RemoveAt(KeptSaves);
        SavePlayers();
        NoteNewest(_saves[0].At);
    }

    // ---------------------------------------------------------------- host

    private static string PlayersPath => WorldCopies.PlayersBeside(Mod.WorldSavePath, _runId);

    /// <summary>The sidecar is written when the world is captured, the world itself a little later: if the game goes down in
    /// between, or that write fails, it's the save before that is loaded again.</summary>
    private const int KeptSaves = 3;

    /// <summary>What goes with one save of the world: the others' inventories, and the gifts on their way. OldFiles turns the files
    /// of older versions into this form.</summary>
    private sealed class Saved
    {
        public double At; // PlaySeconds of that save
        public Dictionary<string, PlayerInv> Players = new();
        public List<Gift> Gifts = []; // the host's own
        public List<Deal> Deals = [];

        public void WriteJson(Utf8JsonWriter w)
        {
            w.WriteStartObject();
            w.WriteNumber("play_seconds", At);
            w.WriteStartObject("players");
            foreach (var (id, p) in Players)
            {
                w.WriteStartObject(id);
                p.WriteJson(w);
                w.WriteEndObject();
            }
            w.WriteEndObject();
            WriteGifts(w, "host_gifts", Gifts);
            if (Deals.Count > 0)
            {
                w.WriteStartArray("deals");
                foreach (var d in Deals) d.WriteJson(w);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }

        public static Saved FromJson(JsonElement e)
        {
            var s = new Saved { At = e.GetProperty("play_seconds").GetDouble(), Gifts = Gift.ListFrom(e, "host_gifts") };
            foreach (var p in e.GetProperty("players").EnumerateObject()) s.Players[p.Name] = PlayerInv.FromJson(p.Value);
            if (e.TryGetProperty("deals", out var deals)) s.Deals = deals.EnumerateArray().Select(Deal.FromJson).ToList();
            return s;
        }
    }

    private static void LoadPlayers()
    {
        // Reports that came in before we knew the run. Those of another run stay out of this one.
        var pending = _playersRunId.Length == 0 ? new Dictionary<string, PlayerInv>(_players) : new();
        _playersRunId = _runId;
        _players.Clear();
        _saves.Clear();
        _playersFile = null;
        WorldOf = "";
        Emotes.Node.Gifts = [];
        Emotes.Node.Deals = [];
        try
        {
            if (File.Exists(PlayersPath))
            {
                _playersFile = OldFiles.Players(PlayersPath, _loadedAt);
                using var doc = JsonDocument.Parse(_playersFile);
                if (doc.RootElement.TryGetProperty("world_of", out var of)) WorldOf = Log.Private(of.GetString() ?? "");
                var all = doc.RootElement.GetProperty("saves").EnumerateArray().Select(Saved.FromJson).ToList();
                var fits = all.Find(s => s.At == _loadedAt);
                var use = fits ?? all[0]; // a backup was put back, or the world went on without the mod: the last that is known
                foreach (var (id, p) in use.Players) _players[id] = p;
                Emotes.Node.Gifts = [.. use.Gifts];
                Emotes.Node.Deals = use.Deals.Select(d => d.Copy()).ToList();
                if (fits != null) _saves.Add(fits);
                Log.Info($"players: loaded {_players.Count} inventories from {PlayersPath}, " + (fits != null ? "saved with this world" : "not saved with this world"));
            }
        }
        catch (Exception e)
        {
            Log.Error("players: reading " + PlayersPath, e);
            try { File.Copy(PlayersPath, PlayersPath + ".bad", overwrite: true); } catch (IOException) { } // the next save writes over it
        }
        foreach (var (k, v) in pending)
            if (!_players.TryGetValue(k, out var old) || v.Rev >= old.Rev) _players[k] = v;
    }

    /// <summary>Only ever what goes with a saved world. Newer reports wait for the next save: without it, they would come
    /// back in a world where none of it happened.</summary>
    private static void SavePlayers()
    {
        if (_saves[0] is { Players.Count: 0, Gifts.Count: 0, Deals.Count: 0 } && WorldOf.Length == 0 && !File.Exists(PlayersPath)) return; // nobody else was ever here
        try
        {
            var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("run_id", _runId);
                if (WorldOf.Length > 0) w.WriteString("world_of", WorldOf);
                w.WriteStartArray("saves"); // newest first
                foreach (var s in _saves) s.WriteJson(w);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            _playersFile = ms.ToArray();
            var tmp = PlayersPath + ".tmp";
            File.WriteAllBytes(tmp, _playersFile);
            File.Move(tmp, PlayersPath, overwrite: true);
        }
        catch (Exception e) { Log.Error("players: writing " + PlayersPath, e); }
    }

    private static void WriteGifts(Utf8JsonWriter w, string key, List<Gift> gifts)
    {
        if (gifts.Count == 0) return;
        w.WriteStartArray(key);
        foreach (var g in gifts) g.WriteJson(w);
        w.WriteEndArray();
    }

    /// <summary>Host: what this player has, as far as it was told.</summary>
    private static PlayerInv? InvOf(Peer peer) => peer.PlayerId is { } id ? _players.GetValueOrDefault(id) : null;

    /// <summary>Host: after a client's world went out, tell it which run this is and what it owned here.</summary>
    private static void SendInventoryAssignment(Peer peer)
    {
        if (peer.PlayerId is { } id) { KnowAgain(id); TakeTold(); SettleLate(id); }
        peer.Shared.Clear(); // it forgets what the others had in the last world
        var stored = InvOf(peer);
        // This world only went on since the player's last report: that's what they get. If the world was loaded since then,
        // the client's own copy may be newer than the world: it decides, by the higher revision.
        if (stored is { InWorld: true }) stored.Outrank();
        _net!.SendEventTo(peer.Id, Packet(Ev.InvAssign, w =>
        {
            w.Write(_runId);
            w.Write(stored != null);
            stored?.Write(w);
        }));
        Log.Info($"players: assigned {(stored == null ? "a fresh inventory" : $"stored inventory rev {stored.Rev}{(stored.InWorld ? "" : ", or its own if that is newer")}")} to player {peer.Id} ({peer.PlayerId ?? "no id"})");
    }

    private static void ApplyInventoryEvent(byte origin, Ev kind, BinaryReader r)
    {
        switch (kind)
        {
            case Ev.InvReport: OnInvReport(origin, r); break;
            case Ev.InvAssign: OnInvAssign(r); break;
            case Ev.InvShare: OnInvShare(r); break; // CarryOn.cs
        }
    }

    private static void OnInvReport(byte origin, BinaryReader r)
    {
        if (!_net!.Peers.TryGetValue(origin, out var peer) || peer.PlayerId is not { } pid) return;
        var inv = PlayerInv.Read(r);
        if (_players.TryGetValue(pid, out var old) && old.Rev > inv.Rev) return;
        if (old?.Keys != inv.Keys) _nextShareMs = 0; // a gate is open, or a chest: with the key as it was before, one of them would count twice
        TakeTold(); // whose its carrots are came before it
        Unreported.RemoveAll(u => u.player == pid);
        TakeOutLate(pid, inv);
        inv.InWorld = true;
        _players[pid] = inv;
        InvReportsStored++;
        if (old is { InWorld: true } || _saves.Count == 0) return;
        // The first one says what the player came with, before doing anything here: that goes with the saves so far, too.
        foreach (var s in _saves) s.Players[pid] = inv;
        SavePlayers();
        NoteNewest(_saves[0].At);
    }

    // ---------------------------------------------------------------- client

    private static string PlayerId
    {
        get
        {
            if (_playerId != null) return _playerId;
            var dir = Mod.PlayerDataDir;
            var path = Path.Combine(dir, "qcmp-player-id.txt");
            try
            {
                if (File.Exists(path)) _playerId = File.ReadAllText(path).Trim();
                if (string.IsNullOrEmpty(_playerId))
                {
                    _playerId = Guid.NewGuid().ToString("N");
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(path, _playerId);
                }
            }
            catch (Exception e) { Log.Error("players: player id file", e); _playerId ??= Guid.NewGuid().ToString("N"); }
            return _playerId;
        }
    }

    private static string LocalInvPath(string runId) =>
        Path.Combine(Mod.PlayerDataDir, "qcmp-inventory", runId + ".json");

    private static PlayerInv? LoadLocalInv(string runId)
    {
        WriteLocalInv();
        try
        {
            var path = LocalInvPath(runId);
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return PlayerInv.FromJson(doc.RootElement);
        }
        catch (Exception e) { Log.Error("players: reading the local inventory", e); return null; }
    }

    private sealed record LocalInv(string Path, byte[] Json);
    private static LocalInv? _unwrittenInv; // the newest copy. kept: until it's on disk, whatever happens
    private static readonly object _localInvGate = new();

    /// <summary>The file is written on another thread, at once: a write takes 1 to 20 ms, and while harvesting there are
    /// four a second.</summary>
    private static void SaveLocalInv(PlayerInv p)
    {
        var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("run_id", _assignedRunId);
            p.WriteJson(w);
            w.WriteEndObject();
        }
        // One still waiting has its writer on the way, who takes the newest.
        if (Interlocked.Exchange(ref _unwrittenInv, new(LocalInvPath(_assignedRunId), ms.ToArray())) == null)
            ThreadPool.QueueUserWorkItem(_ => WriteLocalInv());
    }

    /// <summary>Any thread: when it returns, the newest copy is on disk. On a slow disk the ones in between are left out.</summary>
    private static void WriteLocalInv()
    {
        lock (_localInvGate)
        {
            if (Interlocked.Exchange(ref _unwrittenInv, null) is not { } inv) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(inv.Path)!);
                File.WriteAllBytes(inv.Path + ".tmp", inv.Json);
                File.Move(inv.Path + ".tmp", inv.Path, overwrite: true);
            }
            catch (Exception e) { Log.Error("players: writing the local inventory", e); }
        }
    }

    private static void OnInvAssign(BinaryReader r)
    {
        if (_net is not { IsHost: false } || _join != JoinState.Loading) return; // else it's for a world we didn't take
        var runId = r.ReadString();
        // It becomes a file name here, and it comes from another PC.
        if (runId.Length > 64 || !runId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            Log.Warn("players: the host sent an unusable run id; ignoring its inventory assignment");
            return;
        }
        _assignedRunId = runId;
        _assignedInv = r.ReadBoolean() ? PlayerInv.Read(r) : null;
        _assigned = true;
        _invApplied = false;
        Log.Info($"players: host assigned run {_assignedRunId}, stored inventory {(_assignedInv == null ? "none" : "rev " + _assignedInv.Rev)}");
    }

    /// <summary>Client, once the host's world is loaded: replace the host's inventory with this player's own.</summary>
    private static void ApplyAssignedInventory()
    {
        if (!_assigned) { Log.Warn("players: the host sent no inventory assignment; keeping the world's inventory"); return; }
        var local = _assignedRunId.Length > 0 ? LoadLocalInv(_assignedRunId) : null;
        PlayerInv chosen;
        if (_assignedInv == null) (chosen, InvSource) = local != null ? (local, "local") : (new PlayerInv(), "fresh");
        else if (local == null || local.Rev <= _assignedInv.Rev) (chosen, InvSource) = (_assignedInv, "host");
        // The host loaded an older world: what this player used up since then is there again (a key, and its gate is closed),
        // and what they picked up since then stays theirs. Gifts are as in that world.
        else (chosen, InvSource) = (_assignedInv.WithMoreOf(local), "both");
        if (!ApplyInv(chosen)) { Log.Warn("players: no inventory to apply to"); return; }
        Emotes.Node.Gifts = [.. chosen.Gifts];
        _invRev = chosen.Rev;
        _lastSent = null;
        _invApplied = true;
        _nextInvCheckMs = 0;
        Log.Info($"players: inventory from {InvSource} (rev {chosen.Rev}): carrots={chosen.Carrots} keys={chosen.Keys} " +
                 $"mandragoras={chosen.Mandragoras} ultimate={chosen.Ultimate}");
    }

    /// <summary>Client: report inventory changes to the host and keep the local copy up to date. Once per frame, before anything goes
    /// out: with what the last frame told it makes one packet, and the host gets both or neither.</summary>
    public static void InventoryTick(bool inGameplay)
    {
        ShareInventories();
        // Cut off, this world will be replaced by the host's: what happens to the inventory meanwhile doesn't count either.
        if (_net is not { IsHost: false, Connected: true } || !InHostsWorld || _resync) return;
        if (!_invApplied || !inGameplay || HoldReports || NowMs < _nextInvCheckMs) return;
        _nextInvCheckMs = NowMs + 250;
        if (WorldBusy()) return;
        if (!_tookSinceReport && _lastSent != null && (CaptureWithSales() is not { } cur || cur.SameAs(_lastSent))) return;
        StoreInventory();
    }

    /// <summary>What changes an inventory by more than a carrot, or moves it all into a box.</summary>
    private static bool ChangesInventory(Ev kind) => kind is Ev.MandraCaught or Ev.BoxSpawn
        || Messages.Of(kind).Twice is Twice.PaysKey or Twice.GetsKey or Twice.PaysMandragora or Twice.PaysUltimate;

    private static void StoreInventory()
    {
        // The host hears what was taken before it hears that it is in the bag: what it refuses never stays in the bag it stores.
        TellTakenNow();
        if (Loot.Count > 0) LootLook();
        if (CaptureWithSales() is not { } cur) return;
        cur.LateSeen = _lateSeen;
        cur.Rev = ++_invRev;
        cur.Name = Mod.PlayerName;
        _lastSent = cur;
        _tookSinceReport = false;
        SaveLocalInv(cur);
        if (_net is { Connected: true })
            _net.SendEvent(Packet(Ev.InvReport, cur.Write));
    }

    // ---------------------------------------------------------------- giving carrots (EmoteNode.cs)

    private static nint _invCollectCarrot, _invRemoveCarrots, _invCanCollect;

    /// <summary>This player's own inventory is in the game, and it's known which gifts go with it.</summary>
    public static bool InventoryReady() => _net != null && (_net.IsHost ? _playersRunId.Length > 0 : _invApplied && _join == JoinState.Idle && !_resync) && Mod.InGameplay
        && _loadingDepth == 0 && !WorldBusy() && Inventory() != 0;

    public static string PlayerKey => _net!.IsHost ? "" : PlayerId;

    /// <summary>Client: the inventory and its gifts, to this player's file and to the host. The host's own goes into
    /// its world save (OnWorldCaptured).</summary>
    public static void CommitInventory()
    {
        if (_net is not { IsHost: false }) return;
        StoreInventory();
        WriteLocalInv(); // on disk before the others hear of the gift
    }

    public static bool HasRoom()
    {
        if (_invCanCollect == 0) _invCanCollect = Il2Cpp.Method(_inventoryClass, "CanCollectCarrots", 1);
        int one = 1;
        return Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_invCanCollect, Inventory(), (nint)(&one))) != 0;
    }

    /// <summary>Takes up to n carrots out, the way the game does: the field of each. What counts is what the inventory
    /// says afterwards; if that isn't exactly n fewer, everything is put back and none are taken.</summary>
    public static int[] TakeCarrots(int n)
    {
        if (CaptureInv() is not { } before) return [];
        n = Math.Min(n, before.Carrots);
        if (n <= 0) return [];
        if (_invRemoveCarrots == 0) _invRemoveCarrots = Il2Cpp.Method(_inventoryClass, "RemoveCarrots", 2);
        var fields = new List<int>();
        try
        {
            nint byField = 0;
            Il2Cpp.Invoke(_invRemoveCarrots, Inventory(), (nint)(&n), (nint)(&byField));
            var after = CaptureInv()!;
            for (int f = 0; f < before.ByField.Length; f++)
                for (int k = after.ByField[f]; k < before.ByField[f]; k++) fields.Add(f);
            if (fields.Count == n && after.Carrots == before.Carrots - n) return fields.ToArray();
            Log.Warn($"gifts: taking {n} of {before.Carrots} carrots left {after.Carrots} and took {fields.Count} by field: put back");
        }
        catch (Exception e) { Log.Error("gifts: taking carrots", e); }
        ApplyInv(before);
        return [];
    }

    /// <summary>Puts carrots in one by one while there is room: how many went in. Checked like TakeCarrots.</summary>
    public static int PutCarrots(int[] fields)
    {
        if (CaptureInv() is not { } before) return 0;
        if (_invCollectCarrot == 0) _invCollectCarrot = Il2Cpp.Method(_inventoryClass, "CollectCarrot", 1);
        var want = CaptureInv()!;
        int n = 0;
        try
        {
            foreach (int f in fields)
            {
                if (f >= want.ByField.Length || !HasRoom()) break;
                int field = f;
                n++;
                want.Carrots++;
                want.ByField[f]++;
                Il2Cpp.Invoke(_invCollectCarrot, Inventory(), (nint)(&field));
            }
        }
        catch (Exception e) { Log.Error("gifts: putting carrots in", e); }
        if (n == 0 || Has(want)) return n;
        Log.Warn($"gifts: the inventory isn't as expected after {n} carrots: set to {want.Carrots}");
        ApplyInv(want);
        if (Has(want)) return n;
        ApplyInv(before);
        return 0;

        static bool Has(PlayerInv p) => CaptureInv() is { } now && now.Carrots == p.Carrots && now.ByField.AsSpan().SequenceEqual(p.ByField);
    }

    /// <summary>A gift that didn't happen after all: takes these out again, or others if they're gone. Returns those there was no carrot for.</summary>
    public static int[] UndoCarrots(int[] fields)
    {
        if (CaptureInv() is not { Carrots: > 0 } p) return fields;
        int n = 0;
        foreach (int wanted in fields)
        {
            if (!p.TakeOut(wanted) && !(Array.FindIndex(p.ByField, c => c > 0) is >= 0 and var other && p.TakeOut(other))) break;
            n++;
        }
        if (n > 0) ApplyInv(p);
        return fields[n..];
    }

    // ---------------------------------------------------------------- control port

    private static void WriteInventory(Utf8JsonWriter w)
    {
        w.WriteStartObject("inventory");
        var cur = CaptureInv();
        if (cur != null) cur.WriteJson(w);
        w.WriteString("run_id", _net?.IsHost == true ? _runId : _assignedRunId);
        if (_net is { IsHost: false })
        {
            w.WriteString("player_id", PlayerId);
            w.WriteString("source", InvSource);
            w.WriteNumber("local_rev", _invRev);
            w.WriteNumber("selling", (CaptureWithSales()?.Carrots ?? 0) - (cur?.Carrots ?? 0));
        }
        w.WriteEndObject();
    }

    private static bool? HandlePlayersCommand(string cmd, JsonElement req, Utf8JsonWriter w)
    {
        switch (cmd)
        {
            case "inventory":
                WriteInventory(w);
                return true;
            case "players":
            {
                // Host: the stored inventories of every client of this run.
                w.WriteString("run_id", _runId);
                w.WriteString("path", _runId.Length > 0 ? PlayersPath : "");
                w.WriteNumber("reports_stored", InvReportsStored);
                w.WriteStartObject("players");
                foreach (var (id, p) in _players) { w.WriteStartObject(id); p.WriteJson(w); w.WriteEndObject(); }
                w.WriteEndObject();
                return true;
            }
            case "take_over":
            {
                // What the players who aren't here have goes to this game's player, as with the buttons of the Multiplayer screen.
                w.WriteStartArray("things");
                foreach (var (id, name, things) in Absent())
                    if (TakeOver(id)) w.WriteStringValue($"{name}: {things}");
                w.WriteEndArray();
                return true;
            }
            case "collect":
            {
                // Test helper: {"cmd":"collect","field":35,"amount":4}: the game's own Inventory.CollectCarrot.
                var inv = Inventory();
                if (inv == 0) { w.WriteString("error", "no inventory"); return false; }
                int field = req.GetProperty("field").GetInt32();
                int n = req.TryGetProperty("amount", out var a) ? a.GetInt32() : 1;
                var collect = Il2Cpp.Method(_inventoryClass, "CollectCarrot", 1);
                for (int i = 0; i < n; i++) Il2Cpp.Invoke(collect, inv, (nint)(&field));
                WriteInventory(w);
                return true;
            }
            case "set_inv":
            {
                // Test helper: {"cmd":"set_inv","carrots":3,"keys":2,...}; unspecified values stay as they are.
                var p = CaptureInv();
                if (p == null) { w.WriteString("error", "no inventory"); return false; }
                if (req.TryGetProperty("carrots", out var c))
                {
                    p.Carrots = c.GetInt32();
                    // Keep the per-field breakdown consistent: put the difference on the first field.
                    if (p.Carrots == 0) Array.Clear(p.ByField);
                    if (p.ByField.Length > 0) p.ByField[0] = Math.Max(0, p.ByField[0] + p.Carrots - p.ByField.Sum());
                }
                if (req.TryGetProperty("keys", out var k)) p.Keys = k.GetInt32();
                if (req.TryGetProperty("mandragoras", out var m)) p.Mandragoras = m.GetInt32();
                if (req.TryGetProperty("ultimate_points", out var u)) p.Ultimate = u.GetInt32();
                ApplyInv(p);
                WriteInventory(w);
                return true;
            }
        }
        return null;
    }
}
