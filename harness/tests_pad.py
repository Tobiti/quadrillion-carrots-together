"""The controller that the mod gives a test game (src/qcmp/Pad.cs, pad.py): both players play at the same time, while another
window is in front."""
from __future__ import annotations

import ctypes
import math
import time
from ctypes import wintypes

import qc
import tests
import winshot
from pad import AIRBORNE, CROUCHED, USING, Pad
from tests import _both, _carrots_converge, _check, _dist, _log, _peer, _wait, start_pair


def _in_front() -> int:
    pid = wintypes.DWORD()
    winshot.user32.GetWindowThreadProcessId(winshot.user32.GetForegroundWindow(), ctypes.byref(pid))
    return pid.value


def _play(who: str, ctl, yaw: float, results: dict) -> None:
    """Everything a player has on the controller, once."""
    pad, ok = Pad(ctl), []
    say = lambda good, what: ok.append(_check(bool(good), f"{who}: {what}"))
    player = lambda: ctl.call("state")["player"]
    results[who] = ok

    first = pad.hold(1)
    say(first["enabled"], f"the game has the controller and takes it without the window ({first['real_ones_off']} real ones are off)")
    a = player()
    ahead = lambda d, up=0.0: [a["pos"][0] + math.sin(math.radians(yaw)) * d, a["pos"][1] + up, a["pos"][2] + math.cos(math.radians(yaw)) * d]
    turned = pad.look_at(ahead(5, 1.6))
    b = player()
    say(turned, f"the right stick turns the head to {yaw:.0f}: {a['yaw']:.0f} -> {b['yaw']:.0f}, {a['pitch']:.0f} -> {b['pitch']:.0f} "
                f"(full stick: {pad.speed[0]:.0f} and {pad.speed[1]:.0f} degrees per second)")
    there = pad.walk_to(ahead(3), 0.8)
    say(there, f"the left stick walks 3 m: {_dist(a['pos'], player()['pos']):.1f} m")

    # Nobody calls again: a harness that died must not leave a player walking.
    pad.hold(300, left=(0, -1))
    moved = _wait(lambda: player()["speed"] > 0.5, 1, 0.03)
    time.sleep(1)
    say(moved and player()["speed"] < 0.1, f"a push ends by itself (speed {player()['speed']:.2f})")

    pad.hold(120, ["a"])
    say(_wait(lambda: player()["flags"] & AIRBORNE, 1, 0.03), "A jumps")
    time.sleep(1)
    pad.hold(800, ["b"])
    say(_wait(lambda: player()["flags"] & CROUCHED, 1, 0.03), "B crouches")
    time.sleep(1)
    if player()["flags"] & CROUCHED:
        _log(f"note: {who} still crouches: B is a switch")
        pad.press("b")

    carrot = ctl.call("pull_drop", pos=player()["pos"], radius=12, look=True, timeout_ms=30000).get("at")
    say(carrot and pad.walk_to(carrot, 1.8) and pad.look_at(carrot), f"walks to a carrot and looks at it: {carrot}")
    dug = lambda: sum(m["collected"] for m in ctl.call("carrots", timeout_ms=15000)["managers"])
    before, used = dug(), False
    for _ in range(8):  # bare hands take a while
        pad.hold(2500, rt=1)
        time.sleep(1)
        used |= bool(player()["flags"] & USING)
        time.sleep(1.8)
        if dug() > before:
            break
    say(used and dug() > before, f"RT pulls it out: {dug() - before} dug up, tool {'in use' if used else 'never in use'}")

    menu = lambda: ctl.call("state")["mp"]["panel_visible"]
    pad.press("start")
    say(_wait(menu, 4, 0.2), "Start opens the pause menu")
    time.sleep(0.5)
    pad.press("b")
    if not _wait(lambda: not menu(), 3, 0.2):
        _log(f"note: {who}: B didn't close it")
        pad.press("start")
    say(_wait(lambda: not menu(), 3, 0.2), "and it closes again")


def test_pad(keep: bool = False) -> bool:
    """Both players turn, walk, jump, crouch, dig and open the pause menu by controller at the same time; no game is in front."""
    ok, results = True, {}
    hp, cp, h, c = start_pair()
    try:
        h.wait_for(lambda s: (p := _peer(s, 1)) is not None and p["in_game"], "host sees client", 30)
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        tests.NEAR = h.call("state")["player"]["pos"]
        winshot.focus(winshot.user32.GetShellWindow())  # the desktop
        ok &= _check(_in_front() not in (hp.pid, cp.pid), "another window is in front")
        _both(lambda: _play("host", h, 93.0, results), lambda: _play("client", c, 0.0, results))
        ok &= all(results["host"]) and all(results["client"])
        ok &= _check(_in_front() not in (hp.pid, cp.pid), "and still is")
        ok &= _carrots_converge(h, c, "after both dug")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        for ctl in (h, c):
            try:
                Pad(ctl).off()  # the next tests have the keyboard
            except OSError as e:
                _log(f"note: {e!r}")
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
