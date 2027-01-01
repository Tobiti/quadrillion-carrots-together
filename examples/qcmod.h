// The QCMP mod API, version 2 (docs/MODS.md). A mod is a 64-bit Windows DLL that exports:
//
//     int qcmod_init(const QcModApi *api);     // return 0, or any other number if the mod can't work
//
// It is called once, on the game's main thread: when the game starts, or in the main menu when the player turns the mod
// on there. The api pointer stays valid.
// Except for log, call these functions on the main thread only: from qcmod_init, on_frame callbacks and hooks.
// Strings are UTF-8 (mod_dir is UTF-16, for the Windows file functions).
#ifndef QCMOD_H
#define QCMOD_H
#include <stdint.h>
#include <stddef.h>
#include <wchar.h>

#ifdef __cplusplus
#define QCMOD_EXPORT extern "C" __declspec(dllexport)
#else
#define QCMOD_EXPORT __declspec(dllexport)
#endif

enum {
    QCMOD_OK = 0,
    QCMOD_BAD_ARGUMENT = 1,
    QCMOD_HOOK_TAKEN = 2,   // the multiplayer mod or another mod has already hooked this method (one hook per method)
    QCMOD_HOOK_FAILED = 3,  // the reason is in the log
    QCMOD_WRONG_THREAD = 4,
    QCMOD_NOT_NOW = 5,      // nobody is connected, that player isn't there, or there is no world
    QCMOD_TOO_MUCH = 6,     // too many messages in this second
};

typedef struct QcModApi {
    uint32_t size;          // sizeof(QcModApi) in the loader: check it before using anything added after version 1
    uint32_t version;       // 2
    const wchar_t *mod_dir; // the folder this mod's DLL was extracted to; may be deleted when the zip changes

    void (*log)(const char *msg); // a line in QCMP\logs

    // Game classes and methods by their real names, also where this build of the game scrambles them.
    // image is the assembly, like "Assembly-CSharp". NULL (or -1) if not found.
    void *(*find_class)(const char *image, const char *namespaze, const char *name);
    void *(*find_method)(void *klass, const char *name, int argc);
    int (*field_offset)(void *klass, const char *name);

    // The native code of a method from find_method. IL2CPP methods take the object first (unless static), then their
    // arguments, then the method pointer itself.
    void *(*method_pointer)(void *method);

    // Replaces a method from find_method by detour, and gives what to call for the original. Methods that run on the
    // main thread only. Those made in qcmod_init go live once it has returned 0, later ones at once. Returns a QCMOD_ code.
    int (*create_hook)(void *method, void *detour, void **original);

    // Calls callback once per frame. Returns a QCMOD_ code.
    int (*on_frame)(void (*callback)(void));

    int (*is_host)(void);      // 1 while hosting a multiplayer game
    int (*is_connected)(void); // 1 while in a multiplayer game, as host or client

    // ---- Version 2: only if api->version >= 2. Where the first argument is an api, pass the one qcmod_init got.

    const wchar_t *data_dir; // QCMP\mods\data\<YourMod>: for settings and the like. Stays when the mod changes

    int (*in_world)(void);         // 1 while the player walks around in a world, alone or with others
    const char *(*language)(void); // the game's language: "en", "fr", "pt-BR"...

    // Players are numbers: 0 is the host. They count while is_connected().
    int (*my_id)(void);                       // -1 without a multiplayer game
    int (*players)(int *ids, int max);        // the other players; returns how many there are, fills in up to max
    int (*player_name)(int id, char *buffer, int size);
    int (*player_position)(int id, float position[3], float *yaw); // yaw in degrees, may be NULL. Your own id works too
    void *(*player_object)(int id);           // its GameObject, or NULL while there is none. Don't keep it
    // joined: 1 = came, 0 = left. Also for those who are there already when you join.
    int (*on_player)(const struct QcModApi *api, void (*callback)(int id, int joined));

    // Messages to the same mod in the others' games, up to 32 KB. They arrive, once and in order. to: a player, or -1 for
    // everyone else. At most 100 messages and 256 KB a second. data is only valid during the callback; it comes from
    // another PC, so check it before you use it.
    int (*send)(const struct QcModApi *api, int to, const void *data, int size);
    int (*on_message)(const struct QcModApi *api, void (*callback)(int from, const void *data, int size));

    // A line of text at the bottom left, for this player only.
    int (*show_text)(const struct QcModApi *api, const char *text);
    // Every line of chat, this player's own too, before it's sent or shown. Return 1 to keep it to yourself: a command.
    int (*on_chat)(const struct QcModApi *api, int (*callback)(int from, const char *text));

    // Names: wave dance clap laugh sit sad thumbs_up high_five pat hug give, or MOD/FILE for a mod's: "EmotesExample/bow".
    // other: who it is done with, or -1. "" ends one that goes on. The usual rules hold: distance, asking first, 3 a second.
    int (*play_emote)(const struct QcModApi *api, const char *name, int other);
    int (*on_emote)(const struct QcModApi *api, void (*callback)(int player, const char *name, int other)); // anyone's, also yours

    // A key of the keyboard (VK_F5, 'G'...) while the player walks around: not in menus, not while typing. down: 1, then 0
    // when it's let go. The game still gets the key.
    int (*on_key)(const struct QcModApi *api, int virtual_key, void (*callback)(int virtual_key, int down));

    // Any file in your zip, like "files/levels.txt". Returns its size, -1 if there is none. It's only copied if it fits
    // in size, so call it with NULL and 0 first.
    int (*read_file)(const struct QcModApi *api, const char *path, void *buffer, int size);
    // A .wav in your zip, but not in its sounds folder. volume 0 to 1. position: three floats, or NULL: the same everywhere.
    int (*play_sound)(const struct QcModApi *api, const char *path, float volume, const float *position);
} QcModApi;

typedef int (*qcmod_init_t)(const QcModApi *api);
#endif
