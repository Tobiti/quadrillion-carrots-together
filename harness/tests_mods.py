"""The Mods page and the same-mods check in the real game: a mod turned on in the main menu runs at once, a
player without it is turned away with the reason and gets in by turning it on, and nobody changes mods in a game. Needs examples/build.cmd's zip."""

import shutil
import time
import zipfile

import qc
import winshot
from tests import CLIENT_CTRL, HOST_CTRL, _check, _log, _peer, _wait


def test_mods(keep: bool = False) -> bool:
    src = qc.ROOT / "build" / "examples" / "HelloCarrots.zip"
    folder = qc.MODS
    if not src.exists():
        _log(f"FAIL: build {src} first (examples/build.cmd)")
        return False
    if qc.own_mods():
        _log(f"FAIL: {folder} isn't empty; this test doesn't touch your own mods")
        return False
    folder.mkdir(parents=True, exist_ok=True)
    state = folder / "enabled.txt"
    ok = True
    shutil.copy2(src, folder / src.name)
    second = folder / "Second.zip"  # one without code
    with zipfile.ZipFile(second, "w") as z:
        z.writestr("manifest.json", '{"name":"Second","version_number":"2.0.0"}')
        z.writestr("models/None.obj", "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n")

    def start(role, port, tag, **kw):
        shutil.rmtree(qc.RUNS / tag, ignore_errors=True)
        p = qc.launch(role, port, tag, **kw)
        c = qc.Ctl(port).connect(120)
        winshot.move_window(winshot.main_window(p.pid), 0, 40)
        c.wait_for(lambda s: s.get("scene") == "Menu", f"{tag} main menu", timeout=120)
        return p, c

    try:
        qc.kill_all()
        # 21:9, where the panel has the least height.
        p, c = start("steam", HOST_CTRL, "mods-panel", width=1720, height=720)
        c.wait_for(lambda s: "Host a game" in ((s.get("mp") or {}).get("panel_buttons") or []), "the Multiplayer screen", timeout=60)
        win = winshot.main_window(p.pid)

        def page(label, name):
            c.call("mp_press", label=label)
            time.sleep(1)
            winshot.capture_png(win, str(qc.RUNS / "mods-panel" / f"{name}.png"))
            mp = c.call("state")["mp"]
            _log(f"{name}: {mp['panel_status']!r} {mp['panel_buttons']}")
            return mp["panel_buttons"]

        mp = c.call("state")["mp"]
        ok &= _check(not mp["panel_open"], "the screen is closed until it's asked for")
        time.sleep(1)
        winshot.capture_png(win, str(qc.RUNS / "mods-panel" / "menu.png"))
        c.call("mp_button", label="Host a game")  # opens the screen
        ok &= _check(c.call("state")["mp"]["panel_open"], "the game's screen manager opened it")
        page("Play", "play")
        page("Character", "character")
        buttons = page("Try an emote: -", "try-wave")
        ok &= _check("Try an emote: Wave" in buttons, "the Character tab's figure plays an emote")
        page("Try an emote: Wave", "try-next")
        page("Difficulty", "difficulty")
        ok &= _check("Try an emote: -" in page("Character", "character-again"), "and stops when the tab is left")
        page("Options", "options")
        buttons = page("Mods", "mods-off")
        off = next((b for b in buttons if b.startswith("HelloCarrots") and b.endswith(": off")), None)
        ok &= _check(off is not None, "a new mod is listed, and off")
        on = (off or "").replace(": off", ": on")
        page(off or "", "mods-on")
        s = c.call("state")
        ok &= _check(s["mods"][0]["on"] and s["mods"][0]["loaded"] and not s["mods_restart"], "turned on: loaded without a restart")
        log = next((qc.RUNS / "mods-panel").glob("qcmp-*.log"))
        ok &= _check("hello from a mod" in log.read_text(encoding="utf-8", errors="replace"), "and it ran")
        page(on, "mods-off-again")
        s = c.call("state")
        ok &= _check(not s["mods"][0]["on"] and s["mods"][0]["loaded"] and s["mods_restart"], "turned off: a mod with code waits for a restart")
        page("Second 2.0.0: off", "mods-second")
        page(off or "", "mods-on-again")
        ok &= _check(not c.call("state")["mods_restart"], "and on again: no restart needed")
        qc.kill_all()
        time.sleep(2)

        hp, h = start("host", HOST_CTRL, "mods-host")
        ok &= _check(h.call("state")["mods"][0]["loaded"], "host: the mod is on at the next start")

        state.unlink()
        cp, c = start("client", CLIENT_CTRL, "mods-client", extra_env={"QCMP_JOIN": "0"})
        clog = next((qc.RUNS / "mods-client").glob("qcmp-*.log"))
        ok &= _check(_wait(lambda: "turned away: Your mods don't match" in clog.read_text(encoding="utf-8", errors="replace"), 15),
                     "client without the mod: turned away with the reason")
        _log(f"client panel: {(c.call('state').get('mp') or {}).get('panel_status')!r}")
        ok &= _check(_peer(h.call("state"), 1) is None, "host: that player isn't in the game")
        winshot.capture_png(winshot.main_window(cp.pid), str(qc.RUNS / "mods-client" / "refused.png"))
        c.call("mp_button", label="Host a game")
        time.sleep(1)
        c.call("mp_press", label="Mods")
        time.sleep(1)
        ok &= _check(not c.call("state")["mods_locked"], "client: can change its mods")
        c.call("mp_press", label=off)
        ok &= _check(bool(_wait(lambda: "Second 2.0.0: turned off here" in c.call("state")["mp"]["panel_status"], 8)), "client: one of two on, the tab says which one is left")
        s = c.call("state")
        _log(f"client's Mods tab: {s['mp']['panel_status']!r}")
        ok &= _check(s["mp"]["panel_status"].count("missing") + s["mp"]["panel_status"].count("turned off here") == 1, "and only that one")
        winshot.capture_png(winshot.main_window(cp.pid), str(qc.RUNS / "mods-client" / "one-left.png"))
        c.call("mp_press", label="Second 2.0.0: off")
        ok &= _check(bool(_wait(lambda: _peer(h.call("state"), 1), 20)), "client: turned both on and is let in, without a restart")
        time.sleep(1)
        for who, ctl in (("client", c), ("host", h)):
            s = ctl.call("state")
            ok &= _check(s["mods_locked"] and all(m["loaded"] for m in s["mods"]), f"{who}: the mods are locked now")
        mp = c.call("state")["mp"]
        _log(f"client's Mods tab: {mp['panel_status']!r} {mp['panel_buttons']}")
        ok &= _check("main menu" in mp["panel_status"] and not any(b.startswith("HelloCarrots") for b in mp["panel_buttons"]), "client: the tab only lists them")
        winshot.capture_png(winshot.main_window(cp.pid), str(qc.RUNS / "mods-client" / "locked.png"))
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
            time.sleep(1)
            for f in (folder / src.name, second, state):
                f.unlink(missing_ok=True)
            shutil.rmtree(folder / ".cache", ignore_errors=True)
            for d in (folder / "data" / "HelloCarrots", folder / "data"):  # made for the mod, which puts nothing there
                if d.exists() and not any(d.iterdir()):
                    d.rmdir()
    _log("PASS" if ok else "FAIL")
    return ok
