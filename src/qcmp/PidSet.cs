using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Qcmp;

/// <summary>A set of carrot ids made to be checked against every carrot in the world: one bit per id, so a look costs
/// about as much as comparing two numbers.</summary>
internal sealed class PidSet
{
    private ulong[] _bits = new ulong[1024];
    /// <summary>One bit for all ids with the same id / 1024 % 128: never missing for one that is in the set.</summary>
    private Vector128<byte> _rough;
    public int Count { get; private set; }

    public bool Contains(int pid)
    {
        uint word = (uint)pid >> 6; // a negative id lands far past the end
        return word < (uint)_bits.Length && (_bits[word] >> (pid & 63) & 1) != 0;
    }

    /// <summary>False when it was in already, or isn't an id a carrot can have.</summary>
    public bool Add(int pid)
    {
        if (pid < 0 || Contains(pid)) return false;
        int word = pid >> 6;
        if (word >= _bits.Length) Array.Resize(ref _bits, Math.Max(word + 1, _bits.Length * 2));
        _bits[word] |= 1UL << (pid & 63);
        int block = pid >> 10 & 127;
        _rough = _rough.WithElement(block >> 3, (byte)(_rough.GetElement(block >> 3) | 1 << (block & 7)));
        Count++;
        return true;
    }

    public bool Remove(int pid)
    {
        if (!Contains(pid)) return false;
        _bits[pid >> 6] &= ~(1UL << (pid & 63));
        Count--;
        return true;
    }

    /// <summary>Index of the first id at or after start that is in the set, or -1.</summary>
    public unsafe int IndexIn(int* ids, int len, int start)
    {
        int i = start;
        if (Ssse3.IsSupported)
        {
            // Sixteen at a time against the rough bits. The ids in a chunk are neighbours, so nearly always that's enough.
            var bits = Vector128.Create((byte)1, 2, 4, 8, 16, 32, 64, 128, 1, 2, 4, 8, 16, 32, 64, 128);
            for (; i <= len - 16; i += 16)
            {
                var blocks = Sse2.PackUnsignedSaturate(Sse2.PackSignedSaturate(Blocks(ids + i), Blocks(ids + i + 4)),
                    Sse2.PackSignedSaturate(Blocks(ids + i + 8), Blocks(ids + i + 12)));
                var parts = Ssse3.Shuffle(_rough, (blocks.AsUInt16() >>> 3).AsByte() & Vector128.Create((byte)15));
                if ((parts & Ssse3.Shuffle(bits, blocks)) == Vector128<byte>.Zero) continue;
                for (int k = i; k < i + 16; k++) if (Contains(ids[k])) return k;
            }
        }
        for (; i < len; i++) if (Contains(ids[i])) return i;
        return -1;
    }

    private static unsafe Vector128<int> Blocks(int* ids) => Vector128.Load(ids) >>> 10 & Vector128.Create(127);
}
