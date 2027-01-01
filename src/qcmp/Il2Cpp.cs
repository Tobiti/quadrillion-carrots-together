using System.Runtime.InteropServices;
using System.Text;

namespace Qcmp;

/// <summary>Thin binding over the IL2CPP C API exported by GameAssembly.dll.</summary>
internal static unsafe class Il2Cpp
{
    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
    [DllImport("kernel32")] private static extern nint GetProcAddress(nint module, [MarshalAs(UnmanagedType.LPStr)] string name);

    public static nint Module;

    private static delegate* unmanaged<nint> _get_corlib;
    private static delegate* unmanaged<nint> _domain_get;
    private static delegate* unmanaged<nint, nint> _thread_attach;
    private static delegate* unmanaged<nint, nuint*, nint*> _domain_get_assemblies;
    private static delegate* unmanaged<nint, nint> _assembly_get_image;
    private static delegate* unmanaged<nint, nint> _image_get_name;
    private static delegate* unmanaged<nint, byte*, byte*, nint> _class_from_name;
    private static delegate* unmanaged<nint, byte*, int, nint> _class_get_method_from_name;
    private static delegate* unmanaged<nint, byte*, nint> _class_get_field_from_name;
    private static delegate* unmanaged<nint, nint> _class_get_type;
    private static delegate* unmanaged<nint, nint> _class_get_name;
    private static delegate* unmanaged<nint, nint> _type_get_object;
    private static delegate* unmanaged<nint, nuint> _field_get_offset;
    private static delegate* unmanaged<nint, void*, void> _field_static_get_value;
    private static delegate* unmanaged<nint, nint, void**, nint*, nint> _runtime_invoke;
    private static delegate* unmanaged<byte*, nint> _string_new;
    private static delegate* unmanaged<nint, void*> _object_unbox;
    private static delegate* unmanaged<nint, nint> _object_get_class;
    private static delegate* unmanaged<nint, byte, nint> _gchandle_new;
    private static delegate* unmanaged<nint, nint> _gchandle_get_target;
    private static delegate* unmanaged<nint, void> _gchandle_free;
    private static delegate* unmanaged<byte*, nint> _resolve_icall;
    private static delegate* unmanaged<nint, nint, nint> _value_box;

    private static readonly Dictionary<string, nint> Images = new(), Procs = new();
    private static readonly Dictionary<(nint klass, string name, int argc), nint> Methods = new();

    /// <summary>When the game's code was built, from its header: another one for every build.</summary>
    public static uint BuildStamp => *(uint*)(Module + *(int*)(Module + 0x3C) + 8);

    public static bool TryBind()
    {
        Module = GetModuleHandleW("GameAssembly.dll");
        if (Module == 0) return false;
        _get_corlib = (delegate* unmanaged<nint>)Proc("il2cpp_get_corlib");
        _domain_get = (delegate* unmanaged<nint>)Proc("il2cpp_domain_get");
        _thread_attach = (delegate* unmanaged<nint, nint>)Proc("il2cpp_thread_attach");
        _domain_get_assemblies = (delegate* unmanaged<nint, nuint*, nint*>)Proc("il2cpp_domain_get_assemblies");
        _assembly_get_image = (delegate* unmanaged<nint, nint>)Proc("il2cpp_assembly_get_image");
        _image_get_name = (delegate* unmanaged<nint, nint>)Proc("il2cpp_image_get_name");
        _class_from_name = (delegate* unmanaged<nint, byte*, byte*, nint>)Proc("il2cpp_class_from_name");
        _class_get_method_from_name = (delegate* unmanaged<nint, byte*, int, nint>)Proc("il2cpp_class_get_method_from_name");
        _class_get_field_from_name = (delegate* unmanaged<nint, byte*, nint>)Proc("il2cpp_class_get_field_from_name");
        _class_get_type = (delegate* unmanaged<nint, nint>)Proc("il2cpp_class_get_type");
        _class_get_name = (delegate* unmanaged<nint, nint>)Proc("il2cpp_class_get_name");
        _type_get_object = (delegate* unmanaged<nint, nint>)Proc("il2cpp_type_get_object");
        _field_get_offset = (delegate* unmanaged<nint, nuint>)Proc("il2cpp_field_get_offset");
        _field_static_get_value = (delegate* unmanaged<nint, void*, void>)Proc("il2cpp_field_static_get_value");
        _runtime_invoke = (delegate* unmanaged<nint, nint, void**, nint*, nint>)Proc("il2cpp_runtime_invoke");
        _string_new = (delegate* unmanaged<byte*, nint>)Proc("il2cpp_string_new");
        _object_unbox = (delegate* unmanaged<nint, void*>)Proc("il2cpp_object_unbox");
        _object_get_class = (delegate* unmanaged<nint, nint>)Proc("il2cpp_object_get_class");
        _gchandle_new = (delegate* unmanaged<nint, byte, nint>)Proc("il2cpp_gchandle_new");
        _gchandle_get_target = (delegate* unmanaged<nint, nint>)Proc("il2cpp_gchandle_get_target");
        _gchandle_free = (delegate* unmanaged<nint, void>)Proc("il2cpp_gchandle_free");
        _resolve_icall = (delegate* unmanaged<byte*, nint>)Proc("il2cpp_resolve_icall");
        _value_box = (delegate* unmanaged<nint, nint, nint>)Proc("il2cpp_value_box");
        return true;
    }

    public static nint RuntimeInvokeExport => Proc("il2cpp_runtime_invoke");

    /// <summary>Finds an overload by exact parameter type names (e.g. "System.Type"), skipping generic methods.</summary>
    public static nint Method(nint klass, string name, params string[] paramTypes)
    {
        var getMethods = (delegate* unmanaged<nint, nint*, nint>)Proc("il2cpp_class_get_methods");
        var getName = (delegate* unmanaged<nint, nint>)Proc("il2cpp_method_get_name");
        var getCount = (delegate* unmanaged<nint, uint>)Proc("il2cpp_method_get_param_count");
        var getParam = (delegate* unmanaged<nint, uint, nint>)Proc("il2cpp_method_get_param");
        var typeName = (delegate* unmanaged<nint, nint>)Proc("il2cpp_type_get_name");
        var isGeneric = (delegate* unmanaged<nint, byte>)Proc("il2cpp_method_is_generic");
        var now = Names.Method(FullName(klass), name, paramTypes);
        nint iter = 0, m;
        while ((m = getMethods(klass, &iter)) != 0)
        {
            var n = Marshal.PtrToStringUTF8(getName(m));
            if ((n != name && n != now) || isGeneric(m) != 0) continue;
            if (getCount(m) != paramTypes.Length) continue;
            bool match = true;
            for (uint i = 0; i < paramTypes.Length && match; i++)
                match = Marshal.PtrToStringUTF8(typeName(getParam(m, i))) == paramTypes[i];
            if (match) return Checked(m, name, takes: string.Join(';', paramTypes));
        }
        throw new InvalidOperationException($"method not found: {ClassName(klass)}.{name}({string.Join(", ", paramTypes)})");
    }

    /// <summary>Refuses a method that takes or returns something else than the mod's code is written for (names.txt). In another
    /// build of the game a wrong name would be that of some other method, and calling or hooking that one can crash the game.</summary>
    private static nint Checked(nint method, string name, string? takes = null)
    {
        var klass = ((delegate* unmanaged<nint, nint>)Proc("il2cpp_method_get_class"))(method); // it can be one that the asked one derives from
        var actual = Signature(method, out int argc);
        var known = Names.Signatures(FullName(klass), name, argc).ToList();
        if (takes != null) known.RemoveAll(s => !s.EndsWith("(" + takes.Replace(" ", "") + ")")); // those are others of the same name
        if (known.Count == 0 || known.Contains(actual)) return method;
        throw new InvalidOperationException($"{ClassName(klass)}.{name} is {actual}, not {string.Join(" or ", known)}");
    }

    /// <summary>"System.Single(System.Int32;System.Boolean)", as in names.txt.</summary>
    private static string Signature(nint method, out int argc)
    {
        var typeName = (delegate* unmanaged<nint, nint>)Proc("il2cpp_type_get_name");
        var getParam = (delegate* unmanaged<nint, uint, nint>)Proc("il2cpp_method_get_param");
        var types = new string?[argc = (int)((delegate* unmanaged<nint, uint>)Proc("il2cpp_method_get_param_count"))(method)];
        for (int i = 0; i < argc; i++) types[i] = Marshal.PtrToStringUTF8(typeName(getParam(method, (uint)i)));
        var returns = Marshal.PtrToStringUTF8(typeName(((delegate* unmanaged<nint, nint>)Proc("il2cpp_method_get_return_type"))(method)));
        return $"{returns}({string.Join(';', types)})".Replace(" ", "");
    }

    public static nint Nested(nint klass, string name)
    {
        var getNested = (delegate* unmanaged<nint, nint*, nint>)Proc("il2cpp_class_get_nested_types");
        var now = Names.Nested(FullName(klass), name) ?? name;
        nint iter = 0, k;
        while ((k = getNested(klass, &iter)) != 0)
            if (ClassName(k) == now) return k;
        throw new InvalidOperationException($"nested class not found: {ClassName(klass)}/{name}");
    }

    // ---------------------------------------------------------------- what is in the game's arrays, texts and lists

    // Where an object has it: written down only here. CheckLayout, and ListField, TableField and NativeListField for the field that
    // holds one, make sure at the start that it is so, or the mod doesn't start: a wrong number would read something else unnoticed.
    private const int HeaderSize = 0x10, TextLengthAt = 0x10, TextAt = 0x14, ArrayLengthAt = 0x18, ArrayItemsAt = 0x20, ListItemsAt = 0x10, ListCountAt = 0x18,
        TableEntriesAt = 0x18, TableCountAt = 0x20, NativeItemsAt = 0, NativeCountAt = 8;

    /// <summary>Makes sure that the game's objects, arrays and texts are laid out as they are read here.</summary>
    public static void CheckLayout()
    {
        static int Tells(string export) => ((delegate* unmanaged<int>)Proc(export))();
        Check("an object's first field", Tells("il2cpp_object_header_size"), HeaderSize);
        Check("an array's length", Tells("il2cpp_offset_of_array_length_in_array_object_header"), ArrayLengthAt);
        Check("an array's first element", Tells("il2cpp_array_object_header_size"), ArrayItemsAt);
        var text = NewString("carrot");
        Check("a text's first letter", (int)(((delegate* unmanaged<nint, nint>)Proc("il2cpp_string_chars"))(text) - text), TextAt);
        Check("a text's length", Chars(text).Length, "carrot".Length);
    }

    private static void Check(string what, int actual, int expected)
    {
        if (actual != expected)
            throw new InvalidOperationException($"the game keeps its data in another way than this version of the mod reads it: {what} is {actual}, not {expected}");
    }

    /// <summary>FieldOffset of a List: for ListSpan, ListItems, ListData and EmptyList. structs: of those, not of objects.</summary>
    public static int ListField(nint klass, string name, bool structs = false)
    {
        var list = Held(klass, name);
        Expect(list, "_items", ListItemsAt);
        Expect(list, "_size", ListCountAt);
        if (IsStruct(ElementClass(Held(list, "_items"))) != structs)
            throw new InvalidOperationException($"{ClassName(klass)}.{name} is a List of {(structs ? "objects" : "structs")}, and the mod reads {(structs ? "structs" : "objects")}");
        return FieldOffset(klass, name);
    }

    /// <summary>FieldOffset of a Dictionary: for Table with the same types.</summary>
    public static int TableField<K, V>(nint klass, string name) where K : unmanaged where V : unmanaged
    {
        var table = Held(klass, name);
        Expect(table, "_entries", TableEntriesAt);
        Expect(table, "_count", TableCountAt);
        var entry = ElementClass(Held(table, "_entries"));
        Entry<K, V> e;
        Expect<int>(entry, "hashCode", (int)((byte*)&e.Hash - (byte*)&e)); // not an uint: that way has another mark for the free ones
        Expect<K>(entry, "key", (int)((byte*)&e.Key - (byte*)&e));
        Expect<V>(entry, "value", (int)((byte*)&e.Value - (byte*)&e));
        Check($"an entry of {ClassName(klass)}.{name}", SizeOf(entry), sizeof(Entry<K, V>));
        return FieldOffset(klass, name);
    }

    /// <summary>FieldOffset of a NativeList of Unity's: for NativeList with the same type.</summary>
    public static int NativeListField<T>(nint klass, string name) where T : unmanaged
    {
        var list = Held(klass, name);
        Expect(list, "m_ListData", HeaderSize); // a struct with only a pointer in it
        var data = ElementClass(Held(list, "m_ListData"));
        Expect(data, "Ptr", HeaderSize + NativeItemsAt);
        Expect(data, "m_length", HeaderSize + NativeCountAt);
        ExpectType<T>(ElementClass(Held(data, "Ptr")), $"{ClassName(klass)}.{name}");
        return FieldOffset(klass, name);
    }

    /// <summary>The class of what a field holds.</summary>
    internal static nint Held(nint klass, string field) => ((delegate* unmanaged<nint, nint>)Proc("il2cpp_class_from_type"))(
        ((delegate* unmanaged<nint, nint>)Proc("il2cpp_field_get_type"))(Field(klass, field)));

    /// <summary>Of an array's class or a pointer's.</summary>
    private static nint ElementClass(nint klass) => ((delegate* unmanaged<nint, nint>)Proc("il2cpp_class_get_element_class"))(klass);

    private static bool IsStruct(nint klass) => ((delegate* unmanaged<nint, byte>)Proc("il2cpp_class_is_valuetype"))(klass) != 0;

    private static int SizeOf(nint klass) => ((delegate* unmanaged<nint, uint*, int>)Proc("il2cpp_class_value_size"))(klass, null);

    private static void Expect(nint klass, string field, int offset) => Check($"{ClassName(klass)}.{field}", FieldOffset(klass, field), offset);

    private static void Expect<T>(nint entry, string field, int offset) where T : unmanaged
    {
        Expect(entry, field, HeaderSize + offset);
        ExpectType<T>(Held(entry, field), $"{ClassName(entry)}.{field}");
    }

    /// <summary>A nint stands for an object, a number for the same kind of number, and a struct of ours for one of the same size.</summary>
    private static void ExpectType<T>(nint klass, string what) where T : unmanaged
    {
        bool isValue = IsStruct(klass);
        var type = isValue ? FullName(klass) : "an object";
        if (typeof(T) == typeof(nint) ? isValue : !isValue || SizeOf(klass) != sizeof(T) || typeof(T).IsPrimitive && type != typeof(T).FullName)
            throw new InvalidOperationException($"{what} is {type}, and the mod reads {typeof(T).Name}");
    }

    /// <summary>Elements of a System.Collections.Generic.List of reference types.</summary>
    public static List<nint> ListItems(nint list) => [.. ListSpan(list)];

    /// <summary>The same in place, without a copy: only while nothing changes the list.</summary>
    public static ReadOnlySpan<nint> ListSpan(nint list) { var (items, count) = ListData(list); return new((void*)items, count); }

    /// <summary>Where a List has its elements, and how many: for structs, whose size StructField tells.</summary>
    public static (nint items, int count) ListData(nint list) => list == 0 ? default : (*(nint*)(list + ListItemsAt) + ArrayItemsAt, *(int*)(list + ListCountAt));

    /// <summary>Empties a List. Returns how many were in it.</summary>
    public static int EmptyList(nint list)
    {
        if (list == 0) return 0;
        int n = *(int*)(list + ListCountAt);
        *(int*)(list + ListCountAt) = 0;
        return n;
    }

    /// <summary>A place in a Dictionary. Used: no other has anything in it, as what was there was removed.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Entry<K, V> where K : unmanaged where V : unmanaged
    {
        internal int Hash;
        private int _next;
        public K Key;
        public V Value;
        public readonly bool Used => Hash >= 0;
    }

    /// <summary>A Dictionary in place, without a copy: only while nothing changes it. An object as key or value is a nint.</summary>
    public static ReadOnlySpan<Entry<K, V>> Table<K, V>(nint dict) where K : unmanaged where V : unmanaged
    {
        if (dict == 0) return default;
        var entries = ArraySpan<Entry<K, V>>(*(nint*)(dict + TableEntriesAt)); // none before the first is added
        int count = *(int*)(dict + TableCountAt);
        return (uint)count <= (uint)entries.Length ? entries[..count] : default;
    }

    /// <summary>A NativeList of Unity's in place, which an object has at this offset.</summary>
    public static Span<T> NativeList<T>(nint owner, int offset) where T : unmanaged
    {
        var list = *(nint*)(owner + offset);
        return list == 0 ? default : new((void*)*(nint*)(list + NativeItemsAt), *(int*)(list + NativeCountAt));
    }

    /// <summary>Elements of a reference-type array.</summary>
    public static List<nint> ArrayItems(nint arr) => [.. ArraySpan<nint>(arr)];

    /// <summary>The same in place, of any type. To put an object into one: SetItem.</summary>
    public static Span<T> ArraySpan<T>(nint arr) where T : unmanaged { var (items, count) = ArrayData(arr); return new((void*)items, count); }

    /// <summary>Where an array has its elements, and how many.</summary>
    public static (nint items, int count) ArrayData(nint arr) => arr == 0 ? default : (arr + ArrayItemsAt, (int)*(long*)(arr + ArrayLengthAt));

    /// <summary>Makes an array that nobody else has shorter.</summary>
    public static void CutArray(nint arr, int most) { if (ArrayData(arr).count > most) *(long*)(arr + ArrayLengthAt) = most; }

    /// <summary>
    /// Elements of an array that nothing but us has, such as what a search of Unity's found. The garbage collector doesn't
    /// see a list of ours, and may drop the managed object of a Transform, a renderer, a picture... in the middle of a loop
    /// (not one of the game's own components: Unity holds those). This holds the array until the loop is over.
    /// </summary>
    public static IEnumerable<nint> HeldItems(nint arr)
    {
        return Items(arr == 0 ? 0 : Pin(arr)); // now, not when the loop starts
        static IEnumerable<nint> Items(nint handle)
        {
            try { foreach (var item in ArrayItems(Target(handle))) yield return item; }
            finally { Free(handle); }
        }
    }

    /// <summary>Elements of an int[] (null array → null).</summary>
    public static int[]? IntArray(nint arr) => arr == 0 ? null : ArraySpan<int>(arr).ToArray();

    private static nint _int32Class;

    /// <summary>A new managed int[] with these values.</summary>
    public static nint NewIntArray(int[] values)
    {
        if (_int32Class == 0) _int32Class = Class("mscorlib", "System", "Int32");
        return NewArray(_int32Class, values.Length, values);
    }

    /// <summary>A new managed array of plain values (Vector3[], byte[]...) filled from the same bytes.</summary>
    public static nint NewArray<T>(nint elementClass, int length, T[] data) where T : unmanaged
    {
        var arr = ((delegate* unmanaged<nint, nuint, nint>)Proc("il2cpp_array_new"))(elementClass, (nuint)length);
        data.CopyTo(new Span<T>((void*)ArrayData(arr).items, data.Length));
        return arr;
    }

    /// <summary>"Namespace.Name" → class, searching all loaded images (or a specific one).</summary>
    public static nint ClassByFullName(string fullName, string? image = null)
    {
        var dot = fullName.LastIndexOf('.');
        var ns = dot < 0 ? "" : fullName[..dot];
        var nm = dot < 0 ? fullName : fullName[(dot + 1)..];
        if (image != null) return Class(image, ns, nm);
        foreach (var img in Images.Keys)
        {
            try { return Class(img, ns, nm); } catch (InvalidOperationException) { }
        }
        throw new InvalidOperationException($"class not found in any image: {fullName}");
    }

    /// <summary>After hooking il2cpp_runtime_invoke, our own calls must go through the trampoline.</summary>
    public static void UseRuntimeInvoke(nint fn) => _runtime_invoke = (delegate* unmanaged<nint, nint, void**, nint*, nint>)fn;

    public static nint Export(string name) => Proc(name);

    private static nint Proc(string name)
    {
        if (Procs.TryGetValue(name, out var p)) return p;
        p = GetProcAddress(Module, name);
        if (p == 0) throw new InvalidOperationException($"GameAssembly export missing: {name}");
        return Procs[name] = p;
    }

    /// <summary>True once il2cpp_init has finished setting up corlib.</summary>
    public static bool IsInitialized => _get_corlib != null && _get_corlib() != 0;

    public static nint Domain => _domain_get();

    public static void AttachThread() => _thread_attach(_domain_get());

    public static void LoadImages()
    {
        nuint count;
        var asms = _domain_get_assemblies(_domain_get(), &count);
        for (nuint i = 0; i < count; i++)
        {
            var img = _assembly_get_image(asms[i]);
            var name = Marshal.PtrToStringUTF8(_image_get_name(img)) ?? "";
            Images[name] = img;
        }
    }

    public static IEnumerable<string> ImageNames => Images.Keys;

    public static nint Class(string image, string ns, string name)
    {
        if (!image.EndsWith(".dll")) image += ".dll";
        if (image == "Assembly-CSharp.dll" && Names.Class(ns + "." + name) is { } now)
        {
            int dot = now.LastIndexOf('.');
            (ns, name) = (now[..dot], now[(dot + 1)..]);
        }
        if (!Images.TryGetValue(image, out var img)) throw new InvalidOperationException($"image not loaded: {image}");
        var nsb = Utf8(ns);
        var nb = Utf8(name);
        nint k;
        fixed (byte* pns = nsb)
        fixed (byte* pn = nb)
            k = _class_from_name(img, pns, pn);
        if (k == 0) throw new InvalidOperationException($"class not found: {image}:{ns}.{name}");
        return k;
    }

    public static nint Method(nint klass, string name, int argc)
    {
        if (Methods.TryGetValue((klass, name, argc), out var m)) return m;
        m = Named(klass, name, argc);
        // Scrambled in this build: look up what it's called now, in the class or the ones it derives from.
        for (var k = klass; m == 0 && k != 0; k = Parent(k))
            if (Names.Method(FullName(k), name, argc) is { } now) m = Named(k, now, argc);
        if (m == 0) throw new InvalidOperationException($"method not found: {ClassName(klass)}.{name}/{argc}");
        return Methods[(klass, name, argc)] = Checked(m, name);
    }

    private static nint Named(nint klass, string name, int argc)
    {
        fixed (byte* pn = Utf8(name)) return _class_get_method_from_name(klass, pn, argc);
    }

    private static nint Parent(nint klass) => ((delegate* unmanaged<nint, nint>)Proc("il2cpp_class_get_parent"))(klass);

    private static string Namespace(nint klass) =>
        Marshal.PtrToStringUTF8(((delegate* unmanaged<nint, nint>)Proc("il2cpp_class_get_namespace"))(klass)) ?? "";

    /// <summary>"Namespace.Name" or "Namespace.Name/Nested" as this build has it.</summary>
    private static string FullName(nint klass)
    {
        var name = Marshal.PtrToStringUTF8(_class_get_name(klass)) ?? "?";
        var outer = ((delegate* unmanaged<nint, nint>)Proc("il2cpp_class_get_declaring_type"))(klass);
        return outer != 0 ? FullName(outer) + "/" + name : Namespace(klass) is { Length: > 0 } ns ? ns + "." + name : name;
    }

    /// <summary>The native code pointer of a MethodInfo (first field of the struct).</summary>
    public static nint MethodPointer(nint method) => *(nint*)method;

    public static nint Field(nint klass, string name)
    {
        var nb = Utf8(name);
        nint f;
        fixed (byte* pn = nb) f = _class_get_field_from_name(klass, pn);
        if (f == 0) throw new InvalidOperationException($"field not found: {ClassName(klass)}.{name}");
        return f;
    }

    public static int FieldOffset(nint klass, string name) => (int)_field_get_offset(Field(klass, name));

    /// <summary>Where a struct's field is inside it (FieldOffset counts the header it has as an object), and the struct's size.</summary>
    public static (int offset, int size) StructField(nint klass, string name) =>
        (FieldOffset(klass, name) - HeaderSize, SizeOf(klass));

    public static nint StaticFieldObject(nint klass, string name)
    {
        nint value = 0;
        _field_static_get_value(Field(klass, name), &value);
        return value;
    }

    /// <summary>The class's real name, also when this build scrambles it.</summary>
    public static string ClassName(nint klass) =>
        Names.RealClassName(Namespace(klass), Marshal.PtrToStringUTF8(_class_get_name(klass)) ?? "?");

    public static nint ObjectClass(nint obj) => _object_get_class(obj);

    /// <summary>True if klass is or derives from baseClass.</summary>
    public static bool IsSubclass(nint klass, nint baseClass)
    {
        var parent = (delegate* unmanaged<nint, nint>)Proc("il2cpp_class_get_parent");
        for (var k = klass; k != 0; k = parent(k)) if (k == baseClass) return true;
        return false;
    }

    public static nint TypeObject(nint klass) => _type_get_object(_class_get_type(klass));

    /// <summary>il2cpp_runtime_invoke. Value-type args are passed as pointers to the value.</summary>
    public static nint Invoke(nint method, nint obj, params ReadOnlySpan<nint> args)
    {
        nint exc = 0;
        nint result;
        fixed (nint* pa = args)
            result = _runtime_invoke(method, obj, (void**)pa, &exc);
        if (exc != 0) throw new Il2CppException(DescribeException(exc));
        return result;
    }

    /// <summary>Resolves a virtual/abstract method to the override for this object's class.</summary>
    public static nint Virtual(nint obj, nint method) =>
        ((delegate* unmanaged<nint, nint, nint>)Proc("il2cpp_object_get_virtual_method"))(obj, method);

    public static nint New(nint klass) => ((delegate* unmanaged<nint, nint>)Proc("il2cpp_object_new"))(klass);

    public static void* Unbox(nint obj) => _object_unbox(obj);

    public static T UnboxValue<T>(nint obj) where T : unmanaged => *(T*)_object_unbox(obj);

    /// <summary>Calls a method that answers yes or no.</summary>
    public static bool Flag(nint method, nint obj, params ReadOnlySpan<nint> args) => UnboxValue<byte>(Invoke(method, obj, args)) != 0;

    public static nint NewString(string s)
    {
        var b = Utf8(s);
        fixed (byte* p = b) return _string_new(p);
    }

    /// <summary>Reads a System.String object.</summary>
    public static string? ReadString(nint str) => str == 0 ? null : new string(Chars(str));

    /// <summary>The characters of a System.String object, read in place: only while the game keeps the string alive.</summary>
    public static ReadOnlySpan<char> Chars(nint str) => new((char*)(str + TextAt), *(int*)(str + TextLengthAt));

    // Unity 6 IL2CPP: GC handles are pointer-sized (Il2CppGCHandle).
    /// <summary>
    /// Stores a reference in an object's field, telling the garbage collector: it works a bit at a time, and frees what is
    /// only used by a field that it looked at before. Clearing one, with a plain 0, needs no telling.
    /// </summary>
    public static void SetRef(nint obj, int offset, nint value) =>
        ((delegate* unmanaged<nint, nint, nint, void>)Proc("il2cpp_gc_wbarrier_set_field"))(obj, obj + offset, value);

    /// <summary>The same for an element of an array.</summary>
    public static void SetItem(nint arr, int index, nint value) => SetRef(arr, ArrayItemsAt + index * 8, value);

    public static nint Pin(nint obj) => _gchandle_new(obj, 0);
    public static nint Target(nint handle) => handle == 0 ? 0 : _gchandle_get_target(handle);
    public static void Free(nint handle) { if (handle != 0) _gchandle_free(handle); }

    public static nint ResolveICall(string name)
    {
        var b = Utf8(name);
        fixed (byte* p = b) return _resolve_icall(p);
    }

    private static string DescribeException(nint exc)
    {
        try
        {
            var k = ObjectClass(exc);
            // System.Exception._message is at a fixed spot in corlib; look it up by name.
            var msgOff = FieldOffset(k, "_message");
            var msg = ReadString(*(nint*)(exc + msgOff));
            return $"{ClassName(k)}: {msg}";
        }
        catch
        {
            return "il2cpp exception";
        }
    }

    private static byte[] Utf8(string s)
    {
        var b = new byte[Encoding.UTF8.GetByteCount(s) + 1];
        Encoding.UTF8.GetBytes(s, 0, s.Length, b, 0);
        return b;
    }
}

internal sealed class Il2CppException(string message) : Exception(message);
