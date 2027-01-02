"""The Multiplayer screen with real keys and clicks (main menu and pause menu), and pictures of the other players'
figures. Sends real input to the foreground window."""

import os
import time
import zipfile

import qc
import winshot
from tests import THREE, _check, _log, _mp, _start_client, _start_host, _tune, _wait, as_started, one_game, three_games

ENTER, ESC, SPACE = 0x0D, 0x1B, 0x20


def _press(win, vk, wait=0.5) -> None:
    winshot.key(win, vk)
    time.sleep(wait)


def _shot(win, name) -> None:
    (qc.RUNS / "menu").mkdir(parents=True, exist_ok=True)
    winshot.capture_png(win, str(qc.RUNS / "menu" / f"{name}.png"))


def test_menu(keep: bool = False) -> bool:
    """At the main menu, with a fresh save: the first test of the one big game."""
    ok = True
    ini = qc.GAME_DIR / "QCMP" / "qcmp.ini"
    before = ini.read_bytes()
    try:
        p, c = one_game("steam")
        win = winshot.main_window(p.pid)
        key, shot = (lambda vk, wait=0.5: _press(win, vk, wait)), (lambda name: _shot(win, name))
        c.wait_for(lambda s: s.get("scene") == "Menu" and (s.get("mp") or {}).get("panel_buttons"), "main menu", timeout=120)
        time.sleep(3)

        def own(option) -> float:
            return c.call("state")["tweaks"][option]["own"]

        def shown(text) -> bool:
            return bool(_wait(lambda: text in _mp(c)["panel_buttons"], 3))

        # New game is selected (a fresh save has no Continue): ours is the next one down.
        winshot.focus(win)
        time.sleep(0.5)
        key(winshot.at("S"))
        shot("selected")
        key(ENTER, 1.2)
        ok &= _check(_mp(c)["panel_open"], "S and Enter in the main menu open the Multiplayer screen")
        key(winshot.at("E"), 0.8)
        ok &= _check(_mp(c)["panel_tab"] == "Character", f"E goes to the next tab ({_mp(c)['panel_tab']})")
        c.call("wear", look="0 0 0 0 0 0 0 0 0 0")
        shown("Character: Cat (male)")  # D goes on from what the line shows: the look in this PC's qcmp.ini until then
        key(winshot.at("D"), 0.8)
        ok &= _check(shown("Character: Cat (female)"), "D on Character: the next one")
        shot("character")
        key(winshot.at("E"), 0.8)
        key(winshot.at("D"), 0.8)
        ok &= _check(shown("Difficulty: Hard") and own("tweaks") == 1 and own("price_multiplier") == 1.5, "D on Difficulty: from Normal to Hard")
        shot("hard")
        key(winshot.at("S"))
        key(winshot.at("S"))
        key(winshot.at("D"), 0.8)
        ok &= _check(own("coin_multiplier") == 1 and shown("Difficulty: Custom"), "D on Coins earned raises it: now it's Custom")
        shot("custom")
        key(winshot.at("W"))
        key(ENTER, 0.8)
        ok &= _check(shown("Gameplay options: off"), "W and Enter turn the switch above it off")
        key(winshot.at("W"))
        key(ENTER, 0.8)
        shot("list")
        key(ESC, 0.8)
        ok &= _check(_mp(c)["panel_open"], "Esc closes the list of choices, not the screen")
        c.call("mp_press", label="Difficulty: Custom")
        ok &= _check(shown("Difficulty: Easy") and "Gameplay options: on" in _mp(c)["panel_buttons"], "after Custom comes Easy")
        shot("easy")
        key(winshot.at("E"), 0.8)
        c.call("tweaks", set={"chat": 0})
        time.sleep(0.5)
        r = c.call("mp_button", label="Reset to default")
        winshot.click(win, round(r["x"]), round(r["y"]))
        ok &= _check(shown("Chat: on"), "a real click on Reset to default puts the options back")
        c.call("mp_press", label="Pack the logs for sending")
        done = _wait(lambda: "The logs are in saves\\QCMP-logs-" in _mp(c)["panel_status"], 20)
        shot("logs")
        text = ""
        for path in (qc.RUNS / "one" / "saves").glob("QCMP-logs-*.zip"):
            with zipfile.ZipFile(path) as z:
                text += "".join(name + "\n" + z.read(name).decode() for name in z.namelist())
        left = [w for w in ("private: ", "\\Users\\", os.environ["USERNAME"]) if w.lower() in text.lower()]
        ok &= _check(bool(done) and "log started: " in text and not left, f"the logs are packed for others, without who plays here ({len(text)} characters, left: {len(left)})")
        key(ESC, 1)
        ok &= _check(not _mp(c)["panel_open"], "Esc goes back to the main menu")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
        ini.write_bytes(before)
    _log("PASS" if ok else "FAIL")
    return ok


def test_pausemenu(keep: bool = False) -> bool:
    """The screen over the pause menu of a running game, and the figures as others see them."""
    ok = True
    ini = qc.GAME_DIR / "QCMP" / "qcmp.ini"
    before = ini.read_bytes()
    try:
        qc.kill_all()
        hp, h = _start_host(fresh=True)
        cp, c = _start_client()
        win = winshot.main_window(hp.pid)
        key, shot = (lambda vk, wait=0.5: _press(win, vk, wait)), (lambda name: _shot(win, name))
        key(ESC, 1.2)
        ok &= _check(_mp(h)["panel_visible"], "Esc in the game: the pause menu")
        shot("pause")
        h.call("ui_show", id="QCMP_Multiplayer")
        time.sleep(1)
        ok &= _check(_mp(h)["panel_open"], "the screen opens over the pause menu")
        shot("pause-multiplayer")
        key(ESC, 1)
        ok &= _check(_mp(h)["panel_visible"] and not _mp(h)["panel_open"], "Esc goes back to the pause menu")
        key(ESC, 1)
        ok &= _check(not _mp(h)["panel_visible"], "and Esc again to the game")

        # The key to point at places, on the Controls tab.
        key(ESC, 1.2)
        h.call("ui_show", id="Settings")
        time.sleep(1)
        ping = lambda: h.call("ping_state")
        was = ping()["key"]
        for what, vk in (("the game's own W", ord("W")), ("the emote wheel's", h.call("emote_state")["vk"])):
            h.call("ping_listen")
            time.sleep(0.8)
            waits = ping()["key_text"]
            shot("pause-controls")
            h.call("emote_key", vk=vk)
            ok &= _check(waits == "Press a key" and bool(_wait(lambda: ping()["key_text"] == "Not that one", 2, 0.1)) and ping()["key"] == was, f"{what} isn't taken for pointing")
        h.call("ping_listen")
        time.sleep(0.8)
        h.call("ping_press", key="mouse_5")
        ok &= _check(bool(_wait(lambda: ping()["key_text"] == "Mouse button 5", 2, 0.1)) and b"ping_key = mouse_5" in ini.read_bytes(), "a mouse button is, and is kept in qcmp.ini")
        h.call("ping_listen")  # the next tests have this game, too
        time.sleep(0.8)
        h.call("ping_press", key="mouse_middle")
        ok &= _check(bool(_wait(lambda: ping()["key"] == was, 2, 0.1)), "and back to the one it was")
        for _ in range(4):
            if _mp(h)["panel_visible"]:
                key(ESC, 1)
        ok &= _check(bool(_wait(lambda: ping()["free"], 3)), "back in the game")

        # The figures, as the host sees the client.
        h.call("look", yaw=0, pitch=5)
        at = h.call("state")["player"]["pos"]
        c.call("teleport", pos=[at[0], at[1] + 0.3, at[2] + 2.2])
        c.call("look", yaw=180, pitch=0)
        time.sleep(1.5)
        for i, look in enumerate(("0 0 0 0 0 0 0 0 0 0", "1 2 3 1 4 1 4 1 2 5", "2 1 5 2 3 2 9 3 5 1", "3 2 0 3 0 1 0 0 4 0", "4 2 7 1 5 2 12 2 4 5", "7 3 2 2 7 2 1 11 3 1")):
            c.call("wear", look=look)
            seen = lambda: next(p.get("avatar_look") for p in h.call("state")["net"]["peers"] if p["id"] == 1)
            ok &= _check(bool(_wait(lambda: seen() == look, 3)), f"the host sees the client's new look at once ({look})")
            time.sleep(0.4)
            shot(f"figure{i}")
        for emote, wait in ((1, 0.8), (2, 1.0), (5, 1.0)):
            c.call("emote", id=emote)
            time.sleep(wait)
            shot(f"emote{emote}")
            time.sleep(1)
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
        ini.write_bytes(before)
    _log("PASS" if ok else "FAIL")
    return ok


def test_looks(keep: bool = False) -> bool:
    """How players dress reaches everyone: at once, through the host to other clients, and to those who join later.
    Three copies in the main menu, no real keys. The first test of the three games: they are dressed as they started."""
    ok = True
    ini = qc.GAME_DIR / "QCMP" / "qcmp.ini"
    before = ini.read_bytes()

    def look(ctl, player):
        return next((p.get("look") for p in ctl.call("state")["net"]["peers"] if p["id"] == player), None)

    def sees(ctl, player, want, within=4.0):
        return bool(_wait(lambda: look(ctl, player) == want, within))

    try:
        h, a, b = (ctl for _, _, ctl in three_games())
        for ctl in (a, b):
            _tune(ctl, auto_join=False)
        as_started(h, "host")
        as_started(a, "client")
        ok &= _check(sees(h, 1, THREE["first"], 20), "the host sees how the client is dressed")
        a.call("wear", look="3 2 5 0 1 2 4 0 3 6")
        began = time.perf_counter()
        while look(h, 1) != "3 2 5 0 1 2 4 0 3 6" and time.perf_counter() - began < 5:
            time.sleep(0.01)
        took = time.perf_counter() - began
        ok &= _check(took < 0.5, f"a change is there at once ({took * 1000:.0f} ms)")
        as_started(b, "client")
        ok &= _check(sees(b, 1, "3 2 5 0 1 2 4 0 3 6", 20), "someone who joins later sees the look chosen before")
        ok &= _check(sees(a, 2, THREE["second"]), "the first client sees the newcomer")
        ok &= _check(sees(a, 0, THREE["host"]) and sees(b, 0, THREE["host"]), "both see the host")
        a.call("wear", look="0 1 0 2 0 1 7 0 6 3")
        ok &= _check(sees(b, 1, "0 1 0 2 0 1 7 0 6 3", 1), "a change goes through the host to the other client")
        try:
            refused = "error" in a.call("wear", look="1 2")
        except Exception:  # noqa: BLE001  the harness raises on an error reply
            refused = True
        a.call("wear", look="200 99 99 99 99 99 99 99 99 99")
        ok &= _check(refused and sees(h, 1, "0 0 0 0 0 0 0 0 0 0"), "nonsense is refused, unknown choices become the default")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
        ini.write_bytes(before)
    _log("PASS" if ok else "FAIL")
    return ok
