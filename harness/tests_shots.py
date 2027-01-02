"""The grenades of the other player on their way through the air (src/qcmp/Shots.cs)."""
from __future__ import annotations

import math
import time
from concurrent.futures import ThreadPoolExecutor

import qc
import winshot
from pad import Pad
from tests import _blasts, _check, _dist, _joined, _log, _peer, _repaired, _see_each_other, _stand, _to_menu, _tune, _wait, _world, start_pair
from tests_movers import _landed

LAUNCHER = 3  # its ToolType
CLUSTER = 3   # so many come out of one that goes off, with the last upgrade
MOST = 64     # copies at once


def _shots(ctl) -> dict:
    return ctl.call("shots")


def _watched(pad, watcher, seconds: float, ask=_shots) -> tuple[list, list]:
    """Presses the trigger once and looks at both games for so long: what "shots" (or ask) says in the shooter's and in the other one."""
    end = time.time() + seconds

    def look(ctl) -> list:
        seen = []
        while time.time() < end:
            seen.append(ask(ctl))
        return seen
    with ThreadPoolExecutor(2) as pool:
        other = pool.submit(look, watcher)
        pad.hold(60, rt=1)
        return look(pad.c), other.result()


def _off_the_way(real: list, pos: list, ms: float) -> tuple[float, float]:
    """How far this is from the way that the real one took ([(ms, pos)]), and how long after the real one it is there."""
    best = (math.inf, 0.0)
    for (t0, a), (t1, b) in zip(real, real[1:]):
        way = [y - x for x, y in zip(a, b)]
        size = sum(v * v for v in way)
        on = 1 + (150 / (t1 - t0) if t1 == real[-1][0] else 0)  # it went on for a moment after the last look at it
        k = 0 if size == 0 else min(max(sum((p - x) * v for p, x, v in zip(pos, a, way)) / size, 0), on)
        best = min(best, (_dist(pos, [x + v * k for x, v in zip(a, way)]), ms - t0 - (t1 - t0) * k))
    return best


def _one_shot(who: str, pad, watcher, player: int) -> bool:
    """One grenade: what the other player sees of it."""
    shooter, ok = pad.c, True
    heard = lambda ctl: {k: ctl.call("heard")["events"].get(str(k), 0) for k in (60, 73, 102)}  # CarrotBlast, Explosion, Shot
    a, b, blasts, told = _shots(shooter), _shots(watcher), [_blasts(x) for x in (shooter, watcher)], [heard(x) for x in (shooter, watcher)]
    mine, theirs = _watched(pad, watcher, 3.5)
    real = [(s["ms"], s["own"][0]["pos"]) for s in mine if s["own"]]
    seen = [(s["ms"], c) for s in theirs for c in s["copies"]]
    ok &= _check(len(real) > 5 and max(len(s["own"]) for s in mine) == 1, f"{who}: the trigger fires one grenade ({len(real)} looks at it in {real[-1][0] - real[0][0] if real else 0:.0f} ms)")
    ok &= _check(len(seen) > 5 and max(len(s["copies"]) for s in theirs) == 1, f"{who}: the other player sees one, too ({len(seen)} looks at it)")
    if not ok:
        return False
    ok &= _check(all(c["only_looks"] and c["player"] == player for _, c in seen), f"{who}: it is theirs, and has no script, no body and no collider")
    began = seen[0][0]
    off = [(_off_the_way(real, c["pos"], ms), ms - began) for ms, c in seen if not c["stopped"]]
    free = [o for o, age in off if age > 400]  # before that it comes from the figure's hands
    late = sorted(t for _, t in free)
    _log(f"{who}: in the figure's hands {off[0][0][0]:.2f} m beside the real way, later {max((d for d, _ in free), default=-1):.2f} m at most; "
         f"{late[len(late) // 2] if late else -1:.0f} ms behind the real one")
    ok &= _check(off[0][0][0] < 4 and free and max(d for d, _ in free) < 0.5, f"{who}: it flies the way of the real one")
    ok &= _check(late and -50 < late[len(late) // 2] < 400, f"{who}: and is where that was a moment ago")
    gone_there, gone_here = (next((s["ms"] for s in reversed(seen_) if s[key]), 0) for seen_, key in ((mine, "own"), (theirs, "copies")))
    ok &= _check(not theirs[-1]["copies"] and not theirs[-1]["broken"] and gone_here - gone_there < 600, f"{who}: it is gone {gone_here - gone_there:.0f} ms after the real one")

    time.sleep(1)
    told = [{k: n - t[k] for k, n in heard(x).items()} for x, t in zip((shooter, watcher), told)]
    a2, b2, blasts = _shots(shooter), _shots(watcher), [{k: n - was[k] for k, n in _blasts(x).items()} for x, was in zip((shooter, watcher), blasts)]
    ok &= _check(a2["sent"] - a["sent"] == 1 == told[1][102] and b2["shown"] - b["shown"] == 1 and b2["sent"] == b["sent"] and told[0][102] == 0,
                 f"{who}: one message for the shot, and none back")
    ok &= _check(blasts[0]["played"] == blasts[1]["played"] == 1 and blasts[0]["sent"] == 1 and blasts[1]["sent"] == 0 and told[1][73] == 1 and told[0][73] == 0,
                 f"{who}: each game has one explosion: {blasts}")
    _log(f"{who}: carrots dug up by it were told {told[1][60]} times")
    ok &= _check(told[0][60] == 0, f"{who}: and no blast comes back")
    return ok


def _same_world(h, c, at: list, what: str) -> bool:
    fields = lambda ctl: [(f["id"], f["sold"], f["pulled"]) for f in _world(ctl)["fields"]]
    same = lambda x, y: all(x[k] == y[k] for k in ("lying", "lying_hash", "in_ground", "ground_hash"))
    fixed = _repaired(h, c)
    for _ in range(3):  # the carrot check may have to put something right
        x, y = _landed(h, c, at, radius=40)
        if same(x, y):
            break
    _wait(lambda: fields(h) == fields(c), 8)
    _log(f"{what}: the carrot check put right until now: {fixed}, meanwhile: {_repaired(h, c)}")
    ok = _check(same(x, y), f"{what}: the same carrots lie and grow there: host {x}, client {y}")
    return ok & _check(fields(h) == fields(c), f"{what}: and every field says the same")


def _ready(h, c, tool: int) -> tuple[dict, object, bool]:
    """Both hold this and see that of the other. Returns how the host stood, and a function for places in front of it."""
    _see_each_other(h, c)
    s = h.call("state")["player"]
    base, yaw = s["pos"], math.radians(s["yaw"])
    ahead = lambda far, right=0.0, up=0.0: [base[0] + math.sin(yaw) * far + math.cos(yaw) * right, base[1] + up, base[2] + math.cos(yaw) * far - math.sin(yaw) * right]
    for ctl, right in ((h, -3), (c, 3)):  # apart: a figure that stands where the player is isn't shown, and has no tool
        ctl.call("teleport", pos=ahead(0, right, 0.3))
        ctl.call("equip", tool=tool)
    return s, ahead, _check(_wait(lambda: all((_peer(ctl.call("state"), other) or {}).get("avatar_tool") == tool for ctl, other in ((h, 1), (c, 0))), 10),
                            "both hold it, and see that of the other")


def _all_upgrades(h, name: str) -> None:
    for u in [u for u in h.call("upgrades")["items"] if name in u["id"].lower()]:
        for _ in range(12):
            now = next(x for x in h.call("upgrades")["items"] if x["id"] == u["id"])
            if "coins" not in now and now["level"] > 0:
                break
            h.call("upgrade", id=u["id"])
        _log(f"upgrade {u['id']}: level {now['level']}")
    time.sleep(1.5)


def test_grenades(keep: bool = False) -> bool:
    """A grenade from the launcher, fired with the trigger, is seen on its way by the other player: one copy for each, that only looks like it
    and is gone when the real one goes off. Also with every upgrade, by both at once, and while one of them comes or goes."""
    ok = True
    hp, cp, h, c = start_pair()
    pads = Pad(h), Pad(c)
    try:
        s, ahead, same = _ready(h, c, LAUNCHER)
        ok &= same

        def stand(h_pitch: float, c_pitch: float) -> None:
            for ctl, right, pitch in ((h, -2, h_pitch), (c, 2, c_pitch)):
                _stand(ctl, ahead(0, right, 0.3), s["yaw"], pitch)
            time.sleep(1.5)

        # One at a time, up and over the yard; then into the carrots in front.
        for h_pitch, c_pitch in ((-35, -35), (0, 0)):
            stand(h_pitch, c_pitch)
            ok &= _one_shot("host", pads[0], c, 0)
            ok &= _one_shot("client", pads[1], h, 1)
        ok &= _same_world(h, c, ahead(10), "after four grenades")

        # Pictures: the client stands aside and sees the host fire, and the grenade in the air.
        stand(-40, 0)
        c.call("teleport", pos=ahead(-3, 7, 0.3))
        c.call("look", yaw=math.degrees(math.atan2(*(a - b for a, b in zip(ahead(5)[::2], ahead(-3, 7)[::2])))), pitch=-12)
        time.sleep(1.5)
        win = winshot.main_window(cp.pid)
        pads[0].hold(60, rt=1)
        ok &= _check(_wait(lambda: _shots(c)["copies"], 2, 0.01), "the client sees one more grenade")
        for n in range(4):
            there = [[round(v, 1) for v in x["pos"]] for x in _shots(c)["copies"]]
            winshot.capture_png(win, str(qc.RUNS / "client" / f"grenade_{n}.png"))
            _log(f"screenshot {qc.RUNS / 'client' / f'grenade_{n}.png'}: grenades at {there}")
        time.sleep(3)

        # Every upgrade of the launcher, and both hold the trigger down.
        _all_upgrades(h, "grenade")
        stand(-30, -30)
        ctls = (h, c)
        was, blasts = [_shots(x) for x in ctls], [_blasts(x) for x in ctls]
        heard = lambda ctl: ctl.call("heard")["events"].get("102", 0)
        told = [heard(x) for x in ctls]
        for ctl in ctls:
            ctl.call("cost")  # from here on

        def rapid(pad) -> tuple[int, int, bool]:
            most, looks, end = 0, True, time.time() + 12
            while time.time() < end:
                pad.hold(1000, rt=1)
                now = _shots(pad.c)
                most, looks = max(most, len(now["copies"])), looks and all(x["only_looks"] for x in now["copies"])
                time.sleep(0.1)
            pad.let_go()
            return most, now["bodies"], looks
        with ThreadPoolExecutor(2) as pool:
            flown = list(pool.map(rapid, pads))
        cost = [x.call("cost") for x in ctls]
        over = _wait(lambda: not any(_shots(x)["copies"] or _shots(x)["own"] for x in ctls), 12)
        ok &= _check(over, "all of them are gone once both stop")
        time.sleep(1.5)
        now = [_shots(x) for x in ctls]
        sent, shown = ([n[k] - w[k] for n, w in zip(now, was)] for k in ("sent", "shown"))
        _log(f"rapid fire: host fired {sent[0]}, client {sent[1]} (with what they split into); copies at once: {[f[0] for f in flown]}, made in all: {[n['bodies'] for n in now]}; "
             f"the mod took {[x['all']['ms'] for x in cost]} ms of a frame, {[x['world']['worst_ms'] for x in cost]} ms at worst in the world, in {[x['frames'] for x in cost]} frames")
        ok &= _check(min(sent) > 8 and sent == shown[::-1], f"each one is seen once by the other: fired {sent}, seen {shown}")
        ok &= _check([heard(x) - t for x, t in zip(ctls, told)] == sent[::-1], "and was told once")
        ok &= _check(all(f[2] for f in flown) and max(n["bodies"] for n in now) <= MOST and not any(n["broken"] for n in now), f"only looks, never more than {MOST}")
        blasts = [{k: n - w[k] for k, n in _blasts(x).items()} for x, w in zip(ctls, blasts)]
        ok &= _check(blasts[0]["played"] == blasts[1]["played"] == blasts[0]["sent"] + blasts[1]["sent"] > min(sent), f"as many explosions in both games: {blasts}")
        ok &= _check(sent[0] >= (1 + CLUSTER) * 3, f"with the last upgrade each splits into {CLUSTER}, and they are told as well ({sent[0]} in all)")
        ok &= _same_world(h, c, ahead(20), "after the rapid fire")

        # Someone who fires and goes: the grenade flies on and ends by itself. What is fired while they load isn't seen later.
        stand(-30, -75)
        pads[1].hold(60, rt=1)
        ok &= _check(_wait(lambda: _shots(h)["copies"], 2, 0.02), "the client fires upwards, and the host sees it")
        _tune(c, auto_join=False)
        worlds, shown = h.call("state")["net"]["join"]["worlds_sent"], _shots(c)["shown"]
        _to_menu(c, "client")
        ok &= _check(_wait(lambda: not _shots(h)["copies"], 10), "the client goes, and the host's copy of its grenade is gone within 10 s")
        _tune(c, auto_join=True)
        ok &= _check(_wait(lambda: h.call("state")["net"]["join"]["worlds_sent"] > worlds, 60, 0.1), "the host sends its world")
        pads[0].hold(60, rt=1)
        ok &= _check(not _joined(c.call("state")), "the host fires while the client still loads")
        c.wait_for(_joined, "client joined", timeout=120)
        time.sleep(3)
        ok &= _check(_shots(c)["shown"] == shown, "the client doesn't see that one when it is there")
        pads[0].hold(60, rt=1)
        ok &= _check(_wait(lambda: _shots(c)["shown"] > shown, 5), "but the next one, in the world it just loaded")
        ok &= _check(_wait(lambda: not _shots(c)["copies"], 10) and not _shots(c)["broken"], "and that it goes off")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
