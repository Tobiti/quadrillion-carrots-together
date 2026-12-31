using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Qcmp;

/// <summary>
/// The pictures, models and sounds that mods bring: textures/NAME.png or .jpg, models/NAME.obj and sounds/NAME.wav in
/// their zips take the place of the game's asset called NAME (Content does that). Read and checked here before the game
/// sees any of it. No game calls: harness/modcheck compiles this file.
/// </summary>
internal static class ContentFiles
{
    public sealed record Sound(float[] Samples, int Channels, int Rate);
    /// <summary>Unity's axes and winding. Colours: RGBA, or null. Parts: triangles, one list per material.</summary>
    public sealed record Model(float[] Vertices, float[] Normals, float[] Uvs, float[]? Colours, int[][] Parts);

    private const int MaxFile = 64 << 20, MaxSide = 4096, MaxVertices = 500_000, MaxCorners = 3_000_000;

    /// <summary>What one mod brings.</summary>
    public sealed class Pack
    {
        public readonly Dictionary<string, byte[]> Textures = new();
        public readonly Dictionary<string, Model> Models = new();
        public readonly Dictionary<string, Sound> Sounds = new();
        /// <summary>These replace nothing of the game's: ModEmotes has them.</summary>
        public readonly List<ModEmote> Emotes = new();
        /// <summary>Of what takes the place of something.</summary>
        public int Count => Textures.Count + Models.Count + Sounds.Count;

        /// <summary>Whether this is one of them, the very same object: Merge copies none.</summary>
        public bool Has(object file) =>
            Textures.Values.Concat<object>(Models.Values).Concat(Sounds.Values).Contains(file, ReferenceEqualityComparer.Instance);

        /// <summary>Adds another mod's, except what is here already: returns those names.</summary>
        public List<string> Merge(Pack from)
        {
            var taken = new List<string>();
            void Add<T>(Dictionary<string, T> to, Dictionary<string, T> items)
            {
                foreach (var (name, item) in items)
                    if (!to.TryAdd(name, item)) taken.Add(name);
            }
            Add(Textures, from.Textures);
            Add(Models, from.Models);
            Add(Sounds, from.Sounds);
            Emotes.AddRange(from.Emotes);
            return taken;
        }
    }

    public sealed class BadFile(string message) : Exception(message);

    /// <summary>What kind of content a zip entry is, and the name of the asset it replaces or of the emote it adds.</summary>
    public static (string folder, string name)? Kind(string path)
    {
        var parts = path.Split('/');
        if (parts.Length != 2) return null;
        string folder = parts[0].ToLowerInvariant(), name = Path.GetFileNameWithoutExtension(parts[1]), type = Path.GetExtension(parts[1]).ToLowerInvariant();
        return name.Length > 0 && (folder, type) is ("textures", ".png" or ".jpg" or ".jpeg") or ("models", ".obj") or ("sounds", ".wav") or ("emotes", ".json") ? (folder, name) : null;
    }

    /// <summary>Everything a zip brings. Throws BadFile if one of its files can't be used.</summary>
    public static Pack Read(ZipArchive zip, Func<ZipArchiveEntry, long, byte[]> read)
    {
        var pack = new Pack();
        var emoteSounds = new Dictionary<string, Sound>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            var path = e.FullName.Replace('\\', '/');
            if (Kind(path) is not var (folder, name))
            {
                if (path.StartsWith("emotes/", StringComparison.OrdinalIgnoreCase) && e.Name.Length > 0)
                {
                    if (path.Count(c => c == '/') > 1 || !path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) throw new BadFile($"{path}: emotes has only .json files and their .wav sounds, no folders");
                    try { emoteSounds[e.Name] = Wav(read(e, MaxFile)); }
                    catch (BadFile x) { throw new BadFile($"{path}: {x.Message}"); }
                    continue;
                }
                if (path.StartsWith("models/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".mtl", StringComparison.OrdinalIgnoreCase)) continue; // comes with every OBJ
                if (e.Name.Length > 0 && path.Split('/') is [var f, _] && f.ToLowerInvariant() is "textures" or "models" or "sounds")
                    throw new BadFile($"{path}: only .png and .jpg textures, .obj models and .wav sounds can be used");
                continue;
            }
            try
            {
                var data = read(e, MaxFile);
                bool added = folder switch
                {
                    "textures" => pack.Textures.TryAdd(name, Picture(data)),
                    "models" => pack.Models.TryAdd(name, Obj(data)),
                    "emotes" => AddEmote(ModEmote.Read(name, data)),
                    _ => pack.Sounds.TryAdd(name, Wav(data)),
                };
                if (!added) throw new BadFile("there are two of it");
            }
            catch (BadFile x) { throw new BadFile($"{folder}/{e.Name}: {x.Message}"); }
        }
        foreach (var e in pack.Emotes)
            if (e.SoundFile.Length > 0 && !emoteSounds.TryGetValue(e.SoundFile, out e.Sound)) throw new BadFile($"emotes/{e.File}.json: there is no emotes/{e.SoundFile}");
        pack.Emotes.Sort((a, b) => string.CompareOrdinal(a.File, b.File)); // for everyone the same, however the zip was made
        return pack;

        bool AddEmote(ModEmote e)
        {
            if (pack.Emotes.Any(other => other.File.Equals(e.File, StringComparison.OrdinalIgnoreCase))) return false;
            pack.Emotes.Add(e);
            return true;
        }
    }

    /// <summary>Unity decodes it; its size is checked first, as a small file can hold a picture that fills the memory.</summary>
    public static byte[] Picture(ReadOnlySpan<byte> d)
    {
        int width = 0, height = 0;
        if (d.Length > 24 && d.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]))
            (width, height) = (BinaryPrimitives.ReadInt32BigEndian(d[16..]), BinaryPrimitives.ReadInt32BigEndian(d[20..]));
        else if (d.Length > 4 && d[0] == 0xFF && d[1] == 0xD8)
        {
            for (int i = 2; i + 9 < d.Length && d[i] == 0xFF; i += 2 + BinaryPrimitives.ReadUInt16BigEndian(d[(i + 2)..]))
            {
                if (d[i + 1] is < 0xC0 or > 0xCF or 0xC4 or 0xC8 or 0xCC) continue; // not the frame header
                (height, width) = (BinaryPrimitives.ReadUInt16BigEndian(d[(i + 5)..]), BinaryPrimitives.ReadUInt16BigEndian(d[(i + 7)..]));
                break;
            }
        }
        else throw new BadFile("not a PNG or JPEG picture");
        if (width is < 1 or > MaxSide || height is < 1 or > MaxSide) throw new BadFile($"the picture must be 1 to {MaxSide} pixels wide and high");
        return d.ToArray();
    }

    /// <summary>RGBA from the bottom, as Unity has it, to a picture that Unity can load.</summary>
    public static byte[] Png(int width, int height, byte[] pixels)
    {
        var rows = new MemoryStream();
        using (var z = new ZLibStream(rows, CompressionLevel.Fastest, leaveOpen: true))
            for (int y = height - 1; y >= 0; y--)
            {
                z.WriteByte(0);
                z.Write(pixels, y * width * 4, width * 4);
            }
        var png = new MemoryStream();
        var number = new byte[4];
        void Number(uint n) { BinaryPrimitives.WriteUInt32BigEndian(number, n); png.Write(number); }
        void Chunk(string kind, byte[] data)
        {
            Number((uint)data.Length);
            byte[] all = [.. Encoding.ASCII.GetBytes(kind), .. data];
            png.Write(all);
            uint crc = uint.MaxValue;
            foreach (byte b in all)
            {
                crc ^= b;
                for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ (0xEDB88320 & (0 - (crc & 1)));
            }
            Number(~crc);
        }
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8; // bits
        header[9] = 6; // RGBA
        Chunk("IHDR", header);
        Chunk("IDAT", rows.ToArray());
        Chunk("IEND", []);
        return png.ToArray();
    }

    /// <summary>PCM of 8, 16, 24 or 32 bits, or 32-bit float; mono or stereo.</summary>
    public static Sound Wav(ReadOnlySpan<byte> d)
    {
        if (d.Length < 12 || !d.StartsWith("RIFF"u8) || !d[8..].StartsWith("WAVE"u8)) throw new BadFile("not a WAV sound");
        int format = 0, channels = 0, rate = 0, bits = 0;
        for (long at = 12; at + 8 <= d.Length;)
        {
            var id = d.Slice((int)at, 4);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(d[((int)at + 4)..]);
            var body = d.Slice((int)at + 8, (int)Math.Min(size, d.Length - at - 8)); // some programs write a wrong size for the last one
            if (id.SequenceEqual("fmt "u8) && body.Length >= 16)
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(body);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
                if (format == 0xFFFE && body.Length >= 26) format = BinaryPrimitives.ReadUInt16LittleEndian(body[24..]); // "extensible"
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (channels is not (1 or 2)) throw new BadFile("the sound must be mono or stereo");
                if (rate is < 8000 or > 192000) throw new BadFile("the sound must have 8000 to 192000 samples a second");
                if ((format, bits) is not ((1, 8 or 16 or 24 or 32) or (3, 32))) throw new BadFile("save the sound as 16-bit PCM");
                int bytes = bits / 8, n = body.Length / (bytes * channels) * channels;
                if (n == 0) throw new BadFile("the sound is empty");
                var samples = new float[n];
                for (int i = 0; i < n; i++)
                {
                    var s = body[(i * bytes)..];
                    float v = bits switch
                    {
                        8 => (s[0] - 128) / 128f,
                        16 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
                        24 => ((s[0] << 8 | s[1] << 16 | s[2] << 24) >> 8) / 8388608f,
                        _ => format == 3 ? BinaryPrimitives.ReadSingleLittleEndian(s) : BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
                    };
                    samples[i] = float.IsFinite(v) ? Math.Clamp(v, -1f, 1f) : 0;
                }
                return new Sound(samples, channels, rate);
            }
            at += 8 + size + (size & 1);
        }
        throw new BadFile("there is no sound in it");
    }

    /// <summary>Wavefront OBJ, turned to Unity's axes the way Unity's own importer does it (x the other way).</summary>
    public static Model Obj(byte[] data)
    {
        List<float> v = [], vt = [], vn = [], vc = [], outV = [], outN = [], outT = [], outC = [];
        var parts = new List<List<int>>();
        var byMaterial = new Dictionary<string, List<int>>();
        var known = new Dictionary<(int, int, int), int>();
        List<int>? part = null;
        bool normals = true, colours = false;
        int corners = 0, line = 0;
        var face = new List<int>();

        float Number(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && MathF.Abs(f) < 1e6f
            ? f : throw new BadFile($"bad number on line {line}");
        void Numbers(string[] w, List<float> to, int n)
        {
            if (w.Length <= n) throw new BadFile($"too few numbers on line {line}");
            for (int i = 1; i <= n; i++) to.Add(Number(w[i]));
        }
        int Index(string s, int count, bool must)
        {
            if (s.Length == 0 && !must) return -1;
            if (!int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int i)) throw new BadFile($"bad face on line {line}");
            i = i > 0 ? i - 1 : count + i; // -1 is the last one so far
            return i >= 0 && i < count ? i : throw new BadFile($"the face on line {line} uses a point that isn't there");
        }

        using var r = new StreamReader(new MemoryStream(data), Encoding.UTF8);
        while (r.ReadLine() is { } text)
        {
            line++;
            var w = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (w.Length == 0) continue;
            switch (w[0])
            {
                case "v":
                    Numbers(w, v, 3);
                    if (w.Length < 7) { vc.AddRange([1, 1, 1]); break; }
                    colours = true; // "v x y z r g b", as Blender writes them
                    for (int i = 4; i < 7; i++) vc.Add(Math.Clamp(Number(w[i]), 0, 1));
                    break;
                case "vt": Numbers(w, vt, 2); break;
                case "vn": Numbers(w, vn, 3); break;
                case "usemtl":
                    var material = string.Join(' ', w.Skip(1));
                    if (!byMaterial.TryGetValue(material, out part)) parts.Add(byMaterial[material] = part = []);
                    break;
                case "f":
                    if (w.Length < 4) throw new BadFile($"bad face on line {line}");
                    if (part == null) parts.Add(byMaterial[""] = part = []);
                    face.Clear();
                    foreach (var corner in w.Skip(1))
                    {
                        var c = corner.Split('/');
                        var key = (Index(c[0], v.Count / 3, true), Index(c.Length > 1 ? c[1] : "", vt.Count / 2, false), Index(c.Length > 2 ? c[2] : "", vn.Count / 3, false));
                        if (!known.TryGetValue(key, out int at))
                        {
                            var (p, t, n) = key;
                            known[key] = at = outV.Count / 3;
                            outV.AddRange([-v[p * 3], v[p * 3 + 1], v[p * 3 + 2]]);
                            outC.AddRange([vc[p * 3], vc[p * 3 + 1], vc[p * 3 + 2], 1]);
                            outT.AddRange(t < 0 ? [0, 0] : [vt[t * 2], vt[t * 2 + 1]]);
                            normals &= n >= 0;
                            outN.AddRange(n < 0 ? [0, 0, 0] : [-vn[n * 3], vn[n * 3 + 1], vn[n * 3 + 2]]);
                        }
                        face.Add(at);
                    }
                    for (int i = 2; i < face.Count; i++) part.AddRange([face[0], face[i], face[i - 1]]); // mirrored: the other way round
                    corners += (face.Count - 2) * 3;
                    break;
            }
            if (v.Count > MaxVertices * 3 || outV.Count > MaxVertices * 3 || vt.Count > MaxVertices * 6 || vn.Count > MaxVertices * 6 || corners > MaxCorners)
                throw new BadFile($"the model is too large (at most {MaxVertices} points and {MaxCorners / 3} triangles)");
        }
        parts.RemoveAll(p => p.Count == 0);
        if (parts.Count == 0) throw new BadFile("there is no model in it");
        var model = new Model(outV.ToArray(), outN.ToArray(), outT.ToArray(), colours ? outC.ToArray() : null, parts.Select(p => p.ToArray()).ToArray());
        if (!normals) MakeNormals(model);
        return model;
    }

    /// <summary>For models saved without them: each corner gets the average of the faces around it.</summary>
    private static void MakeNormals(Model m)
    {
        var (v, n) = (m.Vertices, m.Normals);
        Array.Clear(n);
        foreach (var part in m.Parts)
            for (int i = 0; i < part.Length; i += 3)
            {
                int a = part[i] * 3, b = part[i + 1] * 3, c = part[i + 2] * 3;
                float ux = v[b] - v[a], uy = v[b + 1] - v[a + 1], uz = v[b + 2] - v[a + 2], wx = v[c] - v[a], wy = v[c + 1] - v[a + 1], wz = v[c + 2] - v[a + 2];
                float x = uy * wz - uz * wy, y = uz * wx - ux * wz, z = ux * wy - uy * wx;
                foreach (int k in (ReadOnlySpan<int>)[a, b, c]) { n[k] += x; n[k + 1] += y; n[k + 2] += z; }
            }
        for (int i = 0; i < n.Length; i += 3)
        {
            float l = MathF.Sqrt(n[i] * n[i] + n[i + 1] * n[i + 1] + n[i + 2] * n[i + 2]);
            if (l > 0) { n[i] /= l; n[i + 1] /= l; n[i + 2] /= l; } else n[i + 1] = 1;
        }
    }
}
