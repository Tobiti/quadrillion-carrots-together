"""The boomerangs of the other player in the air, and the plane of their air strike (src/qcmp/Throws.cs)."""
from __future__ import annotations

import math
import time
from concurrent.futures import ThreadPoolExecutor

import qc
import winshot
from pad import Pad
from tests import _blasts, _check, _joined, _log, _peer, _to_menu, _tune, _wait, start_pair
from tests_shots import _off_the_way, _same_world, _shots, _watched

AIR_STRIKE, BOOMERANG = 4, 7  # their ToolTypes
AT_ONCE = 3                   # boomerangs of one player, with the last upgrade
SHOT, THROWN, PLANE = "102", "104", "105"  # messages


def _throws(ctl) -> dict:
    return ctl.call("throws")


def _heard(ctl, *which) -> list[int]:
    events = ctl.call("heard")["events"]
    return [events.get(k, 0) for k in which]


def _ready(h, c, tool: int) -> tuple[dict, object, bool]:
    """Both hold this and see that of the other. Returns how the host stood, and a function for places in front of it."""
    c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
    h.wait_for(lambda s: (p := _peer(s, 1)) is not None and p["in_game"], "host sees client", 30)
    s = h.call("state")["player"]
    base, yaw = s["pos"], math.radians(s["yaw"])
    ahead = lambda far, right=0.0, up=0.0: [base[0] + math.sin(yaw) * far + math.cos(yaw) * right, base[1] + up, base[2] + math.cos(yaw) * far - math.sin(yaw) * right]
    for ctl, right in ((h, -3), (c, 3)):  # apart: a figure that stands where the player is isn't shown, and has no tool
        ctl.call("teleport", pos=ahead(0, right, 0.3))
        ctl.call("equip", tool=tool)
    return s, ahead, _check(_wait(lambda: all((_peer(ctl.call("state"), other) or {}).get("avatar_tool") == tool for ctl, other in ((h, 1), (c, 0))), 10),
                            "both hold it, and see that of the other")


def _stand(ctl, pos: list, yaw: float, pitch: float) -> None:
    ctl.call("teleport", pos=pos)
    ctl.call("look", yaw=yaw, pitch=pitch)


def _all_upgrades(h, name: str) -> None:
    for u in [u for u in h.call("upgrades")["items"] if name in u["id"].lower()]:
        for _ in range(12):
            now = next(x for x in h.call("upgrades")["items"] if x["id"] == u["id"])
            if "coins" not in now and now["level"] > 0:
                break
            h.call("upgrade", id=u["id"])
        _log(f"upgrade {u['id']}: level {now['level']}")
    time.sleep(1.5)


def _beside(who: str, real: list, seen: list, after: float, near: float) -> bool:
    """[(ms, pos)] of the real one and of its copy: it goes the same way a moment later."""
    began = seen[0][0]
    off = [_off_the_way(real, pos, ms) for ms, pos in seen if ms - began > after]
    late = sorted(t for _, t in off)
    _log(f"{who}: at first {_off_the_way(real, seen[0][1], began)[0]:.2f} m beside the real way, later {max((d for d, _ in off), default=-1):.2f} m at most; "
         f"{late[len(late) // 2] if late else -1:.0f} ms behind the real one")
    return _check(off and max(d for d, _ in off) < near, f"{who}: it goes the way of the real one") & _check(late and -50 < late[len(late) // 2] < 400, f"{who}: and is where that was a moment ago")


def _one_throw(who: str, pad, watcher, player: int, bounces: bool = False) -> bool:
    """One boomerang: what the other player sees of it, and of the hand it came from."""
    thrower, ok = pad.c, True
    a, b, told = _throws(thrower), _throws(watcher), [_heard(x, THROWN)[0] for x in (thrower, watcher)]
    mine, theirs = _watched(pad, watcher, 6, _throws)  # after a wall it is longer on its way back
    real = [(s["ms"], s["own"][0]["pos"]) for s in mine if s["own"]]
    seen = [(s["ms"], s["copies"][0]) for s in theirs if s["copies"]]
    ok &= _check(len(real) > 5 and max(len(s["own"]) for s in mine) == 1, f"{who}: the trigger throws one boomerang ({len(real)} looks at it in {real[-1][0] - real[0][0] if real else 0:.0f} ms)")
    ok &= _check(len(seen) > 5 and max(len(s["copies"]) for s in theirs) == 1, f"{who}: the other player sees one, too ({len(seen)} looks at it)")
    if not ok:
        return False
    ok &= _check(all(x["only_looks"] and x["player"] == player for _, x in seen), f"{who}: it is theirs, and has no script, no body and no collider")
    # Told of a hit it can be a bit beyond the wall already, and goes back beside the real way for a moment.
    ok &= _beside(who, real, [(ms, x["pos"]) for ms, x in seen], 400, 1.5 if bounces else 0.5)
    gone_there, gone_here = (next((s["ms"] for s in reversed(seen_) if s[key]), 0) for seen_, key in ((mine, "own"), (theirs, "copies")))
    ok &= _check(not mine[-1]["own"] and not theirs[-1]["copies"] and abs(gone_here - gone_there) < 600, f"{who}: once it is caught, it is gone there, too ({gone_here - gone_there:.0f} ms later)")
    hand = [bool(s["copies"]) == (player in s["empty_hands"]) for s in theirs]
    ok &= _check(hand.count(False) <= 4 and not theirs[-1]["empty_hands"], f"{who}: the hand is empty as long as it flies ({hand.count(False)} of {len(hand)} looks say something else)")
    time.sleep(0.5)
    a2, b2, now = _throws(thrower), _throws(watcher), [_heard(x, THROWN)[0] for x in (thrower, watcher)]
    hits = a2["hits_sent"] - a["hits_sent"]
    ok &= _check(a2["sent"] - a["sent"] == 1 == b2["shown"] - b["shown"] and now[1] - told[1] == 2 + hits and now[0] == told[0] and not b2["broken"],
                 f"{who}: a message for the throw, one for the end, {hits} for hits, and none back")
    return ok & _check(hits > 0 or not bounces, f"{who}: it hit something {hits} times")


def test_boomerangs(keep: bool = False) -> bool:
    """A boomerang thrown with the trigger is seen by the other player: one copy that only looks like it, flies out, bounces and comes back as
    the real one does, and until then the hand is empty. Also three at once, with the tool changed meanwhile, and when its thrower goes."""
    ok = True
    hp, cp, h, c = start_pair()
    pads = Pad(h), Pad(c)
    try:
        s, ahead, same = _ready(h, c, BOOMERANG)
        ok &= same

        def stand(pitch: float, up: float = 0.3) -> None:
            for ctl, right in ((h, -3), (c, 3)):
                _stand(ctl, ahead(0, right, up), s["yaw"], pitch)
            time.sleep(1.5 if up < 1 else 0)
        for pitch in (-20, 0):  # over the yard, and into the carrots in front
            stand(pitch)
            ok &= _one_throw("host", pads[0], c, 0)
            ok &= _one_throw("client", pads[1], h, 1)
        # Straight down out of the air: it hits the ground and comes back from there.
        for who, pad, watcher, player in (("host", pads[0], c, 0), ("client", pads[1], h, 1)):
            stand(85, 7)
            ok &= _one_throw(f"{who}, at the ground", pad, watcher, player, bounces=True)
        ok &= _same_world(h, c, ahead(8), "after six boomerangs")

        # Pictures: the client stands aside and sees the host throw.
        stand(-10)
        _stand(c, ahead(-3, 6, 0.3), math.degrees(math.atan2(*(a - b for a, b in zip(ahead(4)[::2], ahead(-3, 6)[::2])))), 0)
        time.sleep(1.5)
        win = winshot.main_window(cp.pid)
        winshot.capture_png(win, str(qc.RUNS / "client" / "boomerang_held.png"))
        pads[0].hold(60, rt=1)
        ok &= _check(_wait(lambda: _throws(c)["copies"], 2, 0.01), "the client sees one more")
        for n in range(4):
            there = [[round(v, 1) for v in x["pos"]] for x in _throws(c)["copies"]]
            winshot.capture_png(win, str(qc.RUNS / "client" / f"boomerang_{n}.png"))
            _log(f"screenshot {qc.RUNS / 'client' / f'boomerang_{n}.png'}: boomerangs at {there}")
        time.sleep(3)

        # Every upgrade: three at once, 30 m far, in every direction, where there are walls and fences. Both hold the trigger down.
        _all_upgrades(h, "boomerang")
        ctls = (h, c)
        was, told = [_throws(x) for x in ctls], [_heard(x, THROWN)[0] for x in ctls]
        for ctl in ctls:
            ctl.call("cost")  # from here on

        def rapid(pad, right: float) -> tuple[int, int, bool]:
            most, empty, looks = 0, 0, True
            for turn in range(8):
                _stand(pad.c, ahead(0, right, 0.3), s["yaw"] + turn * 45, -5)
                end = time.time() + 3
                while time.time() < end:
                    pad.hold(1000, rt=1)
                    now = _throws(pad.c)
                    most, looks = max(most, len(now["copies"])), looks and all(x["only_looks"] for x in now["copies"])
                    empty += bool(now["empty_hands"]) and len(now["copies"]) < AT_ONCE - 1  # it may be told of the third before it counts the copies
                    time.sleep(0.1)
            pad.let_go()
            return most, empty, looks
        with ThreadPoolExecutor(2) as pool:
            flown = list(pool.map(rapid, pads, (-3, 3)))
        cost = [x.call("cost") for x in ctls]
        over = _wait(lambda: not any(_throws(x)["copies"] or _throws(x)["own"] for x in ctls), 16)
        ok &= _check(over, "all of them are back once both stop")
        time.sleep(1)
        now = [_throws(x) for x in ctls]
        sent, shown, hits = ([n[k] - w[k] for n, w in zip(now, was)] for k in ("sent", "shown", "hits_sent"))
        _log(f"host threw {sent[0]}, client {sent[1]}, which hit something {hits} times; copies at once: {[f[0] for f in flown]}, made in all: {[n['bodies'] for n in now]}; "
             f"the mod took {[x['all']['ms'] for x in cost]} ms of a frame, {[x['world']['worst_ms'] for x in cost]} ms at worst in the world, in {[x['frames'] for x in cost]} frames")
        ok &= _check(min(sent) > 8 and sent == shown[::-1], f"each one is seen once by the other: thrown {sent}, seen {shown}")
        ok &= _check([_heard(x, THROWN)[0] - t for x, t in zip(ctls, told)] == [2 * n + k for n, k in zip(sent, hits)][::-1], "and told of with two messages, and one for each hit")
        # The next can be on its way before the copy of the one that was just caught is gone.
        ok &= _check(all(AT_ONCE <= f[0] <= 2 * AT_ONCE and f[2] for f in flown) and max(n["bodies"] for n in now) <= 2 * AT_ONCE and not any(n["broken"] for n in now), f"only looks, {AT_ONCE} at once")
        ok &= _check(sum(f[1] for f in flown) <= 6, f"the hand isn't empty before the third is thrown ({[f[1] for f in flown]} looks say something else)")
        ok &= _check(not any(n["empty_hands"] for n in now), "and holds one again at the end")
        ok &= _same_world(h, c, ahead(15), "after those")

        # Another tool in the hand meanwhile: that one is seen, and the boomerang comes back all the same.
        stand(-20)
        pads[0].hold(60, rt=1)
        ok &= _check(_wait(lambda: _throws(c)["copies"], 2, 0.02), "the host throws one more")
        h.call("equip", tool=1)
        ok &= _check(_wait(lambda: (_peer(c.call("state"), 0) or {}).get("avatar_tool") == 1, 5, 0.05) and not _throws(c)["empty_hands"], "and takes another tool, which the client sees")
        ok &= _check(_wait(lambda: not _throws(c)["copies"] and not _throws(h)["own"], 8, 0.1), "the boomerang comes back to them")
        h.call("equip", tool=BOOMERANG)

        # Someone who throws and goes: nobody is there to catch it. What is thrown while they load isn't seen later.
        stand(-20)
        pads[1].hold(60, rt=1)
        ok &= _check(_wait(lambda: _throws(h)["copies"], 2, 0.02), "the client throws, and the host sees it")
        _tune(c, auto_join=False)
        worlds, shown = h.call("state")["net"]["join"]["worlds_sent"], _throws(c)["shown"]
        _to_menu(c, "client")
        ok &= _check(_wait(lambda: not _throws(h)["copies"], 3), "the client goes, and so does the host's copy of it")
        _tune(c, auto_join=True)
        ok &= _check(_wait(lambda: h.call("state")["net"]["join"]["worlds_sent"] > worlds, 60, 0.1), "the host sends its world")
        pads[0].hold(60, rt=1)
        ok &= _check(not _joined(c.call("state")), "the host throws while the client still loads")
        c.wait_for(_joined, "client joined", timeout=120)
        time.sleep(3)
        ok &= _check(_throws(c)["shown"] == shown and not _throws(c)["empty_hands"], "the client doesn't see that one when it is there")
        pads[0].hold(60, rt=1)
        ok &= _check(_wait(lambda: _throws(c)["shown"] > shown, 5), "but the next one, in the world it just loaded")
        ok &= _check(_wait(lambda: not _throws(c)["copies"], 8) and not _throws(c)["broken"], "and that it comes back")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _in_the_air(ctl) -> dict:
    return {"t": _throws(ctl), "s": _shots(ctl)}


def _strike(pad, timeout: float = 90) -> bool:
    """Calls a plane, as soon as the tool is ready again."""
    was, end = _throws(pad.c)["planes_sent"], time.time() + timeout
    while time.time() < end:
        pad.press("rt")
        if _wait(lambda: _throws(pad.c)["planes_sent"] > was, 0.5, 0.05):
            return True
    return False


def test_airstrike(keep: bool = False) -> bool:
    """The plane of an air strike flies over in the other player's game as well, with its bombs, and all of it only looks like that: one
    explosion for each bomb, and the same carrots in both games. Also two at once, and one whose player goes."""
    ok = True
    hp, cp, h, c = start_pair()
    pads = Pad(h), Pad(c)
    try:
        s, ahead, same = _ready(h, c, AIR_STRIKE)
        ok &= same
        for ctl, right in ((h, -2), (c, 2)):
            _stand(ctl, ahead(0, right, 0.3), s["yaw"], -15)
        time.sleep(1.5)

        # One of each player. The plane is there for about 4 s, after half a second.
        for who, pad, watcher, player, process in (("host", pads[0], c, 0, cp), ("client", pads[1], h, 1, hp)):
            caller = pad.c
            a, b, blasts = _in_the_air(caller), _in_the_air(watcher), [_blasts(x) for x in (caller, watcher)]
            told = [_heard(x, SHOT, PLANE) for x in (caller, watcher)]
            win = winshot.main_window(process.pid)
            end = []

            def look(ctl) -> list:
                seen, shot = [], 0
                while not end or time.time() < end[0]:
                    seen.append(_in_the_air(ctl))
                    if ctl is watcher and shot < 5 and seen[-1]["t"]["planes"] and len(seen) % 8 == 0:
                        path = qc.RUNS / ("client" if process is cp else "host") / f"airstrike_{shot}.png"
                        winshot.capture_png(win, str(path))
                        _log(f"screenshot {path}: plane at {seen[-1]['t']['planes'][0]['pos']}, {sum(x['bomb'] for x in seen[-1]['s']['copies'])} bombs")
                        shot += 1
                return seen
            with ThreadPoolExecutor(2) as pool:
                looks = [pool.submit(look, x) for x in (caller, watcher)]
                called = _strike(pad)
                end.append(time.time() + (9 if called else 0))
                mine, theirs = (x.result() for x in looks)
            if not (good := _check(called, f"{who}: the trigger calls a plane")):
                ok = False
                continue
            real = [(x["t"]["ms"], x["t"]["own_planes"][0]["pos"]) for x in mine if x["t"]["own_planes"]]
            seen = [(x["t"]["ms"], x["t"]["planes"][0]) for x in theirs if x["t"]["planes"]]
            good &= _check(len(real) > 5 and len(seen) > 5, f"{who}: it flies over in both games ({len(real)} and {len(seen)} looks at it)")
            if good:
                good &= _check(all(p["only_looks"] and p["player"] == player for _, p in seen), f"{who}: the other's is only looks")
                good &= _beside(f"{who}'s plane", real, [(ms, p["pos"]) for ms, p in seen], 0, 1)
            bombs = [[x["s"] for x in looks_] for looks_ in (mine, theirs)]
            most = max(len(x["own"]) for x in bombs[0]), max(sum(y["bomb"] for y in x["copies"]) for x in bombs[1])
            good &= _check(most[0] > 1 and abs(most[0] - most[1]) <= 1 and all(y["only_looks"] for x in bombs[1] for y in x["copies"]), f"{who}: bombs in the air at once: {most[0]}, seen by the other {most[1]}, which are only looks")
            good &= _check(not theirs[-1]["t"]["planes"] and not theirs[-1]["s"]["copies"] and not mine[-1]["t"]["own_planes"], f"{who}: and then all of it is gone")
            a2, b2 = _in_the_air(caller), _in_the_air(watcher)
            told = [[y - x for x, y in zip(was, _heard(ctl, SHOT, PLANE))] for ctl, was in zip((caller, watcher), told)]
            n = a2["s"]["sent"] - a["s"]["sent"]
            good &= _check(told[1] == [n, 1] and told[0] == [0, 0] and b2["s"]["shown"] - b["s"]["shown"] == n > 1, f"{who}: a message for the plane, one for each of {n} bombs, and none back")
            blasts = [{k: m - was[k] for k, m in _blasts(x).items()} for x, was in zip((caller, watcher), blasts)]
            good &= _check(blasts[0]["played"] == blasts[1]["played"] == blasts[0]["sent"] <= n and blasts[1]["sent"] == 0, f"{who}: as many explosions in both games: {blasts}")
            good &= not (b2["t"]["broken"] or b2["s"]["broken"])
            ok &= good & _same_world(h, c, ahead(20), f"after the {who}'s air strike")

        # Every upgrade: both call one at once.
        _all_upgrades(h, "strike")
        was = [_in_the_air(x) for x in (h, c)]
        with ThreadPoolExecutor(2) as pool:
            called = list(pool.map(_strike, pads))
        ok &= _check(all(called), "both call one more")
        ok &= _check(_wait(lambda: all(_throws(x)["planes"] and _throws(x)["own_planes"] for x in (h, c)), 4, 0.05), "two planes at once in both games") if all(called) else False
        ok &= _check(_wait(lambda: not any(y["planes"] or y["own_planes"] for y in map(_throws, (h, c))) and not any(y["copies"] or y["own"] for y in map(_shots, (h, c))), 15), "and all of it is gone again")
        now = [_in_the_air(x) for x in (h, c)]
        bombs = [[y["s"][k] - x["s"][k] for x, y in zip(was, now)] for k in ("sent", "shown")]
        ok &= _check(min(bombs[0]) > 6 and bombs[0] == bombs[1][::-1], f"each bomb is seen once by the other: {bombs}")
        ok &= _same_world(h, c, ahead(20), "after two at once")

        # Its player goes: the plane flies on and away.
        ok &= _check(_strike(pads[1]), "the client calls a last one")
        ok &= _check(_wait(lambda: _throws(h)["planes"], 3, 0.05), "the host sees it")
        _tune(c, auto_join=False)
        _to_menu(c, "client")
        ok &= _check(_wait(lambda: not _throws(h)["planes"] and not _shots(h)["copies"], 15) and not _throws(h)["broken"], "the client goes, and the plane flies on and away")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
