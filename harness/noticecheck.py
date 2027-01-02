"""The message that the mod didn't start: when it comes, and when not. On a desktop of its own and without its sound, so the
player doesn't notice. No game needed, but build/version.dll and build/qcmp/qcmp.dll.

    python harness/noticecheck.py [folder for the pictures]

A Python process stands in for the game. It loads version.dll from a scratch folder, and that loads the real qcmp.dll. Its
GameAssembly.dll has the functions that the mod looks for, but no classes: that is where the start fails.
"""
import ctypes as C
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

import qc
import setupshot
from setupshot import CODES, Setup, k, u

for f in (u.FindWindowW, u.CreateWindowExW, u.GetActiveWindow, k.CreateFileW):
    f.restype = C.c_void_p
u.SetForegroundWindow.argtypes = u.IsWindowVisible.argtypes = [C.c_void_p]
k.CloseHandle.argtypes = [C.c_void_p]
k.CreateFileW.argtypes = [C.c_wchar_p, C.c_uint, C.c_uint, C.c_void_p, C.c_uint, C.c_uint, C.c_void_p]

LANG = qc.ROOT / "src" / "qcmp" / "lang"
DIDNT, HALF, UPDATED = "The multiplayer mod didn't start. ", "The multiplayer mod didn't start properly", "Quadrillion Carrots was updated"


# ---------------------------------------------------------------- the game's side

def game(folder: Path, what: str) -> None:
    """what: "" = as the game does it, "old" = with a version.dll from long ago, "stuck" = no hook can be turned off,
    "full" = the game goes into exclusive full screen, "yes" = programs that should start are only written down."""
    def say(text):
        with open(folder / "said.txt", "a") as f:
            f.write(text + "\n")
    say(f"pid {os.getpid()}")
    for dll, name in (("user32", "MessageBeep"), ("win32u", "NtUserMessageBeep")):  # do nothing, return 1
        beep = C.cast(getattr(C.WinDLL(dll), name), C.c_void_p)
        k.VirtualProtect(beep, 6, 0x40, C.byref(C.c_ulong()))
        C.memmove(beep, b"\xb8\x01\0\0\0\xc3", 6)
    loader = C.WinDLL(str(folder / "version.dll"))
    dll = folder / "GameAssembly.dll"
    code = C.WinDLL(str(dll)) if dll.exists() else None
    if what in ("old", "stuck"):
        api, no = (C.c_void_p * 8)(), C.CFUNCTYPE(C.c_int, C.c_void_p)(lambda _: 9)
        loader.qc_api_test(api)
        if what == "old":
            api[0] = 1
        else:
            api[3] = C.cast(no, C.c_void_p).value
        say(f"init {C.WinDLL(str(folder / 'QCMP' / 'qcmp.dll')).qcmp_init(api, C.c_wchar_p(str(folder / 'QCMP')))}")
    else:
        threading.Thread(target=lambda: say(f"loader {loader.boot_thread(None)}"), daemon=True).start()
    if what == "yes":  # nothing may really start
        kind = C.WINFUNCTYPE(C.c_int, C.c_wchar_p, C.c_wchar_p, *[C.c_void_p] * 2, C.c_int, C.c_uint, *[C.c_void_p] * 4)
        keep = kind(lambda app, line, *_: say(f"starts {line or app}") or 0)
        at = C.cast(k.CreateProcessW, C.c_void_p)
        k.VirtualProtect(at, 12, 0x40, C.byref(C.c_ulong()))
        C.memmove(at, b"\x48\xb8" + struct.pack("<Q", C.cast(keep, C.c_void_p).value) + b"\xff\xe0", 12)
    while code:
        if any("hooked il2cpp_runtime_invoke" in p.read_text() for p in (folder / "QCMP" / "logs").glob("*.log")):
            start = time.time()
            say(f"invoke {code.il2cpp_runtime_invoke(None, None, None, None)} {time.time() - start:.1f}")
            break
        time.sleep(0.05)
    if what == "full":
        box = Setup.wait(lambda: u.FindWindowW("#32770", None), "the box")
        window = u.CreateWindowExW(8, "Static", "the game", 0x90000000, 0, 0, 800, 600, None, None, None, None)
        u.SetForegroundWindow(window)
        for _ in range(40):  # again if the message came in front meanwhile: when it opens, and then once a second
            u.SetWindowPos(C.c_void_p(window), C.c_void_p(-1), 0, 0, 0, 0, 0x13)
            if covered := above(window, box):
                break
            time.sleep(0.05)
        say(f"covered {covered}")
        time.sleep(2.5)
        say(f"active {u.GetActiveWindow() == window}")
    time.sleep(60)


def above(a: int, b: int) -> bool:
    w = None
    while w := u.FindWindowExW(None, w, None, None):
        if w in (a, b):
            return w == a
    return False


# ---------------------------------------------------------------- the check's side

class Game:
    def __init__(self, scratch: Path, what: str = "", assembly: bytes | None = None, mod: bytes | None = None, folder: bool = True, locked: bool = False, setup: bool = False, ini: str = "", **env):
        self.dir = Path(tempfile.mkdtemp(dir=scratch))
        shutil.copy2(qc.BUILD / "version.dll", self.dir)
        if folder:
            (self.dir / "QCMP").mkdir()
        if mod:
            (self.dir / "QCMP" / "qcmp.dll").write_bytes(mod)
        self.lock = k.CreateFileW(str(self.dir / "QCMP" / "qcmp.ini"), 0x40000000, 0, None, 1, 0, None) if locked else None
        if ini:
            (self.dir / "QCMP" / "qcmp.ini").write_text(ini)
        if setup:
            (self.dir / "QCMP" / "QCMP-Setup.exe").write_bytes(b"")
        if assembly:
            (self.dir / "GameAssembly.dll").write_bytes(assembly)
        for name in [n for n in os.environ if n.startswith("QCMP_")]:
            del os.environ[name]
        os.environ.update({"QCMP_" + n: v for n, v in {"LANG": "en", **env}.items()})
        setupshot.start([sys.executable, __file__, "--game", str(self.dir), what], "qcnotice", 0x08000000)
        self.pid = int(self.said("pid"))  # not the one it was started with: the python.exe of a venv starts another one
        self.process = k.OpenProcess(0x100001, False, self.pid)

    def boxes(self) -> list:
        return [w for w in setupshot.windows(self.pid, "#32770") if u.IsWindowVisible(w)]

    def text(self) -> str:
        """What the box says, as soon as there is one."""
        self.box = Setup.wait(lambda: next(iter(self.boxes()), None), "the box")
        return setupshot.text_of(self.box, 0xFFFF)

    def once(self) -> bool:
        time.sleep(1.5)
        return len(self.boxes()) == 1

    def said(self, start: str) -> str:
        """What the game's side says about something, as soon as it does."""
        file = self.dir / "said.txt"
        return Setup.wait(lambda: next((s[len(start):].strip() for s in file.read_text().splitlines() if s.startswith(start)), "") if file.exists() else "", start)

    def log(self) -> Path:
        return next((self.dir / "QCMP" / "logs").glob("*.log"))

    def running(self) -> bool:
        return k.WaitForSingleObject(self.process, 0) != 0

    def __enter__(self):
        return self

    def __exit__(self, *_):
        k.TerminateProcess(self.process, 0)
        k.WaitForSingleObject(self.process, 8000)
        if self.lock:
            k.CloseHandle(self.lock)


def assembly(out: Path) -> bytes:
    """A GameAssembly.dll that has what Il2Cpp.TryBind wants."""
    code = (qc.ROOT / "src" / "qcmp" / "Il2Cpp.cs").read_text(encoding="utf-8")
    names = set(re.findall(r'Proc\("(\w+)"\)', code[code.index("bool TryBind"):code.index("return true;")]))
    special = {"il2cpp_runtime_invoke": "(void) { return (void *)42; }", "il2cpp_domain_get_assemblies": "(void *d, size_t *n) { *n = 0; return 0; }"}
    out.mkdir(parents=True, exist_ok=True)
    (out / "GameAssembly.c").write_text("#include <stddef.h>\n" + "".join(
        f"__declspec(dllexport) void *{n}{special.get(n, '(void) { return 0; }')}\n" for n in sorted(names)))
    (out / "build.cmd").write_text(f"""@echo off
for /f "usebackq delims=" %%i in (`"{qc.VS_INSTALLER}\\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do call "%%i\\VC\\Auxiliary\\Build\\vcvars64.bat" >nul
cl /nologo /O2 /MT /LD GameAssembly.c
""")
    env = dict(os.environ, PATH=os.environ["PATH"] + os.pathsep + qc.VS_INSTALLER)
    subprocess.run(["cmd", "/c", str(out / "build.cmd")], cwd=out, env=env, check=True, stdout=subprocess.DEVNULL)
    return (out / "GameAssembly.dll").read_bytes()


def main(pictures: Path | None) -> int:
    setupshot.enter_desktop("qcnotice")
    bad = 0
    if pictures:
        pictures.mkdir(parents=True, exist_ok=True)

    def check(ok, what):
        nonlocal bad
        bad += not ok
        print("ok  " if ok else "FAIL", what, flush=True)

    def picture(g, name):
        if pictures:
            setupshot.picture(g.box, pictures / f"{name}.png")

    known = {c: {} if c == "en" else json.loads((LANG / f"{c}.json").read_text(encoding="utf-8")) for c in CODES}
    english = next(t for t in known["de"] if t.startswith(DIDNT))
    mod = (qc.BUILD / "qcmp" / "qcmp.dll").read_bytes()
    other = assembly(qc.BUILD / "noticecheck")  # of another build of the game: it has another time in its header
    at = struct.unpack_from("<I", other, 0x3C)[0] + 8
    stamp = int(qc.game_stamp(), 16)
    right = other[:at] + struct.pack("<I", stamp) + other[at + 4:]

    scratch = Path(tempfile.mkdtemp(prefix="qcmp-notice-"))
    try:
        # ---- version.dll can't start qcmp.dll
        for c in CODES:
            with Game(scratch, LANG=c) as g:
                text = g.text()
                check(text == known[c].get(english, english).replace("{0}", str(g.dir / "QCMP" / "boot.log")), f"no qcmp.dll: told in {c}")
                picture(g, f"loader-{c}")
                if c == "en":
                    check("LoadLibrary(qcmp.dll) failed: 126" in (g.dir / "QCMP" / "boot.log").read_text() and g.once(), "once, and the log says why")
                    u.PostMessageW(g.box, 0x10, 0, 0)
                    check(g.said("loader") == "1" and g.running(), "closed: the game goes on")
        own = setupshot.windows_language()
        with Game(scratch, LANG="") as g:
            check(g.text().startswith(known.get(own, {}).get(english, english)[:30]), f"in the language of this Windows, {own}")
        with Game(scratch, mod=b"MZ damaged") as g:
            check(g.text().startswith(DIDNT) and g.once(), "a damaged qcmp.dll: told once, not by Windows as well")
        with Game(scratch, mod=(Path(os.environ["SystemRoot"]) / "System32" / "version.dll").read_bytes()) as g:
            check(g.text().startswith(DIDNT) and "export missing" in (g.dir / "QCMP" / "boot.log").read_text(), "another DLL with its name")
        for what, kw in (("save_dir", {"SAVE_DIR": str(scratch)}), ("role = off", {"ROLE": "off"}), ("QCMP_DISABLE", {"DISABLE": "1"}), ("the QCMP folder deleted", {"folder": False})):
            with Game(scratch, **kw) as g:
                check(g.said("loader") in "01" and not g.boxes(), f"{what}: no message")  # a box would hold up the loader

        # ---- qcmp.dll can't start
        with Game(scratch, "full", right, mod) as g:
            text = g.text()
            result, seconds = g.said("invoke").split()
            log = g.log().read_text(encoding="utf-8")
            check(text.startswith(DIDNT) and text.endswith("\n" + str(g.log())), "the start fails in the game: told, with the right log")
            check("boot failed" in log and "the game runs without the mod" in log, "the log says why")
            check(result == "42" and float(seconds) < 2, f"the game goes on while the message is there ({seconds} s)")
            picture(g, "mod-en")
            check(g.said("covered") == "True", "the game covers the message in exclusive full screen")
            check(g.said("active") == "True" and len(g.boxes()) == 1 and above(g.box, u.FindWindowExW(None, None, "Static", "the game")),
                  "then the message is in front again, and the game still has the keyboard")
        with Game(scratch, "stuck", right, mod) as g:
            check(g.text().startswith(HALF) and g.once(), "its hooks can't be turned off: no word of normal saves")
            picture(g, "stuck-en")
        told = lambda c, start: next(v if c != "en" else t for t, v in known["de" if c == "en" else c].items() if t.startswith(start))
        with Game(scratch, "", other, mod, LANG="de") as g:
            check(g.text() == told("de", UPDATED) + "\n\n" + told("de", "You get it with").replace("{0}", "github.com/" + qc.repository()) and g.once(),
                  "another build of the game: only told that, and where there is a newer version")
            picture(g, "updated-by-hand-de")
        with Game(scratch, "", other, mod, ini="role = off\nname = Player\n# role: off | host | client\nhost = 10.1.2.3\n") as g:
            check(g.text().startswith(UPDATED), "a qcmp.ini from before Steam multiplayer: its role = off was nobody's choice, so this is told")
            now = (g.dir / "QCMP" / "qcmp.ini").read_text()
            check("\nrole = steam\n" in now and "\nhost = 10.1.2.3\n" in now and "\nupdate_check = 1\n" in now and len(list((g.dir / "QCMP").glob("qcmp.ini.*.old"))) == 1, "the mod made a new one of it and kept the old")
            check("role=steam host=10.1.2.3" in g.log().read_text(encoding="utf-8"), "and goes by it at once")
        with Game(scratch, "", other, mod, ini="role = steam\nport = 4321\n", ROLE="off") as g:
            g.said("loader")
            now = (g.dir / "QCMP" / "qcmp.ini").read_text()
            check(now.startswith("role = steam\nport = 4321\n\n# New since") and "emote_button = dpad_up" in now and "\nport = 1234" not in now, "a qcmp.ini of an older version gets the settings that are new")
        for answer, c in ((6, "de"), (7, "en")):  # Yes, No
            with Game(scratch, "yes", other, mod, setup=True, LANG=c) as g:
                check(g.text() == told(c, UPDATED) + "\n\n" + told(c, "Look for a newer version") and g.once(), "the same with the setup beside the mod: asked whether to look")
                picture(g, f"updated-{c}")
                u.SendMessageW(g.box, 0x111, answer, 0)
                if answer == 6:
                    started = g.said("starts")
                    check(started.lower().endswith(f'explorer.exe" "{g.dir}\\qcmp\\qcmp-setup.exe"'.lower()), f"yes: {started}")
                else:
                    time.sleep(1)
                    check(not g.boxes() and "starts" not in (g.dir / "said.txt").read_text() and g.running(), "no: nothing starts")
                check("hooked" not in g.log().read_text(encoding="utf-8"), "and no hook is made in it")
        with Game(scratch, "", (Path(os.environ["SystemRoot"]) / "System32" / "version.dll").read_bytes(), mod) as g:
            check(g.text().startswith(DIDNT) and g.once() and "export missing" in g.log().read_text(encoding="utf-8"), "a function of the game is missing: told")
        with Game(scratch, "old", None, mod) as g:
            check(g.text().startswith(DIDNT) and g.said("init") == "1" and "older than qcmp.dll" in g.log().read_text(encoding="utf-8"), "an old version.dll: told")
        with Game(scratch, "old", None, mod, ROLE="client") as g:
            check(g.text().startswith(DIDNT), "the same with role = client, which had its saves guarded")
        with Game(scratch, "old", None, mod, locked=True) as g:
            check(g.text().startswith(DIDNT) and "qcmp.ini" in g.log().read_text(encoding="utf-8"), "another program has the settings: told, and the log has it")
        with Game(scratch, "old", None, mod, locked=True, SAVE_DIR=str(scratch / "saves")) as g:
            check(g.said("init") == "1" and not g.boxes(), "the same with save_dir set: no message")
        with Game(scratch, "", right, mod, ROLE="client") as g:
            check(g.text().startswith(DIDNT) and "save guard: no writes" in (log := g.log().read_text(encoding="utf-8")) and "save guard: off" in log, "role = client: its own saves are let go first")
        for what, asm in (("the start fails", right), ("another build", other)):
            for quiet in ({"SAVE_DIR": str(scratch / "saves")}, {"ROLE": "off"}):
                with Game(scratch, "", asm, mod, **quiet) as g:
                    g.said("loader")
                    Setup.wait(lambda: re.search("boot failed|another build", g.log().read_text(encoding="utf-8")), "the end of the start")
                    time.sleep(1)
                    check(not g.boxes(), f"{what}, {' '.join(quiet).lower()} set: no message")
    finally:
        shutil.rmtree(scratch, ignore_errors=True)
    print("PASS" if not bad else f"{bad} FAILED")
    return bad


if __name__ == "__main__":
    if sys.argv[1:2] == ["--game"]:
        game(Path(sys.argv[2]), sys.argv[3])
    else:
        sys.exit(main(Path(sys.argv[1]) if len(sys.argv) > 1 else None))
