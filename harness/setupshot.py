"""The setup's window, driven and photographed on a desktop of its own: nothing shows up on the player's screen.

    python harness/setupshot.py <folder for the pictures>
"""
import ctypes as C
import ctypes.wintypes as W
import hashlib
import http.server
import io
import json
import os
import struct
import subprocess
import sys
import tempfile
import threading
import time
import zipfile
from pathlib import Path

from PIL import Image

import qc

u, g, k = C.WinDLL("user32", use_last_error=True), C.WinDLL("gdi32"), C.WinDLL("kernel32", use_last_error=True)
for f, r, a in ((u.CreateDesktopW, W.HANDLE, [W.LPCWSTR, C.c_void_p, C.c_void_p, W.DWORD, W.DWORD, C.c_void_p]), (u.SetThreadDesktop, W.BOOL, [W.HANDLE]),
                (u.GetDlgItem, W.HWND, [W.HWND, C.c_int]), (u.FindWindowExW, W.HWND, [W.HWND, W.HWND, W.LPCWSTR, W.LPCWSTR]), (u.PrintWindow, W.BOOL, [W.HWND, W.HDC, W.UINT]),
                (u.GetWindowThreadProcessId, W.DWORD, [W.HWND, C.POINTER(W.DWORD)]), (u.SendMessageW, C.c_ssize_t, [W.HWND, W.UINT, C.c_size_t, C.c_void_p]),
                (u.PostMessageW, W.BOOL, [W.HWND, W.UINT, C.c_size_t, C.c_ssize_t]), (u.IsWindowEnabled, W.BOOL, [W.HWND]), (u.GetClientRect, W.BOOL, [W.HWND, C.POINTER(W.RECT)]),
                (g.CreateCompatibleDC, W.HDC, [W.HDC]), (g.CreateDIBSection, W.HANDLE, [W.HDC, C.c_void_p, W.UINT, C.POINTER(C.c_void_p), W.HANDLE, W.DWORD]),
                (g.SelectObject, W.HANDLE, [W.HDC, W.HANDLE])):
    f.restype, f.argtypes = r, a
PRIMARY, REMOVE, CHANGE, STATUS, INSTALLED, LATEST, SUPPORT, SOURCE, LANGUAGE, UNOFFICIAL, LANGUAGES = 100, 101, 102, 110, 112, 117, 120, 121, 122, 123, 200
CODES = "en fr de es it pt pl tr ru uk ja ko zh".split()  # as in Window.cs


class Startup(C.Structure):
    _fields_ = [("cb", W.DWORD), ("r", W.LPWSTR), ("desktop", W.LPWSTR), ("title", W.LPWSTR), ("n", W.DWORD * 8), ("w", W.WORD * 2), ("r2", C.c_void_p), ("h", W.HANDLE * 3)]


class Info(C.Structure):
    _fields_ = [("process", W.HANDLE), ("thread", W.HANDLE), ("pid", W.DWORD), ("tid", W.DWORD)]


def enter_desktop(name: str) -> None:
    """A desktop of its own, which nobody sees: what this thread does with windows happens there from now on."""
    desktop = u.CreateDesktopW(name, None, None, 0, 0x10000000, None)
    if not desktop or not u.SetThreadDesktop(desktop):
        raise C.WinError(C.get_last_error())


def start(cmd: list, desktop: str, flags: int = 0) -> Info:
    s, info = Startup(desktop=desktop), Info()
    s.cb = C.sizeof(s)
    if not k.CreateProcessW(None, C.create_unicode_buffer(subprocess.list2cmdline(cmd)), None, None, False, flags, None, None, C.byref(s), C.byref(info)):
        raise C.WinError(C.get_last_error())
    return info


def windows(pid: int, kind: str) -> list:
    """The windows of this class that belong to the process."""
    found, w, of = [], None, W.DWORD()
    while w := u.FindWindowExW(None, w, kind, None):
        u.GetWindowThreadProcessId(w, C.byref(of))
        if of.value == pid:
            found.append(w)
    return found


def text_of(window: int, item: int) -> str:
    b = C.create_unicode_buffer(2048)
    u.SendMessageW(u.GetDlgItem(window, item), 0x0D, 2048, C.addressof(b))
    return b.value


def picture(window: int, path: Path) -> None:
    r = W.RECT()
    u.GetClientRect(window, C.byref(r))
    w, h, bits, head = r.right, r.bottom, C.c_void_p(), (C.c_int32 * 11)(40, r.right, -r.bottom, 1 | 32 << 16)
    dc = g.CreateCompatibleDC(None)
    g.SelectObject(dc, g.CreateDIBSection(None, head, 0, C.byref(bits), None, 0))
    u.PrintWindow(window, dc, 1)
    Image.frombuffer("RGB", (w, h), C.string_at(bits, w * h * 4), "raw", "BGRX", 0, 1).save(path)


def windows_language() -> str:
    code = C.create_unicode_buffer(85)
    k.LCIDToLocaleName(k.GetUserDefaultUILanguage(), code, 85, 0)
    return code.value.split("-")[0]


class Setup:
    """One run of the setup; closes with the `with` block."""

    def __init__(self, *args: str, lang: str = "en"):
        os.environ["QCMP_LANG"] = lang
        self.info = start([str(qc.SETUP), *args], "qcsetup")
        self.window = self.wait(lambda: windows(self.info.pid, "QcmpSetup"), "its window")[0]

    @staticmethod
    def wait(what, name: str, timeout: float = 20):
        end = time.time() + timeout
        while time.time() < end:
            if r := what():
                return r
            time.sleep(0.05)
        raise TimeoutError(name)

    def text(self, item: int) -> str:
        return text_of(self.window, item)

    def enabled(self, item: int) -> bool:
        return bool(u.IsWindowEnabled(u.GetDlgItem(self.window, item)))

    def click(self, item: int) -> None:
        u.PostMessageW(self.window, 0x111, item, 0)  # as the button tells it; BM_CLICK wants an active window

    def picture(self, path: Path) -> None:
        picture(self.window, path)

    def __enter__(self):
        return self

    def __exit__(self, *_):
        u.PostMessageW(self.window, 0x10, 0, 0)
        if k.WaitForSingleObject(self.info.process, 8000):
            k.TerminateProcess(self.info.process, 9)
            raise TimeoutError("the setup didn't close")


def stamped(zip_: bytes, version: str) -> bytes:
    """The mod's zip as it would be if it were `version`: qcmp.dll says so in its properties. (Nobody loads it.)"""
    out, name = io.BytesIO(), "ProductVersion\0".encode("utf-16-le")
    with zipfile.ZipFile(io.BytesIO(zip_)) as old, zipfile.ZipFile(out, "w") as new:
        for e in old.namelist():
            data = bytearray(old.read(e))
            if e == "QCMP/qcmp.dll":
                at = data.index(name) + len(name)
                at += data[at:at + 4].startswith(b"\0\0") * 2  # the value starts at a multiple of 4
                value = (version + "\0").encode("utf-16-le")
                data[at:at + len(value)] = value
            new.writestr(e, bytes(data))
    return out.getvalue()


def unpack(zip_: bytes, version: str, game: Path) -> None:
    """As somebody does it by hand, without the setup."""
    with zipfile.ZipFile(io.BytesIO(stamped(zip_, version))) as z:
        z.extractall(game)


class GitHub:
    """A stand-in for the releases page: `version`, its zip, and what goes wrong with it; or only an `answer` (HTTP status, text)."""

    def __init__(self, version: str = "", zip_: bytes = b"", slow: float = 0, wrong: bool = False, answer: tuple[int, str] | None = None, setup: bytes = b"", page: str = ""):
        me = self
        self.fetched = False  # the setup
        zip_ = stamped(zip_, version) if zip_ else zip_

        class Handler(http.server.BaseHTTPRequestHandler):
            def log_message(self, *_):
                pass

            def do_GET(self):
                sha = hashlib.sha256(b"else" if wrong else zip_).hexdigest()
                body = zip_ if self.path == "/zip" else answer[1].encode() if answer else json.dumps({"tag_name": "v" + version, "body": page, "assets": [
                    {"name": "QCMP-mod.zip", "digest": "sha256:" + sha, "browser_download_url": me.url + "/zip"},
                    {"name": "QCMP-Setup.exe", "digest": "sha256:" + hashlib.sha256(setup).hexdigest(), "browser_download_url": me.url + "/setup"}]}).encode()
                if self.path == "/setup":
                    me.fetched, body = True, setup
                self.send_response(answer[0] if answer else 200)
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                step = max(1, len(body) // 20)
                try:
                    for i in range(0, len(body), step):
                        self.wfile.write(body[i:i + step])
                        if self.path == "/zip" and slow:
                            time.sleep(slow / 20)
                except OSError:
                    pass

        self.server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.url = f"http://127.0.0.1:{self.server.server_port}"
        threading.Thread(target=self.server.serve_forever, daemon=True).start()


NOWHERE = "http://127.0.0.1:9/"  # nothing listens there


def main(out: Path) -> int:
    out.mkdir(parents=True, exist_ok=True)
    enter_desktop("qcsetup")
    game = Path(tempfile.mkdtemp(prefix="qcmp-window-")) / "Quadrillion Carrots"
    game.mkdir()
    (game / "Quadrillion_Carrots.exe").write_bytes(b"")
    log = out / "setup-window.log"
    log.unlink(missing_ok=True)
    base = [f"/D={game}", "/noregistry", f"/log={log}"]
    mine, newer, bad = qc.mod_version(), "9.8.7", 0
    zip_ = qc.PACKAGE.read_bytes()
    dll = game / "QCMP" / "qcmp.dll"

    def check(ok, what):
        nonlocal bad
        bad += not ok
        print("ok  " if ok else "FAIL", what, flush=True)

    nice = Path(os.environ["PUBLIC"]) / "Quadrillion Carrots"  # for the README: nobody's name in it
    if not nice.exists():
        nice.mkdir()
        (nice / "Quadrillion_Carrots.exe").write_bytes(b"")
        with Setup(f"/D={nice}", "/noregistry", f"/releases={GitHub(mine, zip_).url}/latest") as s:
            s.wait(lambda: s.enabled(PRIMARY), "the main button")
            s.picture(out / "0-readme.png")
        (nice / "Quadrillion_Carrots.exe").unlink()
        nice.rmdir()

    ready = lambda s: s.wait(lambda: s.enabled(PRIMARY), "the main button")
    done = lambda s: s.wait(lambda: s.enabled(PRIMARY) and "Installing" not in s.text(STATUS) and "Downloading" not in s.text(STATUS) and s.text(STATUS), "the end")

    with Setup(*base, f"/releases={NOWHERE}") as s:
        ready(s)
        check(s.text(PRIMARY) == f"Install version {mine}" and not s.enabled(REMOVE), "without internet: offers the version it contains")
        s.picture(out / "1-install.png")
        s.click(PRIMARY)
        done(s)
        check(s.text(STATUS).startswith("Done!") and dll.exists(), "installs it")
        ini = game / "QCMP" / "qcmp.ini"
        check(ini.read_bytes() == (qc.ROOT / "dist" / "qcmp.ini").read_bytes(), "with its settings")
        ini.write_bytes(mine_ini := "role = off\nname = Möhre\n".encode())
        check(s.text(PRIMARY) == "Repair" and s.enabled(REMOVE), "then offers to repair or uninstall")
        s.picture(out / "2-installed.png")
        dll.write_bytes(b"broken")
        s.click(PRIMARY)
        s.wait(lambda: dll.stat().st_size > 1000 and s.enabled(PRIMARY), "the repair")
        check(ini.read_bytes() == mine_ini, "repairs a broken file, and leaves the player's settings alone")

    nothing = GitHub(answer=(404, '{"message": "Not Found"}'))
    for other, offer in (("0.9.9", "Update to"), (newer, "Install")):  # an older one, and one of another project that counts on its own
        unpack(zip_, other, game)
        with Setup(*base, f"/releases={nothing.url}/latest") as s:
            ready(s)
            check(s.text(INSTALLED) == f"Installed: {other}" and s.text(PRIMARY) == f"{offer} version {mine}", f"{other} unpacked by hand over it: offers {mine} again")
            check(s.text(LATEST) == f"Latest version: {mine}", "no release on GitHub yet: this setup's is the newest")
            s.picture(out / f"2-over-{other}.png")
            s.click(PRIMARY)
            done(s)
            check(s.text(PRIMARY) == "Repair" and s.text(INSTALLED) == f"Installed: {mine}", "and installs it")
            owner = qc.repository().split("/")[0]
            check(s.text(SOURCE) == ("GitHub" if owner == "ImRyuma" else f"GitHub: ImRyuma, fork by {owner}"), "says whose mod it is")

    hub = GitHub(mine, zip_)
    with Setup(*base, f"/releases={hub.url}/latest") as s:
        ready(s)
        check(s.text(PRIMARY) == "Repair", "the newest version already: nothing to update")

    hub = GitHub(newer, zip_, slow=2.5)
    with Setup(*base, f"/releases={hub.url}/latest", lang="fr") as s:
        ready(s)
        check(s.text(PRIMARY) == f"Mettre à jour vers la version {newer}", "finds a newer version on GitHub")
        s.picture(out / "3-update-fr.png")
        s.click(PRIMARY)
        time.sleep(1.5)
        s.picture(out / "4-downloading-fr.png")
        s.wait(lambda: s.enabled(PRIMARY), "the update")
        check(s.text(PRIMARY) == "Réparer" and newer in s.text(INSTALLED), "downloads and installs it")

    hub = GitHub("9.9.9", zip_, wrong=True)
    with Setup(*base, f"/releases={hub.url}/latest") as s:
        ready(s)
        s.click(PRIMARY)
        done(s)
        check("download failed" in s.text(STATUS) and newer in s.text(INSTALLED), "refuses a file that doesn't match its checksum")
        s.picture(out / "5-failed.png")

    # After an update of the game. Its GameAssembly.dll only has to say when it was made.
    stamp = int(qc.made_for()[-10:-2], 16)
    of = lambda build: (game / "GameAssembly.dll").write_bytes(b"MZ".ljust(0x3C, b"\0") + struct.pack("<I4sII", 0x40, b"PE\0\0", 0, build))
    made_for = lambda build: "What's new: a button of the game (the big one)\n\n" + qc.made_for(f"{build:08x}")
    newer_mod, for_newer, no_mod = "Check your internet connection", "Let Steam update the game first", "There is no version of the mod for your version of the game yet"
    for name, build, hub, said in (
            ("this build of the game", stamp, GitHub(mine, zip_, page=made_for(stamp)), ""),
            ("a newer one, without internet", stamp + 9, None, newer_mod),
            ("a newer one, and no newer version of the mod", stamp + 9, GitHub(mine, zip_, page=made_for(stamp)), no_mod),
            ("a newer one, and the newest version is for an older one too", stamp + 9, GitHub("10.0.0", zip_, page=made_for(stamp + 5)), no_mod),
            ("a newer one, and the newest version is for it", stamp + 9, GitHub("10.0.1", zip_, page=made_for(stamp + 9)), ""),
            ("a newer one, and the newest version doesn't say what it is for", stamp + 9, GitHub("10.0.2", zip_), ""),
            ("one that is too old for the newest version", stamp, GitHub("10.0.3", zip_, page=made_for(stamp + 9)), for_newer)):
        of(build)
        with Setup(*base, f"/releases={hub.url + '/latest' if hub else NOWHERE}") as s:
            ready(s)
            before = s.text(STATUS)
            s.click(PRIMARY)
            s.wait(lambda: s.text(STATUS) != before or said, "the start")
            done(s)
            after = s.text(STATUS)
            check(said in before and bool(before) == bool(said) and (said in after if said else after.startswith("Done!")), f"{name}: {before!r}, then {after[:40]!r}")
            if said:
                s.picture(out / f"8-{'internet' if said == newer_mod else 'older' if said == for_newer else 'none'}.png")
    (game / "GameAssembly.dll").unlink()

    for lang in ("ja", "de", "ru"):
        with Setup(*base, f"/releases={NOWHERE}", lang=lang) as s:
            ready(s)
            s.picture(out / f"6-{lang}.png")
    with Setup(*base, f"/releases={NOWHERE}", lang="") as s:  # in the language of this PC, then in the others by its list
        ready(s)
        own = windows_language()
        own = own if own in CODES else "en"
        known = {c: {} if c == "en" else json.loads((qc.ROOT / "src" / "qcmp" / "lang" / f"{c}.json").read_text(encoding="utf-8")) for c in CODES}
        said = lambda c: all(s.text(i) == known[c].get(t, t) for i, t in ((CHANGE, "Change"), (REMOVE, "Uninstall"), (SUPPORT, "Support the creators: get the game on Steam"),
                             (UNOFFICIAL, "Unofficial fan mod, not affiliated with the makers of Quadrillion Carrots.")))
        check(said(own), f"starts in this PC's language, {own}")
        names = set()
        for i, c in enumerate(CODES):
            s.click(LANGUAGES + i)
            s.wait(lambda: said(c), f"everything in {c}", 5)
            names.add(s.text(LANGUAGE))
            s.picture(out / f"7-{c}.png")
        check(len(names) == len(CODES) == len(list((qc.ROOT / "src" / "qcmp" / "lang").glob("*.json"))) + 1, "every language can be picked")
    print("PASS" if not bad else f"{bad} FAILED")
    return bad


if __name__ == "__main__":
    sys.exit(main(Path(sys.argv[1])))
