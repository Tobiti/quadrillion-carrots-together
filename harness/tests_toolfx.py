"""How the other players' tools sound and look (src/qcmp/ToolEffects.cs)."""
from __future__ import annotations

import math
import time
from concurrent.futures import ThreadPoolExecutor

import qc
import winshot
from pad import Pad
from tests import _check, _dist, _log, _peer, _see_each_other, _stand, _to_menu, _tune, _wait, start_pair

HANDS, FORK, VACUUM, RAKE = 0, 1, 2, 6  # ToolType
REACH = {HANDS: 3, FORK: 3, VACUUM: 7, RAKE: 5}
NAMES = {HANDS: "hands", FORK: "fork", VACUUM: "vacuum", RAKE: "rake"}


def _work(ctl, player: int) -> dict:
    """What this game does for that player's tool; {} if they aren't in the world."""
    p = _peer(ctl.call("state"), player) or {}
    return {**p.get("tool_work", {}), **{k: p.get(k) for k in ("whirls", "whirl", "avatar_tool", "pos")}} if "tool_work" in p else {}


def _quiet(w: dict) -> bool:
    return not w or not (w["runs"] or w["hums"] or w["rings"] or w["whirls"] or w["dust"] or (w["whirl"] or 0) > 0)


def _use(pad, tool: int, seconds: float) -> None:
    """Bare hands pull with every press, the others work while the trigger is held."""
    end = time.time() + seconds
    if tool != HANDS:
        pad.hold(int(seconds * 1000), rt=1)
    while time.time() < end:
        if tool == HANDS:
            pad.hold(60, rt=1)
        time.sleep(0.2)
    pad.let_go()


def _watched(pad, tool: int, watcher, player: int, seconds: float, picture=None) -> list:
    """Uses the tool for so long. What the watcher's game does for it meanwhile."""
    seen, end = [], time.time() + seconds
    with ThreadPoolExecutor(1) as pool:
        used = pool.submit(_use, pad, tool, seconds)
        while time.time() < end:
            seen.append(_work(watcher, player))
            if picture and time.time() > end - seconds / 2:
                picture()
                picture = None
        used.result()
    return [w for w in seen if w]


def _one_tool(who: str, pad, watcher, player: int, tool: int, picture=None) -> bool:
    what, ok = f"{who}'s {NAMES[tool]}", True
    before = _work(watcher, player)
    if before["avatar_tool"] != tool:
        pad.c.call("equip", tool=tool)
        ok &= _check(_wait(lambda: (w := _work(watcher, player)) and w["avatar_tool"] == tool and w["equips"] == before["equips"] + 1, 5, 0.05), f"{what}: the other player sees it taken")
        ok &= _check(_wait(lambda: _work(watcher, player)["sounds"] > before["sounds"], 2, 0.05), f"{what}: and hears that ({_work(watcher, player)['said']})")
        time.sleep(1.5)
    before, own = _work(watcher, player), pad.c.call("state")["tool_hits"]
    ok &= _check(_quiet(before), f"{what}: nothing is heard or seen before it is used: {before}")
    seen = _watched(pad, tool, watcher, player, 5, picture)
    time.sleep(0.4)
    after, own = _work(watcher, player), pad.c.call("state")["tool_hits"] - own
    hits, sounds, flown = (after[k] - before[k] for k in ("hits", "sounds", "flown"))
    top = lambda k: max((w.get(k) or 0 for w in seen), default=0)
    _log(f"{what}: {own} hits in its own game, {hits} here, {sounds} sounds (the last is {after['said']}), at most {top('dust')} particles where it hits, {top('whirl')} in the whirl, "
         f"volume {top('volume'):.2f} of {sorted({w['clip'] for w in seen if w['hums']})}, {flown} carrots flew to it")
    ok &= _check(own > 1 and any(w["runs"] for w in seen), f"{what}: it runs, and hits")
    if tool == VACUUM:
        ok &= _check(5 < hits <= own + 1, f"{what}: hits come along, at most one a packet")
        ok &= _check(any(w["hums"] for w in seen) and 0.1 < top("volume") <= 0.6 and not sounds, f"{what}: it hums, quieter than one's own")
        ok &= _check(any(w["whirls"] for w in seen) and top("whirl") > 0, f"{what}: the air whirls in front of it")
    else:
        ok &= _check(abs(hits - own) <= 1, f"{what}: each of its hits comes along")
        ok &= _check(not any(w["hums"] or w["whirls"] for w in seen), f"{what}: and no vacuum is heard or seen")
        if tool != HANDS:  # they are only heard when a carrot moves
            ok &= _check(sounds >= max(1, hits - 1) and "Dig" in after["said"], f"{what}: and is heard")
    ok &= _check(top("dust") > 0, f"{what}: something flies up where it hits")
    off = [(_dist(w["aim"], w["pos"]), _dist(w["from"], w["pos"])) for w in seen if w.get("made") and w["dust"]]
    ok &= _check(off and max(a for a, _ in off) < REACH[tool] + 3 and max(b for _, b in off) < 2.5, f"{what}: near the player who uses it, {max((a for a, _ in off), default=-1):.1f} m from their feet")
    ok &= _check(all(w["only_looks"] for w in seen), f"{what}: no script and no collider on what is made for it")
    start = time.time()
    ok &= _check(_wait(lambda: _quiet(_work(watcher, player)), 5, 0.05), f"{what}: all of it is over {time.time() - start + 0.4:.1f} s after it stopped")
    return ok


def _facing(a: list, b: list) -> float:
    return math.degrees(math.atan2(b[0] - a[0], b[2] - a[2]))


def _places(h) -> tuple:
    """Two places at the carrots around the yard, and which way those are."""
    p = h.call("state")["player"]["pos"]
    at = lambda yaw, far: [p[0] + math.sin(math.radians(yaw)) * far, p[1] + 0.3, p[2] + math.cos(math.radians(yaw)) * far]
    return at(93, 4), at(93, 1), 93.0


def test_toolfx(keep: bool = False) -> bool:
    """Every tool of the other player is heard and seen here while it is used, from where they are, and is over when it ends, also when they change
    the tool, are far away, lose the connection or go."""
    ok = True
    hp, cp, h, c = start_pair()
    pads = Pad(h), Pad(c)
    try:
        _see_each_other(h, c)
        front, back, yaw = _places(h)
        side = [back[0], back[1], back[2] + 2.5]
        _stand(h, front, yaw, 45)
        _stand(c, side, _facing(side, front), 15)
        time.sleep(2)
        win = winshot.main_window(cp.pid)

        def picture(tool: int):
            out = str(qc.RUNS / "client" / f"toolfx_{NAMES[tool]}.png")
            return lambda: (winshot.capture_png(win, out), _log(f"screenshot {out}"))
        flown = 0
        for tool in (FORK, RAKE, VACUUM, HANDS):
            was = _work(c, 0)["flown"]
            ok &= _one_tool("host", pads[0], c, 0, tool, picture(tool))
            flown += _work(c, 0)["flown"] - was
            h.call("look", yaw=yaw + 15 * (tool + 1), pitch=45)  # other carrots for the next
            time.sleep(1)
        ok &= _check(flown > 0, f"carrots that the host took flew to it ({flown})")

        # The other way round, and it is changed while it runs.
        _stand(c, front, yaw + 40, 45)
        _stand(h, side, _facing(side, front), 15)
        time.sleep(1.5)
        ok &= _one_tool("client", pads[1], h, 1, VACUUM)
        pads[1].hold(6000, rt=1)
        ok &= _check(_wait(lambda: (w := _work(h, 1))["hums"] and w["whirls"], 3, 0.05), "the client's vacuum runs")
        r = c.call("equip", tool=FORK)
        ok &= _check(r.get("equipped") and _wait(lambda: not ((w := _work(h, 1))["hums"] or w["whirls"]), 1.5, 0.05), f"it takes the fork meanwhile: no vacuum is heard or seen any more: {r}")
        pads[1].let_go()
        c.call("equip", tool=VACUUM)
        time.sleep(1)

        # From 200 m away.
        h.call("teleport", pos=[side[0] + 200, side[1] + 20, side[2]])
        ok &= _check(_wait(lambda: (w := _work(h, 1))["metres"] > 150 and not w["dust"], 5, 0.05), "the host is far away, and the last dust from before is gone")
        was = _work(h, 1)
        seen = _watched(pads[1], VACUUM, h, 1, 3)
        now = _work(h, 1)
        ok &= _check(any(w["runs"] for w in seen) and not any(w["hums"] or w["whirls"] or w["dust"] for w in seen) and now["sounds"] == was["sounds"],
                     f"nothing is heard or seen from there: at {[w['metres'] for w in seen[::max(1, len(seen) // 8)]]} m, runs {sum(w['runs'] for w in seen)} of {len(seen)}, hums "
                     f"{sum(w['hums'] for w in seen)}, whirls {sum(bool(w['whirls']) for w in seen)}, dust {sum(bool(w['dust']) for w in seen)}, sounds {was['sounds']} to {now['sounds']}")
        _stand(h, side, _facing(side, front), 15)

        # Without a connection for a moment: it doesn't hum on. And when it is back it does.
        ok &= _check(_wait(lambda: _work(h, 1)["metres"] < 10, 5), "the host is back")
        pads[1].hold(12_000, rt=1)
        ok &= _check(_wait(lambda: _work(h, 1)["hums"], 3, 0.05), "the client's vacuum is heard again")
        for ctl in (h, c):
            _tune(ctl, sim_kbps=100_000, sim_loss=1)
        start = time.time()
        ok &= _check(_wait(lambda: not ((w := _work(h, 1))["hums"] or w["whirls"]), 3, 0.05), f"without a connection it is over after {time.time() - start:.1f} s")
        for ctl in (h, c):
            _tune(ctl, sim_kbps=0, sim_loss=0)
        ok &= _check(_wait(lambda: (w := _work(h, 1)) and w["hums"], 5, 0.05), "and heard again with one")

        # It leaves the world while it runs.
        pads[1].hold(20_000, rt=1)
        _tune(c, auto_join=False)
        _to_menu(c, "client")
        ok &= _check(_wait(lambda: not _work(h, 1), 5), "the client goes: nothing of its tool is left")
        ok &= _check(not any(ctl.call("state")["tool_effects_broken"] for ctl in (h, c)), "nothing broke")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_toolcrowd(keep: bool = False) -> bool:
    """Two friends with a vacuum beside the host: each is heard a little quieter than alone, and the frames hardly take longer."""
    from tests_expansion import _start_three
    ok = True
    try:
        games = _start_three()
        h, friends = games[0][2], [ctl for _, _, ctl in games[1:]]
        ids = [ctl.call("state")["net"]["my_id"] for ctl in friends]
        front, back, yaw = _places(h)
        _stand(h, back, yaw, 15)
        for n, ctl in enumerate(friends):
            _stand(ctl, [front[0], front[1], front[2] + 3 * n - 1.5], yaw, 45)
            ctl.call("equip", tool=VACUUM)
        time.sleep(3)
        pads = [Pad(ctl) for ctl in friends]

        def cost(seconds: float = 5) -> dict:
            h.call("cost")  # from here on
            time.sleep(seconds)
            return h.call("cost")
        idle = cost()
        pads[0].hold(3000, rt=1)
        time.sleep(1.5)
        alone = _work(h, ids[0]).get("volume", 0)
        time.sleep(2.5)
        for pad in pads:
            pad.hold(9000, rt=1)
        time.sleep(1.5)
        both = [_work(h, i) for i in ids]
        busy = cost()
        winshot.capture_png(winshot.main_window(games[0][1].pid), str(qc.RUNS / "host" / "toolcrowd.png"))
        _log(f"the mod's part of a frame: {idle['players']} for the players while they stand, {busy['players']} while both use the vacuum; in all {idle['all']} and {busy['all']}; "
             f"{idle['frames']} and {busy['frames']} frames in 5 s")
        ok &= _check(all(w.get("hums") for w in both) and 0 < both[0]["volume"] <= alone, f"both are heard: {alone:.2f} for the first alone, now {[round(w.get('volume', 0), 2) for w in both]}")
        ok &= _check(busy["players"]["ms"] - idle["players"]["ms"] < 0.3, "two at work cost less than 0.3 ms a frame")
        for pad in pads:
            pad.let_go()
        ok &= _check(_wait(lambda: all(_quiet(_work(h, i)) for i in ids), 5, 0.1), "and both are quiet afterwards")
        ok &= _check(not h.call("state")["tool_effects_broken"], "nothing broke")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
