using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

/// <summary>Compares what the mod and the game's methods take and return. A name that fits says nothing of that after a game update.</summary>
static unsafe class Kinds
{
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static nint _dll;
    private static Type _il2cpp = null!;
    public static readonly Dictionary<nint, List<nint>> Methods = []; // by their code: several can have the same

    private static nint Ask(string export, nint of) => ((delegate* unmanaged<nint, nint>)NativeLibrary.GetExport(_dll, export))(of);
    private static string Text(string export, nint of) => Marshal.PtrToStringUTF8(Ask(export, of)) ?? "?";

    public static void Check(Assembly mod, nint dll, List<(nint Target, nint Detour)> hooks)
    {
        _dll = dll;
        _il2cpp = mod.GetType("Qcmp.Il2Cpp")!;
        var names = mod.GetType("Qcmp.Names")!;
        var unknown = Unknown(names);
        X.Say(unknown.Count == 0, $"names.txt says what every method takes and returns that the mod looks up by the number of its parameters{string.Concat(unknown.Order().Select(x => "\n     missing: " + x))}");

        var classes = new Dictionary<string, nint>();
        var seen = new HashSet<nint>();
        foreach (var image in ((IDictionary)_il2cpp.GetField("Images", Any)!.GetValue(null)!).Values.Cast<nint>())
            for (nuint i = 0; i < ((delegate* unmanaged<nint, nuint>)NativeLibrary.GetExport(dll, "il2cpp_image_get_class_count"))(image); i++)
                for (var k = ((delegate* unmanaged<nint, nuint, nint>)NativeLibrary.GetExport(dll, "il2cpp_image_get_class"))(image, i); k != 0 && seen.Add(k); k = Ask("il2cpp_class_get_parent", k))
                {   // (A class like ToolUpgrade<float> is only found as the one that another derives from.)
                    classes.TryAdd(FullName(k), k);
                    nint iter = 0, m;
                    while ((m = ((delegate* unmanaged<nint, nint*, nint>)NativeLibrary.GetExport(dll, "il2cpp_class_get_methods"))(k, &iter)) != 0)
                        if (!Methods.TryAdd(*(nint*)m, [m])) Methods[*(nint*)m].Add(m);
                }
        Rows(names, classes);

        var detours = mod.GetTypes().SelectMany(t => t.GetMethods(Any)).Where(m => m.IsDefined(typeof(UnmanagedCallersOnlyAttribute)))
            .ToDictionary(m => m.MethodHandle.GetFunctionPointer());
        int wrong = 0;
        foreach (var (target, detour) in hooks.Distinct())
        {
            if (!detours.TryGetValue(detour, out var ours)) { Console.WriteLine($"     a hook of 0x{target:X} that isn't one of the mod's methods"); wrong++; continue; }
            var mine = string.Join(" ", ours.GetParameters().Select(p => Kind(p.ParameterType)).Prepend(Kind(ours.ReturnType)));
            var theirs = Methods.GetValueOrDefault(target, []).Select(m => (Name: Name(m), Kinds: Passed(m))).ToList();
            if (theirs.Any(t => t.Kinds == mine)) continue;
            Console.WriteLine($"     {ours.Name} has {mine}, but {(theirs.Count == 0 ? $"0x{target:X} is no method of the game" : string.Join(", ", theirs.Select(t => $"{t.Name} has {t.Kinds}")))}");
            wrong++;
        }
        X.Say(wrong == 0, $"what {hooks.Distinct().Count()} hooks take and return is what the game's methods do{(wrong == 0 ? "" : $": {wrong} don't")}");
    }

    public static string Name(nint method) => Text("il2cpp_class_get_name", Ask("il2cpp_method_get_class", method)) + "." + Text("il2cpp_method_get_name", method);

    private static string FullName(nint klass) => (string)_il2cpp.GetMethod("FullName", Any)!.Invoke(null, [klass])!;

    /// <summary>Everything in names.txt, looked up as the mod does: also what it only looks up in the middle of a game.</summary>
    private static void Rows(Type names, Dictionary<string, nint> classes)
    {
        var lookup = _il2cpp.GetMethod("Method", Any, [typeof(nint), typeof(string), typeof(int)])!;
        int rows = 0, wrong = 0;
        foreach (DictionaryEntry e in (IDictionary)names.GetField("Methods", Any)!.GetValue(null)!)
        {
            var (klass, name) = ((string, string))e.Key;
            var same = (List<(string Now, string Signature, string[] Types)>)e.Value!;
            foreach (var (now, signature, types) in same)
            {
                rows++;
                var problem = "";
                if (!classes.TryGetValue(klass, out var k)) problem = "there is no such class";
                else
                    try
                    {
                        var found = Text("il2cpp_method_get_name", (nint)lookup.Invoke(null, [k, name, types.Length])!);
                        nint iter = 0, m;
                        var there = new List<string>();
                        while ((m = ((delegate* unmanaged<nint, nint*, nint>)NativeLibrary.GetExport(_dll, "il2cpp_class_get_methods"))(k, &iter)) != 0)
                            if (Text("il2cpp_method_get_name", m) == now) there.Add((string)_il2cpp.GetMethod("Signature", Any)!.Invoke(null, [m])!);
                        if (!there.Contains(signature)) problem = there.Count == 0 ? $"has no {now}" : "is " + string.Join(", ", there);
                        else if (!same.Any(x => x.Now == found && x.Types.Length == types.Length)) problem = $"the mod gets {found} instead";
                    }
                    catch (TargetInvocationException x) { problem = x.InnerException!.Message; }
                if (problem == "") continue;
                Console.WriteLine($"     {klass} {name} {now} {signature}: {problem}");
                wrong++;
            }
        }
        X.Say(wrong == 0, $"{rows} methods of names.txt are in the game, with what they take and return{(wrong == 0 ? "" : $": {wrong} aren't")}");
    }

    /// <summary>Rows that names.txt should have, for what the mod looked up so far.</summary>
    private static List<string> Unknown(Type names)
    {
        var missing = new List<string>();
        foreach (DictionaryEntry e in (IDictionary)_il2cpp.GetField("Methods", Any)!.GetValue(null)!)
        {
            var (_, name, argc) = ((nint, string, int))e.Key;
            var m = (nint)e.Value!;
            var klass = FullName(Ask("il2cpp_method_get_class", m));
            if (klass.Contains('`')) continue; // List<int>, List<string>... are one class: their methods take something else each
            if (((IEnumerable<string>)names.GetMethod("Signatures", Any)!.Invoke(null, [klass, name, argc])!).Any()) continue;
            missing.Add($"m {klass} {name} {Text("il2cpp_method_get_name", m)} {_il2cpp.GetMethod("Signature", Any)!.Invoke(null, [m])}");
        }
        return [.. missing.Distinct()];
    }

    /// <summary>How the game's code passes it all, in the order of Windows' calling convention: what it returns, the place for that if it
    /// doesn't fit a register, the object, the arguments, the MethodInfo.</summary>
    private static string Passed(nint method)
    {
        uint impl;
        var kinds = new List<string>();
        var returns = Kind(Ask("il2cpp_method_get_return_type", method));
        kinds.Add(returns == "struct" ? "8" : returns);
        if (returns == "struct") kinds.Add("8");
        if ((((delegate* unmanaged<nint, uint*, uint>)NativeLibrary.GetExport(_dll, "il2cpp_method_get_flags"))(method, &impl) & 0x10) == 0) kinds.Add("8");
        for (uint i = 0; i < (uint)Ask("il2cpp_method_get_param_count", method); i++)
            kinds.Add(Kind(((delegate* unmanaged<nint, uint, nint>)NativeLibrary.GetExport(_dll, "il2cpp_method_get_param"))(method, i)) is var k && k == "struct" ? "8" : k);
        kinds.Add("8");
        return string.Join(" ", kinds);
    }

    /// <summary>The bytes it has in a register, "float" or "double" for the registers of those, "struct" if it's passed by its address.</summary>
    private static string Kind(nint type)
    {
        var name = Text("il2cpp_type_get_name", type);
        if (name is "System.Void") return "void";
        if (name is "System.Single") return "float";
        if (name is "System.Double") return "double";
        var klass = Ask("il2cpp_class_from_type", type);
        if (name.EndsWith('&') || name.EndsWith('*') || ((delegate* unmanaged<nint, byte>)NativeLibrary.GetExport(_dll, "il2cpp_class_is_valuetype"))(klass) == 0) return "8";
        uint align;
        int size = ((delegate* unmanaged<nint, uint*, int>)NativeLibrary.GetExport(_dll, "il2cpp_class_value_size"))(klass, &align);
        return size is 1 or 2 or 4 or 8 ? size.ToString() : "struct";
    }

    private static string Kind(Type type) =>
        type == typeof(void) ? "void" : type == typeof(float) ? "float" : type == typeof(double) ? "double" : type.IsPointer ? "8"
        : ((int)typeof(Unsafe).GetMethod("SizeOf")!.MakeGenericMethod(type).Invoke(null, null)!).ToString();
}
