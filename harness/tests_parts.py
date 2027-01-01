"""After an update of the game in which a name or a field of the boss and the elevators couldn't be found again: the mod runs without these
parts (src/qcmp/Groups.cs). harness/names/initcheck does the same without the game for every part."""

import math
import shutil
import time

import qc
import tests
from tests import (CLIENT_CTRL, HOST_CTRL, SHARED_ENV, _all_landed, _at_menu, _check, _carrots_converge, _dug, _joined, _log, _mp, _new_game, _peer,
                   _stand_up, _wait)
from tests_safety import _mod_log

SPOILED = {**SHARED_ENV, "QCMP_SPOIL": "BossEncounter.TakeHit=Gone,WorldService._elevators=Inventory"}
MISSING = "The boss (it rests while friends are here), Shared elevators"


def test_parts(keep: bool = False) -> bool:
    """Two players without the boss and the elevators: the menu says so, they dig together, and the boss rests until the host is alone.
    Who has both is turned away and told what the host's mod can't do."""
    ok = True
    qc.kill_all()
    time.sleep(1)
    for tag in ("parts-host", "parts-client", "parts-whole"):
        shutil.rmtree(qc.RUNS / tag, ignore_errors=True)
    try:
        hp = qc.launch("host", HOST_CTRL, "parts-host", extra_env=SPOILED)
        time.sleep(2)
        cp = qc.launch("client", CLIENT_CTRL, "parts-client", extra_env={**SPOILED, "QCMP_JOIN": "0"})
        h, c = _at_menu(hp, "host"), _at_menu(cp, "client")
        off = h.call("state")["off"]
        ok &= _check(set(off) == {"boss", "elevators"}, f"the mod runs, and only these parts are off: {off}")
        told = f"since the game's last update: {MISSING}"
        ok &= _check(_wait(lambda: told in _mp(h).get("panel_status", "")), "the Multiplayer menu says so")
        _new_game(h, "host")
        _stand_up("host", hp, h)

        tests._tune(c, auto_join=True)
        c.wait_for(_joined, "a player whose mod lacks the same has joined", timeout=240)
        ok &= _check(all(_wait(lambda: "boss: rests while others are here" in _mod_log(tag)) for tag in ("parts-host", "parts-client")), "the boss rests in both games")

        me = h.call("state")["player"]
        tests.NEAR = me["pos"]
        for who, ctl, turn in (("host", h, 0.0), ("client", c, 0.8)):
            before = _dug(ctl)
            for ahead in (6, 8, 10, 12):  # not everywhere do carrots grow
                yaw = math.radians(me["yaw"]) + turn
                ctl.call("dig", pos=[me["pos"][0] + math.sin(yaw) * ahead, me["pos"][1], me["pos"][2] + math.cos(yaw) * ahead], radius=2.0)
                _all_landed(h, c)
                if _dug(ctl) > before:
                    break
            ok &= _check(_dug(ctl) > before, f"the {who} digs up {_dug(ctl) - before} carrots")
            ok &= _carrots_converge(h, c, f"after the {who} dug")
        ok &= _check(not any("refused" in _mod_log(tag) for tag in ("parts-host", "parts-client")), "and nothing that came was refused")

        qc.kill(cp.pid)
        ok &= _check(_wait(lambda: "boss: awake again" in _mod_log("parts-host"), 30), "alone again: the boss is awake")

        c = _at_menu(qc.launch("client", CLIENT_CTRL, "parts-whole"), "client")
        why = f"Your multiplayer mod can do this, the host's can't: {MISSING}"
        ok &= _check(_wait(lambda: f"turned away: {why}" in _mod_log("parts-whole"), 60), "who has all parts is turned away, and told why")
        ok &= _check(_wait(lambda: why in _mp(c).get("panel_status", "")), "also in the Multiplayer menu")
        s = c.call("state")
        ok &= _check(s["off"] == {}, "where nothing is missing")
        _log(f"its panel: {(s.get('mp') or {}).get('panel_status')!r}")
        ok &= _check(_peer(h.call("state"), 1) is None, "and isn't in the host's game")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
