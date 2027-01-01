// Proves that an error of the game gets through our hooks, without the game: this program throws and catches as IL2CPP's
// code does, version.dll sets the hooks and hooks.dll (Hooks.cs, C# compiled like qcmp.dll) has them.
// Usage: game.exe <version.dll> <hooks.dll> [game dir]
// With the game's folder also with a method of the game's own code. That only loads GameAssembly.dll, it starts nothing.
#include <windows.h>
#include <intrin.h>
#include <stdio.h>
#include <string.h>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>
#include <atomic>

#define GAME extern "C" __declspec(dllexport, noinline)
typedef long long i64;

struct Il2CppExceptionWrapper { void *ex; Il2CppExceptionWrapper(void *e) : ex(e) {} };
static void *const kError = (void *)0x1234, *const kOther = (void *)0x5678;
__declspec(noinline) static void raise(void *e) { throw Il2CppExceptionWrapper(e); }

static int g_bad;
static void is(bool ok, const char *what) { printf("%s %s\n", ok ? "ok  " : "FAIL", what); fflush(stdout); if (!ok) g_bad++; }

// Who was there, in which order: the game's destructors and catch blocks in small letters, the end of a hook in capitals.
static char g_trace[64];
static bool g_tracing = true;
static void trace(char c) { size_t n = strlen(g_trace); if (g_tracing && n < sizeof g_trace - 1) g_trace[n] = c; }
struct Local { char c; ~Local() { trace(c); } };
static bool traced(const char *want) {
    bool ok = !strcmp(g_trace, want);
    if (!ok) printf("     %s instead of %s\n", g_trace, want);
    memset(g_trace, 0, sizeof g_trace);
    return ok;
}

// ---- the game's methods, all hooked ----
GAME double game_mixed(void *self, int a, float b, double c, i64 d, unsigned char e, float f, double g, short h, float i, void *method) {
    return self == kError && method == kOther ? a + b * 10 + c * 100 + d * 1000.0 + e * 1e4 + f * 1e5 + g * 1e6 + h * 1e7 + i * 1e8 : -1;
}
struct Big { double x[6]; };
GAME Big game_big(void *self, float x) { Big b; for (int i = 0; i < 6; i++) b.x[i] = x * i + (self == kError); return b; }
GAME float game_float(void *self, float x) { return self == kError ? x * 2 : -1; }
GAME i64 game_many(int a0, float a1, int a2, float a3, int a4, float a5, int a6, float a7, int a8, float a9, int a10, float a11, int a12, float a13,
                   int a14, float a15, int a16, float a17, int a18, float a19, int a20, float a21, int a22, float a23, int a24, float a25,
                   int a26, float a27, int a28, float a29, int a30, float a31, i64 a32) {
    double all[] = {(double)a0, a1, (double)a2, a3, (double)a4, a5, (double)a6, a7, (double)a8, a9, (double)a10, a11, (double)a12, a13, (double)a14, a15,
                    (double)a16, a17, (double)a18, a19, (double)a20, a21, (double)a22, a23, (double)a24, a25, (double)a26, a27, (double)a28, a29,
                    (double)a30, a31, (double)a32};
    double sum = 0;
    for (int i = 0; i < 33; i++) sum += all[i] * (i + 1);
    return (i64)sum;
}
GAME int game_inner(int x) { Local l{'i'}; if (x < 0) raise(x == -2 ? kOther : kError); return x * 2; }
static int (*volatile inner)(int) = game_inner; // so that nothing gets inlined around the hook
GAME int game_outer(int x) { Local l{'o'}; return inner(x) + 1; }
GAME int game_catches(int x) { Local l{'k'}; try { return inner(x); } catch (Il2CppExceptionWrapper &) { trace('x'); return 1000; } }
GAME int game_cross(int mode) { Local l{'r'}; return mode + 1; } // its hook does more: see Hooks.cs
static std::atomic<int> g_alive;
struct Counted { std::string text; Counted(const char *t) : text(t) { g_alive++; } Counted(const Counted &o) : text(o.text) { g_alive++; } ~Counted() { g_alive--; } };
GAME int game_std(int kind) {
    if (kind == 1) throw std::runtime_error("a text that is too long to fit into the object itself");
    if (kind == 2) throw Counted("another text that is too long to fit into the object itself");
    if (kind == 3) try { raise(kError); } catch (Il2CppExceptionWrapper &) { trace('t'); throw; }
    return kind;
}
GAME DWORD WINAPI game_thread(void *x) { return (DWORD)(size_t)x + 1; }
GAME int game_crash(int *p) { return *p + 1; }
GAME int game_quick(int x) { return x + 1; }
static volatile int g_calls[5];
GAME int game_one(int x) { g_calls[0]++; return x; }
GAME int game_two(int x) { g_calls[1]++; return x; }
GAME int game_three(int x) { g_calls[2]++; return x; }
GAME int game_four(int x) { g_calls[3]++; return x; }
GAME int game_five(int x) { g_calls[4]++; return x; }

// What il2cpp_runtime_invoke does: the hooks' C# code calls the game through it.
GAME int game_invoke(int (*f)(int), int x, void **error) {
    try { *error = 0; return f(x); } catch (Il2CppExceptionWrapper &e) { trace('c'); *error = e.ex; return 0; }
}

// Where the arguments on the stack begin that a function called with the same ones would get.
__declspec(noinline) static char *arguments(void *, int, float, double, i64, unsigned char, float, double, short, float, void *) {
    return (char *)_AddressOfReturnAddress() + 40;
}

// The step around a hook copies more than there are arguments, but nothing from beyond the end of the stack. Windows
// leaves some hundred bytes there, so this moves the end: it has room for the seven arguments and `more` bytes.
__declspec(noinline) static bool at_the_end(int more) {
    double (*volatile mixed)(void *, int, float, double, i64, unsigned char, float, double, short, float, void *) = game_mixed;
    char *args = arguments(kError, 1, 2, 3, 4, 5, 6, 7, 8, 9, kOther);
    unsigned __int64 end = __readgsqword(8);
    __writegsqword(8, (unsigned __int64)args + 7 * 8 + more);
    double got = mixed(kError, 1, 2, 3, 4, 5, 6, 7, 8, 9, kOther);
    __writegsqword(8, end);
    return got == 987654321.0;
}

static void results() {
    double (*volatile mixed)(void *, int, float, double, i64, unsigned char, float, double, short, float, void *) = game_mixed;
    is(mixed(kError, 1, 2, 3, 4, 5, 6, 7, 8, 9, kOther) == 987654321.0, "eleven arguments, integers and floats, and a double back");
    Big (*volatile big)(void *, float) = game_big;
    Big b = big(kError, 3);
    is(b.x[0] == 1 && b.x[5] == 16, "a struct back");
    float (*volatile flt)(void *, float) = game_float;
    is(flt(kError, 1.5f) == 3, "a float back");
    decltype(&game_many) volatile many = game_many;
    double want = 0;
    for (int i = 0; i < 32; i++) want += (100 + i) * (i + 1);
    is(many(100, 101, 102, 103, 104, 105, 106, 107, 108, 109, 110, 111, 112, 113, 114, 115, 116, 117, 118, 119, 120, 121, 122, 123, 124, 125, 126, 127, 128,
            129, 130, 131, 1LL << 40) == (i64)want + 33 * (1LL << 40), "33 arguments");
    int good = 0;
    for (int more = 0; more < 256; more += 8) good += at_the_end(more);
    is(good == 32, "arguments at the end of the stack");
    DWORD code = 0;
    HANDLE t = CreateThread(NULL, 0, game_thread, (void *)41, 0, NULL);
    WaitForSingleObject(t, INFINITE);
    GetExitCodeThread(t, &code);
    is(code == 42, "a hook on the first method of a thread");
}

static void errors(int (*collections)()) {
    int (*volatile outer)(int) = game_outer, (*volatile catches)(int) = game_catches, (*volatile cross)(int) = game_cross, (*volatile standard)(int) = game_std;
    void *error;
    is(game_invoke(inner, 4, &error) == 8 && !error && traced("iI"), "no error, nothing happens");
    game_invoke(inner, -1, &error);
    is(error == kError && traced("iIc"), "an error: the hook gets to its end, then the game gets the error");
    game_invoke(outer, -1, &error);
    is(error == kError && traced("iIoOc"), "through two hooks, one inside the other");
    is(game_invoke(catches, -1, &error) == 1000 && !error && traced("iIxkK"), "the game catches it between two hooks: the outer one goes on as if nothing had been");
    is(game_invoke(cross, 1, &error) == 0 && error == kError && traced("irRc"), "a hook runs another method's original, which fails");
    is(game_invoke(cross, 2, &error) == 3 && !error && traced("iIcrR"), "a hook has the game run a hooked method, which fails: only the hook hears of it");
    game_invoke(cross, 3, &error);
    is(error == kOther && traced("iirRc"), "two errors in one hook: the first one counts");
    game_invoke(cross, 4, &error);
    is(error == kError && traced("irRc"), "a hook has its own C# exceptions while the game's waits");
    game_invoke(standard, 3, &error);
    is(error == kError && traced("tSc"), "an error the game catches and throws on");
    int caught = 0;
    try { standard(1); } catch (std::exception &e) { caught = !strcmp(e.what(), "a text that is too long to fit into the object itself"); }
    is(caught, "an error of the C++ library, with its text");
    caught = 0;
    try { standard(2); } catch (Counted &e) { caught = e.text == "another text that is too long to fit into the object itself" && g_alive == 1; }
    is(caught && g_alive == 0, "an object with a destructor: there is one of it, and it is destroyed once");
    is(collections() > 0, "with garbage collections all along");
    memset(g_trace, 0, sizeof g_trace);
}

static void threads() {
    g_tracing = false;
    std::atomic<int> wrong = 0;
    std::vector<std::thread> all;
    for (int t = 0; t < 8; t++)
        all.emplace_back([&wrong, t] {
            void *error;
            for (int i = 1; i <= 4000; i++) {
                bool fails = (i * 7 + t) % 3 == 0, outer = i & 1;
                int want = outer ? i * 2 + 1 : i * 2;
                if (fails) want = outer ? 0 : 1000; // game_catches keeps the error to itself
                int got = game_invoke(outer ? game_outer : game_catches, fails ? (outer ? -2 : -1) : i, &error);
                if (got != want || error != (fails && outer ? kOther : NULL)) wrong++;
            }
        });
    for (auto &t : all) t.join();
    is(wrong == 0, "eight threads, 32000 calls, a third of them with an error");
    g_tracing = true;
}

static void speed() {
    int (*volatile quick)(int) = game_quick;
    LARGE_INTEGER f, a, b;
    QueryPerformanceFrequency(&f);
    double best = 1e9;
    for (int k = 0; k < 20; k++) {
        QueryPerformanceCounter(&a);
        for (int i = 0; i < 200000; i++) quick(i);
        QueryPerformanceCounter(&b);
        double ns = (b.QuadPart - a.QuadPart) * 1e9 / f.QuadPart / 200000;
        if (ns < best) best = ns;
    }
    printf("     a hooked call that does nothing takes %.1f ns\n", best);
}

static DWORD crash() {
    int (*volatile bad)(int *) = game_crash;
    __try { bad(NULL); return 0; } __except (EXCEPTION_EXECUTE_HANDLER) { return GetExceptionCode(); }
}

// Code that can't be made writable, so that no hook on it can go live: a view that was mapped without that right.
static void *stuck() {
    HANDLE h = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_EXECUTE_READWRITE, 0, 4096, NULL);
    unsigned char *w = (unsigned char *)MapViewOfFile(h, FILE_MAP_WRITE, 0, 0, 0);
    if (!w) return NULL;
    memcpy(w, "\x89\xC8\x01\xC8\x01\xC8\xC3\x90\x90\x90\x90\x90\x90\x90\x90\x90", 16); // int f(int x) { return x + x + x; }
    UnmapViewOfFile(w);
    return MapViewOfFile(h, FILE_MAP_READ | FILE_MAP_EXECUTE, 0, 0, 0);
}

// The game's own Int32.Parse with a text that is no number, and its garbage collector while the error waits.
static void real(const char *dir, HMODULE hooks) {
    std::string d = dir;
    HMODULE m = LoadLibraryExA((d + "\\GameAssembly.dll").c_str(), NULL, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!m) { is(false, "GameAssembly.dll loads"); return; }
#define IL2CPP(result, name, ...) auto name = (result (*)(__VA_ARGS__))GetProcAddress(m, "il2cpp_" #name)
    IL2CPP(void, set_data_dir, const char *);
    IL2CPP(int, init, const char *);
    IL2CPP(void *, get_corlib);
    IL2CPP(void *, class_from_name, void *, const char *, const char *);
    IL2CPP(void **, class_get_method_from_name, void *, const char *, int);
    IL2CPP(void *, string_new, const char *);
    IL2CPP(void *, runtime_invoke, void *, void *, void **, void **);
    IL2CPP(void *, object_get_class, void *);
    IL2CPP(const char *, class_get_name, void *);
    IL2CPP(int *, object_unbox, void *);
    set_data_dir((d + "\\Quadrillion_Carrots_Data\\il2cpp_data").c_str());
    init("hookcheck");
    void **parse = class_get_method_from_name(class_from_name(get_corlib(), "System", "Int32"), "Parse", 1);
    if (!parse) { is(false, "Int32.Parse is there"); return; }
    is(((int (*)(void *, void *, void *))GetProcAddress(hooks, "hook_real"))(*parse, (void *)string_new, (void *)GetProcAddress(m, "il2cpp_gc_collect")) == 0, "a hook on the game's Int32.Parse");
    void *error = NULL, *arg = string_new("123"), *n = runtime_invoke(parse, NULL, &arg, &error);
    is(n && !error && *object_unbox(n) == 123, "it still works");
    int wrong = 0;
    for (int i = 0; i < 50; i++) {
        arg = string_new("carrot");
        error = NULL;
        n = runtime_invoke(parse, NULL, &arg, &error);
        if (n || !error || strcmp(class_get_name(object_get_class(error)), "FormatException")) wrong++;
    }
    is(!wrong, "its FormatException reaches the game 50 times, though the garbage collector came by each time");
}

int main(int argc, char **argv) {
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    if (argc < 3) return 2;
    void *api[8];
    HMODULE loader = LoadLibraryA(argv[1]), hooks = LoadLibraryA(argv[2]);
    if (!loader || !hooks) { printf("FAIL loading: %lu\n", GetLastError()); return 2; }
    ((void (*)(void *))GetProcAddress(loader, "qc_api_test"))(api);
    if (((int (*)(void *, HMODULE, void *))GetProcAddress(hooks, "hook_all"))(api, GetModuleHandleA(NULL), (void *)trace)) return 2;
    results();
    errors((int (*)())GetProcAddress(hooks, "collections"));
    threads();
    speed();
    if (argc > 3) real(argv[3], hooks);
    void *code = stuck();
    is(code && !((int (*)(void *, void *))GetProcAddress(hooks, "hook_steps"))(code, (void *)is), "the steps in which hooks go live");
    is(crash() == EXCEPTION_ACCESS_VIOLATION && traced(""), "a crash is not swallowed: it stays the crash it was");
    printf(g_bad ? "RESULT: %d FAILED\n" : "RESULT: PASS\n", g_bad);
    fflush(stdout);
    TerminateProcess(GetCurrentProcess(), g_bad ? 1 : 0); // after a crash inside a hook nothing is left to clean up
}
