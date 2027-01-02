namespace Qcmp;

/// <summary>
/// What all that the mod shows is made of, so that it looks like one thing and like the game: its colours, cards and icons, and a mark for each
/// player. The cards and icons are the game's own pictures, by name. One that isn't loaded, or not there any more after an update, is left
/// out and its place stays empty. Pictures.cs draws the rest.
/// Places and sizes are as the drafts had them: of a screen that is 1440 high, from the upper left corner of what something is on. The
/// game's own menus are drawn a little smaller than they are made (its setting for the size of everything, 0.9 on a PC): see MenuUnit.
/// </summary>
internal static unsafe partial class Menu
{
    private static Unity.Color Rgb(int rgb, float a = 1) => new((rgb >> 16) / 255f, (rgb >> 8 & 255) / 255f, (rgb & 255) / 255f, a);

    private static readonly Unity.Color Soft = Rgb(0x5F6D5B), OwnLine = Rgb(0xECEFD6), OwnRim = Rgb(0xCBD6AE), Peach = Rgb(0xFFD69C), Amber = Rgb(0xFF8F02), Gold = Rgb(0xFFC64E),
        Forest = Rgb(0x395D21), Track = Rgb(0xD5DDBF), Rule = Rgb(0xC9D1B2), PillIn = Rgb(0xF1F2DE), PillRim = Rgb(0xBFCFA3), GoneRing = Rgb(0x9AA48F), Darkest = Rgb(0x1F3323), White = Rgb(0xFFFFFF);
    private const string SoftTag = "<color=#5F6D5B>";

    // How TextMeshPro calls where a text is: in the middle of its height, and at the left, in the middle or at the right.
    private const int AtLeft = 513, AtMiddle = 514, AtRight = 516;

    /// <summary>How much larger something has to be made in the game's own menus to be as large as it is meant.</summary>
    private const float MenuUnit = 1 / 0.9f;

    // ---------------------------------------------------------------- where things are

    /// <summary>From the upper left corner of what it is on, down and to the right.</summary>
    private static void At(nint rt, float x, float y, float w, float h) => Hang(rt, 0, 1, x, -y, w, h);
    /// <summary>From the middle of what it is on, up and to the right.</summary>
    private static void Middle(nint rt, float x, float y, float w, float h) => Hang(rt, 0.5f, 0.5f, x, y, w, h);

    /// <summary>The same for what changes its size, or turns, around this point of itself: (0, 0) is its lower left corner.</summary>
    private static void Around(nint rt, float pointX, float pointY, float x, float y, float w, float h)
    {
        At(rt, x + pointX * w, y + (1 - pointY) * h, w, h);
        Pivot(rt, pointX, pointY);
    }

    private static void Pivot(nint rt, float x, float y)
    {
        var at = new Vec2(x, y);
        Il2Cpp.Invoke(_rtPivot, rt, (nint)(&at));
    }

    /// <summary>Hangs it up by the same point of itself and of what it is on, (0, 0) is the lower left one.</summary>
    private static void Hang(nint rt, float pointX, float pointY, float x, float y, float w, float h) => Put(rt, new(pointX, pointY), new(pointX, pointY), x, y, w, h);

    /// <summary>By a point of what it is on, and one of itself.</summary>
    private static void Put(nint rt, Vec2 by, Vec2 own, float x, float y, float w, float h)
    {
        var at = new Vec2(x, y);
        Il2Cpp.Invoke(_rtAnchorMin, rt, (nint)(&by));
        Il2Cpp.Invoke(_rtAnchorMax, rt, (nint)(&by));
        Il2Cpp.Invoke(_rtPivot, rt, (nint)(&own));
        Il2Cpp.Invoke(_rtPos, rt, (nint)(&at));
        Size(rt, new Vec2(w, h));
    }

    /// <summary>A part of the screen or of a card that holds others. Gives its RectTransform.</summary>
    private static nint Holder(string name, nint parent)
    {
        var t = Add(NewGo(name), Il2Cpp.TypeObject(_rtClass)); // it replaces the Transform that every object has
        Unity.SetParent(t, parent, false);
        return t;
    }

    private static Vec2 RectSize(nint rt)
    {
        var rect = Il2Cpp.UnboxValue<Unity.Color>(Call(rt, "get_rect")); // four numbers too: x, y, width, height
        return new(rect.B, rect.A);
    }

    // ---------------------------------------------------------------- pictures

    private static nint NewImage(string name, nint parent, nint sprite, Unity.Color color, bool sliced = false)
    {
        var image = Add(NewGo(name), _imageType);
        Unity.SetParent(ComponentRt(image), parent, false);
        if (sprite != 0) Call(image, "set_sprite", sprite);
        int type = 1;
        if (sliced) Call(image, "set_type", (nint)(&type));
        SetColor(image, color);
        SetRaycast(image, false);
        return image;
    }

    private static readonly Dictionary<string, nint> _pictures = new(); // gchandles: what Pictures.cs draws, each once and for good
    private static nint _round;                                         // gchandle: the sprite of a disc, cut in nine
    private const int RoundPixels = 128;

    private static nint OwnPicture(string name, int size, Func<int, byte[]> draw)
    {
        if (_pictures.TryGetValue(name, out var known) && Il2Cpp.Target(known) is var there && Unity.Alive(there)) return there;
        var texture = NewTexture(size);
        Paint(texture, _ahead.Remove(name, out var drawn) ? drawn.Result : draw(size));
        ForGood(texture);
        int clamp = 1;
        Call(texture, "set_wrapMode", (nint)(&clamp)); // or its upper edge shines through at the lower one
        Il2Cpp.Free(known);
        _pictures[name] = Il2Cpp.Pin(texture);
        return texture;
    }

    private static readonly Dictionary<string, Task<byte[]>> _ahead = new(); // kept: each until it is needed

    /// <summary>A large one that is needed soon: on another thread, or the game would stand still for a moment when it is.</summary>
    private static void DrawAhead(string name, int size, Func<int, byte[]> draw)
    {
        if (!_pictures.ContainsKey(name) && !_ahead.ContainsKey(name)) _ahead[name] = Task.Run(() => draw(size));
    }

    /// <summary>The game throws out what no scene uses when it loads a world.</summary>
    internal static void ForGood(nint asset)
    {
        int dontUnload = 32;
        Call(asset, "set_hideFlags", (nint)(&dontUnload));
    }

    private static nint DiscPicture => OwnPicture("disc", RoundPixels, Pictures.Disc);
    private static nint MarkPicture => OwnPicture("mark", 128, Pictures.Mark);
    private static nint GonePicture => OwnPicture("gone", 128, size => Pictures.Ring(size, 0.14f));

    private static nint NewPicture(string name, nint parent, nint texture, Unity.Color color)
    {
        var raw = RawImage(NewGo(name), texture);
        Unity.SetParent(ComponentRt(raw), parent, false);
        SetColor(raw, color);
        return raw;
    }

    /// <summary>A card, row or pill with round corners: at most half its height, which makes its ends round.</summary>
    private static nint NewRound(string name, nint parent, Unity.Color color, float radius)
    {
        if (!Unity.Alive(Il2Cpp.Target(_round)))
        {
            var texture = DiscPicture;
            var all = new Unity.Color(0, 0, RoundPixels, RoundPixels); // a Rect
            var middle = new Vec2(0.5f, 0.5f);
            float perUnit = 100, cut = RoundPixels / 2 - 1;
            uint around = 0;
            int fullRect = 0;
            var border = new Unity.Color(cut, cut, cut, cut); // a Vector4
            var sprite = Il2Cpp.Invoke(Il2Cpp.Method(_spriteClass, "Create", "UnityEngine.Texture2D", "UnityEngine.Rect", "UnityEngine.Vector2", "System.Single", "System.UInt32",
                "UnityEngine.SpriteMeshType", "UnityEngine.Vector4"), 0, texture, (nint)(&all), (nint)(&middle), (nint)(&perUnit), (nint)(&around), (nint)(&fullRect), (nint)(&border));
            ForGood(sprite);
            Replace(ref _round, sprite);
        }
        var image = NewImage(name, parent, Il2Cpp.Target(_round), color, sliced: true);
        float smaller = RoundPixels / 2f / radius;
        Call(image, "set_pixelsPerUnitMultiplier", (nint)(&smaller));
        return image;
    }

    /// <summary>The same with a rim.</summary>
    private static void NewRimmed(nint parent, Unity.Color color, Unity.Color rim, float radius, float width, float x, float y, float w, float h)
    {
        At(ComponentRt(NewRound("Rim", parent, rim, radius)), x, y, w, h);
        At(ComponentRt(NewRound("In", parent, color, radius - width)), x + width, y + width, w - 2 * width, h - 2 * width);
    }

    // ---------------------------------------------------------------- the game's own

    private static readonly string[] _spriteNames = ["Panel", "Panel_Small", "Carrot", "Pitchfork", "Inventory", "Luck", "AirStrike", "Mandragora", "Hand", "Sprint", "Robot_Plucker"];
    private static readonly Dictionary<string, nint> _sprites = new(); // gchandles
    private static long _spritesLookedMs;

    /// <summary>One of these, or 0. All of them are looked for at once, as that goes through everything that is loaded.</summary>
    private static nint KnownSprite(string name)
    {
        if (_sprites.TryGetValue(name, out var known) && Il2Cpp.Target(known) is var there && Unity.Alive(there)) return there;
        if (_spritesLookedMs != 0 && Environment.TickCount64 - _spritesLookedMs < 5000) return 0;
        _spritesLookedMs = Environment.TickCount64;
        foreach (var old in _sprites.Values) Il2Cpp.Free(old);
        _sprites.Clear();
        foreach (var sprite in Probe.AllLoaded(_spriteClass))
            if (sprite != 0 && Probe.Name(sprite) is var called && Array.IndexOf(_spriteNames, called) >= 0 && !_sprites.ContainsKey(called)) _sprites[called] = Il2Cpp.Pin(sprite);
        return Il2Cpp.Target(_sprites.GetValueOrDefault(name));
    }

    /// <summary>An icon of the game in a square. Most are white and take a colour.</summary>
    private static void NewIcon(nint parent, string name, Unity.Color color, float x, float y, float size)
    {
        if (KnownSprite(name) is not (not 0 and var sprite)) return;
        var image = NewImage(name, parent, sprite, color);
        byte yes = 1;
        Call(image, "set_preserveAspect", (nint)(&yes));
        At(ComponentRt(image), x, y, size, size);
    }

    /// <summary>A card like the game's own: large as its menus, or small as what it shows while playing.</summary>
    private static nint NewCard(nint parent, bool small)
    {
        var sprite = KnownSprite(small ? "Panel_Small" : "Panel");
        return sprite != 0 ? NewImage("Card", parent, sprite, White, sliced: true) : NewRound("Card", parent, Rgb(0xFFF7E7), small ? 30 : 60);
    }

    // ---------------------------------------------------------------- texts

    /// <summary>One line. What is too wide ends in "...", or with least gets smaller letters, but none smaller than that.</summary>
    private static nint Label(nint parent, string text, float size, Unity.Color color, int align, bool bold = true, float least = 0)
    {
        TextFont();
        var label = Text("Text", parent, size, bold, align);
        int noWrap = 0, dots = 1;
        Il2Cpp.Invoke(_tmpSetWrap, label, (nint)(&noWrap));
        if (least > 0) Fit(label, least, size);
        else Call(label, "set_overflowMode", (nint)(&dots));
        SetColor(label, color);
        if (text.Length > 0) Say(label, text);
        return label;
    }

    private static nint Label(nint parent, string text, float size, Unity.Color color, int align, float x, float y, float w, float h, bool bold = true, float least = 0)
    {
        var label = Label(parent, text, size, color, align, bold, least);
        // A text is cut off, or gets smaller, as well where its line is too high for its box, and a Chinese line is higher than others.
        float more = align is AtLeft or AtMiddle or AtRight ? size / 2 : 0;
        At(ComponentRt(label), x, y - more, w, h + 2 * more);
        return label;
    }

    private static nint _tmpPreferred;

    /// <summary>How wide a text is with the letters of this one, if nothing holds it.</summary>
    private static float WidthOf(nint label, string text)
    {
        if (_tmpPreferred == 0) _tmpPreferred = Il2Cpp.Method(Il2Cpp.Class("Unity.TextMeshPro", "TMPro", "TMP_Text"), "GetPreferredValues", "System.String");
        return Il2Cpp.UnboxValue<Vec2>(Il2Cpp.Invoke(_tmpPreferred, label, Il2Cpp.NewString(text))).X;
    }

    // ---------------------------------------------------------------- a player's mark

    /// <summary>A disc in their colour with the first letter of their name. Who isn't here any more has an empty ring.</summary>
    private static void NewMark(nint parent, string name, byte id, bool here, float x, float y, float size)
    {
        At(ComponentRt(NewPicture("Mark", parent, here ? MarkPicture : GonePicture, here ? PlayerColors.For(id) : GoneRing)), x, y, size, size);
        Label(parent, Plain(Pictures.Letter(name)), size * 0.62f, here ? Darkest : Soft, AtMiddle, x, y, size, size);
    }

    /// <summary>For whoever earned something, with the game's picture of what it is for.</summary>
    private static void NewRosette(nint parent, string icon, float x, float y, float size)
    {
        At(ComponentRt(NewPicture("Rosette", parent, OwnPicture("rosette", 256, pixels => Pictures.Rosette(pixels, ribbons: false)), White)), x, y, size, size);
        float inner = size * 56 / 120;
        NewIcon(parent, icon, icon is "Mandragora" or "Carrot" ? White : Dark, x + (size - inner) / 2, y + (size - inner) / 2, inner);
    }

    // ---------------------------------------------------------------- what changes

    /// <summary>A text or a picture that changes while it is there. Only what is new is told to the game, so it costs nothing to say it again.</summary>
    private sealed class Part(nint component)
    {
        private readonly nint _handle = Il2Cpp.Pin(component);
        private string _text = "";
        private (float, float, float, float) _color = (-1, 0, 0, 0), _at = (float.NaN, 0, 0, 0);
        private nint _picture;
        private bool _shown = true;

        public nint Target => Il2Cpp.Target(_handle);
        public string Said => _shown ? _text : "";

        public Part Say(string text) { SetText(_handle, ref _text, text); return this; }

        public Part Color(Unity.Color c)
        {
            if (_color != (c.R, c.G, c.B, c.A)) { _color = (c.R, c.G, c.B, c.A); SetColor(Target, c); }
            return this;
        }

        /// <summary>From the upper left corner of what it is on.</summary>
        public Part At(float x, float y, float w, float h)
        {
            if (_at != (x, y, w, h)) { _at = (x, y, w, h); Menu.At(ComponentRt(Target), x, y, w, h); }
            return this;
        }

        public Part Picture(nint texture)
        {
            if (_picture != texture) { _picture = texture; Call(Target, "set_texture", texture); } // one of ours, which stay
            return this;
        }

        public Part Show(bool shown)
        {
            if (_shown != shown) Unity.SetActive(Unity.ComponentGameObject(Target), _shown = shown);
            return this;
        }

        public void Free() => Il2Cpp.Free(_handle);
    }
}
