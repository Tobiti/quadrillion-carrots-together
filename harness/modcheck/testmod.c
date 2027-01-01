// A mod that uses every API function against modcheck's fake game. QCMOD_TEST picks what it does.
#define _CRT_SECURE_NO_WARNINGS
#include <windows.h>
#include <stdio.h>
#include "../../examples/qcmod.h"

static const QcModApi *g_api;
static char g_line[200];
static void *g_from_thread;
static int (*g_orig)(int);

static int detour(int x) { return g_orig(x) + 1; }
static void frame(void) {
    static int n;
    g_api->log("testmod frame");
    if (++n == 1) {
        int sent = 0;
        if (g_api->send(g_api, 1, "one", 3) != QCMOD_OK || g_api->send(g_api, 9, "one", 3) != QCMOD_NOT_NOW) g_api->log("send is wrong");
        while (g_api->send(g_api, -1, NULL, 0) == QCMOD_OK) sent++;
        char line[64];
        sprintf(line, "sent %d more", sent);
        g_api->log(line);
    }
}
static void joined(int id, int here) { sprintf(g_line, "player %d %s", id, here ? "came" : "left"); g_api->log(g_line); }
static void message(int from, const void *data, int size) { sprintf(g_line, "message from %d: %.*s", from, size, (const char *)data); g_api->log(g_line); }
static void key(int vk, int down) { sprintf(g_line, "key %d %s", vk, down ? "down" : "up"); g_api->log(g_line); }
static void emote(int player, const char *name, int other) { sprintf(g_line, "emote %d %s %d", player, name, other); g_api->log(g_line); }
static int chat(int from, const char *text) { sprintf(g_line, "chat %d %s", from, text); g_api->log(g_line); return text[0] == '/'; }
// Another mod: one hook at its start, one later.
static void second_frame(void) {
    static int n;
    if (!n++) g_api->create_hook(g_api->find_method(g_api->find_class("Assembly-CSharp", "Game", "Known"), "Later", 0), detour, (void **)&g_orig);
}
static int second(const QcModApi *api) {
    if (api->create_hook(api->find_method(api->find_class("Assembly-CSharp", "Game", "Known"), "Other", 0), detour, (void **)&g_orig)) return 1;
    return api->on_frame(second_frame);
}
static DWORD WINAPI other_thread(void *unused) {
    (void)unused;
    g_from_thread = g_api->find_class("Assembly-CSharp", "Game", "Known");
    return g_api->on_frame(frame);
}

QCMOD_EXPORT int qcmod_init(const QcModApi *api) {
    char mode[16] = "";
    g_api = api;
    GetEnvironmentVariableA("QCMOD_TEST", mode, sizeof mode);
    if (!strcmp(mode, "crash")) *(volatile int *)0 = 1;
    if (api->size != sizeof *api || api->version != 2) return 10;
    if (GetFileAttributesW(api->mod_dir) == INVALID_FILE_ATTRIBUTES) return 11;
    if (wcsstr(api->data_dir, L"ZSecond")) return second(api);
    void *k = api->find_class("Assembly-CSharp", "Game", "Known");
    if (!k || api->find_class("Assembly-CSharp", "Game", "Nope")) return 12;
    void *m = api->find_method(k, "Update", 0);
    if (!m || api->find_method(k, "Nope", 0) || api->find_method(NULL, "Update", 0)) return 13;
    if (api->field_offset(k, "_speed") != 24 || api->field_offset(k, "_nope") != -1) return 14;
    if (!api->method_pointer(m) || api->method_pointer(NULL)) return 15;
    if (api->create_hook(m, detour, (void **)&g_orig) != QCMOD_OK || !g_orig) return 16;
    if (api->create_hook(m, detour, (void **)&g_orig) != QCMOD_HOOK_TAKEN) return 17;
    if (api->create_hook(m, NULL, (void **)&g_orig) != QCMOD_BAD_ARGUMENT) return 18;
    void *late;
    if (api->create_hook(api->find_method(k, "LateUpdate", 0), detour, &late) != QCMOD_OK) return 35;
    if (api->is_host() != 1 || api->is_connected() != 1) return 19;
    HANDLE t = CreateThread(NULL, 0, other_thread, NULL, 0, NULL);
    DWORD rc = 0;
    WaitForSingleObject(t, INFINITE);
    GetExitCodeThread(t, &rc);
    if (g_from_thread || rc != QCMOD_WRONG_THREAD) return 20;
    if (api->on_frame(frame) != QCMOD_OK) return 21;
    if (GetFileAttributesW(api->data_dir) == INVALID_FILE_ATTRIBUTES) return 22;
    if (strcmp(api->language(), "en") || api->in_world() != 1 || api->my_id() != 0) return 23;
    int ids[4] = {-1, -1, -1, -1}, n = api->players(ids, 1);
    if (n != 2 || ids[0] != 1 || ids[1] != -1 || api->players(NULL, 0) != 2) return 24;
    char name[4];
    if (api->player_name(1, name, 4) != QCMOD_OK || strcmp(name, "Z\xc3\xa9") || api->player_name(9, name, 4) != QCMOD_NOT_NOW) return 25;
    float at[3], yaw;
    if (api->player_position(1, at, &yaw) != QCMOD_OK || at[2] != 3 || yaw != 90 || api->player_position(-1, at, NULL) != QCMOD_NOT_NOW) return 26;
    char text[16] = "";
    if (api->read_file(api, "files/hello.txt", NULL, 0) != 5 || api->read_file(api, "FILES\\hello.txt", text, 4) != 5 || text[0]) return 27;
    if (api->read_file(api, "files/hello.txt", text, sizeof text) != 5 || strcmp(text, "hello") || api->read_file(api, "nope", NULL, 0) != -1) return 28;
    if (api->play_sound(api, "files/a.wav", 1, NULL) != QCMOD_OK || api->play_sound(api, "files/a.wav", 2, NULL) != QCMOD_BAD_ARGUMENT || api->play_sound(api, "files/hello.txt", 1, at) != QCMOD_BAD_ARGUMENT) return 29;
    if (api->play_emote(api, "wave", -1) != QCMOD_OK || api->play_emote(api, "hug", 1) != QCMOD_OK || api->play_emote(api, "hug", 9) != QCMOD_NOT_NOW || api->play_emote(api, "waltz", -1) != QCMOD_BAD_ARGUMENT) return 30;
    if (api->show_text(api, "hi") != QCMOD_OK || api->show_text(api, "") != QCMOD_BAD_ARGUMENT || api->show_text(NULL, "hi") != QCMOD_BAD_ARGUMENT) return 31;
    if (api->on_player(api, joined) || api->on_message(api, message) || api->on_chat(api, chat) || api->on_emote(api, emote) || api->on_key(api, 'G', key)) return 32;
    if (api->on_key(api, 0, key) != QCMOD_BAD_ARGUMENT || api->on_player(api, NULL) != QCMOD_BAD_ARGUMENT) return 33;
    if (api->send(api, -1, "x", 1) != QCMOD_NOT_NOW || api->send(api, 1, NULL, 1) != QCMOD_BAD_ARGUMENT || api->send(api, 1, "x", 40000) != QCMOD_BAD_ARGUMENT) return 34;
    return strcmp(mode, "fail") ? 0 : 7;
}
