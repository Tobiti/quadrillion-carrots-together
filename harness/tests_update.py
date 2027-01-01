"""The button "Update now": from the press in the game to the setup that has replaced the mod. Nothing here asks GitHub, and nothing starts
the game through Steam. What the mod makes of GitHub's answers is in harness/updatecheck."""
from __future__ import annotations

import json
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

import qc
import winshot
from tests import HOST_CTRL, _check, _continue_game, _log, _stand_up, _start_client, _start_host, _wait, _world


def test_setupgame(keep: bool = False) -> bool:
    """QCMP-Setup.exe as the mod starts it, in scratch game folders (no game needed): it waits until the game has closed, puts itself
    over an older version and leaves nothing behind."""
    import setupshot
    ok, mine = True, qc.mod_version()
    root = Path(tempfile.mkdtemp(prefix="qcmp-from-game-"))
    log = qc.RUNS / "setupgame.log"
    log.parent.mkdir(exist_ok=True)
    log.unlink(missing_ok=True)
    version = lambda game: json.loads((game / "QCMP" / qc.INSTALL_MANIFEST).read_text())["version"] if (game / "QCMP" / qc.INSTALL_MANIFEST).exists() else None

    def place(name: str, there: str) -> tuple[Path, Path]:
        """A game folder with this version of the mod, unpacked by hand, and a folder to hand over in."""
        game, folder = root / name / "Quadrillion Carrots", root / name / "QCMP-Update"
        game.mkdir(parents=True)
        folder.mkdir()
        (game / "Quadrillion_Carrots.exe").write_bytes(b"")
        setupshot.unpack(qc.PACKAGE.read_bytes(), there, game)
        (game / "QCMP" / "qcmp.ini").write_text("role = steam\nname = Möhre\n", encoding="utf-8")
        shutil.copy2(qc.SETUP, folder / "QCMP-Setup.exe")
        return game, folder

    def start(folder: Path) -> subprocess.Popen:
        return subprocess.Popen([str(folder / "QCMP-Setup.exe"), "/S", "/noregistry", f"/fromgame={folder}", f"/log={log}"])

    try:
        # The game, as far as the setup can tell: some process, which ends at some time.
        for name, there, want in (("older", "1.0.2", mine), ("newer", "99.0", None)):
            game, folder = place(name, there)
            running = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"])
            try:
                (folder / "game.txt").write_text(f"{running.pid}\n{game}\n", encoding="utf-8")
                setup = start(folder)
                ok &= _check(bool(_wait(lambda: not (folder / "game.txt").exists(), 20, 0.1)), f"{there} is there: the setup takes the note")
                time.sleep(1.5)
                ok &= _check(setup.poll() is None and version(game) is None, "and waits for the game")
            finally:
                running.kill()
            rc = setup.wait(30)
            ok &= _check(rc == 0 and version(game) == want, f"the game has closed: {f'{want} is installed' if want else 'nothing is changed, as this setup has an older one'}")
            ok &= _check((game / "QCMP" / "qcmp.ini").read_text(encoding="utf-8") == "role = steam\nname = Möhre\n", "the settings are as they were")
            ok &= _check(bool(_wait(lambda: not folder.exists(), 15)), "nothing is left of the download")

        # And all of it, with the mod's own part in the place of the game.
        game, folder = place("whole", "1.0.2")
        r = subprocess.run([str(qc.DOTNET), "run", "-c", "Release", "--project", str(qc.ROOT / "harness" / "updatecheck"), "--", str(qc.SETUP), mine, str(game), str(log)],
                           capture_output=True, text=True, encoding="utf-8", timeout=300)
        ok &= _check(r.returncode == 0, "the mod fetches the setup and hands over to it: " + "; ".join((r.stdout + r.stderr).strip().splitlines()[-4:]))
        ok &= _check(bool(_wait(lambda: version(game) == mine, 30)), f"{version(game)} is installed then")
        ok &= _check((game / "QCMP" / "qcmp.dll").read_bytes() == (qc.BUILD / "qcmp" / "qcmp.dll").read_bytes(), "with its qcmp.dll")
        ok &= _check("ERROR" not in log.read_text(encoding="utf-8") and "starting the game" not in log.read_text(encoding="utf-8"), "without an error, and a test doesn't start the game")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        time.sleep(1)
        shutil.rmtree(root, ignore_errors=True)
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_update(keep: bool = False) -> bool:
    """The button in the game, with a friend connected. Instead of the setup only its answer comes: the host is asked first, its world
    is saved, and its game closes. The newer version is one on a server of this test."""
    import setupshot
    ok = True
    folder = Path(tempfile.mkdtemp(prefix="qcmp-update-"))
    mp = lambda ctl: ctl.call("state").get("mp") or {}
    status = lambda: mp(h).get("panel_status") or ""
    buttons = lambda: mp(h).get("panel_buttons") or []
    at = lambda want, t=15: bool(_wait(lambda: mp(h).get("update") == want, t, 0.2))
    try:
        hp, h = _start_host(fresh=True)
        cp, c = _start_client()
        ok &= _check(mp(h).get("update") == "NotLooked", "the tests' games don't ask GitHub by themselves")
        hub = setupshot.GitHub("99.0", setup=b"a newer setup" * 100_000)
        h.call("update_test", url=hub.url + "/latest", folder=str(folder))

        winshot.key(winshot.main_window(hp.pid), 0x1B)  # Escape: the pause menu
        ok &= _check(bool(_wait(lambda: buttons()[-1:] == ["Look for updates"])), f"the last line of the Play tab ({buttons()})")
        h.call("mp_button", label="Look for updates")
        _wait(lambda: mp(h).get("panel_open"))
        h.call("mp_press", label="Look for updates")
        ok &= _check(at("Newer") and bool(_wait(lambda: "Update now" in buttons())), f"a newer version is found ({status()!r})")
        ok &= _check("Version 99.0 is out" in status() and "You're the host: the game ends for" in status(), "the host hears for whom the game ends")
        winshot.capture_png(winshot.main_window(hp.pid), str(qc.RUNS / "host" / "update.png"))
        ok &= _check(not hub.fetched, "nothing has been fetched yet")
        h.call("mp_press", label="Update now")
        ok &= _check(at("Ready") and hub.fetched, "fetched")
        ok &= _check(bool(_wait(lambda: "Back to main menu" in buttons())), f"in the world it asks to go to the main menu ({status()!r})")
        time.sleep(4)
        ok &= _check(mp(h).get("update") == "Ready" and h.call("state")["net"]["peers"], "the game goes on until then, with the friend in it")
        h.call("mp_press", label="Cancel")
        ok &= _check(at("Newer"), "Cancel")
        h.call("mp_press", label="Update now (version 99.0)")
        _wait(lambda: "Update now" in buttons())
        h.call("mp_press", label="Update now")
        ok &= _check(at("Ready"), "and once more")

        h.call("earn", amount=123)
        time.sleep(1)
        coins = _world(h)["coins"]
        h.call("to_menu")  # without the game's question (the button asks it)
        seen = set()
        closed = _wait(lambda: hp.poll() is not None or seen.add(_quiet(status)), 60, 0.2)
        ok &= _check(bool(closed) and hp.poll() == 0, f"at the main menu the game closes by itself (exit code {hp.poll()})")
        ok &= _check(any(s and "The game closes now" in s for s in seen), "and says so before")
        ok &= _check((folder / "QCMP-Setup.exe").read_bytes() == b"a newer setup" * 100_000 and not (folder / "game.txt").exists(), "the setup lies ready")
        ok &= _check(bool(_wait(lambda: not (c.call("state")["net"] or {}).get("connected"), 20)), "the friend's game knows that the host is gone")

        hp, h = _again()
        ok &= _check(abs(_world(h)["coins"] - coins) < 0.01, f"the world was saved: {_world(h)['coins']} coins, {coins} before")
    except Exception as e:  # noqa: BLE001
        import traceback
        _log(f"FAIL: {e}\n{traceback.format_exc()}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
        shutil.rmtree(folder, ignore_errors=True)
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _quiet(f):
    try:
        return f()
    except (OSError, ValueError, RuntimeError):
        return None  # the game is closing


def _again():
    p = qc.launch("host", HOST_CTRL, "host")
    ctl = qc.Ctl(HOST_CTRL).connect(120)
    ctl.wait_for(lambda s: s.get("scene") == "Menu", "host main menu", timeout=120)
    _continue_game(ctl)
    return p, ctl
