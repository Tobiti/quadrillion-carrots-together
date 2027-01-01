using System.Buffers.Binary;
using System.Text;

namespace Qcmp;

/// <summary>
/// Looks through the world a host sent before the game loads it. A world is a .NET BinaryFormatter file, and such a file
/// names the classes the game has to create: with a made-up one, a host could have the game create anything there is in it.
/// Only the classes a world is made of get through. The file is read from front to back just as the game does, so that
/// nothing can hide behind something else, and what the game never writes is refused. No game calls in here.
/// The format is described in [MS-NRBF].
/// </summary>
internal static class WorldCheck
{
    private const string Root = "TryMyGames.Platform.GenericFile`1+Serialized", Game = "QuadrillionCarrots.";

    /// <summary>What may be in a world besides the game's own classes: collections, what they compare with, and plain values.</summary>
    private static readonly HashSet<string> Plain =
    [
        "System.Collections.Generic.List`1", "System.Collections.Generic.Dictionary`2", "System.Collections.Generic.HashSet`1",
        "System.Collections.Generic.KeyValuePair`2", "System.Collections.Generic.Queue`1", "System.Collections.Generic.Stack`1",
        "System.Collections.Generic.GenericEqualityComparer`1", "System.Collections.Generic.ObjectEqualityComparer`1",
        "System.Collections.Generic.NullableEqualityComparer`1", "System.Collections.Generic.EnumEqualityComparer`1",
        "System.Collections.Generic.SByteEnumEqualityComparer`1", "System.Collections.Generic.ShortEnumEqualityComparer`1",
        "System.Collections.Generic.LongEnumEqualityComparer`1", "System.Collections.Generic.ByteEqualityComparer",
        "System.Collections.Generic.InternalStringComparer",
        "System.Object", "System.String", "System.Boolean", "System.Char", "System.SByte", "System.Byte", "System.Int16", "System.UInt16",
        "System.Int32", "System.UInt32", "System.Int64", "System.UInt64", "System.Single", "System.Double", "System.Decimal",
        "System.Guid", "System.DateTime", "System.TimeSpan",
    ];

    /// <summary>Places in lists of objects, all of them together: an empty place takes no room in the file, but it does in the game.</summary>
    private const int MaxPlaces = 16_000_000;
    private const int MaxDepth = 200;

    /// <summary>Why this isn't a world to load; null when it is one.</summary>
    public static string? Problem(byte[] file) => Problem(file, out _);

    /// <summary>What a world says about itself. Version: of how the game saves worlds. Seconds: how long it was played, -1 if it doesn't say.</summary>
    public readonly record struct About(int Version, Guid Run, double Seconds);

    /// <summary>The same look as Problem; null when this isn't a world to load.</summary>
    public static About? Look(byte[] file) => Problem(file, out var about) == null ? about : null;

    private static string? Problem(byte[] file, out About about)
    {
        var reader = new Reader(file);
        try
        {
            reader.Read();
            return null;
        }
        catch (InvalidDataException e) { return e.Message; }
        finally { about = reader.About; }
    }

    private static InvalidDataException Bad(string why) => new(why);

    /// <summary>May the game create this class? What a generic one is made for doesn't matter: whatever is put into it comes
    /// with a name of its own.</summary>
    private static void Check(string name)
    {
        int end = name.IndexOf('[');
        var plain = end < 0 ? name : name[..end];
        bool ok = (plain == Root || plain.StartsWith(Game, StringComparison.Ordinal) || Plain.Contains(plain))
            && plain.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '+' or '`' or '_');
        if (!ok) throw Bad($"'{Short(name)}' doesn't belong in a world");
    }

    private static string Short(string s) => new(s.Take(120).Select(c => char.IsControl(c) ? ' ' : c).ToArray());

    /// <summary>A class as the file brings it. Members: of each the plain type, 0 = a record of its own. Told: the one that About wants, -1 = none.</summary>
    private sealed record Class(string Name, byte[] Members, int Told);

    private static string? Wanted(string name) => name switch
    {
        _ when name.StartsWith(Root, StringComparison.Ordinal) => "Version",
        Game + "WorldSave" => "RunId",
        Game + "StatisticsSave" => "TotalPlaySeconds",
        _ => null,
    };

    /// <summary>What is still to come of a class (its members) or a list (so many places).</summary>
    private struct Open
    {
        public Class? Class;
        public int Next;
        public int Places;
    }

    private sealed class Reader(byte[] file)
    {
        private int _at;
        private long _places;
        private readonly Dictionary<int, Class> _classes = new(); // by the id of the object that brought them
        private readonly Stack<Open> _open = new();
        private bool _runNext;
        public About About = new(0, default, -1);

        public void Read()
        {
            if (Byte() != 0) throw Bad("not a saved world");
            Skip(8);
            if (Int() != 1 || Int() != 0) throw Bad("not a saved world");
            while (true)
            {
                if (_open.TryPop(out var top))
                {
                    if (top.Class is { Members: var members } c)
                    {
                        while (top.Next < members.Length && members[top.Next] != 0)
                        {
                            if (top.Next == c.Told) Tell(members[top.Next]);
                            Value(members[top.Next++]);
                        }
                        if (top.Next == members.Length) continue; // all of it is read
                        _runNext = top.Next == c.Told && c.Name == Game + "WorldSave";
                        top.Next++;
                    }
                    else if (top.Places-- == 0) continue;
                    _open.Push(top);
                }
                byte record = Byte();
                while (record == 12) { Int(); Text(); record = Byte(); } // the name of a library: goes before what needs it
                if (record == 11)
                {
                    if (_open.Count > 0 || _classes.Count == 0) throw Bad("the file ends too early");
                    return;
                }
                Record(record);
            }
        }

        /// <summary>A plain value that About wants comes next.</summary>
        private void Tell(byte type)
        {
            if (type == 8 && file.Length - _at >= 4) About = About with { Version = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(_at)) };
            if (type == 6 && file.Length - _at >= 8) About = About with { Seconds = BinaryPrimitives.ReadDoubleLittleEndian(file.AsSpan(_at)) };
        }

        private void Record(byte record)
        {
            switch (record)
            {
                case 1: // another object of a class that came before
                {
                    Int();
                    if (!_classes.TryGetValue(Int(), out var known)) throw Bad("an object without a class");
                    Enter(new Open { Class = known });
                    break;
                }
                case 4 or 5: // an object with its class; 5: of a library
                {
                    int id = Int();
                    var name = Text();
                    if (_classes.Count == 0 && !name.StartsWith(Root + "[[QuadrillionCarrots.WorldSave,", StringComparison.Ordinal)) throw Bad($"a '{Short(name)}', not a world");
                    Check(name);
                    int count = Int();
                    if (count < 0 || count > file.Length - _at) throw Bad("a class with an impossible size");
                    var (wanted, told) = (Wanted(name), -1);
                    for (int i = 0; i < count; i++) if (Text() == wanted) told = i;
                    var kinds = Take(count).ToArray();
                    var members = new byte[count];
                    for (int i = 0; i < count; i++) members[i] = TypeInfo(kinds[i], check: false);
                    if (record == 5) Int();
                    Enter(new Open { Class = _classes[id] = new(name, members, told) });
                    break;
                }
                case 6: Int(); Text(); break; // a string
                case 7: // a list of anything
                {
                    Int();
                    if (Byte() > 1 || Int() != 1) throw Bad("a list the game doesn't write"); // several dimensions, or not from 0
                    int length = Int();
                    byte kind = Byte(), plain = TypeInfo(kind, check: true);
                    if (plain != 0) Values(plain, length); else List(length);
                    break;
                }
                case 8: Value(Byte()); break; // a plain value where any object can be
                case 9: Int(); break; // an object from elsewhere in the file
                case 10: break; // nothing
                case 13: Empty(Byte()); break;
                case 14: Empty(Int()); break;
                case 15: { Int(); int length = Int(); Values(Byte(), length); break; }
                case 16 or 17: Int(); List(Int()); break; // objects, strings
                default: throw Bad($"record {record}, which the game doesn't write");
            }
        }

        /// <summary>What a member or the places of a list are: gives the plain type, 0 when each is a record of its own.</summary>
        private byte TypeInfo(byte kind, bool check)
        {
            switch (kind)
            {
                case 0: return Byte() is > 0 and var plain ? plain : throw Bad("an unknown kind of value");
                case 1 or 2 or 5 or 6: return 0; // string, object, lists of those
                case 7: Byte(); return 0; // a list of plain values
                case 3 or 4: // 4: of a library
                {
                    var name = Text();
                    if (kind == 4) Int();
                    if (check) Check(name); // the list itself is created; what a member may hold comes with its own name
                    return 0;
                }
                default: throw Bad("an unknown kind of value");
            }
        }

        private void Enter(Open o)
        {
            if (_open.Count >= MaxDepth) throw Bad("too many objects inside each other");
            if (_runNext && o.Class is { Name: "System.Guid" } && file.Length - _at >= 16) About = About with { Run = new(file.AsSpan(_at, 16)) };
            _runNext = false;
            _open.Push(o);
        }

        private void List(int length)
        {
            if (length < 0 || (_places += length) > MaxPlaces) throw Bad("a list with an impossible length");
            Enter(new Open { Places = length });
        }

        /// <summary>Several empty places in a row; the first is already counted.</summary>
        private void Empty(int count)
        {
            if (count < 1 || !_open.TryPop(out var list) || list.Class != null || list.Places < count - 1) throw Bad("empty places outside of a list");
            list.Places -= count - 1;
            _open.Push(list);
        }

        private void Values(byte type, int length)
        {
            if (length < 0 || length > file.Length - _at) throw Bad("a list with an impossible length"); // each takes a byte at least
            if (Size(type) is > 0 and var size) { if ((long)size * length > file.Length - _at) throw Bad("the file ends too early"); Skip(size * length); }
            else for (int i = 0; i < length; i++) Value(type);
        }

        private void Value(byte type)
        {
            if (Size(type) is > 0 and var size) Skip(size);
            else if (type is 5 or 18) Text(); // decimal, string
            else if (type == 3) Skip(Byte() switch { < 0x80 => 0, < 0xE0 => 1, < 0xF0 => 2, _ => throw Bad("a broken character") });
            else throw Bad("an unknown kind of value");
        }

        private static int Size(byte type) => type switch
        {
            1 or 2 or 10 => 1, // bool, byte, sbyte
            7 or 14 => 2, // short, ushort
            8 or 11 or 15 => 4, // int, float, uint
            6 or 9 or 12 or 13 or 16 => 8, // double, long, TimeSpan, DateTime, ulong
            _ => 0,
        };

        private ReadOnlySpan<byte> Take(int n)
        {
            if (n < 0 || n > file.Length - _at) throw Bad("the file ends too early");
            _at += n;
            return file.AsSpan(_at - n, n);
        }

        private void Skip(int n) => Take(n);
        private byte Byte() => Take(1)[0];
        private int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

        private string Text()
        {
            int length = 0;
            for (int shift = 0; ; shift += 7)
            {
                byte b = Byte();
                length |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                if (shift >= 21) throw Bad("a text with an impossible length");
            }
            return Encoding.UTF8.GetString(Take(length));
        }
    }
}
