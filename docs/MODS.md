# Making mods

Quadrillion Carrots Together ("the multiplayer mod" on this page) has a small mod loader. This page is for people who want to make a mod for it; [Using mods](#using-mods)
is what players need to know.

- [What a mod can be](#what-a-mod-can-be)
- [Using mods](#using-mods)
- [Your first mod, without code](#your-first-mod-without-code)
- [Pictures, models and sounds](#pictures-models-and-sounds)
- [Emotes](#emotes)
- [Your first mod with code](#your-first-mod-with-code)
- [Changing the game: MoonJump step by step](#changing-the-game-moonjump-step-by-step)
- [The API](#the-api)
- [Rules for code](#rules-for-code)
- [Finding your way in the game's code](#finding-your-way-in-the-games-code)
- [The zip and manifest.json](#the-zip-and-manifestjson)
- [Mods in multiplayer](#mods-in-multiplayer)
- [Settings of your own](#settings-of-your-own)
- [Game updates](#game-updates)
- [Sharing and proposing a mod](#sharing-and-proposing-a-mod)
- [When it doesn't work](#when-it-doesnt-work)

## What a mod can be

A mod is one `.zip` in the game's `QCMP\mods` folder. There are two kinds, and a zip can be both:

| | Content mod | Code mod |
|---|---|---|
| What it does | puts your pictures, models and sounds in the place of the game's; adds emotes to the wheel | anything: new rules, new behaviour, new menus, messages between the players |
| What you need | an image editor, Blender, a sound editor or just a text editor | a compiler for native 64-bit Windows DLLs (C, C++, Rust, C# with NativeAOT) |
| Turning it on and off | at once | on at once, off with a restart of the game |

**BepInEx and MelonLoader mods don't work here**, and neither does any other ordinary .NET DLL: this loader is native
code, and there is no .NET runtime in the game to load them with.

What the loader has no ready-made function for (new levels, new tools, new items) is possible from a code mod in the
measure that you can drive the game's own classes yourself.

## Using mods

1. In the main menu: **Multiplayer**, **Mods** tab, **Open mods folder**. Put the zip there. Don't unpack it.
2. Press **Refresh**, then turn the mod on.

- Mods can only be changed in the main menu, and only while nobody is connected. In a game the tab just lists the ones
  in use, so they stay the same for everyone.
- A new mod is off until you turn it on. If its zip changes in any way, it goes back to off.
- If the game crashes while loading a mod, or while putting its pictures, models and sounds in the game, that mod is off
  at the next start and the tab names it. A mod that crashes the game later, while you play, isn't caught: turn it off, or
  delete its zip if you can't get that far.
- `role = off` in `qcmp.ini` switches off everything, mods too.

**Only turn on mods you trust.** A mod with a DLL is a program: it can do anything you can do on your PC, read and delete
files, use the network, change your saves. Nothing checks or limits what it does. The tab says which mods have no code.
Mods are never downloaded, sent to other players or received from them.

## Your first mod, without code

Another menu sound and another fork, in five minutes:

1. Make a folder with a folder `sounds` in it. Save any short sound as WAV and call it `UI SFX_MENU_Hover.wav`.
2. Next to `sounds`, make a folder `textures` and put a picture in it called `SM_Fork_M_Fork_BaseMap.png`. Plain yellow
   will do.
3. Next to both, make a text file `manifest.json`:

       {
         "name": "MyFirstMod",
         "version_number": "1.0.0",
         "description": "A yellow fork and another menu sound."
       }

4. Select the three (not the folder around them) and make a zip of them. It has to look like this inside:

       manifest.json
       sounds/UI SFX_MENU_Hover.wav
       textures/SM_Fork_M_Fork_BaseMap.png

5. Put it in `QCMP\mods`, press **Refresh** on the Mods tab and turn it on. The menu sounds different at once.

`python examples/content/make.py` makes a bigger example, `build\examples\ContentExample.zip`, with models too.

To change a file: make the zip again over the old one, press **Refresh** and turn the mod on again. No restart needed.

## Pictures, models and sounds

A file takes the place of the game's own asset of the same name. [CONTENT_NAMES.txt](CONTENT_NAMES.txt) lists the names
in the first world. Capitals count. If the game has several assets with one name, all of them are replaced.

| Folder | Files | Limits |
|---|---|---|
| `textures` | `.png`, `.jpg` | 4096 x 4096 |
| `models` | `.obj` | 500,000 points, 1,000,000 triangles |
| `sounds` | `.wav`: mono or stereo; 8, 16, 24 or 32-bit PCM or 32-bit float | 8 to 192 kHz |

- The files go directly in these three folders, at the top of the zip: no folders inside them, no folder around them.
- Each file can be up to 64 MB. If one is of the wrong kind or damaged, the whole mod isn't loaded and the tab says
  which file and why.
- What only shows once the game uses the asset is in `QCMP\logs` instead (lines with `content:`), and the rest of the
  mod works: a picture Unity can't decode, a model with bones, a picture the game writes letters in.
- Turned off, everything goes back to the game's own at once. In the rare case that a picture can't, the tab asks for a
  restart.
- Only the look and the sound change. What you bump into stays as it was.

**Textures.** Any size will do, not just the original's. `_BaseMap` and `_BaseColor` are the colours. `_Normal` pictures
are ordinary normal maps; in `_ORM` pictures red is the shade, green the roughness and blue the metal. Many plants, and
the carrots, share one picture, `TFP_Atlas_1A`: changing it changes them all. The names that start with `sactx-` are sheets
with the game's icons and buttons. A `|` in one of the game's names is `_` in yours, as no file can have it.

**Models.** Export from Blender with File > Export > Wavefront, with its default axes (forward -Z, up Y), UV coordinates
and normals on. One unit is a metre. Keep the original's origin and direction, or the tool won't sit in the hand.

- Each material in the file is one part of the model, in the order they first appear. The game's materials stay, so have
  as many as the original. The `.mtl` file isn't used; it may be in the zip.
- Plants, the carrots too, take from the colours of their points how far the wind moves each one: black stays, white
  sways. Turn on Colors in Blender's export. Without colours, everything sways.
- `_LOD0` is what you see up close, `_LOD1` and up from further away. Replace each of them, or the old model comes back
  at a distance. `Carrot_LOD2` and `Carrot_LOD3` are flat pictures.
- Models that bend with bones (animals, robots' arms) can't be replaced.

**Sounds.** Save MP3 and OGG files as WAV first. Music can be replaced like any other sound.

**Names that don't exist** are listed in the log each time the world loads (the first 20). Some assets only load further
into the game, so a name listed there isn't always wrong.

If two mods replace the same thing, the one whose name comes first in the alphabet counts, for everyone in the game, and
the tab says so on the other.

## Emotes

An emote is a text file: `emotes/NAME.json` in your zip. It says how the body moves, what is heard and what the players
read. No code, no Blender. The wheel takes in every emote of every mod that is on, and makes more pages by itself when
there are more than 12: there is nothing to register. Everyone in the game has the same mods, so everyone sees them.

`python examples/emotes/make.py` makes `build\examples\EmotesExample.zip` with four of them: a bow, a cheer that goes on, a
boop on the nose and a fist bump. The files are in [examples/emotes/emotes](../examples/emotes/emotes); copying one is the
fastest way to start. The smallest there can be:

    {
      "name": "Nod",
      "seconds": 1.2,
      "keys": [
        { "at": 0.0, "head": [0, 0, 0] },
        { "at": 0.3, "head": [20, 0, 0] },
        { "at": 0.6, "head": [0, 0, 0] },
        { "at": 0.9, "head": [20, 0, 0] },
        { "at": 1.2, "head": [0, 0, 0] }
      ]
    }

**Try it alone.** In the main menu, **Multiplayer**, **Character** tab: **Try an emote** has the figure play one again and
again, with its sound. Change the file, zip, **Refresh** and turn the mod on again: no restart, no second player.

### What is in the file

| | | If you leave it out |
|---|---|---|
| `name` | on the wheel, up to 24 characters | it has to be there |
| `hint` | in the middle of the wheel while the mouse is on it: what it does, how to use it | nothing |
| `with` | `"nobody"`; `"touch"`: a player in front of you, at once, like a pat; `"ask"`: the same, but they have to press the emote key first, like a hug | `"nobody"` |
| `seconds` | how long it takes once, 0.2 to 30 | 2 |
| `repeat` | how many times in a row; at most 30 seconds in all | 1 |
| `loop` | `true`: it goes on until the player moves. Only with `"nobody"` | `false` |
| `keys` | the movement, see below | nothing moves |
| `eyes` | `"open"`, `"happy"` or `"sad"` | `"open"` |
| `feet` | `"ground"`: they stay on it, whatever the body does. `"free"`: the legs go with the body, to sit, jump or roll | `"ground"` |
| `skirt` | how long skirts and coats stay, 0.5 to 1: less if the legs would come through | 1 |
| `other` | what the other player does meanwhile: its own `keys`, `eyes`, `feet` and `skirt` | the same as you |
| `sound` | a `.wav` next to the file, in `emotes` | silence |
| `sound_at` | when it starts, in seconds | 0 |
| `volume` | 0 to 1 | 1 |
| `text` | what you read when it plays. `{0}` is the other player's name | the emote's name |
| `text_other` | what the other player reads; `{0}` is your name | `text` |
| `question` | for `"ask"`: what they are asked, with `{0}` for your name. "press B" is added | your name and the emote's |
| `languages` | the texts in other languages | everyone reads the ones above, whatever the language of their game |

The texts can be up to 120 characters. In `languages`, use the codes of the game: `de es fr it ja ko pl pt ru tr uk zh`.

    "languages": {
      "fr": { "name": "Révérence", "text": "Vous faites la révérence." },
      "de": { "name": "Verbeugung" }
    }

One language is enough: write your texts once, in the language you like, and they are shown as they are in all 13. With
translations, players whose language isn't there read the texts outside `languages`, or else the English ones.

### Keys

A key says where parts of the body are at one moment, `at`, in seconds. In between they move there smoothly.

- **Every part has its own way.** A key only counts for the parts it names, and a part that no key names goes on as usual:
  breathing, looking, swaying its tail.
- Before its first key and after its last one, a part stays where that key puts it. In a loop it goes from the last key
  back to the first in the time that is left, so don't put the first key again at the end.
- The change from what the player did before, and back, takes 0.2 seconds and comes by itself.

| Part | Numbers |
|---|---|
| `move` | the whole body, in metres: right, up, forward. Up to 2 |
| `body` | leans and turns from the hips, in degrees |
| `head`, `tail`, `left_ear`, `right_ear` | degrees, from how they are on the body |
| `left_paw`, `right_paw` | where the paw goes, in metres: right, up from the ground, forward, for a body that stands straight. The easy way to move an arm: the elbow bends by itself. Too far away, the arm is stretched out towards it |
| `left_arm`, `right_arm` | the same arm in degrees, nearly straight, if you'd rather. Use the arm or the paw in a file, not both |
| `left_leg`, `right_leg` | degrees, from hanging straight down |
| `left_foot`, `right_foot` | one number: how high above the ground, 0 to 1 metre. The knee bends by itself |

Degrees are `[x, y, z]`: x bows forward (a leg or an arm goes back), y turns to the right, z tips over to the left. More
than 360 is fine: `"body": [0, 720, 0]` with `"feet": "free"` spins twice. To jump, `move` up and give both feet the same
height, as `cheer.json` does.

Some measures: the figure is 1.2 m tall to the top of its head before it is made as big as the player. Hips at 0.44,
shoulders 0.19 to each side at 0.84, an arm 0.42 long, the chin at about 0.9. A paw in front of the belly is
`[0.1, 0.65, 0.4]`, one held up beside the head `[0.45, 1.15, 0.1]` (higher, the head is in the way). Two players who do
something together stand up to 2.5 m apart, but plan for 1.2 on this scale: a high five meets at 0.6 forward.

What you needn't care about: arms and tail don't go through the body, the clothes or the hat, for any of the animals;
that is worked out for each one. The head only goes back 7 degrees, for the same reason.

**Rules.** Players can turn emotes off, a player can start three in a second at most, and one that needs another player
only works close by. They hold for yours as well. All mods together can have 242 emotes; one with another player counts for two.

## Your first mod with code

You need Visual Studio, or its free Build Tools, with "Desktop development with C++". Get this repository, then:

    examples\build.cmd hello HelloCarrots

That makes `build\examples\HelloCarrots.zip`. Put it in `QCMP\mods` and turn it on: `QCMP\logs` now has a line
`[HelloCarrots] hello from a mod`, and one every 600 frames.

`examples/hello/hello.c` is all there is to it:

    #include "qcmod.h"

    QCMOD_EXPORT int qcmod_init(const QcModApi *api) {
        if (api->version < 1) return 1;
        api->log("hello from a mod");
        return 0;
    }

For your own mod, copy the folder, change `manifest.json` and run `examples\build.cmd <folder> <ModName>`; the folder can
be anywhere. Everything the loader offers is in one header, [examples/qcmod.h](../examples/qcmod.h), so any other build
system will do too.

**When it runs.** `qcmod_init` is called once, on the game's main thread: at the start of the game, before the first
scene, or in the main menu when the player turns the mod on there. So don't count on a world, a menu or a player being
there; wait for them in a frame callback or a hook. Return 0, or another number if the mod can't work: its hooks and
callbacks are switched off and the tab shows the number. The DLL is never unloaded, and one that failed isn't tried again
until the next start.

**Something for two players.** `examples\build.cmd horn HornExample` makes a mod that uses most of the rest of the API: G
honks, the others hear it from where you stand and read who it was, `/honks` in the chat says how often you did, and the
number is still there tomorrow. It has 60 lines, in [examples/horn/horn.c](../examples/horn/horn.c). What you put in
folders called `files`, `textures`, `models`, `sounds` and `emotes` next to your code goes into the zip with it.

## Changing the game: MoonJump step by step

`examples/moonjump` makes you jump three times as high. It shows what almost every code mod does.

**1. Find the class, the field and the method**, by the names the game's makers gave them:

    void *player = api->find_class("Assembly-CSharp", "QuadrillionCarrots", "PlayerCharacter");
    g_height     = api->field_offset(player, "JumpHeight");
    void *method = api->find_method(player, "Jump", 0);
    if (!player || g_height < 0 || !method) return 3;

Always check them. A game update can take any of them away, and a mod that says no is better than a crash.

**2. Write the function that takes the method's place.** `void PlayerCharacter.Jump()` becomes, in C:

    typedef void (*jump_t)(char *player, const void *method);

The object comes first (not for a static method), then the method's own arguments, then one that IL2CPP adds: the
method itself. Leaving that last one out corrupts nothing you see at first, and crashes later.

    static void jump(char *player, const void *method) {
        float *height = (float *)(player + g_height);
        if (*height != g_set) g_set = *height *= 3; // anything but our own value is the game's
        g_original(player, method);
    }

A field is at the object's address plus its offset. The hook is also how you get at the object: the game hands it over.

**Measure what your mod does.** This one first hooked `HandleJumpInput`, a name that promises more, and changed nothing at
all. A look at the numbers in the game says more than a name.

**3. Hook it.**

    if (api->create_hook(method, (void *)jump, (void **)&g_original) != QCMOD_OK) return 4;

Once `qcmod_init` has returned 0, the game calls yours. `g_original` is the method as it was: call it, unless you want it not
to happen.

To **call** a method yourself, ask for its code and use the same kind of type:

    typedef float (*get_float_t)(void *object, const void *method);
    float value = ((get_float_t)api->method_pointer(method))(object, method);

How the game's types look in C:

| In the game | In C |
|---|---|
| `int`, `float`, `bool`, `byte` | `int32_t`, `float`, `uint8_t`, `uint8_t` |
| an enum | `int32_t`, unless it says otherwise |
| any class | a pointer; 0 is null |
| an array | the length is an `int32_t` at 0x18, the first element at 0x20 |
| a `List` | its array is at 0x10, how many of it count is an `int32_t` at 0x18 |
| a string's text | the length is an `int32_t` at 0x10, UTF-16 from 0x14 |
| `Vector3` (more than 8 bytes) as an argument | a pointer to it |

Numbers like coins and carrots are kept encrypted by the game's anti-cheat (`ObscuredFloat`, `ObscuredInt`): use the
methods that get and set them, not the fields.

## The API

| | |
|---|---|
| `size`, `version` | the size of the struct in this loader, and 2. New functions are only ever added at the end: say no in `qcmod_init` if `version` is lower than what you need |
| `mod_dir` | the folder the DLL was extracted to, UTF-16. It goes away when the zip changes |
| `log(msg)` | a line in `QCMP\logs`, with your mod's name. UTF-8. The only one allowed on any thread |
| `find_class(image, namespace, name)` | a class, or NULL. `image` is the assembly: `"Assembly-CSharp"`, `"UnityEngine.CoreModule"`, `"ECM2"`... Not for a class inside another one |
| `find_method(class, name, argc)` | a method with that many arguments, or NULL. If several have as many, you get one of them and can't choose. Ask the class that declares it, not one derived from it |
| `field_offset(class, name)` | where a field is in an object, or -1. Not for static fields |
| `method_pointer(method)` | the method's native code, to call it |
| `create_hook(method, detour, &original)` | puts `detour` in a method's place. If the game's method throws, `original` returns 0 and the game gets its exception once your hook returns. The hooks you make in `qcmod_init` go live together once it has returned 0, later ones at once (each stops the game for a moment) |
| `on_frame(callback)` | calls `void callback(void)` once per frame, in the menus too |
| `is_host()`, `is_connected()` | hosting a multiplayer game; in one, as host or client |

Since version 2. Where a function takes `api` first, give it the pointer that `qcmod_init` got: that is how the loader knows
which mod is calling, from a hook too.

| The game | |
|---|---|
| `data_dir` | `QCMP\mods\data\YourMod`, UTF-16: a folder for what your mod writes. It is there, and stays when the zip changes |
| `in_world()` | 1 while the player walks around in a world, alone or with others |
| `language()` | the game's language: `"en"`, `"fr"`, `"pt-BR"`... |
| `on_key(api, key, callback)` | a key of the keyboard goes down (1) or up (0), as a Windows virtual-key code. Only while the player walks around: not in menus, not while typing. The game still gets the key, so choose one it doesn't use |
| `read_file(api, path, buffer, size)` | any file in your zip. Returns its size, or -1; copies it if it fits. Call it with NULL first to know how much room it takes |
| `play_sound(api, path, volume, position)` | a `.wav` of your zip, at a place in the world or, with NULL, everywhere. It follows the game's volume settings. Keep it out of the `sounds` folder, which replaces the game's |
| `show_text(api, text)` | a line at the bottom left, for this player only. Not shown to players who turned the chat off |

| The other players | |
|---|---|
| `my_id()`, `players(ids, max)` | players are numbers, 0 is the host. `my_id` is -1 without a multiplayer game |
| `player_name(id, buffer, size)` | UTF-8, cut to fit |
| `player_position(id, position, yaw)` | three floats, and degrees. Your own id works too, 0 when you play alone |
| `player_object(id)` | the player's GameObject: for another one the figure you see, to hang something on, with parts called `Body`, `Head`, `ArmL`, `Grip`...; for yourself the game's own player. It can be made anew at any time: ask each time |
| `on_player(api, callback)` | somebody came (1) or left (0); also for everyone who is there when you join |
| `send(api, to, data, size)` | to the same mod in another player's game, or with -1 in everyone's. See [Mods in multiplayer](#mods-in-multiplayer) |
| `on_message(api, callback)` | what the others sent |
| `on_chat(api, callback)` | every line of chat, your own before it is sent. Return 1 and nobody sees it: that makes commands |
| `play_emote(api, name, other)` | as if the player had chosen it on the wheel, with the same rules. `"wave"`, `"high_five"`..., or `"EmotesExample/bow"` for a mod's |
| `on_emote(api, callback)` | somebody's emote starts, with whom: a hug that heals, a dance that opens a door |

A lookup that fails is written to the log. The others return:

| | |
|---|---|
| `QCMOD_OK` (0) | done |
| `QCMOD_BAD_ARGUMENT` (1) | something is NULL |
| `QCMOD_HOOK_TAKEN` (2) | the multiplayer mod, or another mod, has this method already. There is one hook per method: find another one near it |
| `QCMOD_HOOK_FAILED` (3) | the log says why |
| `QCMOD_WRONG_THREAD` (4) | only on the main thread |
| `QCMOD_NOT_NOW` (5) | nobody is connected, that player isn't there, or there is no world |
| `QCMOD_TOO_MUCH` (6) | too many messages: at most 100 and 256 KB a second |

## Rules for code

- **Main thread only**, except `log`. Only hook methods that the game runs there.
- **No exception may leave your functions**: no C++ exception, Rust panic or C# exception. It takes the game down.
- **Don't keep objects.** Class and method pointers stay valid; the game's objects don't, once a scene goes or the
  garbage collector comes by. Get them again, from a hook or a method that returns them.
- **One hook can be several.** IL2CPP gives methods with identical code (empty ones, simple getters) the same address:
  hooking one hooks them all. Hook a method that does something.
- **Every frame counts.** `on_frame` and hooks in `Update` methods run while everyone waits. Look classes and methods up
  once, in `qcmod_init`.
- **Link the C runtime statically** (`/MT`; build.cmd does). Other DLLs are only looked for in Windows' System32 folder.
- **One DLL per mod.** Nothing else in the zip is extracted: get your own files with `read_file`.
- **Saves.** What you change in a world is saved with it. Say so in your description if turning the mod off doesn't undo
  it.

## Finding your way in the game's code

The game is IL2CPP: its C# became native code, but the names of its classes, fields and methods are still in there. This
lists them all, straight from your own copy of the game (it needs the [.NET 10 SDK](https://dotnet.microsoft.com/download)):

    dotnet run -c Release --project harness/names/classlist -- "<game folder>" classes.txt

    class Assembly-CSharp|QuadrillionCarrots.PlayerCharacter : Character
      field System.Single SprintSpeed
      field System.Single JumpHeight
      ...

A third argument is another assembly, for example `ECM2` (how the player moves) or `UnityEngine.CoreModule`.

This build of the game has most of its method names, and some class names, **scrambled**: the list says `cbk` where the
source said `HandleJumpInput`. [src/qcmp/names.txt](../src/qcmp/names.txt) has the real names of what the multiplayer mod
needed, with their scrambled ones and what they take and return: over 1200 methods. Search there first. The API takes the real names from that file and
translates them; for anything that isn't in it, use the scrambled name, and expect to look it up again after every update.
Fields, Unity's own methods (`Update`, `Start`...) and most class names aren't scrambled.

What the multiplayer mod does with these classes, in `src/qcmp`, is the best documentation of the game there is:
`Carrots.cs`, `Robots.cs`, `Creatures.cs`, `Tweaks.cs` (prices, speeds, damage) and so on.

Try things without a mod first: with `control_port = 28001` in `qcmp.ini`, `python harness/qc.py ctl 28001 "{...}"` asks
the running game for things and calls its methods. `HandleCommand` in `src/qcmp/Mod.cs` has the commands, with an example
of each.

## The zip and manifest.json

    manifest.json                 at the top, required
    YourMod.dll                   at the top or in plugins/, at most one
    textures/  models/  sounds/   content, if any
    emotes/                       emotes and their sounds, if any
    README.md  icon.png  ...      anything else: only your own code uses it (read_file)

`manifest.json` has Thunderstore's fields:

    {
      "name": "YourMod",
      "version_number": "1.0.0",
      "website_url": "https://github.com/you/yourmod",
      "description": "What it does.",
      "dependencies": []
    }

- `name`: letters, digits and `_`, at most 128. It is what the loader knows your mod by: two zips with the same name are
  two versions of one mod, and only one can be on. Don't change it.
- `version_number`: three numbers, at most 16 characters. Raise it with every version you share.
- The other three aren't read. Dependencies are not installed or checked.
- At most 64 MB for the zip and for the DLL, 256 MB unpacked and 1000 files. The folder can hold 100 zips.

## Mods in multiplayer

**Everyone needs the same mods as the host**: the same names, versions and zip files, down to the byte. Whoever joins with
others is turned away and told which are missing, turned off, extra or different. They fix it on the Mods tab and get in
by themselves as soon as it matches. So give everyone the very same zip: zipping the same files again makes another one.

This is a check that games fit together, not a protection against cheating: a changed client can say anything.

**What your mod changes isn't sent to the others**, unless it is something that is shared already: coins, carrots, gates,
tools and upgrades, robots, boxes, mandragoras ([What is shared](../README.md#what-is-shared)). These work well with friends
without any more effort:

- what everyone sees for themselves: pictures, sounds, menus, your own movement (MoonJump);
- the same rule in everyone's game, as everyone has the mod: a price, a speed;
- what only one game should do: ask `is_host()`, and do it there. The host runs the robots and mandragoras, and keeps
  the wallet and the save.

For the rest there are **messages**: `send` hands some bytes to the same mod in another player's game, whose `on_message`
gets them, once and in the order they were sent. What the bytes mean is up to you; as everyone has the same DLL, a C struct
will do. The way to keep games equal is the multiplayer mod's own: a player asks the host, the host decides, does it and
tells everyone.

    typedef struct { uint8_t kind; float x, y, z; } Msg;

    static void on_message(int from, const void *data, int size) {
        Msg m;
        if (size != sizeof m) return;
        memcpy(&m, data, sizeof m); // it may lie anywhere in memory
        ...
    }

- **Check what arrives**: sizes, numbers, whether that player may do this. It comes from another PC, and the name in
  `from` is the only thing the loader vouches for.
- Somebody can join later. `on_player` on the host is the moment to send them how things are.
- Small and seldom is best: they share the way with the game itself. For something that changes all the time, ten a
  second is plenty.

Try it with two copies of the game: `python harness/qc.py launch host` and `python harness/qc.py launch client`.

## Settings of your own

There is no settings page for mods. If yours needs settings, it makes them itself: a file is enough for most, or a command
in the chat (`on_chat`). `data_dir` is the place for the file; `mod_dir` goes away with every new version.

## Game updates

Every update of the game can move, rename or remove what a mod uses.

- The multiplayer mod itself only runs on the build of the game it was made for. After an update it stays off, and your
  mod with it, until there is a new version.
- Mods that use the API with real names, and check what they get, often work again without a change. Offsets and
  addresses written into the code never do: always use `field_offset` and `method_pointer`.
- Content mods only break where the game renames an asset. The log lists those.

## Sharing and proposing a mod

To have a mod listed for other players, open an issue on [this project's GitHub page](https://github.com/ImRyuma/quadrillion-carrots-together/issues) called "Mod: YourMod" with:

- [ ] a link to the download, and the version of the game and of the multiplayer mod you tried it with;
- [ ] what it does, in a sentence or two, and a picture if there is something to see;
- [ ] for a code mod, a link to its source. Nobody should have to run a DLL they can't look into;
- [ ] whether it changes the saved world, and whether that stays when the mod is off;
- [ ] that you tried it with a friend, or that you didn't.

Only share what you made yourself or may pass on: the game's own files, even changed ones, belong to its makers. A mod must
not unlock what the game sells, get around the need to own it, or do anything on a player's PC that its description
doesn't say.

Improvements to the loader itself, such as a new function in the API, are welcome as a pull request.

## When it doesn't work

`QCMP\logs` has a file for each of the last 30 starts of the game; everything about mods starts with `mods:`, `content:`
or `[YourMod]`.

| The Mods tab says | |
|---|---|
| no manifest.json | it isn't at the top of the zip: you zipped the folder instead of what's in it |
| manifest.json can't be read... | a comma too many or too few, or no `name` or `version_number` |
| no DLL, and nothing in textures, models, sounds or emotes | the files are in other folders, or one folder too deep |
| only .png and .jpg textures, .obj models... | that file is of another kind |
| emotes/x.json: key 3: ... | what is wrong in that emote, and in which of its keys, counted from 1 |
| emotes/x.json: not readable as JSON, line 7 | a comma or a bracket too many or too few, there or just before |
| another zip here is the same mod | delete the old one |
| another mod already replaces ... | the two can't both have it; the name first in the alphabet does |
| the file has changed, so it's off again | on purpose: turn it on again |
| another program is using it | it is still being copied or zipped: Refresh |
| its DLL isn't a 64-bit Windows DLL | build it for x64 |
| its DLL needs another DLL that isn't there | link it statically (`/MT`) |
| not a mod for this loader (no qcmod_init) | a mod for another loader, or the function isn't exported |
| it reported error 3 | your own `qcmod_init` returned 3 |
| crashed the game while loading | it's off; the log's last lines say how far it got |

A mod that works alone but not together with another: look for `create_hook: ... = 3` in the log: the other one has that
method.

To check changes to the loader itself: `harness\modcheck\check.cmd <dotnet.exe>` tries it without the game,
`python harness/qc.py test content`, `test mods` and `test modemotes` with it. `dotnet run -c Release --project
harness/emotecheck` checks emotes, yours too if you put them in `examples/emotes/emotes`.
