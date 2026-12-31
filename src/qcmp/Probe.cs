using System.Text.Json;

namespace Qcmp;

/// <summary>Scene inspection for the control port: hierarchy and component dumps (used to find models/animators).</summary>
internal static unsafe class Probe
{
    private const string Core = "UnityEngine.CoreModule";
    private static nint _getName, _getGameObject, _getParent, _childCount, _getChild, _getComponents, _activeSelf,
        _findAllOfType, _componentType, _goType, _compClass, _goClass;

    private static void Init()
    {
        if (_getName != 0) return;
        var obj = Il2Cpp.Class(Core, "UnityEngine", "Object");
        var comp = Il2Cpp.Class(Core, "UnityEngine", "Component");
        var go = Il2Cpp.Class(Core, "UnityEngine", "GameObject");
        var tr = Il2Cpp.Class(Core, "UnityEngine", "Transform");
        _getName = Il2Cpp.Method(obj, "get_name", 0);
        _getGameObject = Il2Cpp.Method(comp, "get_gameObject", 0);
        _getParent = Il2Cpp.Method(tr, "get_parent", 0);
        _childCount = Il2Cpp.Method(tr, "get_childCount", 0);
        _getChild = Il2Cpp.Method(tr, "GetChild", 1);
        _getComponents = Il2Cpp.Method(go, "GetComponentsInternal", 6);
        _activeSelf = Il2Cpp.Method(go, "get_activeInHierarchy", 0);
        _findAllOfType = Il2Cpp.Method(Il2Cpp.Class(Core, "UnityEngine", "Resources"), "FindObjectsOfTypeAll", "System.Type");
        _componentType = Il2Cpp.TypeObject(comp);
        _compClass = comp; _goClass = go;
        _goType = Il2Cpp.TypeObject(go);
    }

    public static string Name(nint o) => Il2Cpp.ReadString(Il2Cpp.Invoke(_getName, o)) ?? "?";

    public static string Path(nint transform)
    {
        var parts = new List<string>();
        for (var t = transform; t != 0 && parts.Count < 30; t = Il2Cpp.Invoke(_getParent, t)) parts.Add(Name(t));
        parts.Reverse();
        return string.Join("/", parts);
    }

    /// <summary>Every loaded object of a class, also inactive ones and assets.</summary>
    public static IEnumerable<nint> AllLoaded(nint klass)
    {
        Init();
        return Il2Cpp.HeldItems(Il2Cpp.Invoke(_findAllOfType, 0, Il2Cpp.TypeObject(klass)));
    }

    public static nint GetComponents(nint go, nint type, bool recursive = false)
    {
        Init();
        byte f = 0, t = 1, rec = recursive ? (byte)1 : (byte)0;
        return Il2Cpp.Invoke(_getComponents, go, type, (nint)(&f), (nint)(&rec), (nint)(&t), (nint)(&f), 0);
    }

    private static List<string> ComponentNames(nint go) =>
        Il2Cpp.HeldItems(GetComponents(go, _componentType))
            .Select(c => c == 0 ? "null" : Il2Cpp.ClassName(Il2Cpp.ObjectClass(c))).ToList();

    private static void Tree(Utf8JsonWriter w, nint t, int depth, int maxDepth)
    {
        var go = Il2Cpp.Invoke(_getGameObject, t);
        w.WriteStartObject();
        w.WriteString("name", Name(t));
        w.WriteBoolean("active", Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_activeSelf, go)) != 0);
        w.WriteStartArray("components");
        foreach (var c in ComponentNames(go)) w.WriteStringValue(c);
        w.WriteEndArray();
        int n = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_childCount, t));
        if (n > 0)
        {
            w.WriteStartArray("children");
            if (depth < maxDepth)
                for (int i = 0; i < n; i++) Tree(w, Il2Cpp.Invoke(_getChild, t, (nint)(&i)), depth + 1, maxDepth);
            else w.WriteStringValue($"... {n} children");
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    /// <summary>
    /// {"cmd":"ui_input","do":"up"}: what the keyboard or a controller does in a menu (left, up, right, down, submit),
    /// without needing the window in front; "" only reads. Answers what's selected then and what's above and below it.
    /// </summary>
    private static void UiInput(string what, Utf8JsonWriter w)
    {
        const string ui = "UnityEngine.UI", events = "UnityEngine.EventSystems";
        Init();
        var systemClass = Il2Cpp.Class(ui, events, "EventSystem");
        var system = Il2Cpp.Invoke(Il2Cpp.Method(systemClass, "get_current", 0), 0);
        nint Selected() => Il2Cpp.Invoke(Il2Cpp.Method(systemClass, "get_currentSelectedGameObject", 0), system);
        var go = Selected();
        if (go != 0 && what.Length > 0)
        {
            int dir = Array.IndexOf(["left", "up", "right", "down"], what);
            var (kind, handler) = dir >= 0 ? ("AxisEventData", "OnMove") : ("BaseEventData", "OnSubmit");
            var dataClass = Il2Cpp.Class(ui, events, kind);
            var data = Il2Cpp.New(dataClass);
            Il2Cpp.Invoke(Il2Cpp.Method(dataClass, ".ctor", 1), data, system);
            if (dir >= 0) Il2Cpp.Invoke(Il2Cpp.Method(dataClass, "set_moveDir", 1), data, (nint)(&dir));
            foreach (var c in Il2Cpp.HeldItems(GetComponents(go, _componentType)))
            {
                nint method;
                try { method = Il2Cpp.Method(Il2Cpp.ObjectClass(c), handler, 1); }
                catch (InvalidOperationException) { continue; }
                Il2Cpp.Invoke(Il2Cpp.Virtual(c, method), c, data);
            }
            go = Selected();
        }
        w.WriteString("selected", go == 0 ? "" : Path(Unity.GameObjectTransform(go)));
        if (go == 0) return;
        var selectable = Il2Cpp.Class(ui, "UnityEngine.UI", "Selectable");
        foreach (var c in Il2Cpp.HeldItems(GetComponents(go, _componentType)))
        {
            if (!Il2Cpp.IsSubclass(Il2Cpp.ObjectClass(c), selectable)) continue;
            foreach (var side in (string[])["Up", "Down"])
            {
                var next = Il2Cpp.Invoke(Il2Cpp.Method(selectable, "FindSelectableOn" + side, 0), c);
                w.WriteString(side, next == 0 ? "" : Path(Unity.ComponentTransform(next)));
            }
            w.WriteNumber("mode", *(int*)(c + Il2Cpp.FieldOffset(selectable, "m_Navigation")));
        }
    }

    /// <summary>{"cmd":"scan","ui":"QuadrillionCarrots.UI.MenuScreen"}: how a screen is built, one line per object.</summary>
    private static void UiTree(Utf8JsonWriter w, nint t, int depth)
    {
        var go = Il2Cpp.Invoke(_getGameObject, t);
        var line = new System.Text.StringBuilder(new string(' ', depth) + Name(t));
        if (Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_activeSelf, go)) == 0) line.Append(" (off)");
        foreach (var c in Il2Cpp.HeldItems(GetComponents(go, _componentType)))
        {
            if (c == 0) continue;
            var k = Il2Cpp.ObjectClass(c);
            line.Append(" | ").Append(Il2Cpp.ClassName(k));
            void Show(string property)
            {
                nint m;
                try { m = Il2Cpp.Method(k, "get_" + property, 0); } catch { return; }
                try
                {
                    var v = Il2Cpp.Invoke(Il2Cpp.Virtual(c, m), c);
                    if (v == 0) { line.Append($" {property}=null"); return; }
                    var name = Il2Cpp.ClassName(Il2Cpp.ObjectClass(v));
                    line.Append($" {property}=").Append(name switch
                    {
                        "Single" => Il2Cpp.UnboxValue<float>(v).ToString("0.###"),
                        "Int32" => Il2Cpp.UnboxValue<int>(v).ToString(),
                        "Boolean" => Il2Cpp.UnboxValue<byte>(v).ToString(),
                        "Vector2" => string.Join(",", new ReadOnlySpan<float>(Il2Cpp.Unbox(v), 2).ToArray().Select(f => f.ToString("0.##"))),
                        "Color" or "Vector4" or "Rect" => string.Join(",", new ReadOnlySpan<float>(Il2Cpp.Unbox(v), 4).ToArray().Select(f => f.ToString("0.###"))),
                        "String" => Il2Cpp.ReadString(v),
                        "Sprite" or "Material" or "TMP_FontAsset" => $"{name}:{Name(v)}",
                        _ => Il2Cpp.IsSubclass(Il2Cpp.ObjectClass(v), Il2Cpp.Class("mscorlib", "System", "Enum"))
                            ? Il2Cpp.UnboxValue<int>(v).ToString() : name,
                    });
                }
                catch (Exception e) { line.Append($" {property}=!{e.Message}"); }
            }
            foreach (var property in (string[])["anchorMin", "anchorMax", "pivot", "anchoredPosition", "sizeDelta", "rect", "sprite",
                         "overrideSprite", "type", "pixelsPerUnitMultiplier", "color", "material", "text", "font", "fontSize", "fontStyle",
                         "characterSpacing", "alignment", "transition", "spacing", "childControlHeight", "childControlWidth",
                         "preferredHeight", "preferredWidth", "ID", "Order", "DrawMode", "StackMode", "referenceResolution", "matchWidthOrHeight", "sortingOrder", "alpha"])
                Show(property);
        }
        w.WriteStringValue(line.ToString());
        int n = Il2Cpp.UnboxValue<int>(Il2Cpp.Invoke(_childCount, t));
        for (int i = 0; i < n; i++) UiTree(w, Il2Cpp.Invoke(_getChild, t, (nint)(&i)), depth + 1);
    }

    /// <summary>
    /// {"cmd":"scan","types":["UnityEngine.Animator", ...]}: every loaded object of those types (scene and assets),
    /// plus {"cmd":"scan","tree":"PlayerCharacter","depth":6} for the player's hierarchy.
    /// </summary>
    public static bool Handle(string cmd, JsonElement req, Utf8JsonWriter w, nint player)
    {
        if (cmd == "ui_show") // {"cmd":"ui_show","id":"Settings"}: open one of the game's screens ("" goes back)
        {
            var manager = Il2Cpp.Class("TryMyGames.UIManager", "TryMyGames.UI", "UIManager");
            var id = req.GetProperty("id").GetString()!;
            if (id.Length > 0) Il2Cpp.Invoke(Il2Cpp.Method(manager, "Show", "System.String"), 0, Il2Cpp.NewString(id));
            else Il2Cpp.Invoke(Il2Cpp.Method(manager, "Back", 0), 0);
            return true;
        }
        if (cmd == "gc") // {"cmd":"gc"}: the game's garbage collector, all of it at once
        {
            ((delegate* unmanaged<int, void>)Il2Cpp.Export("il2cpp_gc_collect"))(0);
            return true;
        }
        if (cmd == "ui_input") { UiInput(req.GetProperty("do").GetString()!, w); return true; }
        if (cmd != "scan") return false;
        Init();
        if (req.TryGetProperty("ui", out var ui))
        {
            // Open now, or else its prefab.
            var screenClass = Il2Cpp.ClassByFullName(ui.GetString()!);
            var screen = Unity.FindAny(screenClass);
            if (screen == 0) screen = AllLoaded(screenClass).FirstOrDefault();
            if (screen == 0) { w.WriteString("error", "that screen isn't loaded"); return true; }
            var top = Unity.ComponentTransform(screen);
            w.WriteString("path", Path(top));
            w.WriteStartArray("ui");
            UiTree(w, top, 0);
            w.WriteEndArray();
        }
        if (req.TryGetProperty("types", out var types))
        {
            w.WriteStartObject("found");
            foreach (var tn in types.EnumerateArray())
            {
                var full = tn.GetString()!;
                var klass = Il2Cpp.ClassByFullName(full);
                w.WriteStartArray(full);
                foreach (var o in AllLoaded(klass))
                {
                    try
                    {
                        if (o == 0) continue;
                        var oc = Il2Cpp.ObjectClass(o);
                        if (!Il2Cpp.IsSubclass(oc, _compClass) && !Il2Cpp.IsSubclass(oc, _goClass))
                        {
                            w.WriteStringValue($"{Il2Cpp.ClassName(oc)} {Name(o)}");
                            continue;
                        }
                        bool isComp = Il2Cpp.IsSubclass(oc, _compClass);
                        var t = isComp ? Unity.ComponentTransform(o) : Unity.GameObjectTransform(o);
                        var go = isComp ? Il2Cpp.Invoke(_getGameObject, o) : o;
                        // "near": [x,y,z], "within": metres: only those around there, with where they are (and a renderer's bounds).
                        var at = Unity.GetPosition(t);
                        bool near = req.TryGetProperty("near", out var center);
                        if (near && at.DistanceTo(center.ReadVec()) > req.GetProperty("within").GetSingle()) continue;
                        w.WriteStartObject();
                        w.WriteString("path", Path(t));
                        w.WriteString("class", Il2Cpp.ClassName(Il2Cpp.ObjectClass(o)));
                        if (near)
                        {
                            w.WriteVec("pos", at);
                            var q = Unity.GetRotation(t);
                            w.WriteVec("forward", AvatarPose.Turn(q, new Vec3(0, 0, 1)));
                            w.WriteVec("up", AvatarPose.Turn(q, new Vec3(0, 1, 0)));
                            if (Il2Cpp.IsSubclass(oc, Il2Cpp.ClassByFullName("UnityEngine.Renderer")))
                            {
                                var bounds = (Vec3*)Il2Cpp.Unbox(Il2Cpp.Invoke(Il2Cpp.Method(oc, "get_bounds", 0), o));
                                w.WriteVec("center", bounds[0]);
                                w.WriteVec("extents", bounds[1]);
                            }
                            if (Il2Cpp.ClassName(oc) == "Camera") w.WriteNumber("fov", Il2Cpp.UnboxValue<float>(Il2Cpp.Invoke(Il2Cpp.Method(oc, "get_fieldOfView", 0), o)));
                        }
                        w.WriteBoolean("active", Il2Cpp.UnboxValue<byte>(Il2Cpp.Invoke(_activeSelf, go)) != 0);
                        w.WriteEndObject();
                    }
                    catch (Exception e) { w.WriteStringValue("error: " + e.Message); }
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        if (req.TryGetProperty("tree", out _) && player != 0)
        {
            int depth = req.TryGetProperty("depth", out var d) ? d.GetInt32() : 6;
            // Climb to the root of the player's hierarchy.
            var t = Unity.ComponentTransform(player);
            for (var p = Il2Cpp.Invoke(_getParent, t); p != 0; p = Il2Cpp.Invoke(_getParent, t)) t = p;
            w.WritePropertyName("tree");
            Tree(w, t, 0, depth);
        }
        return true;
    }
}
