// Lists every class of one of the game's assemblies with its fields and methods, straight from the game's DLL and without
// starting the game. Usage: classlist <game folder> <out.txt> [assembly, default Assembly-CSharp] [--code]
// --code adds the interfaces, and what each method's code looks like (Code.cs): adapt.py recognizes by it what got another name.
using System.Runtime.InteropServices;

unsafe static class Program
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint LoadLibraryExW(string path, nint file, uint flags);
    static nint _dll;

    static nint P(string export) => NativeLibrary.GetExport(_dll, export);
    static string S(nint utf8) => Marshal.PtrToStringUTF8(utf8) ?? "?";
    static nint Ask(string export, nint of) => ((delegate* unmanaged<nint, nint>)P(export))(of);
    static uint Flags(nint method) { uint impl; return ((delegate* unmanaged<nint, uint*, uint>)P("il2cpp_method_get_flags"))(method, &impl); }

    static int Main(string[] a)
    {
        bool withCode = a.Contains("--code");
        a = [.. a.Where(x => x != "--code")];
        if (a.Length < 2) { Console.WriteLine("usage: classlist <game folder> <out.txt> [assembly] [--code]"); return 2; }
        string game = Path.GetFullPath(a[0]), assembly = a.Length > 2 ? a[2] : "Assembly-CSharp";
        _dll = LoadLibraryExW(Path.Combine(game, "GameAssembly.dll"), 0, 8); // 8: what it needs is in its folder
        if (_dll == 0) { Console.WriteLine($"can't load GameAssembly.dll from {game}: error {Marshal.GetLastWin32Error()}"); return 1; }
        ((delegate* unmanaged<nint, void>)P("il2cpp_set_data_dir"))(Marshal.StringToCoTaskMemUTF8(Path.Combine(game, "Quadrillion_Carrots_Data", "il2cpp_data")));
        ((delegate* unmanaged<nint, int>)P("il2cpp_init"))(Marshal.StringToCoTaskMemUTF8("classlist"));

        nuint count;
        var assemblies = ((delegate* unmanaged<nint, nuint*, nint*>)P("il2cpp_domain_get_assemblies"))(((delegate* unmanaged<nint>)P("il2cpp_domain_get"))(), &count);
        var images = new List<nint>();
        for (nuint i = 0; i < count; i++) images.Add(Ask("il2cpp_assembly_get_image", assemblies[i]));

        var code = withCode ? new Code(_dll) : null;
        if (code != null)
            foreach (var k in images.SelectMany(Classes))
                foreach (var m in Members("il2cpp_class_get_methods", k))
                    code.Name(*(nint*)m, Name(k) + "." + S(Ask("il2cpp_method_get_name", m)));

        using var w = new StreamWriter(a[1]) { NewLine = "\n" };
        foreach (var k in images.Where(i => S(Ask("il2cpp_image_get_name", i)) == assembly + ".dll").SelectMany(Classes))
        {
            var parent = Ask("il2cpp_class_get_parent", k);
            w.WriteLine($"class {assembly}|{Name(k)} : {(parent == 0 ? "" : S(Ask("il2cpp_class_get_name", parent)))}");
            if (code != null)
                foreach (var i in Members("il2cpp_class_get_interfaces", k)) w.WriteLine($"  implements {S(Ask("il2cpp_type_get_name", Ask("il2cpp_class_get_type", i)))}");
            foreach (var f in Members("il2cpp_class_get_fields", k))
                w.WriteLine($"  field {S(Ask("il2cpp_type_get_name", Ask("il2cpp_field_get_type", f)))} {S(Ask("il2cpp_field_get_name", f))}");
            var fields = code == null ? [] : Layout(k);
            foreach (var m in Members("il2cpp_class_get_methods", k))
            {
                var types = new string[((delegate* unmanaged<nint, uint>)P("il2cpp_method_get_param_count"))(m)];
                for (uint q = 0; q < types.Length; q++) types[q] = S(Ask("il2cpp_type_get_name", ((delegate* unmanaged<nint, uint, nint>)P("il2cpp_method_get_param"))(m, q)));
                var returns = Ask("il2cpp_method_get_return_type", m);
                w.Write($"  method {S(Ask("il2cpp_type_get_name", returns))} {S(Ask("il2cpp_method_get_name", m))}({string.Join(", ", types)})");
                if (code != null)
                    w.Write(" #" + code.Look(*(nint*)m, (Flags(m) & 0x10) != 0 ? Code.This.None : InMemory(returns) ? Code.This.Second : Code.This.First, fields));
                w.WriteLine();
            }
        }
        w.Flush();
        Console.WriteLine("done");
        Console.Out.Flush();
        Environment.Exit(0); // the game's own threads would keep us
        return 0;
    }

    static List<nint> Classes(nint image)
    {
        var list = new List<nint>();
        nuint n = ((delegate* unmanaged<nint, nuint>)P("il2cpp_image_get_class_count"))(image);
        for (nuint i = 0; i < n; i++) list.Add(((delegate* unmanaged<nint, nuint, nint>)P("il2cpp_image_get_class"))(image, i));
        return list;
    }

    static List<nint> Members(string export, nint klass)
    {
        var list = new List<nint>();
        nint iter = 0, x;
        while ((x = ((delegate* unmanaged<nint, nint*, nint>)P(export))(klass, &iter)) != 0) list.Add(x);
        return list;
    }

    /// <summary>"Namespace.Class/Nested".</summary>
    static string Name(nint klass)
    {
        var name = S(Ask("il2cpp_class_get_name", klass));
        if (Ask("il2cpp_class_get_declaring_type", klass) is not 0 and var outer) return Name(outer) + "/" + name;
        var ns = S(Ask("il2cpp_class_get_namespace", klass));
        return ns == "" ? name : ns + "." + name;
    }

    static bool IsValue(nint klass) => ((delegate* unmanaged<nint, byte>)P("il2cpp_class_is_valuetype"))(klass) != 0;

    /// <summary>Whether a method returns this through a pointer that the caller passes first: structs that don't fit a register.</summary>
    static bool InMemory(nint type)
    {
        var k = Ask("il2cpp_class_from_type", type);
        uint align;
        return S(Ask("il2cpp_type_get_name", type)) != "System.Void" && k != 0 && IsValue(k)
               && ((delegate* unmanaged<nint, uint*, int>)P("il2cpp_class_value_size"))(k, &align) is not (1 or 2 or 4 or 8);
    }

    /// <summary>Where an object of this class has its fields, those of the classes it derives from too.</summary>
    static SortedList<long, string> Layout(nint klass)
    {
        var fields = new SortedList<long, string>();
        int header = IsValue(klass) ? 0x10 : 0; // the offsets count it for structs too, which have none
        for (var k = klass; k != 0; k = Ask("il2cpp_class_get_parent", k))
            foreach (var f in Members("il2cpp_class_get_fields", k))
                if ((((delegate* unmanaged<nint, int>)P("il2cpp_field_get_flags"))(f) & 0x10) == 0)
                    fields.TryAdd((long)((delegate* unmanaged<nint, nuint>)P("il2cpp_field_get_offset"))(f) - header, S(Ask("il2cpp_field_get_name", f)));
        return fields;
    }
}
