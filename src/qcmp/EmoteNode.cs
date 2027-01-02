using System.Text.Json;

namespace Qcmp;

/// <summary>Emote numbers, the same in every game (Avatar.cs plays them).</summary>
internal static class Emote
{
    public const byte None = 0, Wave = 1, Dance = 2, Clap = 3, Laugh = 4, Sit = 5, Sad = 6, ThumbsUp = 7,
        HighFive = 8, Pat = 9, Hug = 10, Give = 11, Patted = 12;
    public const byte Nobody = 255;
    /// <summary>"Point here" on the wheel: no emote, and never sent as one (Pings.cs).</summary>
    public const byte Point = 254;

    /// <summary>One that a player can ask the host for, or that the host may tell of: the game's own, or a mod's (ModEmotes).</summary>
    public static bool Known(byte e) => e <= Give || ModEmotes.Get(e) != null;
    public static bool Alone(byte e) => e is >= Wave and <= ThumbsUp || ModEmotes.Get(e) is { With: ModEmote.Meet.Alone };
    /// <summary>Goes on until the player moves or does something else.</summary>
    public static bool Loops(byte e) => e is Dance or Sit or Sad || ModEmotes.Get(e) is { Loop: true };
    /// <summary>With another player, who needn't agree.</summary>
    public static bool Touches(byte e) => e == Pat || ModEmotes.Get(e) is { With: ModEmote.Meet.Touch };
    /// <summary>The other player has to agree first.</summary>
    public static bool NeedsYes(byte e) => e is HighFive or Hug || ModEmotes.Get(e) is { With: ModEmote.Meet.Ask };

    private static readonly string[] Names = ["", "wave", "dance", "clap", "laugh", "sit", "sad", "thumbs_up", "high_five", "pat", "hug", "give"];
    /// <summary>What mods call it (examples/qcmod.h): "wave", or "MOD/FILE" for a mod's.</summary>
    public static string KeyOf(byte e) => e < Names.Length ? Names[e] : ModEmotes.Get(e)?.Key ?? "";
    /// <summary>None if there is no such emote.</summary>
    public static byte ByKey(string key) =>
        Array.IndexOf(Names, key) is > 0 and var i ? (byte)i : ModEmotes.Ids.FirstOrDefault(id => ModEmotes.Get(id)!.Key == key);
}

/// <summary>Carrots on their way between two players, in the inventory of one of them: it is saved and sent together
/// with that inventory, so the two always agree. Fields has one entry per carrot: the field it comes from.</summary>
internal sealed record Gift(ulong Id, Gift.State Is, int[] Fields)
{
    /// <summary>Out: taken from this inventory, the host hasn't said yet how many went over. In: put into this
    /// inventory, not confirmed yet. Back: to return to this inventory as soon as it has room. Owed: put in, but the gift
    /// fell through after they were sold or given on; taken from the next carrots.</summary>
    public enum State : byte { Out, In, Back, Owed }

    /// <summary>More than there ever are, as only one goes out at a time: a limit for what others send.</summary>
    public const int MaxOpen = 64;

    public bool SameAs(Gift o) => Id == o.Id && Is == o.Is && Fields.AsSpan().SequenceEqual(o.Fields);

    public void Write(BinaryWriter w) { w.Write(Id); w.Write((byte)Is); WriteFields(w, Fields); }

    public static Gift Read(BinaryReader r)
    {
        var g = new Gift(r.ReadUInt64(), (State)r.ReadByte(), ReadFields(r));
        return g.Is <= State.Owed ? g : throw new InvalidDataException($"gift in state {g.Is}");
    }

    public static void WriteFields(BinaryWriter w, int[] fields)
    {
        w.Write((byte)fields.Length);
        foreach (var f in fields) w.Write((ushort)f);
    }

    public static int[] ReadFields(BinaryReader r)
    {
        var fields = new int[r.ReadByte()];
        for (int i = 0; i < fields.Length; i++) fields[i] = r.ReadUInt16();
        return fields;
    }

    public void WriteJson(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteNumber("id", Id);
        w.WriteNumber("state", (byte)Is);
        WriteJson(w, Fields);
        w.WriteEndObject();
    }

    public static void WriteJson(Utf8JsonWriter w, int[] fields)
    {
        w.WriteStartArray("fields");
        foreach (var f in fields) w.WriteNumberValue(f);
        w.WriteEndArray();
    }

    public static int[] FieldsFrom(JsonElement e) => e.GetProperty("fields").EnumerateArray().Select(f => f.GetInt32()).ToArray();

    public static List<Gift> ListFrom(JsonElement owner, string key) => !owner.TryGetProperty(key, out var list) ? [] :
        list.EnumerateArray().Select(e => new Gift(e.GetProperty("id").GetUInt64(), (State)e.GetProperty("state").GetByte(), FieldsFrom(e))).ToList();
}

/// <summary>The host's record of a gift. It decides once how many carrots went over (Taken) and keeps that until both
/// players have it in their inventory. From and To are player ids that last ("" = the host). It is saved with the world
/// and the inventories of that moment, never alone: whoever goes back to a save has them all from then.</summary>
internal sealed class Deal
{
    public ulong Id;
    public string From = "", To = "";
    public int[] Fields = [];
    public int Taken = -1;      // -1: the receiver hasn't answered yet
    public bool FromDone, ToDone;
    public long SinceMs;

    public Deal Copy() => (Deal)MemberwiseClone();

    public void WriteJson(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteNumber("id", Id);
        w.WriteString("from", From);
        w.WriteString("to", To);
        w.WriteNumber("taken", Taken);
        w.WriteBoolean("from_done", FromDone);
        w.WriteBoolean("to_done", ToDone);
        Gift.WriteJson(w, Fields);
        w.WriteEndObject();
    }

    public static Deal FromJson(JsonElement e) => new()
    {
        Id = e.GetProperty("id").GetUInt64(), From = e.GetProperty("from").GetString()!, To = e.GetProperty("to").GetString()!,
        Taken = e.GetProperty("taken").GetInt32(), FromDone = e.GetProperty("from_done").GetBoolean(),
        ToDone = e.GetProperty("to_done").GetBoolean(), Fields = Gift.FieldsFrom(e),
    };
}

/// <summary>What EmoteNode needs from the game (Emotes.cs; harness/emotecheck has a fake one).</summary>
internal interface IEmoteGame
{
    long NowMs { get; }
    bool IsHost { get; }
    byte MyId { get; }
    /// <summary>The other players.</summary>
    IEnumerable<byte> Others { get; }
    /// <summary>The connection to a player (on a client: to the host), equal as long as it's the same one; null: none.</summary>
    object? Link(byte player);
    void Send(byte player, byte[] payload);
    /// <summary>Host: the player is in the world.</summary>
    bool InWorld(byte player);
    /// <summary>Host: close enough to touch.</summary>
    bool Near(byte a, byte b);

    /// <summary>The player's own setting.</summary>
    bool Enabled { get; }
    /// <summary>The player's own inventory is loaded and may be changed.</summary>
    bool Ready { get; }
    /// <summary>The id this player's inventory is kept under ("" on the host).</summary>
    string PlayerKey { get; }
    /// <summary>Takes up to n carrots out of the inventory: the field of each one taken.</summary>
    int[] Take(int n);
    /// <summary>Puts carrots in, from the first on, while there is room: how many went in.</summary>
    int Put(int[] fields);
    /// <summary>Takes these carrots out again, or as many as are left: the ones that are missing.</summary>
    int[] Undo(int[] fields);
    /// <summary>Saves the inventory with its gifts, and sends the host its copy, before anything sent after this.</summary>
    void Commit();

    void Show(byte player, byte emote);
    /// <summary>Someone's emote started, with that other player or Nobody: for the mods.</summary>
    void Played(byte player, byte emote, byte other);
    string Name(byte player);
    /// <summary>A line about this player and another one.</summary>
    void Say(string text);
    /// <summary>A short confirmation, for this player only.</summary>
    void Flash(string text);
}

/// <summary>
/// Emotes and interactions between players, without anything of the game in it. Clients ask, the host checks and tells
/// everyone; the host's own player goes through the same code.
///
/// Giving carrots must never lose or double any, wherever it is cut off:
///   1. The giver takes the carrots out, notes the gift in the same saved inventory (Out), then tells the host.
///   2. The host notes the deal and offers the carrots to the receiver.
///   3. The receiver puts in what fits, notes that in the same saved inventory (In), then tells the host how many.
///   4. That number is final; the host sends it to both. The giver takes the rest back, both drop their note and say so.
/// If the receiver's connection goes before the host has its answer, the answer is "none" and all goes back. A player
/// who comes back tells the host which notes it has, and gets the answer for each: a gift the host never heard of
/// didn't happen.
/// </summary>
internal sealed class EmoteNode(IEmoteGame game)
{
    public const int GiftSize = 10, MaxPerSecond = 3, AskMs = 6000;
    private const int DealMs = 60_000, MaxField = 4096;

    private enum Msg : byte
    {
        // to the host
        Do = 1,         // emote, other player
        Accept = 2,     // who asked
        Give = 3,       // gift, to, carrots
        Took = 4,       // gift, how many
        Done = 5,       // gift
        Hello = 6,      // player key, enabled, notes (Out and In)
        // from the host
        Play = 20,      // player, emote, other player
        Asked = 21,     // who, emote
        Offer = 22,     // gift, from, carrots
        Settled = 23,   // gift, how many went over
        No = 24,        // other player
    }

    // ---------------------------------------------------------------- this player

    /// <summary>The notes in this player's inventory; replaced with it when another inventory is loaded.</summary>
    public List<Gift> Gifts = [];
    /// <summary>Who is dancing, sitting or sad right now.</summary>
    public readonly Dictionary<byte, byte> Looping = new();
    /// <summary>Someone wants a high five or a hug from this player.</summary>
    public (byte from, byte emote, long untilMs)? Question { get; private set; }

    private object? _saidHelloOn;
    private bool _saidEnabled;
    private readonly Recent _over = new(); // gifts this player is done with
    private long _nextBackMs;
    private readonly Dictionary<ulong, string> _with = new(); // gift -> the other player, for the line about it

    /// <summary>The other games know this player's inventory and setting.</summary>
    public bool Known => _saidHelloOn != null && Equals(_saidHelloOn, game.Link(0)) && game.Ready;

    public void Do(byte emote, byte other = Emote.Nobody)
    {
        if (game.Link(0) == null || (!game.Enabled && emote != Emote.None)) return;
        if (emote == Emote.Give) Give(other);
        else ToHost(Msg.Do, w => { w.Write(emote); w.Write(other); });
        Pump();
    }

    public bool Accept()
    {
        if (Question is not { } q || game.NowMs > q.untilMs || !game.Enabled) return false;
        Question = null;
        ToHost(Msg.Accept, w => w.Write(q.from));
        Pump();
        return true;
    }

    private void Give(byte to)
    {
        if (!Known || Gifts.Exists(g => g.Is != Gift.State.In)) { game.Flash(Tr("You can't give carrots right now.")); return; }
        var fields = game.Take(GiftSize);
        if (fields.Length == 0) { game.Flash(Tr("You have no carrots to give.")); return; }
        var id = (ulong)Random.Shared.NextInt64();
        Gifts.Add(new Gift(id, Gift.State.Out, fields));
        game.Commit();
        _with[id] = game.Name(to);
        ToHost(Msg.Give, w => { w.Write(id); w.Write(to); Gift.WriteFields(w, fields); });
    }

    private void OnOffer(ulong id, byte from, int[] fields)
    {
        if (_over.Has(id)) return; // an old offer that came again
        int took;
        if (Gifts.Find(g => g.Id == id) is { } note) took = note.Fields.Length;
        else
        {
            took = game.Ready && game.Enabled && Gifts.Count < Gift.MaxOpen ? game.Put(fields) : 0;
            if (took > 0)
            {
                Gifts.Add(new Gift(id, Gift.State.In, fields[..took]));
                game.Commit();
                _with[id] = game.Name(from);
            }
        }
        ToHost(Msg.Took, w => { w.Write(id); w.Write((byte)took); });
    }

    private void OnSettled(ulong id, int taken)
    {
        int i = Gifts.FindIndex(g => g.Id == id && g.Is is (Gift.State.Out or Gift.State.In));
        if (i >= 0)
        {
            if (!game.Ready) { _saidHelloOn = null; return; } // asked again once the inventory is there
            var note = Gifts[i];
            taken = Math.Min(taken, note.Fields.Length);
            Gifts.RemoveAt(i);
            _over.Add(id);
            _with.Remove(id, out var name); // null: from before a restart
            if (note.Is == Gift.State.In)
            {
                if (taken < note.Fields.Length) { Gifts.Insert(i, new Gift(id, Gift.State.Owed, note.Fields[taken..])); Balance(); }
                if (name != null && taken > 0) game.Say(Trf($"{name} gives you {Carrots(taken)}."));
            }
            else
            {
                if (taken < note.Fields.Length) { Gifts.Insert(i, new Gift(id, Gift.State.Back, note.Fields[taken..])); Balance(); }
                if (name != null)
                    game.Say(taken > 0 ? Trf($"You give {name} {Carrots(taken)}.") : Trf($"{name} can't take your carrots right now."));
            }
            game.Commit();
        }
        ToHost(Msg.Done, w => w.Write(id));
    }

    private static string Carrots(int n) => n == 1 ? Tr("a carrot") : Trf($"{n} carrots");

    /// <summary>Puts back what is to come back, takes out what is owed, as far as that goes now.</summary>
    private bool Balance()
    {
        bool changed = false;
        for (int i = Gifts.Count - 1; i >= 0; i--)
        {
            var g = Gifts[i];
            if (g.Is is not (Gift.State.Back or Gift.State.Owed)) continue;
            var left = g.Is == Gift.State.Back ? g.Fields[game.Put(g.Fields)..] : game.Undo(g.Fields);
            if (left.Length == g.Fields.Length) continue;
            changed = true;
            if (left.Length == 0) Gifts.RemoveAt(i); else Gifts[i] = g with { Fields = left };
        }
        return changed;
    }

    /// <summary>The session ends. Host: what isn't decided yet comes back now, not when it hosts again.</summary>
    public void Stop()
    {
        if (game.IsHost) foreach (var deal in Deals.Where(d => d.Taken < 0).ToList()) Finish(deal, 0);
        Pump();
        _saidHelloOn = null;
        Question = null;
        Looping.Clear();
    }

    /// <summary>Every frame of a session, connected or not.</summary>
    public void Tick()
    {
        var link = game.Link(0);
        if (link == null || (Question is { } q && game.NowMs > q.untilMs)) Question = null;
        foreach (var id in Looping.Keys.Where(id => link == null || (id != game.MyId && !game.Others.Contains(id))).ToList()) Loop(id, Emote.None);
        if (game.Ready)
        {
            if (link != null && (!Equals(link, _saidHelloOn) || _saidEnabled != game.Enabled)) SayHello(link);
            if (game.NowMs >= _nextBackMs)
            {
                _nextBackMs = game.NowMs + 1000;
                if (Balance()) game.Commit();
            }
        }
        else _saidHelloOn = null; // another inventory comes: its notes have to be told
        if (game.IsHost) CancelDeals();
        Pump();
    }

    private void SayHello(object link)
    {
        if (!game.IsHost && !Equals(link, _saidHelloOn)) // what happened in between is lost; the host tells again who is sitting
            foreach (var id in Looping.Keys.ToList()) { Loop(id, Emote.None); game.Show(id, Emote.None); }
        _saidHelloOn = link;
        _saidEnabled = game.Enabled;
        var notes = Gifts.Where(g => g.Is is Gift.State.Out or Gift.State.In).ToList();
        ToHost(Msg.Hello, w =>
        {
            w.Write(game.PlayerKey);
            w.Write(game.Enabled);
            w.Write((byte)notes.Count);
            foreach (var g in notes) w.Write(g.Id);
        });
    }

    private void Loop(byte player, byte emote)
    {
        if (Emote.Loops(emote)) Looping[player] = emote; else Looping.Remove(player);
    }

    private void OnPlay(byte player, byte emote, byte other)
    {
        Loop(player, emote);
        game.Show(player, emote);
        if (other != Emote.Nobody && emote != Emote.Give)
        {
            Loop(other, Emote.None);
            game.Show(other, emote == Emote.Pat ? Emote.Patted : ModEmotes.OtherPart(emote));
        }
        if (emote != Emote.None) game.Played(player, emote, other);
        if (ModEmotes.Get(emote) is { } mod) { Told(mod, player, emote, other); return; }
        if (player == game.MyId && Emote.Alone(emote))
            game.Flash(emote switch
            {
                Emote.Wave => Tr("You wave."), Emote.Dance => Tr("You dance."), Emote.Clap => Tr("You clap."), Emote.Laugh => Tr("You laugh."),
                Emote.Sit => Tr("You sit down."), Emote.Sad => Tr("You look sad."), _ => Tr("You give a thumbs up."),
            });
        if (other == Emote.Nobody || (player != game.MyId && other != game.MyId)) return;
        byte with = player == game.MyId ? other : player;
        if (Question?.from == with && Question?.emote == emote) Question = null; // both had asked
        var name = game.Name(with);
        if (emote == Emote.HighFive) game.Say(Trf($"You and {name} high five."));
        else if (emote == Emote.Hug) game.Say(Trf($"You and {name} hug."));
        else if (emote == Emote.Pat) game.Say(player == game.MyId ? Trf($"You pat {name}'s head.") : Trf($"{name} pats your head."));
    }

    /// <summary>The line about a mod's emote that this player has a part in.</summary>
    private void Told(ModEmote mod, byte player, byte emote, byte other)
    {
        if (player != game.MyId && other != game.MyId) return;
        if (other == Emote.Nobody) { game.Flash(mod.Text("text") is { Length: > 0 } text ? text : mod.Name); return; }
        byte with = player == game.MyId ? other : player;
        if (Question?.from == with && Question?.emote == emote) Question = null; // both had asked
        string line = player == game.MyId ? mod.Text("text") : mod.Text("text_other") is { Length: > 0 } own ? own : mod.Text("text");
        game.Say(line.Length > 0 ? line.Replace("{0}", game.Name(with)) : $"{mod.Name}: {game.Name(with)}");
    }

    // ---------------------------------------------------------------- the host

    /// <summary>Host: gifts that aren't finished for both players; saved with their inventories and the world.</summary>
    public List<Deal> Deals = [];

    private readonly Dictionary<byte, (object link, string key, bool enabled)> _here = new();
    private readonly Dictionary<byte, (byte other, byte emote, long untilMs)> _asked = new();
    private readonly Dictionary<byte, Queue<long>> _recent = new();
    private readonly Recent _closed = new(); // finished gifts: a message that comes again must not start one again

    private bool Here(byte player, out string key)
    {
        key = "";
        if (!_here.TryGetValue(player, out var h) || !Equals(h.link, game.Link(player))) return false;
        key = h.key;
        return true;
    }

    private bool CanTouch(byte player, byte other) => other != player && Here(other, out _) && _here[other].enabled
        && game.InWorld(player) && game.InWorld(other) && game.Near(player, other);

    private bool TooFast(byte player)
    {
        if (!_recent.TryGetValue(player, out var times)) _recent[player] = times = new();
        while (times.Count > 0 && game.NowMs - times.Peek() >= 1000) times.Dequeue();
        if (times.Count >= MaxPerSecond) return true;
        times.Enqueue(game.NowMs);
        return false;
    }

    private void HostDo(byte from, byte emote, byte other)
    {
        if (emote == Emote.None)
        {
            // Never held back, or the player would go on dancing: it only counts once per emote.
            if (Looping.ContainsKey(from)) PlayAll(from, Emote.None, Emote.Nobody);
            return;
        }
        if (!game.InWorld(from) || !(Emote.Alone(emote) || Emote.Touches(emote) || Emote.NeedsYes(emote)) || TooFast(from)) return;
        if (Emote.Alone(emote)) { PlayAll(from, emote, Emote.Nobody); return; }
        if (!CanTouch(from, other)) { To(from, Msg.No, w => w.Write(other)); return; }
        if (Emote.Touches(emote)) { PlayAll(from, emote, other); return; }
        if (_asked.TryGetValue(other, out var a) && a.other == from && a.emote == emote && game.NowMs <= a.untilMs)
        {
            HostAccept(from, other); // both asked each other
            return;
        }
        _asked[from] = (other, emote, game.NowMs + AskMs + 2000); // the answer may take a while to get here
        To(other, Msg.Asked, w => { w.Write(from); w.Write(emote); });
    }

    private void HostAccept(byte from, byte asker)
    {
        if (!_asked.TryGetValue(asker, out var a) || a.other != from) return;
        _asked.Remove(asker);
        if (game.NowMs > a.untilMs) return;
        if (CanTouch(asker, from)) PlayAll(asker, a.emote, from);
        else To(from, Msg.No, w => w.Write(asker));
    }

    private void HostGive(byte from, ulong id, byte to, int[] fields)
    {
        var deal = Deals.Find(d => d.Id == id);
        bool known = Here(from, out var key);
        if (deal != null && known && deal.From == key)
        {
            if (deal.Taken >= 0) Settle(from, id, deal.Taken);
            return;
        }
        if (deal != null || !known || _closed.Has(id) || Deals.Exists(d => d.From == key && !d.FromDone)
            || fields.Length is 0 or > GiftSize || fields.Any(f => f >= MaxField) || TooFast(from) || !CanTouch(from, to))
        {
            if (deal == null) _closed.Add(id);
            Settle(from, id, 0);
            return;
        }
        Here(to, out var toKey);
        Deals.Add(new Deal { Id = id, From = key, To = toKey, Fields = fields, SinceMs = game.NowMs });
        To(to, Msg.Offer, w => { w.Write(id); w.Write(from); Gift.WriteFields(w, fields); });
    }

    private void HostTook(byte from, ulong id, int count)
    {
        var deal = Deals.Find(d => d.Id == id);
        if (deal == null) { Settle(from, id, 0); return; }
        if (!Here(from, out var key) || deal.To != key) return;
        if (deal.Taken >= 0) { Settle(from, id, deal.Taken); return; }
        Finish(deal, count > deal.Fields.Length ? 0 : count);
    }

    private void Finish(Deal deal, int taken)
    {
        deal.Taken = taken;
        byte giver = Emote.Nobody, getter = Emote.Nobody;
        foreach (var id in _here.Keys.ToList())
        {
            if (!Here(id, out var key)) continue;
            if (key == deal.From) giver = id; else if (key == deal.To) getter = id; else continue;
            Settle(id, deal.Id, taken);
        }
        if (taken > 0 && giver != Emote.Nobody && getter != Emote.Nobody) PlayAll(giver, Emote.Give, getter);
    }

    private void HostDone(byte from, ulong id)
    {
        if (Deals.Find(d => d.Id == id && d.Taken >= 0) is not { } deal || !Here(from, out var key)) return;
        if (key == deal.From) deal.FromDone = true;
        else if (key == deal.To) deal.ToDone = true;
        if (deal.FromDone && deal.ToDone) { Deals.Remove(deal); _closed.Add(id); }
    }

    private void HostHello(byte from, string key, bool enabled, List<ulong> notes)
    {
        if (game.Link(from) is not { } link || (key.Length == 0) != (from == game.MyId)) return;
        CancelDeals(); // offers made over this player's old connection
        _here[from] = (link, key, enabled);
        foreach (var id in notes)
        {
            var deal = Deals.Find(d => d.Id == id && (d.From == key || d.To == key));
            if (deal == null) { _closed.Add(id); Settle(from, id, 0); }
            else if (deal.Taken >= 0) Settle(from, id, deal.Taken);
        }
        // Decided, and no note of it any more: only the word that it's done got lost.
        foreach (var deal in Deals.Where(d => d.Taken >= 0 && (d.From == key || d.To == key) && !notes.Contains(d.Id)).ToList())
            HostDone(from, deal.Id);
        if (from != game.MyId)
            foreach (var (id, emote) in Looping.ToList())
                To(from, Msg.Play, w => { w.Write(id); w.Write(emote); w.Write(Emote.Nobody); });
    }

    /// <summary>Host: what the receiver can't answer any more goes back to the giver.</summary>
    private void CancelDeals()
    {
        if (Deals.Count == 0) return;
        var here = _here.Keys.Where(id => Here(id, out _)).Select(id => _here[id].key).ToHashSet();
        foreach (var deal in Deals.Where(d => d.Taken < 0 && (!here.Contains(d.To) || game.NowMs - d.SinceMs > DealMs)).ToList())
            Finish(deal, 0);
    }

    /// <summary>Host: the field of every carrot that is in no inventory, but on its way to another player or back. notes: those
    /// in the others' inventories. Of a gift that fell through, what the receiver still has to give back counts for both.</summary>
    public IEnumerable<int> Underway(IEnumerable<Gift> notes)
    {
        var all = notes.Concat(Gifts).ToList();
        int Arrived(ulong id) => Deals.Find(d => d.Id == id) is { Taken: >= 0 } deal ? deal.Taken
            : all.Find(g => g.Id == id && g.Is == Gift.State.In)?.Fields.Length ?? 0;
        return all.Where(g => g.Is is Gift.State.Out or Gift.State.Back).SelectMany(g => g.Fields.Skip(g.Is == Gift.State.Out ? Arrived(g.Id) : 0));
    }

    /// <summary>The last gift ids of some kind.</summary>
    private sealed class Recent
    {
        private readonly HashSet<ulong> _ids = new();
        private readonly Queue<ulong> _order = new();
        public bool Has(ulong id) => _ids.Contains(id);
        public void Add(ulong id)
        {
            if (!_ids.Add(id)) return;
            _order.Enqueue(id);
            if (_order.Count > 1024) _ids.Remove(_order.Dequeue());
        }
    }

    private void Settle(byte player, ulong id, int taken) => To(player, Msg.Settled, w => { w.Write(id); w.Write((byte)taken); });

    private void PlayAll(byte player, byte emote, byte other)
    {
        void Body(BinaryWriter w) { w.Write(player); w.Write(emote); w.Write(other); }
        foreach (var id in game.Others) To(id, Msg.Play, Body);
        To(game.MyId, Msg.Play, Body);
    }

    // ---------------------------------------------------------------- messages

    private readonly Queue<(bool toHost, byte[] payload)> _own = new(); // the host's player and the host, to each other
    private bool _pumping;

    private static byte[] Pack(Msg kind, Action<BinaryWriter> body)
    {
        var ms = new MemoryStream(32);
        using (var w = new BinaryWriter(ms)) { w.Write((byte)Ev.Emotes); w.Write((byte)kind); body(w); }
        return ms.ToArray();
    }

    private void ToHost(Msg kind, Action<BinaryWriter> body)
    {
        if (game.IsHost) _own.Enqueue((true, Pack(kind, body)));
        else if (game.Link(0) != null) game.Send(0, Pack(kind, body));
    }

    private void To(byte player, Msg kind, Action<BinaryWriter> body)
    {
        if (player == game.MyId) _own.Enqueue((false, Pack(kind, body)));
        else game.Send(player, Pack(kind, body));
    }

    private void Pump()
    {
        if (_pumping) return;
        _pumping = true;
        try { while (_own.TryDequeue(out var m)) Handle(game.MyId, m.toHost, m.payload); }
        finally { _pumping = false; }
    }

    /// <summary>A message from another player (origin is who really sent it). Anything malformed is ignored.</summary>
    public void Receive(byte origin, byte[] payload)
    {
        if (!game.IsHost && origin != 0) return; // only the host speaks to clients
        if (game.IsHost) CancelDeals();
        Handle(origin, game.IsHost, payload);
        Pump();
    }

    private void Handle(byte origin, bool atHost, byte[] payload)
    {
        try
        {
            using var r = new BinaryReader(new MemoryStream(payload));
            r.ReadByte();
            var kind = (Msg)r.ReadByte();
            // Everything is read before anything is done.
            if (atHost)
                switch (kind)
                {
                    case Msg.Do: { byte emote = r.ReadByte(), other = r.ReadByte(); HostDo(origin, emote, other); break; }
                    case Msg.Accept: HostAccept(origin, r.ReadByte()); break;
                    case Msg.Give: { var id = r.ReadUInt64(); var to = r.ReadByte(); HostGive(origin, id, to, Gift.ReadFields(r)); break; }
                    case Msg.Took: { var id = r.ReadUInt64(); HostTook(origin, id, r.ReadByte()); break; }
                    case Msg.Done: HostDone(origin, r.ReadUInt64()); break;
                    case Msg.Hello:
                    {
                        var key = r.ReadString();
                        bool enabled = r.ReadBoolean();
                        int n = r.ReadByte();
                        if (n > Gift.MaxOpen || key.Length > 64) return;
                        var notes = new List<ulong>();
                        while (n-- > 0) notes.Add(r.ReadUInt64());
                        HostHello(origin, key, enabled, notes);
                        break;
                    }
                }
            else
                switch (kind)
                {
                    case Msg.Play:
                    {
                        byte player = r.ReadByte(), emote = r.ReadByte(), other = r.ReadByte();
                        if (Emote.Known(emote) && Exists(player) && (Exists(other) || other == Emote.Nobody)) OnPlay(player, emote, other);
                        break;
                    }
                    case Msg.Asked:
                    {
                        byte from = r.ReadByte(), emote = r.ReadByte();
                        if (Emote.NeedsYes(emote) && Exists(from) && game.Enabled) Question = (from, emote, game.NowMs + AskMs);
                        break;
                    }
                    case Msg.Offer:
                    {
                        var id = r.ReadUInt64();
                        var from = r.ReadByte();
                        var fields = Gift.ReadFields(r);
                        if (fields.Length <= GiftSize && fields.All(f => f < MaxField)) OnOffer(id, from, fields);
                        break;
                    }
                    case Msg.Settled: { var id = r.ReadUInt64(); OnSettled(id, r.ReadByte()); break; }
                    case Msg.No: game.Flash(Trf($"{game.Name(r.ReadByte())} is too far away or busy.")); break;
                }
        }
        catch (Exception e) when (e is IOException or FormatException) { Log.Warn($"emotes: bad message from player {origin}: {e.Message}"); }
    }

    public string NameOf(byte player) => game.Name(player);

    private bool Exists(byte player) => player == game.MyId || game.Others.Contains(player);
}
