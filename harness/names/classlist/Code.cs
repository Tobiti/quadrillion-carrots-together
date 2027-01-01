using System.Text;
using System.Text.RegularExpressions;
using Iced.Intel;

/// <summary>
/// What a method's code looks like, in a few characters that stay the same when the game is built again: which instructions on
/// which registers, which fields of its object it uses and which methods it calls, as far as those have readable names. Left out
/// are addresses, as they move with every build.
/// "12.9a3f01c2.77e0b1d4.&lt;64 digits&gt;": how many instructions (with a ~ if they name nothing); a checksum without the other
/// numbers in the code (constants, offsets of fields in other objects, which move when a class gets another field); one with them;
/// and 32 samples of all runs of three instructions: as many as are equal in two methods, as much of their code is (MinHash).
/// </summary>
unsafe sealed class Code(nint dll)
{
    /// <summary>In which argument a method gets its object.</summary>
    public enum This { None, First, Second }

    private const int Samples = 32;
    private static readonly Register[] LostInCalls = [Register.RAX, Register.RCX, Register.RDX, Register.R8, Register.R9, Register.R10, Register.R11];
    private static readonly Regex Scrambled = new(@"(?<=^|[./])[a-z]{1,4}(?=$|[./])");
    private static readonly Regex Number = new(@"(?<=__|\||DisplayClass)\d+(_\d+)?"); // the compiler's: a place in the class, as stem() in match.py says
    private readonly Dictionary<nint, string> _names = [];
    private readonly Dictionary<uint, (uint End, bool Continues)> _functions = Functions(dll);
    private readonly InstructionInfoFactory _uses = new();

    /// <summary>From the DLL's exception directory: where each function begins and ends, and if it only continues the one before it.</summary>
    private static Dictionary<uint, (uint, bool)> Functions(nint dll)
    {
        uint* directory = (uint*)(dll + *(int*)(dll + 0x3C) + 24 + 112 + 3 * 8);
        uint* table = (uint*)(dll + (nint)directory[0]);
        var functions = new Dictionary<uint, (uint, bool)>();
        for (uint i = 0; i < directory[1] / 12; i++)
            functions[table[i * 3]] = (table[i * 3 + 1], (*((byte*)dll + table[i * 3 + 2]) >> 3 & 4) != 0);
        return functions;
    }

    /// <summary>Tells whose code is there. The linker gives methods with equal code the same one: then it's nobody's.</summary>
    public void Name(nint code, string name)
    {
        name = Number.Replace(Scrambled.Replace(name, "?"), "");
        if (code != 0) _names[code] = _names.TryGetValue(code, out var other) && other != name ? "" : name;
    }

    public string Look(nint code, This self, SortedList<long, string> fields)
    {
        if (code == 0) return "-";
        uint begin = (uint)(code - dll), end = begin + 4096; // a small one that calls nobody isn't in the table: up to its last ret
        bool inTable = _functions.TryGetValue(begin, out var f);
        if (inTable) for (end = f.End; _functions.TryGetValue(end, out var more) && more.Continues;) end = more.End;
        var decoder = Iced.Intel.Decoder.Create(64, new Reader((byte*)code, (int)(end - begin)));
        decoder.IP = (ulong)code;

        List<string> shape = [], exact = [];
        HashSet<Register> me = self == This.None ? [] : [self == This.First ? Register.RCX : Register.RDX]; // registers with the object in them
        ulong furthest = 0;
        bool named = false;
        while (decoder.IP < (ulong)dll + end)
        {
            var i = decoder.Decode();
            if (i.IsInvalid) break;
            if (i.Mnemonic is Mnemonic.Int3 or Mnemonic.Nop) continue;
            var (text, name, numbers) = Describe(i, me, fields);
            named |= name != "";
            shape.Add(text + name);
            exact.Add(text + name + numbers);
            Follow(i, me);
            if (i.FlowControl is FlowControl.ConditionalBranch or FlowControl.UnconditionalBranch && !_functions.ContainsKey((uint)(i.NearBranchTarget - (ulong)dll)))
                furthest = Math.Max(furthest, i.NearBranchTarget);
            if (!inTable && i.FlowControl is FlowControl.Return or FlowControl.UnconditionalBranch && i.NextIP > furthest) break;
        }

        var least = new ulong[Samples];
        Array.Fill(least, ulong.MaxValue);
        for (int i = -2; i < shape.Count; i++)
        {
            ulong run = Hash(string.Join('|', Enumerable.Range(i, 3).Select(x => x < 0 || x >= shape.Count ? "" : shape[x])));
            for (uint s = 0; s < Samples; s++) least[s] = Math.Min(least[s], Mix(run + s * 0x9E3779B97F4A7C15));
        }
        return $"{shape.Count}{(named ? "" : "~")}.{(uint)Hash(string.Join('|', shape)):x8}.{(uint)Hash(string.Join('|', exact)):x8}."
               + string.Concat(least.Select(x => $"{(byte)x:x2}"));
    }

    private (string text, string name, string numbers) Describe(in Instruction i, HashSet<Register> me, SortedList<long, string> fields)
    {
        if (i.IsCallNear || i.IsJmpNear || i.IsJmpShort)
            return (i.Mnemonic.ToString(), _names.TryGetValue((nint)i.NearBranchTarget, out var callee) && callee != "" ? " " + callee : "", "");
        StringBuilder text = new(i.Mnemonic.ToString()), numbers = new();
        string name = "";
        for (int o = 0; o < i.OpCount; o++)
        {
            var kind = i.GetOpKind(o);
            if (kind == OpKind.Register) text.Append(' ').Append(i.GetOpRegister(o));
            else if (kind == OpKind.Memory)
            {
                text.Append($" {i.MemorySize}[{i.MemoryBase}+{i.MemoryIndex}*{i.MemoryIndexScale}]");
                long offset = (long)i.MemoryDisplacement64;
                if (me.Contains(i.MemoryBase) && fields.LastOrDefault(f => f.Key <= offset) is { Value: not null } field)
                    name = $" {field.Value}+{offset - field.Key:x}";
                else if (!i.IsIPRelativeMemoryOperand) numbers.Append($" {offset:x}");
            }
            else if (kind is >= OpKind.Immediate8 and <= OpKind.Immediate32to64) { text.Append(" n"); numbers.Append($" {i.GetImmediate(o):x}"); }
        }
        return (text.ToString(), name, numbers.ToString());
    }

    /// <summary>Which registers have the object in them after this instruction. Takes no notice of branches: it does the same in both builds.</summary>
    private void Follow(in Instruction i, HashSet<Register> me)
    {
        if (me.Count == 0) return;
        bool copied = i.Mnemonic == Mnemonic.Mov && i.Op0Kind == OpKind.Register && i.Op1Kind == OpKind.Register && me.Contains(i.Op1Register);
        if (i.FlowControl is FlowControl.Call or FlowControl.IndirectCall) me.ExceptWith(LostInCalls);
        foreach (var used in _uses.GetInfo(i).GetUsedRegisters())
            if (used.Access is OpAccess.Write or OpAccess.ReadWrite or OpAccess.CondWrite or OpAccess.ReadCondWrite) me.Remove(used.Register.GetFullRegister());
        if (copied) me.Add(i.Op0Register);
    }

    private static ulong Hash(string s) // FNV-1a
    {
        ulong h = 14695981039346656037;
        foreach (var b in Encoding.UTF8.GetBytes(s)) h = (h ^ b) * 1099511628211;
        return Mix(h);
    }

    private static ulong Mix(ulong x)
    {
        x = (x ^ x >> 30) * 0xBF58476D1CE4E5B9;
        x = (x ^ x >> 27) * 0x94D049BB133111EB;
        return x ^ x >> 31;
    }

    private sealed class Reader(byte* at, int length) : CodeReader
    {
        private int _next;
        public override int ReadByte() => _next < length ? at[_next++] : -1;
    }
}
