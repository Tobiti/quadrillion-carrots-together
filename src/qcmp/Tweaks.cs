using System.Runtime.InteropServices;
using System.Text.Json;

namespace Qcmp;

/// <summary>
/// The Options of the Multiplayer panel (Config.cs has the list): this player's own values, and the gameplay
/// multipliers in force. In someone else's game those are the host's: a client asks for them when it connects and
/// the host sends them again whenever they change. Main thread only.
/// </summary>
internal static class Tweaks
{
    /// <summary>Client to host: empty, "send me your values". Host to clients: one float per gameplay option, then whether the
    /// boss's carrots are for everyone (1.0.2 doesn't look at that, nor send it).</summary>
    public const byte EvTweaks = 90;

    private static float[] _own = Option.Defaults();
    private static float[]? _host;                      // client: what the host sent
    private static float[] _active = Vanilla();
    private static byte[] _sent = [];                   // host: what a player was told last
    private static string _ini = "";
    private static (Net? net, int connection) _asked;

    /// <summary>Why an option can't work in this build of the game ("" = it can).</summary>
    public static readonly string[] Problem = Option.All.Select(_ => "").ToArray();
    /// <summary>Game code the option's hooks don't reach (overrides in derived classes), for the log and the tests.</summary>
    public static readonly List<string>[] Bypass = Option.All.Select(_ => new List<string>()).ToArray();
    public static string SaveError = "";

    /// <summary>The multiplier in force for a gameplay option (1 = the game as it is).</summary>
    public static float Active(int option) => _active[option];
    public static float Own(int option) => _own[option];
    /// <summary>In a host's game: its values, or null until they arrive.</summary>
    public static float[]? FromHost => _host;
    /// <summary>In a host's game: the boss's carrots are for everyone there (Loot.cs).</summary>
    public static bool HostSharesLoot { get; private set; }
    public static int MaxPlayers => (int)_own[Option.MaxPlayers];
    /// <summary>In a game this player hosts: from how many players on the boss's health stops growing.</summary>
    public static int BossPlayers => (int)_own[Option.BossPlayers];
    /// <summary>In a game this player hosts: everyone sees what a hit knocks out of the boss, and can pick it up (Loot.cs).</summary>
    public static bool BossCarrots => _own[Option.BossCarrots] != 0;
    public static bool NameTags => _own[Option.NameTags] != 0;
    public static bool OwnBody => _own[Option.OwnBody] != 0;
    public static bool ChatOn => _own[Option.Chat] != 0;
    public static bool EmotesOn => _own[Option.Emotes] != 0;

    private static float[] Vanilla() => Option.All.Select(_ => 1f).ToArray();

    public static void Init(Config cfg, string ini)
    {
        _own = cfg.Options;
        _ini = ini;
        Refresh();
    }

    /// <summary>Works out the values in force; called when a setting, the session or the host's values change.</summary>
    public static void Refresh()
    {
        var net = Session.Net;
        bool client = net is { IsHost: false };
        if (!client) (_host, HostSharesLoot) = (null, false);
        Net.ClientLimit = MaxPlayers - 1;
        var now = Vanilla();
        for (int i = Option.FirstGameplay; i <= Option.LastGameplay; i++)
            if (Problem[i].Length == 0)
                now[i] = client ? _host?[i] ?? 1 : _own[Option.Tweaks] != 0 ? _own[i] : 1;
        bool changed = !now.AsSpan().SequenceEqual(_active), robots = now[Option.RobotSpeed] != _active[Option.RobotSpeed];
        _active = now;
        if (changed)
            Log.Info($"options: {(client ? "the host's" : "own")} values in force: " + string.Join(", ",
                Enumerable.Range(Option.FirstGameplay, Option.LastGameplay).Select(i => $"{Option.All[i].Key}={Option.Text(now[i])}")));
        if (net is { IsHost: true } && Packet() is var packet && !packet.AsSpan().SequenceEqual(_sent)) net.SendEvent(_sent = packet);
        if (robots) Sync.ReapplyRobotSpeed();
    }

    private static byte[] Packet()
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms))
        {
            w.Write(EvTweaks);
            for (int i = Option.FirstGameplay; i <= Option.LastGameplay; i++) w.Write(_active[i]);
            w.Write(Sync.SharesLoot);
        }
        return ms.ToArray();
    }

    /// <summary>Every frame. The client asks, rather than the host sending on its own: an event that overtakes the
    /// host's Welcome would be lost with the link the Welcome replaces, and block every event after it.</summary>
    public static void Tick()
    {
        if (Session.Net is not { IsHost: false, Connected: true } net || _asked == (net, net.Reconnects)) return;
        _asked = (net, net.Reconnects);
        net.SendEvent([EvTweaks]);
    }

    public static void Receive(byte origin, BinaryReader r)
    {
        if (Session.Net is not { } net) return;
        if (net.IsHost) { net.SendEventTo(origin, _sent = Packet()); return; }
        if (origin != 0) return;
        var v = Vanilla();
        for (int i = Option.FirstGameplay; i <= Option.LastGameplay; i++)
        {
            v[i] = r.ReadSingle();
            if (Option.All[i].InRange(v[i])) continue;
            Log.Warn($"options: the host sent {Option.All[i].Key} = {Option.Text(v[i])}, out of range: its values are ignored");
            return;
        }
        _host = v;
        HostSharesLoot = r.BaseStream.Position < r.BaseStream.Length && r.ReadBoolean();
        Refresh();
    }

    // ---------------------------------------------------------------- changing them

    /// <summary>The player chose a value for an option.</summary>
    public static void Choose(int option, float value) => Set([(option, value)]);

    public static void Use(float[] preset) => Set(preset.Select((v, i) => (i, v)).ToArray());

    public static void Reset(int first, int last) =>
        Set(Enumerable.Range(first, last - first + 1).Select(i => (i, Option.All[i].Default)).ToArray());

    private static void Set((int option, float value)[] changes, bool save = true)
    {
        foreach (var (i, v) in changes) _own[i] = v;
        if (!ChatOn) { Chat.Lines.Clear(); Chat.Revision++; }
        Refresh();
        if (save) Save(changes.Select(c => (Option.All[c.option].Key, Option.Text(c.value))));
    }

    public static void Save(IEnumerable<(string key, string value)> changes)
    {
        try
        {
            Config.SetValues(_ini, changes);
            SaveError = "";
        }
        catch (Exception e)
        {
            SaveError = Tr("Couldn't write QCMP\\qcmp.ini: these settings are lost when the game closes.");
            Log.Error("options: saving qcmp.ini", e);
        }
    }

    // ---------------------------------------------------------------- control port

    /// <summary>{"cmd":"tweaks","set":{"tweaks":1,"coin_multiplier":2}}: changes own values without touching qcmp.ini.</summary>
    public static bool HandleCommand(JsonElement req, Utf8JsonWriter w)
    {
        var changes = new List<(int, float)>();
        foreach (var p in req.GetProperty("set").EnumerateObject())
        {
            int i = Array.FindIndex(Option.All, o => o.Key == p.Name);
            if (i < 0 || !Option.All[i].InRange(p.Value.GetSingle())) { w.WriteString("error", $"bad option {p.Name}"); return false; }
            changes.Add((i, p.Value.GetSingle()));
        }
        Set(changes.ToArray(), save: false);
        WriteState(w);
        return true;
    }

    public static void WriteState(Utf8JsonWriter w)
    {
        w.WriteStartObject("tweaks");
        for (int i = 0; i < Option.All.Length; i++)
        {
            bool gameplay = i is >= Option.FirstGameplay and <= Option.LastGameplay;
            w.WriteStartObject(Option.All[i].Key);
            w.WriteNumber("own", _own[i]);
            w.WriteNumber("active", gameplay ? _active[i] : _own[i]);
            w.WriteBoolean("available", Problem[i].Length == 0);
            if (Problem[i].Length > 0) w.WriteString("problem", Problem[i]);
            if (Bypass[i].Count > 0) w.WriteString("bypassed_by", string.Join(", ", Bypass[i]));
            w.WriteEndObject();
        }
        w.WriteBoolean("from_host", _host != null);
        w.WriteNumber("robot_price_raw", Sync.RobotPriceRaw);
        w.WriteNumber("sell_point_price_raw", Sync.SellPointPriceRaw);
        w.WriteNumber("tool_damage_raw", Sync.ToolDamageRaw);
        w.WriteNumber("tool_damage_calls", Sync.ToolDamageCalls);
        w.WriteEndObject();
    }
}

/// <summary>The game methods the gameplay options change. Coins are in EarnCoinsHook (Sync.cs) and CompleteSaleHook
/// (Boxes.cs).</summary>
internal static unsafe partial class Sync
{
    private static nint _robotPriceOrig, _sellPointPriceOrig, _toolDamageOrig,
        _mandraDamage1Next, _mandraDamageNext, _maxSpeedOrig, _setTravelSpeed, _setTravelSpeedOrig, _upgradeGetCurrency;
    private static List<(nint klass, nint method)>? _gameMethods;

    private static void InitTweaks()
    {
        const string F = "System.Single", RobotType = "QuadrillionCarrots.AI.RobotType";
        var player = Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", "PlayerCharacter");
        var hooks = new (int option, nint klass, string name, string[] types, string signature, Action<nint> install)[]
        {
            (Option.Prices, _worldServiceClass, "GetRobotPurchasePrice", [RobotType, F], $"{F}(System.Int32, {F})", m => _robotPriceOrig = Hooks.Install(m,
                (nint)(delegate* unmanaged<nint, int, float, nint, float>)&RobotPriceHook, "WorldService.GetRobotPurchasePrice")),
            (Option.Prices, _worldServiceClass, "GetSellPointPurchasePrice", [F], $"{F}({F})", m => _sellPointPriceOrig = Hooks.Install(m,
                (nint)(delegate* unmanaged<nint, float, nint, float>)&SellPointPriceHook, "WorldService.GetSellPointPurchasePrice")),
            (Option.ToolDamage, _toolClass, "GetDamage", [], $"{F}()", m => _toolDamageOrig = Hooks.Install(m,
                (nint)(delegate* unmanaged<nint, nint, float>)&ToolDamageHook, "Tool.GetDamage")),
            // Creatures.cs has the hooks on these two (they send hits to the host): go between them and the game's code.
            (Option.Toughness, _mandragoraClass, "ReceiveDamage", [F], $"{F}({F})", _ =>
            {
                _mandraDamage1Next = _mandraDamage1Orig;
                _mandraDamage1Orig = (nint)(delegate* unmanaged<nint, float, nint, float>)&ToughMandragora1;
                _mandraHealthOff = Il2Cpp.FieldOffset(_mandragoraClass, "Health");
                _healthNowOff = Il2Cpp.FieldOffset(Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots.AI", "Health"), "<Current>k__BackingField");
            }),
            (Option.Toughness, _mandragoraClass, "ReceiveDamage", [F, "System.Boolean"], $"{F}({F}, System.Boolean)", _ =>
            {
                _mandraDamageNext = _mandraDamageOrig;
                _mandraDamageOrig = (nint)(delegate* unmanaged<nint, float, byte, nint, float>)&ToughMandragora;
            }),
            // Not GetSpeedWithBonus: the compiler has copied it into its callers, so a hook there never runs.
            (Option.PlayerSpeed, player, "GetMaxSpeed", [], $"{F}()", m => _maxSpeedOrig = Hooks.Install(m,
                (nint)(delegate* unmanaged<nint, nint, float>)&MaxSpeedHook, "PlayerCharacter.GetMaxSpeed")),
            (Option.RobotSpeed, _robotClass, "SetTravelSpeed", [F], $"System.Void({F})", m => _setTravelSpeedOrig = Hooks.Install(_setTravelSpeed = m,
                (nint)(delegate* unmanaged<nint, float, nint, void>)&SetTravelSpeedHook, "Robot.SetTravelSpeed")),
        };
        foreach (var option in hooks.GroupBy(h => h.option))
        {
            try
            {
                List<nint> next = [], unlocked = [];
                if (option.Key == Option.Prices)
                {
                    _upgradeGetCurrency = Il2Cpp.Method(_upgradeClass, "get_Currency", 0);
                    next = UpgradeCode("GetNextLevelCost", NextCostOrig);
                    unlocked = UpgradeCode("GetUnlockedLevelsCost", UnlockedCostOrig);
                }
                // All of an option's methods are checked before the first is hooked: half an option is worse than none.
                foreach (var (h, m) in option.Select(h => (h, CheckedMethod(h.option, h.klass, h.name, h.types, h.signature))).ToList())
                    h.install(m);
                HookUpgrades(next, NextCostOrig, (nint)(delegate* unmanaged<nint, nint, float>)&NextLevelCostHook, "GetNextLevelCost");
                HookUpgrades(unlocked, UnlockedCostOrig, (nint)(delegate* unmanaged<nint, nint, float>)&UnlockedCostHook, "GetUnlockedLevelsCost");
            }
            catch (Exception e)
            {
                Tweaks.Problem[option.Key] = e.Message;
                Log.Error($"options: {Option.All[option.Key].Key} not available", e);
            }
        }
        _gameMethods = null;
    }

    /// <summary>The method, if its real signature is the one our detour has and no other method shares its code.</summary>
    private static nint CheckedMethod(int option, nint klass, string name, string[] types, string expected)
    {
        var label = $"{Il2Cpp.ClassName(klass)}.{name}";
        var m = Il2Cpp.Method(klass, name, types);
        uint flags = MethodFlags(m);
        var actual = ((flags & 0x10) != 0 ? "static " : "") + Signature(m);
        if (actual != expected) throw new InvalidOperationException($"{label} is {actual}, not {expected}");
        var code = Il2Cpp.MethodPointer(m);
        if (code == 0 || (flags & 0x400) != 0) throw new InvalidOperationException($"{label} has no code of its own (abstract)");
        _gameMethods ??= GameMethods(klass);
        nint last = 0;
        bool derived = false;
        foreach (var (k, other) in _gameMethods)
        {
            if (k != last) { last = k; derived = k != klass && Il2Cpp.IsSubclass(k, klass); }
            // The linker merges methods with identical code: a hook there would change unrelated ones too.
            if (other != m && Il2Cpp.MethodPointer(other) == code)
                throw new InvalidOperationException($"{label} shares its code with {Il2Cpp.ClassName(k)}.{MethodName(other)}");
            if (derived && (MethodFlags(other) & 0x40) != 0 && MethodName(other) == MethodName(m) && Signature(other) == expected)
            {
                Tweaks.Bypass[option].Add($"{Il2Cpp.ClassName(k)}.{name}");
                Log.Warn($"options: {Il2Cpp.ClassName(k)} overrides {label}: {Option.All[option].Key} may not reach it");
            }
        }
        return m;
    }

    // What an upgrade costs is abstract in Upgrade: the code is in the classes derived from it, and several of them can
    // share one. So every piece of code is hooked once, and the upgrade's class says which original to go on to.
    private static readonly Dictionary<nint, nint> NextCostOrig = new(), UnlockedCostOrig = new();

    /// <summary>Fills byClass with the code each kind of upgrade runs for this method, and returns the distinct ones.</summary>
    private static List<nint> UpgradeCode(string name, Dictionary<nint, nint> byClass)
    {
        var isAbstract = (delegate* unmanaged<nint, byte>)Il2Cpp.Export("il2cpp_class_is_abstract");
        var isGeneric = (delegate* unmanaged<nint, byte>)Il2Cpp.Export("il2cpp_class_is_generic");
        var getMethod = (delegate* unmanaged<nint, byte*, int, nint>)Il2Cpp.Export("il2cpp_class_get_method_from_name");
        var getName = (delegate* unmanaged<nint, nint>)Il2Cpp.Export("il2cpp_method_get_name");
        var now = (byte*)getName(Il2Cpp.Method(_upgradeClass, name, 0));
        var stub = Il2Cpp.MethodPointer(Il2Cpp.Method(_upgradeClass, name, 0));
        _gameMethods ??= GameMethods(_upgradeClass);
        foreach (var k in _gameMethods.Select(g => g.klass).Distinct())
        {
            if (!Il2Cpp.IsSubclass(k, _upgradeClass) || isAbstract(k) != 0 || isGeneric(k) != 0) continue;
            var m = getMethod(k, now, 0);
            var code = m == 0 ? 0 : Il2Cpp.MethodPointer(m);
            // The second field is what a virtual call runs.
            if (code == 0 || code == stub || Signature(m) != "System.Single()" || ((nint*)m)[1] != code)
                throw new InvalidOperationException($"{Il2Cpp.ClassName(k)}.{name} can't be hooked");
            byClass[k] = code;
        }
        if (byClass.Count == 0) throw new InvalidOperationException($"no upgrade has {name}");
        var codes = byClass.Values.Distinct().ToList();
        var currentName = Marshal.PtrToStringUTF8((nint)now);
        foreach (var (k, m) in _gameMethods)
            if (codes.Contains(Il2Cpp.MethodPointer(m)) && !(Il2Cpp.IsSubclass(k, _upgradeClass) && MethodName(m) == currentName))
                throw new InvalidOperationException($"{name} shares its code with {Il2Cpp.ClassName(k)}.{MethodName(m)}");
        return codes;
    }

    private static void HookUpgrades(List<nint> codes, Dictionary<nint, nint> byClass, nint detour, string name)
    {
        foreach (var code in codes)
            Hooks.InstallAt(code, detour, $"Upgrade.{name}", orig =>
            {
                foreach (var k in byClass.Keys.ToList()) if (byClass[k] == code) byClass[k] = orig;
            });
    }

    private static List<(nint klass, nint method)> GameMethods(nint anyClass)
    {
        var image = ((delegate* unmanaged<nint, nint>)Il2Cpp.Export("il2cpp_class_get_image"))(anyClass);
        var getClass = (delegate* unmanaged<nint, nuint, nint>)Il2Cpp.Export("il2cpp_image_get_class");
        var getMethods = (delegate* unmanaged<nint, nint*, nint>)Il2Cpp.Export("il2cpp_class_get_methods");
        nuint n = ((delegate* unmanaged<nint, nuint>)Il2Cpp.Export("il2cpp_image_get_class_count"))(image);
        var list = new List<(nint, nint)>();
        for (nuint i = 0; i < n; i++)
        {
            var k = getClass(image, i);
            nint iter = 0, m;
            while ((m = getMethods(k, &iter)) != 0) list.Add((k, m));
        }
        return list;
    }

    private static uint MethodFlags(nint m)
    {
        uint impl;
        return ((delegate* unmanaged<nint, uint*, uint>)Il2Cpp.Export("il2cpp_method_get_flags"))(m, &impl);
    }

    private static string MethodName(nint m) =>
        Marshal.PtrToStringUTF8(((delegate* unmanaged<nint, nint>)Il2Cpp.Export("il2cpp_method_get_name"))(m)) ?? "";

    /// <summary>"System.Single(System.Int32, System.Single)", with enums as the number they are.</summary>
    private static string Signature(nint m)
    {
        var getParam = (delegate* unmanaged<nint, uint, nint>)Il2Cpp.Export("il2cpp_method_get_param");
        uint n = ((delegate* unmanaged<nint, uint>)Il2Cpp.Export("il2cpp_method_get_param_count"))(m);
        var types = new string[n];
        for (uint i = 0; i < n; i++) types[i] = TypeName(getParam(m, i));
        return TypeName(((delegate* unmanaged<nint, nint>)Il2Cpp.Export("il2cpp_method_get_return_type"))(m)) + "(" + string.Join(", ", types) + ")";
    }

    private static string TypeName(nint type)
    {
        var getName = (delegate* unmanaged<nint, nint>)Il2Cpp.Export("il2cpp_type_get_name");
        var name = Marshal.PtrToStringUTF8(getName(type)) ?? "";
        if (name.EndsWith('&')) return name;
        var klass = ((delegate* unmanaged<nint, nint>)Il2Cpp.Export("il2cpp_class_from_type"))(type);
        if (klass == 0 || ((delegate* unmanaged<nint, byte>)Il2Cpp.Export("il2cpp_class_is_enum"))(klass) == 0) return name;
        return Marshal.PtrToStringUTF8(getName(((delegate* unmanaged<nint, nint>)Il2Cpp.Export("il2cpp_class_enum_basetype"))(klass))) ?? "";
    }

    // ---------------------------------------------------------------- coins and prices

    /// <summary>A sale has just set Coins directly: its gain gets the multiplier here, before it's sent to the others.</summary>
    private static void ScaleSale(double before)
    {
        var inv = Inventory();
        double gain = LocalCoins() - before;
        if (inv == 0 || gain <= 0 || Tweaks.Active(Option.Coins) == 1) return;
        double v = before + gain * Tweaks.Active(Option.Coins);
        Il2Cpp.Invoke(_statFloatSetExact, *(nint*)(inv + _invCoinsOff), (nint)(&v));
    }

    // For the tests: what the game last said, before the multiplier.
    public static float RobotPriceRaw, SellPointPriceRaw, ToolDamageRaw;
    public static int ToolDamageCalls;

    private static int _priceDepth; // a price worked out from other prices is only scaled as a whole

    private static float Priced(float price) => --_priceDepth > 0 || !(price > 0) ? price : price * Tweaks.Active(Option.Prices);

    /// <summary>Only what is paid in coins: other upgrades cost a few ultimate points.</summary>
    private static float PricedUpgrade(nint upgrade, float price)
    {
        float scaled = Priced(price);
        if (scaled == price) return price;
        try { return Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(Il2Cpp.Virtual(upgrade, _upgradeGetCurrency), upgrade)) == 0 ? scaled : price; }
        catch (Exception e) { LogOnceSync("upgrade currency", e); return price; }
    }

    [UnmanagedCallersOnly]
    private static float NextLevelCostHook(nint self, nint method)
    {
        _priceDepth++;
        return PricedUpgrade(self, ((delegate* unmanaged<nint, nint, float>)NextCostOrig[Il2Cpp.ObjectClass(self)])(self, method));
    }

    [UnmanagedCallersOnly]
    private static float UnlockedCostHook(nint self, nint method)
    {
        _priceDepth++;
        return PricedUpgrade(self, ((delegate* unmanaged<nint, nint, float>)UnlockedCostOrig[Il2Cpp.ObjectClass(self)])(self, method));
    }

    [UnmanagedCallersOnly]
    private static float RobotPriceHook(nint self, int type, float x, nint method)
    {
        _priceDepth++;
        return Priced(RobotPriceRaw = ((delegate* unmanaged<nint, int, float, nint, float>)_robotPriceOrig)(self, type, x, method));
    }

    [UnmanagedCallersOnly]
    private static float SellPointPriceHook(nint self, float x, nint method)
    {
        _priceDepth++;
        return Priced(SellPointPriceRaw = ((delegate* unmanaged<nint, float, nint, float>)_sellPointPriceOrig)(self, x, method));
    }

    // ---------------------------------------------------------------- damage

    [UnmanagedCallersOnly]
    private static float ToolDamageHook(nint self, nint method)
    {
        ToolDamageCalls++;
        return (ToolDamageRaw = ((delegate* unmanaged<nint, nint, float>)_toolDamageOrig)(self, method)) * Tweaks.Active(Option.ToolDamage);
    }

    private static int _mandraHealthOff, _healthNowOff;

    // The game takes 1 from a mandragora's health for every hit, whatever the damage. So its health is raised before the
    // hit by what a tougher (or lowered by what a weaker) one keeps (or loses) more, and put back if the hit didn't count.
    private static float* Toughen(nint mandragora, out float before, out float raised)
    {
        before = raised = 0;
        float toughness = Tweaks.Active(Option.Toughness);
        nint health = *(nint*)(mandragora + _mandraHealthOff);
        if (toughness == 1 || health == 0) return null;
        var now = (float*)(health + _healthNowOff);
        before = *now;
        float left = before - 1 / toughness;
        *now = raised = (left < 0.01f ? 0 : left) + 1;
        return now;
    }

    [UnmanagedCallersOnly]
    private static float ToughMandragora1(nint self, float damage, nint method)
    {
        var health = Toughen(self, out float before, out float raised);
        float r = ((delegate* unmanaged<nint, float, nint, float>)_mandraDamage1Next)(self, damage, method);
        if (health != null && *health == raised) *health = before;
        return r;
    }

    [UnmanagedCallersOnly]
    private static float ToughMandragora(nint self, float damage, byte lethal, nint method)
    {
        float before = 0, raised = 0;
        var health = lethal != 0 ? null : Toughen(self, out before, out raised);
        float r = ((delegate* unmanaged<nint, float, byte, nint, float>)_mandraDamageNext)(self, damage, lethal, method);
        if (health != null && *health == raised) *health = before;
        return r;
    }

    // ---------------------------------------------------------------- speed

    [UnmanagedCallersOnly]
    private static float MaxSpeedHook(nint self, nint method) =>
        ((delegate* unmanaged<nint, nint, float>)_maxSpeedOrig)(self, method) * Tweaks.Active(Option.PlayerSpeed);

    /// <summary>The speed the game last gave each robot (object → gchandle, speed), to apply a changed multiplier at once.</summary>
    private static readonly Dictionary<nint, (nint handle, float speed)> RobotTravel = new();

    [UnmanagedCallersOnly]
    private static void SetTravelSpeedHook(nint self, float speed, nint method)
    {
        try
        {
            if (!RobotTravel.TryGetValue(self, out var known))
            {
                ForgetDeadRobots();
                known.handle = Il2Cpp.Pin(self);
            }
            RobotTravel[self] = (known.handle, speed);
        }
        catch (Exception e) { LogOnceSync("Robot.SetTravelSpeed hook", e); }
        ((delegate* unmanaged<nint, float, nint, void>)_setTravelSpeedOrig)(self, speed * Tweaks.Active(Option.RobotSpeed), method);
    }

    private static void ForgetDeadRobots()
    {
        foreach (var (robot, (handle, _)) in RobotTravel.ToList())
            if (!Unity.Alive(robot)) { RobotTravel.Remove(robot); Il2Cpp.Free(handle); }
    }

    public static void ReapplyRobotSpeed()
    {
        try
        {
            ForgetDeadRobots();
            foreach (var (robot, (_, given)) in RobotTravel.ToList())
            {
                if (IsPuppet(robot)) continue; // the host drives it
                float speed = given;
                Il2Cpp.Invoke(_setTravelSpeed, robot, (nint)(&speed));
            }
        }
        catch (Exception e) { Log.Error("options: robot speed", e); }
    }
}
