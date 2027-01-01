"""Quadrillion Carrots multiplayer mod: deploy + test harness.

Usage (from the repo root):
  python harness/qc.py build              # build proxy + mod + setup, or only the parts named: build proxy mod
  python harness/qc.py deploy             # copy mod into the game folder (backs up anything replaced)
  python harness/qc.py undeploy           # remove the mod, restore backups
  python harness/qc.py package            # build/QCMP-mod.zip for players (unzip into the game folder);
                                          # build/QCMP-Setup.exe (made by build) is the installer
  python harness/qc.py launch host|client [--ctrl PORT] [--tag NAME]
  python harness/qc.py ctl PORT '{"cmd":"state"}'
  python harness/qc.py kill               # kill all game instances
  python harness/qc.py shot OUT.png [--index N]
  python harness/qc.py test presence      # two instances, assert they see each other
  python harness/qc.py test NAME --deploy # deploy this checkout's build, then test (one global lock)
  python harness/qc.py suite              # build, deploy, run every test in one go (host and client launched once)
  python harness/qc.py suite --groups 2   # the same in less time: two groups of tests side by side, with four games (groups.py)
  python harness/qc.py suite --offline    # only the tests that need no game

Game runs are serialised across checkouts/worktrees by harness/.test.lock in the main checkout (see test_lock).
"""
from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import groups
import realsaves
import screenprefs

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(Path(__file__).resolve().parent))
GAME_DIR = Path(os.environ.get("QC_GAME_DIR", r"C:\Program Files (x86)\Steam\steamapps\common\Quadrillion Carrots"))
EXE = GAME_DIR / "Quadrillion_Carrots.exe"
APP_ID = "5152560"
BUILD = ROOT / "build"
RUNS = groups.MINE  # runs, or runs/group2
CTRL = 28001 + groups.SHIFT  # the control port of the first game, the others have the next ones
PORT = 1234 + groups.SHIFT  # the network port of role = host and client
IP_PORT = 23456 + groups.SHIFT  # and of games hosted by IP address in the tests: the player's own game may be using 1234
MANIFEST = GAME_DIR / "QCMP" / "deploy-manifest.json"


def _main_root() -> Path:
    """The main checkout (differs from ROOT inside a git worktree)."""
    try:
        common = subprocess.run(["git", "-C", str(ROOT), "rev-parse", "--path-format=absolute", "--git-common-dir"],
                                capture_output=True, text=True, check=True).stdout.strip()
        return Path(common).resolve().parent
    except (OSError, subprocess.CalledProcessError):
        return ROOT


MAIN_ROOT = _main_root()
DOTNET = ROOT / "tools" / "dotnet" / "dotnet.exe"
if not DOTNET.exists():  # git worktree: the SDK is untracked, use the main checkout's
    DOTNET = MAIN_ROOT / "tools" / "dotnet" / "dotnet.exe"
if not DOTNET.exists():  # no local SDK: the .NET 10 SDK on PATH
    DOTNET = Path(shutil.which("dotnet") or "dotnet")
VS_INSTALLER = r"C:\Program Files (x86)\Microsoft Visual Studio\Installer"


# ---------------------------------------------------------------- build / deploy

PARTS = ("proxy", "mod", "setup")


def build(parts: tuple | list = PARTS) -> None:
    env = dict(os.environ)
    env["PATH"] = env["PATH"] + os.pathsep + VS_INSTALLER
    if "proxy" in parts:
        subprocess.run(["cmd", "/c", str(ROOT / "src" / "proxy" / "build.cmd")], check=True, env=env)
    if "mod" in parts:
        subprocess.run([str(DOTNET), "publish", str(ROOT / "src" / "qcmp" / "qcmp.csproj"), "-c", "Release",
                        "-o", str(BUILD / "qcmp"), "--nologo", "-v", "q"], check=True, env=env)
    if "setup" in parts:
        mod_zip()  # the setup embeds it, so the setup comes last
        subprocess.run([str(DOTNET), "publish", str(ROOT / "src" / "installer" / "installer.csproj"), "-c", "Release",
                        "-o", str(BUILD / "installer"), "--nologo", "-v", "q"], check=True, env=env)
        shutil.copy2(BUILD / "installer" / "QCMP-Setup.exe", SETUP)
    print(f"build ok (mod {mod_version()}, {SETUP if 'setup' in parts else ' '.join(parts)})")


def mod_version() -> str:
    """The release version, from the VERSION file (the builds read the same file)."""
    return (ROOT / "VERSION").read_text(encoding="utf-8").strip()


def repository() -> str:
    """OWNER/NAME on GitHub, from the REPOSITORY file: whose build this is, and where its setup looks for newer versions."""
    name = (ROOT / "REPOSITORY").read_text(encoding="utf-8").strip()
    if not re.fullmatch(r"[A-Za-z0-9-]+/[\w.-]+", name, re.ASCII):
        raise ValueError(f"REPOSITORY should be one line, OWNER/NAME on GitHub: {name!r}")
    return name


def deploy() -> None:
    refuse_if_playing()
    if game_pids():
        kill_all()
        time.sleep(2)
    qdir = GAME_DIR / "QCMP"
    qdir.mkdir(exist_ok=True)
    manifest = json.loads(MANIFEST.read_text()) if MANIFEST.exists() else {"created": [], "backups": {}}
    setup_manifest = qdir / INSTALL_MANIFEST  # installed with QCMP-Setup.exe: those files are ours too
    installed = json.loads(setup_manifest.read_text()) if setup_manifest.exists() else {"created": []}
    manifest["created"] += [r for r in installed["created"] if r not in manifest["created"]]

    def place(src: Path, dst: Path) -> None:
        rel = str(dst.relative_to(GAME_DIR))
        if dst.exists() and rel not in manifest["created"] and rel not in manifest["backups"]:
            bak = dst.with_name(dst.name + ".qcmp-backup")
            shutil.copy2(dst, bak)
            manifest["backups"][rel] = str(bak.relative_to(GAME_DIR))
            print(f"backed up {rel}")
        elif not dst.exists() and rel not in manifest["created"]:
            manifest["created"].append(rel)
        shutil.copy2(src, dst)
        print(f"deployed {rel}")

    place(BUILD / "version.dll", GAME_DIR / "version.dll")
    place(BUILD / "qcmp" / "qcmp.dll", qdir / "qcmp.dll")
    appid = GAME_DIR / "steam_appid.txt"
    if not appid.exists():
        appid.write_text(APP_ID)
        manifest["created"].append("steam_appid.txt")
        print("created steam_appid.txt (lets the exe start without relaunching through Steam)")
    ini = qdir / "qcmp.ini"
    template = (ROOT / "dist" / "qcmp.ini").read_text()
    if not ini.exists():
        shutil.copy2(ROOT / "dist" / "qcmp.ini", ini)
        manifest["created"].append(str(ini.relative_to(GAME_DIR)))
    else:
        old = ini.read_text()
        new = upgrade_ini(old, template)
        if new != old:
            shutil.copy2(ini, ini.with_name("qcmp.ini.old"))
            if "QCMP\\qcmp.ini.old" not in manifest["created"]:
                manifest["created"].append("QCMP\\qcmp.ini.old")
            ini.write_text(new)
            print("upgraded QCMP/qcmp.ini to the current settings file (Steam multiplayer on; old one in qcmp.ini.old)")
    MANIFEST.write_text(json.dumps(manifest, indent=2))


INI_KEYS = ("role", "host", "port", "name", "control_port", "join", "save_dir")


def parse_ini(text: str) -> dict:
    values = {}
    for raw in text.splitlines():
        line = raw.strip()
        if not line or line[0] in "#;[" or "=" not in line:
            continue
        k, v = line.split("=", 1)
        values[k.strip().lower()] = v.strip()
    return values


def upgrade_ini(old: str, template: str) -> str:
    """Settings files written before Steam multiplayer (header "# role: off | host | client") defaulted to
    role = off and name = Player, which hide the Multiplayer panel and the Steam name. Rewrite them from the
    current template, keeping what the player chose (UDP host/client, address, port, name, ...)."""
    if "# role: off | host | client" not in old:
        return old  # current format: the player's own file, leave it alone
    keep = parse_ini(old)
    if keep.get("role", "off").lower() == "off":
        keep.pop("role", None)  # the old default, not a choice
    if keep.get("name") == "Player":
        keep.pop("name", None)
    out = []
    for line in template.splitlines():
        s = line.strip()
        key = s.lstrip("#").split("=", 1)[0].strip().lower() if "=" in s else ""
        if key in INI_KEYS and key in keep and (not s.startswith("#") or key == "save_dir"):
            line = f"{key} = {keep[key]}"
        out.append(line)
    return "\n".join(out) + "\n"


PACKAGE = BUILD / "QCMP-mod.zip"
SETUP = BUILD / "QCMP-Setup.exe"
INSTALL_MANIFEST = "install-manifest.json"  # written by QCMP-Setup.exe


def mod_zip() -> Path:
    """What the setup installs and downloads, and what players can install by hand: version.dll, QCMP\\qcmp.dll,
    QCMP\\qcmp.ini and INSTALL.txt."""
    import zipfile
    files = {"version.dll": BUILD / "version.dll", "QCMP/qcmp.dll": BUILD / "qcmp" / "qcmp.dll",
             "QCMP/qcmp.ini": ROOT / "dist" / "qcmp.ini", "QCMP-INSTALL.txt": ROOT / "dist" / "INSTALL.txt"}
    for src in files.values():
        if not src.exists():
            raise FileNotFoundError(f"{src} missing: run build first")
    with zipfile.ZipFile(PACKAGE, "w", zipfile.ZIP_DEFLATED) as z:
        for name, src in files.items():
            if name == "QCMP-INSTALL.txt":  # the version goes in its title, and a fork says that it is one
                text = src.read_text(encoding="utf-8").replace("(QCMP)\n=", f"(QCMP) {mod_version()}\n=", 1)
                home = f"https://github.com/{repository()}"
                if home not in text:
                    text = text.replace("Copyright (c) 2026 ImRyuma.\n", f"Copyright (c) 2026 ImRyuma.\nThis version is from a fork of it, under the same license: {home}\n", 1)
                z.writestr(name, text.replace("\n", "\r\n"))
            else:
                z.write(src, name)
        z.comment = f"QCMP {mod_version()}".encode()
    return PACKAGE


def package() -> Path:
    """The files of a release: the mod's zip (the setup looks for it by this name), the setup, and the setup in a zip."""
    import zipfile
    mod_zip()
    print(f"package: {PACKAGE} ({PACKAGE.stat().st_size // 1024} KB)")
    if SETUP.exists():
        print(f"setup:   {SETUP} ({SETUP.stat().st_size // 1024} KB, mod {mod_version()})")
        # The setup in a zip too: some browsers and chat apps won't download a bare .exe.
        setup_zip = BUILD / f"QCMP-Setup-{mod_version()}.zip"
        for old in BUILD.glob("QCMP-Setup-*.zip"):
            old.unlink()
        with zipfile.ZipFile(setup_zip, "w", zipfile.ZIP_DEFLATED) as z:
            z.write(SETUP, "QCMP-Setup.exe")
        print(f"setup zip: {setup_zip} ({setup_zip.stat().st_size // 1024} KB)")
    return PACKAGE


def undeploy() -> None:
    if not MANIFEST.exists():
        print("nothing deployed")
        return
    manifest = json.loads(MANIFEST.read_text())
    for rel in manifest["created"]:
        p = GAME_DIR / rel
        if p.exists():
            p.unlink()
            print(f"removed {rel}")
    for rel, bak in manifest["backups"].items():
        shutil.move(str(GAME_DIR / bak), str(GAME_DIR / rel))
        print(f"restored {rel}")
    MANIFEST.unlink()
    print("undeployed (QCMP/logs kept)")


# ---------------------------------------------------------------- instances

def launch(role: str, ctrl: int, tag: str, width: int = 960, height: int = 540, x: int | None = None,
           extra_env: dict | None = None) -> subprocess.Popen:
    run_dir = RUNS / tag
    run_dir.mkdir(parents=True, exist_ok=True)
    env = dict(os.environ)
    env.update({
        "QCMP_ROLE": role,
        "QCMP_CONTROL_PORT": str(ctrl),
        "QCMP_PORT": str(PORT),
        "QCMP_TAG": tag,
        "QCMP_NAME": tag,
        "QCMP_LANG": "en",  # the tests look for the English texts, whatever the game's language is
        "QCMP_SKIP_INTRO": "1",  # 20 s of every new game
        "QCMP_LOG_DIR": str(run_dir),
        "QCMP_WINDOW": f"{width}x{height}",
        "QCMP_SAVE_DIR": str(run_dir / "saves"),
        "SteamAppId": APP_ID,
        "SteamGameId": APP_ID,
    })
    if extra_env:
        env.update(extra_env)
    args = [str(EXE), "-screen-fullscreen", "0", "-screen-width", str(width), "-screen-height", str(height),
            "-logFile", str(run_dir / "unity.log")]
    if x is not None:
        args += ["-monitor", "1"]
    if not env.get("QCMP_SAVE_DIR"):
        sys.exit("a test game needs its own save_dir")
    groups.room_for_a_game()
    with groups.HANDS:  # its window comes to the front
        refuse_if_playing()
        realsaves.protect(RUNS / "real-save-backups", lambda: _close_games(both=True))  # not kill_all: tests.py replaces that
        with groups.GAMES:
            screenprefs.keep(SCREEN_PREFS)
            proc = subprocess.Popen(args, cwd=str(GAME_DIR), env=env)
            RUNS.mkdir(exist_ok=True)
            with open(LAUNCHED, "a") as f:
                f.write(f" {proc.pid}")
        CONTROLS[proc.pid] = ctrl
        print(f"launched {tag} pid={proc.pid} role={role} ctrl={ctrl}")
        if groups.GROUP:
            _window_is_up(proc)
    return proc


CONTROLS: dict[int, int] = {}  # the control ports of the games that this process started


def say_heard(pid: int) -> None:
    """Before a game of the suite is closed: which kinds of events and streams others sent it, for never_came."""
    port = CONTROLS.pop(pid, None)
    if port is None or os.environ.get("QC_SHARED") != "1":
        return
    try:
        ctl = Ctl(port, timeout=3).connect(0)
        r = ctl.call("heard")
        ctl.sock.close()
        print("HEARD " + json.dumps({k: r[k] for k in ("events", "streams")}), flush=True)
    except (OSError, ValueError, KeyError):
        pass  # it hangs or is gone already


CANT_COME = {"LooseKeyTaken"}  # this version of the game has no loose keys


def never_came(log: str) -> list[str]:
    """The events and streams that none of the run's games got from another: no test has tried them. harness/guardcheck knows them all."""
    heard = [json.loads(line) for line in re.findall(r"^HEARD (.*)", log, re.M)]
    table, out = (ROOT / "harness" / "guardcheck" / "Program.cs").read_text(encoding="utf-8"), []
    for what in ("events", "streams"):
        came = {int(kind) for h in heard for kind in h[what]}
        kinds = re.findall(r'new\((\d+), "([^"]+)"', table.split(f"Message[] {what} =", 1)[1].split("\n];", 1)[0])
        out += [f"{what[:-1]} {n} ({name})" for n, name in kinds if int(n) not in came and name not in CANT_COME]
    return out


def _window_is_up(proc) -> None:
    import winshot
    try:
        winshot.main_window(proc.pid, timeout=30)
    except TimeoutError:
        return  # whoever started it finds out why
    time.sleep(1)


def game_pids() -> list[int]:
    out = subprocess.run(["tasklist", "/FI", f"IMAGENAME eq {EXE.name}", "/FO", "CSV", "/NH"],
                         capture_output=True, text=True).stdout
    return [int(line.split(",")[1].strip('"')) for line in out.splitlines() if line.startswith('"')]


LAUNCHED = RUNS / "launched-pids.txt"
ALL_LAUNCHED = [runs / LAUNCHED.name for runs in groups.BOTH]
# One for all worktrees: another one would take the test windows' values for the player's.
SCREEN_PREFS = MAIN_ROOT / "runs" / "player-screen-prefs.json"


def _launched(files: list[Path]) -> set[int]:
    out = set()
    for file in files:
        try:
            out |= {int(x) for x in file.read_text().split()}
        except (OSError, ValueError):
            pass
    return out


def players_game() -> list[int]:
    """Copies of the game running that the tests didn't start: someone is playing."""
    with groups.GAMES:  # the other group may be starting one
        ours = _launched(ALL_LAUNCHED)
        return [p for p in game_pids() if p not in ours]


def refuse_if_playing() -> None:
    """Never close or overwrite a game someone is playing. QC_FORCE=1 overrides."""
    if os.environ.get("QC_FORCE") == "1":
        return
    if players_game():
        raise SystemExit("The game is running and the tests didn't start it (someone is playing): close it first, "
                         "or set QC_FORCE=1.")


def kill_all() -> None:
    """Closes only the copies the tests started (never a game someone is playing), and of two groups only this one's."""
    _close_games(both=not groups.GROUP)


def _close_games(both: bool) -> None:
    files = ALL_LAUNCHED if both else [LAUNCHED]
    with groups.GAMES:
        ours, tests, running = _launched(files), _launched(ALL_LAUNCHED), game_pids()
    for pid in running:
        if pid in ours or os.environ.get("QC_FORCE") == "1" and pid not in tests:
            say_heard(pid)
            subprocess.run(["taskkill", "/F", "/PID", str(pid)], capture_output=True)
    alive, end = set(game_pids()), time.time() + 10
    while ours & alive and time.time() < end:  # a closing game may still write its window's size
        time.sleep(0.3)
        alive = set(game_pids())
    with groups.GAMES:
        alive = set(game_pids())
        for file in files:
            if file.parent.exists():
                file.write_text(" ".join(str(p) for p in _launched([file]) & alive))
        if not alive:
            screenprefs.put_back(SCREEN_PREFS)


class Ctl:
    """Client for the mod's JSON control port."""

    def __init__(self, port: int, timeout: float = 10.0):
        self.port = port
        self.timeout = timeout
        self.sock: socket.socket | None = None
        self.buf = b""

    def connect(self, wait: float = 120.0) -> "Ctl":
        deadline = time.time() + wait
        while True:
            try:
                self.sock = socket.create_connection(("127.0.0.1", self.port), timeout=self.timeout)
                return self
            except OSError:
                if time.time() > deadline:
                    raise TimeoutError(f"control port {self.port} not up after {wait}s")
                time.sleep(0.5)

    def call(self, cmd: str, **kw) -> dict:
        assert self.sock
        kw["cmd"] = cmd
        self.sock.sendall((json.dumps(kw) + "\n").encode())
        while b"\n" not in self.buf:
            chunk = self.sock.recv(65536)
            if not chunk:
                raise ConnectionError("control connection closed")
            self.buf += chunk
        line, self.buf = self.buf.split(b"\n", 1)
        return json.loads(line)

    def wait_for(self, pred, what: str, timeout: float = 60.0, interval: float = 0.5) -> dict:
        deadline = time.time() + timeout
        last = None
        while time.time() < deadline:
            try:
                last = self.call("state")
                if last.get("ok") and pred(last):
                    return last
            except (ConnectionError, OSError):
                self.connect()
            time.sleep(interval)
        raise TimeoutError(f"[{self.port}] timed out waiting for {what}; last state: {json.dumps(last)}")


# ---------------------------------------------------------------- global test lock



def _pid_alive(pid: int) -> bool:
    out = subprocess.run(["tasklist", "/FI", f"PID eq {pid}", "/FO", "CSV", "/NH"], capture_output=True, text=True).stdout
    return f'"{pid}"' in out


def _keep_awake(on: bool) -> None:
    """With the screen off Windows gives the games 4 frames a second. Only input turns it on again."""
    if sys.platform == "win32":
        import ctypes
        ctypes.windll.kernel32.SetThreadExecutionState(0x80000000 | (3 if on else 0))  # ES_CONTINUOUS, _DISPLAY_ and _SYSTEM_REQUIRED
        if on:
            for dy in (1, -1):
                ctypes.windll.user32.mouse_event(1, 0, dy, 0, 0)  # MOUSEEVENTF_MOVE


class test_lock:
    """Only one thread/worktree may run the game at a time: exclusive-create harness/.test.lock in the main repo.

    Worktrees share the lock through QC_LOCK (or the default path of the main checkout via git's common dir).
    A lock left by a dead process is taken over."""

    def __init__(self, what: str = "test", poll: float = 5.0):
        self.what, self.poll = what, poll
        self.path = Path(os.environ.get("QC_LOCK", _common_lock_path()))

    def __enter__(self):
        if os.environ.get("QC_LOCK_HELD") == "1":
            return self  # a suite run started us and holds the lock
        waited = 0.0
        while True:
            try:
                fd = os.open(str(self.path), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                os.write(fd, json.dumps({"pid": os.getpid(), "what": self.what, "root": str(ROOT),
                                         "since": time.strftime("%H:%M:%S")}).encode())
                os.close(fd)
                _keep_awake(True)
                return self
            except FileExistsError:
                try:
                    info = json.loads(self.path.read_text() or "{}")
                except (OSError, ValueError):
                    info = {}
                pid = info.get("pid")
                if pid and not _pid_alive(int(pid)):
                    print(f"removing stale test lock of dead pid {pid}", flush=True)
                    try:
                        self.path.unlink()
                    except OSError:
                        pass
                    continue
                if waited == 0 or waited % 60 < self.poll:
                    print(f"waiting for test lock held by {info}", flush=True)
                time.sleep(self.poll)
                waited += self.poll

    def __exit__(self, *exc):
        if os.environ.get("QC_LOCK_HELD") == "1":
            return False
        _keep_awake(False)
        try:
            self.path.unlink()
        except OSError:
            pass
        return False


def _common_lock_path() -> str:
    """The lock lives in the main checkout's harness folder even when running from a git worktree."""
    return str(MAIN_ROOT / "harness" / ".test.lock")


# ---------------------------------------------------------------- whole suite

# One host and one client are launched once and every test in SHARED_TESTS runs on them, each from a fresh world
# (tests.py, QC_SHARED=1). OWN_LAUNCH_TESTS start the game with broken settings, so they launch their own copies
# afterwards; OFFLINE_TESTS need no game at all.
SHARED_TESTS = ["presence", "economy", "carrots", "carrotcheck", "tool", "join", "world", "popup", "interactables", "paytwice", "avatar", "inventory",
                "purchases", "flight", "boxes", "boxjoin", "boxonce", "robots", "robotcarry", "robotcollect", "propeller", "beacon",
                "elevator", "elevatorjoin", "hatch", "explosion", "blastpickup", "buysellpoint", "drops", "fieldsettle", "settlebig", "pause",
                "robotbox", "creatures", "creaturesfar", "expansion", "objectives", "boss", "bossloot", "chat", "tweaks", "emotes", "emotepad", "bigjoin", "pad", "reconnect"]  # reconnect stops the hosting: keep it last
OWN_LAUNCH_TESTS = ["trio", "safety", "ipjoin", "door", "menu", "looks", "toughness", "ownbody", "mods", "modemotes", "content", "worlds", "lever", "race", "handover", "robotrest", "alone", "soldonce", "takenonce", "lastpickup", "bossjoin", "copies", "update", "lang"]
OFFLINE_TESTS = ["install", "setup", "setupover", "setupgame"]
GAME_TESTS = SHARED_TESTS + OWN_LAUNCH_TESTS

# For two groups. These use what there is only once: real keys and mouse, the window in front, qcmp.ini, the mods folder or Steam.
# A new test that does belongs here. Most don't have to: pad.py plays with a controller.
ONLY_ONE = {"tool", "chat", "ipjoin", "door", "menu", "lang", "ownbody", "mods", "modemotes", "content", "steam", "pad"}
THREE_GAMES = {"trio", "lever", "looks"}  # with two more beside them the memory wouldn't do
SECOND_GROUP = {"robotrest"}  # of OWN_LAUNCH_TESTS, so that both groups take about as long


def in_groups(names: list[str]) -> tuple[list, list, list]:
    """Who takes which: the first group, the second, and what runs alone after both."""
    return groups.split(names, SHARED_TESTS, ONLY_ONE, SECOND_GROUP, THREE_GAMES | set(OFFLINE_TESTS))


def _run_tests(names: list[str] | None, log: Path, group: int = 0, saves_copy: Path | None = None) -> int:
    """These tests in one python process, which has the test lock from us. Everything goes to the log, what counts to the screen too."""
    env = dict(os.environ, QC_LOCK_HELD="1", QC_SHARED="1", PYTHONUNBUFFERED="1", QC_GROUP=str(group), QC_SAVES_COPY=str(saves_copy or ""))
    code = ("import sys, tests; sys.exit(0 if tests.test_all(names=" + repr(names) + ") else 1)")
    with open(log, "w", encoding="utf-8") as f:
        proc = subprocess.Popen([sys.executable, "-c", code], cwd=str(Path(__file__).parent), env=env,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8",
                                errors="replace")
        for line in proc.stdout:
            f.write(line)
            f.flush()
            if any(word in line for word in ("=====", "RESULT", "FAIL", "SKIPPED", "SUMMARY")):
                print(line.rstrip() + (f"   (group {group})" if group else "") + "\n", end="", flush=True)  # in one piece: the other group prints too
        return proc.wait()


def _in_groups(names: list[str], out: Path) -> int | None:
    """Two groups side by side, then the tests that want the PC for themselves. None: not now, or not worth it."""
    first, second, last = in_groups(names)
    why = groups.too_little_memory(4) if first and second else "nothing to do side by side"
    if why:
        print(f"one test after the other: {why}")
        return None
    print(f"group 1: {' '.join(first)}\ngroup 2: {' '.join(second)}\nafterwards: {' '.join(last) or '-'}", flush=True)
    copy = realsaves.make_copy(RUNS / "real-save-backups")  # one for all: a group that starts later mustn't take a damaged save for the real one
    logs = [out / f"console-{n}.log" for n in (1, 2, 3)]
    with ThreadPoolExecutor(2) as pool:
        codes = list(pool.map(lambda n: _run_tests((first, second)[n - 1], logs[n - 1], n, copy), (1, 2)))
    if last and not (copy / realsaves.CHANGED).exists():
        codes.append(_run_tests(last, logs[2], 0, copy))
    # One log of all, for whoever reads console.log: one part after the other, not by the clock.
    (out / "console.log").write_text("".join(p.read_text(encoding="utf-8") for p in logs if p.exists()), encoding="utf-8")
    return max(codes)


EXAMPLES = {"mods": ("hello", "HelloCarrots"), "modemotes": ("horn", "HornExample")}  # tests with a mod of examples/build.cmd


def _prepare(names: list[str]) -> None:
    """What these tests need besides the mod is built if it is missing or old. What can't be helped stops the run here, not after an hour."""
    import zipfile
    want = [BUILD / "version.dll", BUILD / "qcmp" / "qcmp.dll"]
    if setups := {"setup", "setupover", "setupgame"} & set(names):
        want += [SETUP, PACKAGE]
    if gone := [str(p.relative_to(ROOT)) for p in want if not p.exists()]:
        raise SystemExit(f"Not built yet: {', '.join(gone)}. python harness/qc.py build makes them.")
    if setups:
        with zipfile.ZipFile(PACKAGE) as z:
            if z.read("QCMP/qcmp.dll") != (BUILD / "qcmp" / "qcmp.dll").read_bytes():
                raise SystemExit(f"The setup is older than the mod, so {' '.join(sorted(setups))} would fail: python harness/qc.py build makes both.")
    mods = GAME_DIR / "QCMP" / "mods"
    if (own := {"mods", "modemotes", "content"} & set(names)) and mods.exists() and any(p.name not in (".cache", "data") for p in mods.iterdir()):
        raise SystemExit(f"{mods} isn't empty, and {' '.join(sorted(own))} don't touch your own mods: move them somewhere else meanwhile, or leave these tests out.")
    for test in [n for n in EXAMPLES if n in names]:
        folder, name = EXAMPLES[test]
        zip_, sources = BUILD / "examples" / f"{name}.zip", [ROOT / "examples" / "qcmod.h", *(ROOT / "examples" / folder).rglob("*")]
        if zip_.exists() and zip_.stat().st_mtime > max((p.stat().st_mtime for p in sources if p.exists()), default=0):
            continue
        if subprocess.run(["cmd", "/c", str(ROOT / "examples" / "build.cmd"), folder, name]).returncode:
            raise SystemExit(f"{zip_.name}, which the test {test} needs, can't be built: examples\\build.cmd {folder} {name}")


MANY = 5  # with more failed tests than this it isn't bad luck


def _once_more(names: list[str], out: Path, began: float) -> dict[str, str]:
    """Each of these failed tests again, by itself: {name: result}. What the run left in runs/ until now goes to first-attempt."""
    for p in [p for runs in groups.BOTH for p in runs.glob("*/*")]:
        if p.suffix in (".log", ".png") and p.stat().st_mtime > began and not p.is_relative_to(out):
            to = out / "first-attempt" / p.relative_to(RUNS)
            to.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(p, to)
    results = {}
    for name in names:
        print(f"once more: {name}", flush=True)
        log = out / f"again-{name}.log"
        rc = _run_tests([name], log)
        m = re.search(rf"RESULT {name} (\w+)", log.read_text(encoding="utf-8"))
        results[name] = m.group(1) if m else "FAIL"
        if rc not in (0, 1):  # the real saves changed: no more test games
            break
    kill_all()
    return results


def suite(names: list[str] | None, build_first: bool, two_groups: bool = False, again: bool = True) -> bool:
    """Build (optional), deploy once, then every test in one python process (or in two at a time): the game is launched once as
    host and once as client for all the shared tests. Writes runs/suite-*/console.log and summary.txt. With nothing but
    OFFLINE_TESTS the game's folder stays as it is. A test that failed runs once more at the end, and if it gets through then the
    summary says so, but the run has failed all the same."""
    began = time.time()
    out = RUNS / ("suite-" + time.strftime("%Y%m%d-%H%M%S"))
    out.mkdir(parents=True, exist_ok=True)
    in_game = not names or not set(names) <= set(OFFLINE_TESTS)
    if in_game:
        refuse_if_playing()
    with test_lock("suite"):
        if build_first:
            build()
        _prepare(names or GAME_TESTS + OFFLINE_TESTS)
        if in_game:
            deploy()
        log = out / "console.log"
        rc = _in_groups(names or GAME_TESTS + OFFLINE_TESTS, out) if two_groups and in_game else None
        if rc is None:
            rc = _run_tests(names or None, log)
        kill_all()
        for runs in groups.BOTH:
            for tag in ("host", "client"):
                for p in (p for p in (runs / tag).glob("qcmp*.log") if p.stat().st_mtime > began):
                    shutil.copy2(p, out / f"{'' if runs == RUNS else runs.name + '-'}{tag}-{p.name}")
        lines = [l.split("] ", 1)[-1].strip() for l in log.read_text(encoding="utf-8").splitlines() if "RESULT " in l]
        missing = [n for n in names or GAME_TESTS + OFFLINE_TESTS if not any(f"RESULT {n} " in l for l in lines)]
        failed = [n for n in names or GAME_TESTS + OFFLINE_TESTS if any(f"RESULT {n} FAIL " in l for l in lines)]
        # Not if a process ended before its time (rc 3: the real saves changed), or if someone plays by now.
        more = _once_more(failed, out, began) if again and rc == 1 and not missing and len(failed) <= MANY and not (in_game and players_game()) else {}
    passed = sum(" PASS " in l for l in lines)
    count = len(lines) + len(missing)
    lines += [f"AGAIN {n}: {'passed, but only at the second attempt' if r == 'PASS' else 'failed at the second attempt, too'}" for n, r in more.items()]
    if missing:  # the process that should have run them ended before
        lines.append(f"NOT RUN: {' '.join(missing)}")
    if set(GAME_TESTS) <= set(names or GAME_TESTS) and (quiet := never_came(log.read_text(encoding="utf-8"))):
        lines.append(f"NEVER CAME, so no test has tried them: {', '.join(quiet)}")
    skipped, parts = sum(" SKIP " in l for l in lines), sum(" PASS " in l and "(skipped: " in l for l in lines)
    notes = [f"{skipped} found nothing to test"] * bool(skipped) + [f"{parts} of them left something out"] * bool(parts)
    if lucky := [n for n, r in more.items() if r == "PASS"]:
        notes.append(f"{len(lucky)} only at the second attempt ({' '.join(lucky)})")
    summary = "\n".join(lines + ["; ".join([f"{passed}/{count} passed in {(time.time() - began) / 60:.0f} min (mod {mod_version()})"] + notes)])
    (out / "summary.txt").write_text(summary + "\n", encoding="utf-8")
    print(summary)
    print(f"logs: {out}")
    return rc == 0


# ---------------------------------------------------------------- CLI

def main() -> None:
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="cmd", required=True)
    p = sub.add_parser("build")
    p.add_argument("parts", nargs="*", default=PARTS, help="only these, of proxy, mod and setup (which contains the other two)")
    sub.add_parser("deploy")
    sub.add_parser("undeploy")
    sub.add_parser("package")
    sub.add_parser("kill")
    p = sub.add_parser("launch")
    p.add_argument("role", choices=["host", "client", "steam", "off"])
    p.add_argument("--ctrl", type=int, default=CTRL)
    p.add_argument("--tag", default=None)
    p = sub.add_parser("ctl")
    p.add_argument("port", type=int)
    p.add_argument("json")
    p = sub.add_parser("shot")
    p.add_argument("out")
    p.add_argument("--index", type=int, default=0, help="which running instance (by start order)")
    p = sub.add_parser("key")
    p.add_argument("key", help="single character or VK code like 0x45")
    p.add_argument("--index", type=int, default=0)
    p.add_argument("--hold", type=float, default=0.08)
    p = sub.add_parser("suite", help="build, deploy and run every test in one go")
    p.add_argument("names", nargs="*", help="only these tests (default: all)")
    p.add_argument("--no-build", action="store_true")
    p.add_argument("--offline", action="store_true", help="only the tests that need no game")
    p.add_argument("--once", action="store_true", help="don't run a failed test a second time")
    p.add_argument("--groups", type=int, choices=[1, 2], default=1, help="2: two groups of tests at the same time, if there is enough memory")
    p = sub.add_parser("test")
    p.add_argument("name")
    p.add_argument("--keep", action="store_true", help="leave the games running afterwards")
    p.add_argument("--deploy", action="store_true", help="deploy this checkout's build first (under the same lock)")
    a = ap.parse_args()

    if a.cmd == "build":
        if unknown := set(a.parts) - set(PARTS):
            ap.error(f"no such part: {' '.join(unknown)}")
        build(a.parts)
    elif a.cmd == "deploy":
        with test_lock("deploy"):
            deploy()
    elif a.cmd == "undeploy":
        undeploy()
    elif a.cmd == "package":
        package()
    elif a.cmd == "kill":
        kill_all()
    elif a.cmd == "launch":
        launch(a.role, a.ctrl, a.tag or a.role)
    elif a.cmd == "ctl":
        req = json.loads(a.json)
        print(json.dumps(Ctl(a.port).connect(5).call(req.pop("cmd"), **req), indent=2))
    elif a.cmd == "shot":
        import winshot
        pids = game_pids()
        winshot.capture_png(winshot.main_window(pids[a.index]), a.out)
        print(a.out)
    elif a.cmd == "key":
        import winshot
        vk = int(a.key, 16) if a.key.startswith("0x") else ord(a.key.upper())
        winshot.key(winshot.main_window(game_pids()[a.index]), vk, a.hold)
    elif a.cmd == "suite":
        sys.exit(0 if suite(OFFLINE_TESTS if a.offline else (a.names or None), not a.no_build, a.groups == 2, not a.once) else 1)
    elif a.cmd == "test":
        sys.path.insert(0, str(Path(__file__).parent))
        import tests  # noqa: E402
        with test_lock(f"test {a.name}"):
            if a.deploy:
                deploy()
            ok = getattr(tests, "test_" + a.name)(keep=a.keep)
        sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
