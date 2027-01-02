"""Pointing at a place: the mark that the others get, and all that must not make one. By the control port and pad.py only."""
from __future__ import annotations

import math
import struct
import time
import zlib

import qc
import winshot
from pad import EYES, Pad
from tests import _begin_client, _check, _dist, _joined, _log, _start_host, _wait
from tests_chat import _chat
from tests_emotes import VK_ESCAPE, VK_RETURN, _em
from tests_map import _PLACE, _marks
from tests_movers import _robots

_COLORS = [(255, 140, 26), (64, 140, 255)]  # PlayerColors.cs: the host's, the client's
_PIN = 115 / 1440  # its height on the screen, of which the middle of its head is at 82/128. The letter is there, and beside it the colour


def _pg(ctl) -> dict:
    return ctl.call("ping_state")


def _mark(ctl, player: int) -> dict | None:
    return next((m for m in _pg(ctl)["marks"] if m["player"] == player), None)


def _look(ctl, yaw: float, pitch: float) -> dict:
    """Turns the player, and what is in the crosshair then."""
    ctl.call("look", yaw=yaw, pitch=pitch)
    time.sleep(0.15)
    return _pg(ctl)


def _aim(ctl, nearest: float, farthest: float, start: int = 0) -> list | None:
    """Turns round until the player looks at something that far away: where that is."""
    me = ctl.call("state")["player"]["pos"]
    for turn in range(start, start + 360, 20):
        for pitch in (4, 2, 7, -4, -9):  # the ground, and the rocks around the yard
            at = _look(ctl, turn % 360, pitch)["aim"]
            if at and nearest <= _dist(at, me) <= farthest:
                return at
    return None


def _press(ctl, **kw) -> int:
    """The key, and how many marks it sent."""
    before = _pg(ctl)["sent"]
    ctl.call("ping_press", **kw)
    time.sleep(0.15)  # the key counts in the next frame
    return _pg(ctl)["sent"] - before


def _pixel(path: str, x: float, y: float) -> tuple:
    """Of one of winshot's pictures; x and y from the lower left corner to (1, 1)."""
    with open(path, "rb") as f:
        data = f.read()
    w, h = struct.unpack(">II", data[16:24])
    raw = zlib.decompress(data[41:41 + struct.unpack(">I", data[33:37])[0]])
    at = min(int((1 - y) * h), h - 1) * (w * 3 + 1) + 1 + min(int(x * w), w - 1) * 3
    return tuple(raw[at:at + 3])


def test_pings(keep: bool = False) -> bool:
    ok = True

    def check(good, what: str) -> bool:
        nonlocal ok
        ok &= _check(good, what)
        return bool(good)

    def gap() -> None:
        time.sleep(0.6)  # a player can point twice a second

    def points(ctl, player: int, at: list) -> bool:
        """This player's mark comes to this place."""
        return bool(_wait(lambda: (m := _mark(ctl, player)) and _dist(m["at"], at) < 0.5, 3, 0.1))

    try:
        hp, h = _start_host(fresh=True)
        h.call("tweaks", set={"emotes": 1, "chat": 1})
        s = _pg(h)
        check(not s["broken"] and s["key"] == "mouse_middle", f"the key is the middle mouse button: {s['key_text']!r}")
        if h.call("state")["net"]["peers"]:
            _log("the client is connected already, at its menu: alone comes at the end")
        else:
            at, sent, marks = _aim(h, 10, 80), _press(h), _pg(h)["marks"]
            check(at is not None and sent == 0 and not marks, f"alone: nothing happens (looks at {at}, sent {sent}, marks {marks})")

        # Somebody comes in while the host points all the time.
        cp, c = _begin_client()
        end = time.time() + 240
        while not _joined(c.call("state")):
            if time.time() > end:
                raise TimeoutError("the client didn't join")
            _press(h)
            time.sleep(0.3)
        _log(f"the host pointed {_pg(h)['sent']} times while the client came in, which heard {_pg(c)['heard']}")
        c.call("tweaks", set={"emotes": 1, "chat": 1})
        time.sleep(9)
        check(not _pg(h)["marks"] and not _pg(c)["marks"] and not _pg(c)["broken"], "all of these are gone again, and nothing broke")
        windows = {"host": winshot.main_window(hp.pid), "client": winshot.main_window(cp.pid)}

        def shot(tag: str, name: str) -> str:
            path = str(qc.RUNS / tag / f"ping_{name}.png")
            winshot.capture_png(windows[tag], path)
            return path

        check(bool(_wait(lambda: _pg(h)["free"] and _pg(c)["free"], 10)), "both walk around")

        # One points, and the other sees it there.
        first = _aim(c, 12, 80)
        if not check(first is not None, f"the client looks at something: {first}"):
            return False
        mine = c.call("state")["player"]["pos"]
        h.call("teleport", pos=[mine[0], mine[1] + 0.3, mine[2]])
        time.sleep(1)
        to = [b - a for a, b in zip(h.call("state")["player"]["pos"], first)]
        there_yaw = math.degrees(math.atan2(to[0], to[2]))
        h.call("look", yaw=there_yaw, pitch=0)
        sounds = [_pg(x)["sounds"] for x in (h, c)]
        began = time.time()
        check(_press(c) == 1, "the client presses it")
        there = _wait(lambda: _mark(h, 1), 2, 0.05)
        if not check(bool(there), f"and the host has a mark after {time.time() - began:.2f} s"):
            return False
        check(_dist(there["at"], first) < 0.5 and _dist(_mark(c, 1)["at"], first) < 0.5, f"both where the client looked: {there['at']}, {first}")
        check(len(_pg(h)["marks"]) == 1 and there["object"] and there.get("scene") == "World", f"one mark, with its object for the map in the world's scene: {there.get('scene')!r}")
        time.sleep(0.5)
        s, there = _pg(h), _mark(h, 1)
        eye = [a + b for a, b in zip(h.call("state")["player"]["pos"], (0, EYES, 0))]
        metres, said = int(_dist(there["at"], eye)), there["text"]
        check("client" in said and any(f"{metres + off} m" in said for off in (-1, 0, 1)), f"with the name and the distance: {said!r}")
        check(s["drawn"] and not there["edge"] and there["by_game"][2] > 0 and abs(there["x"] - there["by_game"][0]) + abs(there["y"] - there["by_game"][1]) < 0.01,
              f"on the screen where the game has that place: {there['x']:.3f} {there['y']:.3f}, {there['by_game']}")
        rgb = _pixel(shot("host", "one"), there["x"] + 0.21 * _PIN * 9 / 16, there["y"] + 82 / 128 * _PIN)
        check(all(abs(a - b) < 40 for a, b in zip(rgb, _COLORS[1])), f"in the client's colour: {rgb}")
        check([_pg(x)["sounds"] - n for x, n in zip((h, c), sounds)] == [1, 1], "and each has heard it once")
        shot("client", "own")
        h.call("look", yaw=there_yaw + 180, pitch=0)
        time.sleep(0.3)
        behind = _mark(h, 1)
        check(behind and behind["edge"] and not 0.1 < behind["x"] < 0.9 and abs(abs(behind["turn"]) - 90) < 30, f"with their back to it, it is at the side: {behind}")
        shot("host", "behind")
        gone = bool(_wait(lambda: not _mark(h, 1), 12, 0.05))
        check(gone and 7.5 < time.time() - began < 9, f"gone after {time.time() - began:.1f} s")
        check(bool(_wait(lambda: not _pg(h)["drawn"] and not _pg(c)["marks"], 2)), "on both, with nothing left on the screen")

        # A new one takes the old one's place; nobody can do it faster than twice a second.
        check(_aim(c, 12, 80) is not None and _press(c) == 1, "the client points")
        second = _aim(c, 6, 80, 180)
        gap()
        before = _pg(c)["sent"]
        for _ in range(3):
            c.call("ping_press")
            time.sleep(0.08)  # a frame or two each: less than half a second in all
        check(second is not None and _pg(c)["sent"] == before + 1, "and at another place, three times at once: that is one")
        check(points(h, 1, second) and len(_pg(h)["marks"]) == 1, "the host has the new place only")

        # Both at once.
        gap()
        both = _aim(h, 12, 80), _aim(c, 12, 80)
        for ctl in (h, c):
            ctl.call("ping_press")
        check(all([points(x, p, both[p]) for x in (h, c) for p in (0, 1)]), "both point at once: each has both marks")
        check(len({m["color"] for m in _pg(c)["marks"]}) == 2, "in two colours")
        time.sleep(0.4)
        shot("host", "two")
        shot("client", "two")

        # And at the same place.
        time.sleep(1)
        for ctl in (h, c):
            ctl.call("ping_send", at=both[0])
        check(all([points(x, p, both[0]) for x in (h, c) for p in (0, 1)]), "both at the same place")
        time.sleep(0.4)
        marks = _pg(h)["marks"]
        check(all(m.get("stacked") for m in marks) and sorted(round(m["pin_turn"]) for m in marks) == [-30, 30], f"their pins lean apart, and the names are above each other: {marks}")
        shot("host", "stacked")

        # Where there is nothing, and when the player doesn't walk around.
        gap()
        sky = next((yaw for yaw in range(0, 360, 30) if _look(c, yaw, -75)["aim"] is None), None)
        check(sky is not None and _press(c) == 0, f"into the sky: nothing (yaw {sky})")
        _aim(c, 6, 80)
        c.call("emote_key", vk=VK_RETURN)
        check(bool(_wait(lambda: _chat(c)["open"], 3)) and _press(c) == 0, "while typing: nothing")
        c.call("emote_key", vk=VK_ESCAPE)
        check(bool(_wait(lambda: _pg(c)["free"], 3)), "walking again")
        pad = Pad(c)
        pad.let_go()
        for button, menu in (("start", "the pause menu"), ("select", "the map")):
            h.call("ping_press")  # the other goes on
            pad.press(button)
            check(bool(_wait(lambda: not _em(c)["walks"], 4)), f"{button} opens {menu}")
            time.sleep(0.6)
            check(_press(c) == 0, f"in {menu}: nothing")
            check(bool(_wait(lambda: _mark(c, 0), 2)) and not _pg(c)["drawn"], "and the host's mark isn't drawn over it")
            if button == "select":
                hosts = lambda m: all(abs(a * 255 - b) < 2 for a, b in zip(m["color"], _COLORS[0]))  # the client's own may still be there
                seen = _wait(lambda: [m for m in _marks(c, _PLACE) if m["shown"] and hosts(m)], 2)
                x, z, wide, deep = c.call("map")["world"]
                at = (_mark(c, 0) or {}).get("at")
                check(at and seen and len(seen) == 1 and abs(seen[0]["at"][0] - (at[0] - x) / wide) + abs(seen[0]["at"][1] - (at[2] - z) / deep) < 0.01, f"but on it, there and in the host's colour: {seen}, {at}")
            shot("client", "in_" + menu.split()[-1])
            for close in ("b", button, "b"):
                if not _em(c)["walks"]:
                    pad.press(close)
                    _wait(lambda: _em(c)["walks"], 3)
            check(_em(c)["walks"], f"{menu} is closed again")
            gap()

        # On the wheel, with the mouse and with a controller.
        check(bool(_wait(lambda: _pg(c)["free"], 5)), "walking again")
        aim = _aim(c, 6, 80)
        before, played = _pg(c)["sent"], [_em(x)["shown"] for x in (h, c)]
        c.call("emote_key", vk=_em(c)["vk"])
        check(bool(_wait(lambda: "point" in _em(c)["on_page"], 3)), "the wheel has it")
        slot, slices = _em(c)["on_page"].index("point"), max(6, len(_em(c)["on_page"]))
        check(_press(c) == 0, "the key does nothing on the wheel")
        c.call("emote_point", slot=slot)
        time.sleep(0.5)
        check("Point here" in _em(c)["wheel_text"] and "Stand in front" not in _em(c)["wheel_text"], f"and says so: {_em(c)['wheel_text']!r}")
        shot("client", "wheel")
        c.call("emote_point", slot=slot, click=True)
        check(bool(_wait(lambda: _pg(c)["sent"] == before + 1, 2, 0.1)) and points(h, 1, aim), "chosen with the mouse")
        check([_em(x)["shown"] for x in (h, c)] == played, "nobody plays an emote for it")
        gap()
        check(bool(_wait(lambda: _em(c)["free"] and not _em(c)["actions_off"], 5)), "walking again")
        pad.press("up")
        angle = math.tau * slot / slices
        pad.hold(400, left=(math.sin(angle), math.cos(angle)))
        time.sleep(0.5)
        check(_em(c)["point"] == slot, f"a stick points at it: {_em(c)['point']}")
        pad.press("a", 200)
        check(bool(_wait(lambda: _pg(c)["sent"] == before + 2, 2, 0.1)), "chosen with A")
        check(bool(_wait(lambda: _em(c)["free"] and not _em(c)["actions_off"], 5)), "and walking again")

        # No emote: with these turned off it is still there.
        c.call("tweaks", set={"emotes": 0})
        gap()
        check(_press(c) == 1, "with emotes turned off the key still points")
        gap()
        before = _pg(c)["sent"]
        pad.press("up")
        check(_pg(c)["sent"] == before + 1 and not _em(c)["open"], "and the wheel's button on the controller does, without a wheel")
        c.call("tweaks", set={"emotes": 1})

        # What another PC could send.
        time.sleep(8.5)
        x, y, z = h.call("state")["player"]["pos"]
        was = _pg(h)
        for bad in ([1e30, 0, 0], [0, -1e39, 0], [x, y, 50_000]):
            c.call("ping_send", at=bad)
        time.sleep(1.5)  # most of them Guard refuses before they are heard
        check(not _pg(h)["marks"] and _pg(h)["shown"] == was["shown"], "places outside of any world are left out")
        for n in range(10):
            c.call("ping_send", at=[x + n, y, z + 20], times=100)
        c.call("ping_send", at=[x, y, z + 30])
        check(bool(_wait(lambda: (m := _mark(h, 1)) and _dist(m["at"], [x, y, z + 30]) < 0.1, 10, 0.1)), "1001 at once: the last one counts")
        now = _pg(h)
        check(now["heard"] - was["heard"] >= 1000 and now["shown"] - was["shown"] <= 15 and now["sounds"] - was["sounds"] <= 15 and not now["broken"],
              f"{now['heard'] - was['heard']} came, {now['shown'] - was['shown']} were shown")

        # A robot: one can walk through it, but point at it.
        me = c.call("state")["player"]["pos"]
        hit = None
        for robot in sorted((r["pos"] for r in _robots(c)[0].values()), key=lambda p: _dist(p, me))[:4]:
            for dx, dz in ((4, 0), (-4, 0), (0, 4), (0, -4)):
                c.call("teleport", pos=[robot[0] + dx, robot[1] + 0.5, robot[2] + dz])
                time.sleep(0.7)
                me = c.call("state")["player"]["pos"]
                d = [robot[0] - me[0], robot[1] + 0.4 - me[1] - EYES, robot[2] - me[2]]
                at = _look(c, math.degrees(math.atan2(d[0], d[2])), -math.degrees(math.atan2(d[1], math.hypot(d[0], d[2]))))["aim"]
                if at and _dist(at, [robot[0], robot[1] + 0.4, robot[2]]) < 1.2:
                    hit = at
                    break
            if hit:
                break
        check(hit is not None and _press(c) == 1, f"a robot can be pointed at: {hit}")
        time.sleep(0.4)
        shot("client", "robot")

        # Whoever leaves takes their mark along.
        check(bool(_wait(lambda: _mark(h, 1), 2)), "the host has that mark")
        c.call("mp_leave")
        check(bool(_wait(lambda: not _pg(h)["marks"], 4)) and bool(_wait(lambda: not _pg(h)["drawn"], 1)), "the client leaves, and their mark is gone")
        _aim(h, 6, 80)
        check(bool(_wait(lambda: not h.call("state")["net"]["peers"], 10)) and _press(h) == 0, "alone again: nothing")
        check(not any(_pg(x)[k] for x in (h, c) for k in ("broken", "map_broken", "sound_broken")), "nothing broke")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
