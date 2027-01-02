"""The friends' marks on the game's own map (src/qcmp/MapMarks.cs). The map is opened with the controller. Pictures: runs/host/map_*.png
and runs/client/map_*.png."""
from __future__ import annotations

import time

import qc
import winshot
from pad import Pad
from tests import _check, _dist, _joined, _log, _peer, _to_menu, _tune, _wait, start_pair

_OWN, _FRIEND, _PLACE = 100, 90, 80  # the priorities of the marks: the higher one is on top
_COLOURS = {0: [1, 0.55, 0.1], 1: [0.25, 0.55, 1]}  # PlayerColors.cs
_CAVE = [211.7, -13.8, 264.2]  # the middle of what the map's second layer shows


def _open_map(ctl, want: bool = True) -> bool:
    pad, shown = Pad(ctl), lambda: ctl.call("map")["open"]
    pad.let_go()
    time.sleep(0.1)  # the game may have to get to know the controller first
    for button in ("select", "select") if want else ("b", "select"):
        if shown() != want:
            pad.press(button)
            _wait(lambda: shown() == want, 3, 0.1)
    return shown() == want


def _marks(ctl, priority: int) -> list[dict]:
    return [m for m in ctl.call("map").get("marks", []) if m["priority"] == priority]


def _fits(ctl, pid: int, at: list | None = None) -> dict | None:
    """The friend's only mark, if it is where the map has the place at which the friend's figure is now. With at: once it is there."""
    s, seen = ctl.call("map"), _peer(ctl.call("state"), pid) or {}
    marks = [m for m in s.get("marks", []) if m["priority"] == _FRIEND]
    if len(marks) != 1 or not marks[0]["shown"] or "avatar_pos" not in seen or at and _dist(seen["avatar_pos"], at) > 15:
        return None
    (x, z, wide, deep), pos = s["world"], seen["avatar_pos"]
    off = [marks[0]["at"][0] - (pos[0] - x) / wide, marks[0]["at"][1] - (pos[2] - z) / deep]
    return marks[0] if marks[0].get("friend") == pid and max(map(abs, off)) < 0.004 else None


def _looks_right(ctl, pid: int, name: str) -> bool:
    """One mark for the friend: the place, the colour, the name beside it, and the player's own mark above, which says so. No name covers a mark
    or another name."""
    mark = _wait(lambda: _fits(ctl, pid), 8)
    if not _check(mark, f"{name} is on the map, once, and where they are"):
        _log(f"note: {ctl.call('map')}")
        return False
    ok = _check(all(abs(a - b) < 0.01 for a, b in zip(mark["color"], _COLOURS[pid])), f"in their colour: {mark['color']}")
    ok &= _check(mark.get("name") == name and mark["name_at"] == mark["at"] and 20 < max(map(abs, mark["name_off"])) < 200, f"with the name beside it: {mark.get('name')!r}, {mark.get('name_off')}")
    own = _marks(ctl, _OWN)
    ok &= _check(len(own) == 1 and own[0]["shown"] and own[0]["order"] > mark["order"], "the player's own mark is there, on top")
    if not _check(own and own[0].get("name") == "You", f"it says 'You': {own}"):
        return False
    a, b = mark["name_off"], own[0]["name_off"]
    wide, high = ctl.call("map")["size"]
    apart = [abs((mark["at"][0] - own[0]["at"][0]) * wide + a[0] - b[0]), abs((mark["at"][1] - own[0]["at"][1]) * high + a[1] - b[1])]
    room = [p + q for p, q in zip(mark["name_size"], own[0]["name_size"])]  # these are halves
    return ok & _check(apart[0] >= room[0] - 0.5 or apart[1] >= room[1] - 0.5, f"and the names don't cover each other: {apart}, {room}")


def test_map(keep: bool = False) -> bool:
    """Each sees the other on the map: where they are, in their colour, with the name. The mark follows, survives another look, and is gone
    while the friend is at the menu. Places can be marked too, and only what is on the map's layer is shown."""
    ok = True
    hp, cp, h, c = start_pair()
    shot = lambda proc, tag, name: winshot.capture_png(winshot.main_window(proc.pid), str(qc.RUNS / tag / f"map_{name}.png"))
    try:
        h.wait_for(lambda s: (p := _peer(s, 1)) is not None and p["in_game"], "host sees client", 30)
        base = h.call("state")["player"]["pos"]
        c.call("teleport", pos=[base[0], base[1] + 0.2, base[2] + 4])
        time.sleep(1)
        ok &= _check(_open_map(h), "Select opens the map")
        ok &= _looks_right(h, 1, "client")
        shot(hp, "host", "near")
        x, z, wide, deep = h.call("map")["world"]
        _log(f"the map shows {h.call('map')['layer']!r}: {wide:.0f} x {deep:.0f} m")

        # Somewhere else on the same layer.
        on_it = [g["pos"] for g in h.call("list", kind="gate")["items"]
                 if x + 20 < g["pos"][0] < x + wide - 20 and z + 20 < g["pos"][2] < z + deep - 20 and g["pos"][1] > 0]
        far = min((p for p in on_it if _dist(p, base) > 60), key=lambda p: _dist(p, base))
        c.call("teleport", pos=[far[0], far[1] + 1, far[2]])
        ok &= _check(_wait(lambda: _fits(h, 1, far), 8), f"the mark goes along, {_dist(far, base):.0f} m away")
        shot(hp, "host", "far")

        was = (_peer(h.call("state"), 1) or {}).get("avatar_look")
        c.call("wear", look="7 0 0 1 0 0 0 0 0 0")  # another animal: the figure's body is made anew
        ok &= _check(_wait(lambda: (_peer(h.call("state"), 1) or {}).get("avatar_look") != was, 8), "the friend looks otherwise")
        ok &= _check(_wait(lambda: _fits(h, 1, far), 5), "and still has one mark")
        c.call("wear", look=was)

        # Places, as other parts of the mod put them there.
        beside = lambda x: [base[0] + x, base[1], base[2] + 20]
        for what, pos, pulse in (("waves", beside(30), True), ("still", beside(-30), False), ("cave", _CAVE, True)):
            h.call("map", put=pos, color=[0.2, 0.9, 0.9], pulse=pulse)
            time.sleep(0.7)
            here = [m for m in _marks(h, _PLACE) if _dist(m["pos"], pos) < 0.1 and m["shown"]]
            if what == "cave":
                ok &= _check(not here, "what is in the cave isn't on the map of the surface")
            else:
                ok &= _check(len(here) == 1 and here[0]["waves"] == pulse, f"a place is marked, {'with' if pulse else 'without'} waves")
        shot(hp, "host", "places")
        h.call("map", clear=True)
        ok &= _check(_wait(lambda: not _marks(h, _PLACE), 3), "and no longer when the thing is gone")

        _to_menu(c, "client")
        ok &= _check(_wait(lambda: not h.call("map")["friends"] and not _marks(h, _FRIEND), 10), "a friend at the menu has no mark")
        shot(hp, "host", "alone")
        ok &= _check(_open_map(h, False), "B closes the map")

        # As most play it: the friend joins, and both look.
        _tune(c, auto_join=True)
        c.wait_for(_joined, "client in the host's world", timeout=180)
        h.wait_for(lambda s: (p := _peer(s, 1)) is not None and p["in_game"], "host sees client again", 30)
        c.call("teleport", pos=[base[0], base[1] + 0.2, base[2] + 4])
        time.sleep(1)
        for ctl, proc, tag, pid, name in ((h, hp, "host", 1, "client"), (c, cp, "client", 0, "host")):
            ok &= _check(_open_map(ctl), f"the {tag} opens the map")
            ok &= _looks_right(ctl, pid, name)
            shot(proc, tag, "joined")
            ok &= _check(_open_map(ctl, False), "and closes it")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
