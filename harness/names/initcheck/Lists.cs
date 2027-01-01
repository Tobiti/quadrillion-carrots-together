using System.Reflection;
using Il2Cpp = Qcmp.Il2Cpp;

/// <summary>Il2Cpp.cs reads the game's arrays, texts, Lists and Dictionaries straight from memory. Here the game's own code fills some and takes
/// things out again: the mod has to read just what is left. And a field that holds something else has to be refused.</summary>
static unsafe class Lists
{
    private static string _wrong = "";

    public static void Check(Assembly mod)
    {
        Say("the game's arrays, texts, Lists and Dictionaries are read as its own code filled them", () => { Arrays(); ListsOfObjects(); Tables(); DugUp(mod); });
        Say("a field that holds something else than the mod reads is refused", Refused);
    }

    private static void Say(string what, Action check)
    {
        _wrong = "";
        try { check(); }
        catch (Exception e) { _wrong += $"\n     {e.InnerException ?? e}"; }
        Console.WriteLine((_wrong == "" ? "ok   " : "FAIL ") + what + _wrong);
        Console.Out.Flush();
    }

    private static void Same<T>(string what, T read, T expected)
    {
        if (!EqualityComparer<T>.Default.Equals(read, expected)) _wrong += $"\n     {what}: {read}, not {expected}";
    }

    private static nint Class(string name) => Il2Cpp.Class("Assembly-CSharp", "QuadrillionCarrots", name);

    private static nint Make(nint klass)
    {
        var o = Il2Cpp.New(klass);
        Il2Cpp.Pin(o);
        Il2Cpp.Invoke(Il2Cpp.Method(klass, ".ctor", 0), o);
        return o;
    }

    /// <summary>A new one of what this field holds.</summary>
    private static nint MakeFor(string klass, string field) => Make(Il2Cpp.Held(Class(klass), field));

    private static nint Do(nint o, string method, params ReadOnlySpan<nint> with) => Il2Cpp.Invoke(Il2Cpp.Method(Il2Cpp.ObjectClass(o), method, with.Length), o, with);

    private static void Arrays()
    {
        Il2Cpp.TryBind();
        Il2Cpp.LoadImages();
        Qcmp.Names.Load();
        foreach (var text in new[] { "", "M\u00F6hre \U0001F955" }) Same("a text", Il2Cpp.ReadString(Il2Cpp.NewString(text)), text);
        var length = (delegate* unmanaged<nint, uint>)Il2Cpp.Export("il2cpp_array_length");
        int[] numbers = [.. Enumerable.Range(5, 1000)];
        var array = Il2Cpp.NewIntArray(numbers);
        Same("an array's length", length(array), 1000u);
        Same("its numbers", Il2Cpp.IntArray(array)!.SequenceEqual(numbers), true);
        Il2Cpp.CutArray(array, 2000);
        Same("not cut", length(array), 1000u);
        Il2Cpp.CutArray(array, 3);
        Same("cut", length(array), 3u);
    }

    private static void ListsOfObjects()
    {
        var list = MakeFor("CarrotManagerSave", "DroppedCarrots");
        Same("an empty List", Il2Cpp.ListItems(list).Count, 0);
        var things = Enumerable.Range(0, 100).Select(_ => Make(Class("DugUpCarrotSave"))).ToList();
        foreach (var t in things) Do(list, "Add", t);
        int seven = 7;
        Do(list, "RemoveAt", (nint)(&seven));
        things.RemoveAt(seven);
        Same("a List", Il2Cpp.ListItems(list).SequenceEqual(things), true);
        Same("how many it had", Il2Cpp.EmptyList(list), 99);
        Same("emptied", Il2Cpp.UnboxValue<int>(Do(list, "get_Count")), 0);
    }

    private static void Tables()
    {
        var table = MakeFor("TutorialProgress", "Counts");
        Same("an empty Dictionary", Il2Cpp.Table<nint, int>(table).Length, 0);
        var expected = new Dictionary<string, int>();
        void Set(string key, int value) { Do(table, "set_Item", Il2Cpp.NewString(key), (nint)(&value)); expected[key] = value; }
        void Remove(string key) { Do(table, "Remove", Il2Cpp.NewString(key)); expected.Remove(key); }
        void Compare(string when)
        {
            var read = new List<string>();
            foreach (ref readonly var e in Il2Cpp.Table<nint, int>(table)) if (e.Used) read.Add($"{Il2Cpp.ReadString(e.Key)}={e.Value}");
            Same(when, string.Join(" ", read.Order()), string.Join(" ", expected.Select(e => $"{e.Key}={e.Value}").Order()));
        }
        for (int i = 0; i < 30; i++) Set("step" + i, i * 1000 - 5);
        Compare("a Dictionary");
        foreach (int i in new[] { 0, 29, 7, 8 }) Remove("step" + i);
        Compare("some taken out");
        Set("new", -1);
        Compare("one in a free place");
    }

    /// <summary>The carrot check's own reading of what is dug up.</summary>
    private static void DugUp(Assembly mod)
    {
        const BindingFlags any = BindingFlags.Static | BindingFlags.NonPublic;
        var (bits, random, dug) = (Make(Class("CarrotBitSet")), new Random(1), new HashSet<int>());
        for (int i = 0; i < 4000; i++) { int id = random.Next(500_000); Do(bits, "Add", (nint)(&id)); dug.Add(id); }
        foreach (int i in dug.Take(1500).ToList()) { int id = i; Do(bits, "Remove", (nint)(&id)); dug.Remove(id); }
        var view = Activator.CreateInstance(mod.GetType("Qcmp.CarrotView")!)!;
        Same("the game's count fits", (bool)mod.GetType("Qcmp.Sync")!.GetMethod("ReadBitSet", any)!.Invoke(null, [bits, view])!, true);
        var read = new HashSet<int>();
        for (int key = 0; key < (int)view.GetType().GetProperty("End")!.GetValue(view)!; key++)
            if (view.GetType().GetProperty("Item")!.GetValue(view, [key]) is { } block)
            {
                var words = (ulong[])block.GetType().GetField("Dug")!.GetValue(block)!;
                for (int i = 0; i < words.Length * 64; i++) if ((words[i / 64] >> (i % 64) & 1) != 0) read.Add(key * words.Length * 64 + i);
            }
        Same("the carrots dug up", read.SetEquals(dug), true);
    }

    private static void Refused()
    {
        var chunk = Il2Cpp.Nested(Class("CarrotManagerBurst"), "Chunk");
        void No(string what, Func<int> field)
        {
            try { field(); _wrong += $"\n     {what} is taken"; }
            catch (InvalidOperationException) { }
        }
        int counts = Il2Cpp.FieldOffset(Class("TutorialProgress"), "Counts");
        Same("the right types", Il2Cpp.TableField<nint, int>(Class("TutorialProgress"), "Counts"), counts);
        No("a Dictionary of texts and numbers as one of objects", () => Il2Cpp.TableField<nint, nint>(Class("TutorialProgress"), "Counts"));
        No("as one of numbers", () => Il2Cpp.TableField<int, int>(Class("TutorialProgress"), "Counts"));
        No("as one of other numbers", () => Il2Cpp.TableField<nint, float>(Class("TutorialProgress"), "Counts"));
        No("as a List", () => Il2Cpp.ListField(Class("TutorialProgress"), "Counts"));
        No("a HashSet as a List", () => Il2Cpp.ListField(Class("TutorialProgress"), "UnlockedGateIds"));
        No("a number as a List", () => Il2Cpp.ListField(Class("TutorialProgress"), "CarrotsCollected"));
        No("a List of structs as one of objects", () => Il2Cpp.ListField(Class("CarrotManagerBurst"), "_pendingExplosionCarrots"));
        No("a List of objects as one of structs", () => Il2Cpp.ListField(Class("CarrotManagerBurst"), "_interactableCarrots", structs: true));
        No("a NativeList of fractions as one of whole numbers", () => Il2Cpp.NativeListField<int>(chunk, "Scale"));
        No("a NativeList of rotations as one of points", () => Il2Cpp.NativeListField<System.Numerics.Vector3>(chunk, "Rotation"));
        No("a NativeArray as a NativeList", () => Il2Cpp.NativeListField<int>(chunk, "RetainedRenderCount"));
    }
}
