"""Tests for things that move on their own: robots, drones, mandragoras, carrot boxes and flying carrots."""
from __future__ import annotations

import json
import math
import shutil
import time

import qc
import winshot
from pad import Pad
from tests import (HOST_CTRL, _blasts, _carrots, _check, _dist, _joined, _log, _new_game, _open_gates, _peer, _skip, _stand_up, _to_menu, _tune, _wait, _world,
                   start_pair)


def _host_only():
    qc.kill_all()
    time.sleep(1)
    shutil.rmtree(qc.RUNS / "host", ignore_errors=True)
    hp = qc.launch("host", HOST_CTRL, "host", extra_env={"QCMP_PROBE": "1"})
    h = qc.Ctl(HOST_CTRL).connect(120)
    winshot.move_window(winshot.main_window(hp.pid), 0, 40)
    h.wait_for(lambda s: s.get("scene") == "Menu", "host main menu", timeout=120)
    _new_game(h, "host")
    _stand_up("host", hp, h)
    return hp, h


def test_movers_probe(keep: bool = False) -> bool:
    """Exploration: what the entity report shows right after a new game."""
    hp, h = _host_only()
    try:
        _log(json.dumps(h.call("entities", timeout_ms=15000)))
    finally:
        if not keep:
            qc.kill_all()
    return True


def _flight(ctl, near, radius=12.0):
    r = ctl.call("carrots", near=near, radius=radius, timeout_ms=15000)
    ms = r["managers"]
    return {"flying": sum(m["flying"] for m in ms), "lying": sum(m["lying_near"] for m in ms),
            "lying_hash": sum(m["lying_hash"] for m in ms), "in_ground": sum(m["in_ground_near"] for m in ms),
            "ground_hash": sum(m["in_ground_hash"] for m in ms), "blasts": r["blasts_replayed"],
            "taken_remotely": r["lying_taken_remotely"], "pending": r["lying_taken_pending"]}


def _landed(a, b, at, radius=12.0) -> tuple:
    """What lies there in both games, as soon as nothing flies any more and it is the same, or after 10 seconds as it is then."""
    time.sleep(1)  # a blast launches them one after the other
    look = lambda: (_flight(a, at, radius), _flight(b, at, radius))

    def there():
        x, y = look()
        return not x["flying"] + y["flying"] and all(x[k] == y[k] for k in ("lying", "lying_hash", "ground_hash")) and (x, y)
    return _wait(there, 9) or look()


def test_flight(keep: bool = False) -> bool:
    """Carrots launched by a dig fly and land for both players; picking up a lying carrot removes it for both."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        s = h.call("state")["player"]
        yaw = math.radians(s["yaw"])
        spot = [s["pos"][0] + math.sin(yaw) * 6, s["pos"][1], s["pos"][2] + math.cos(yaw) * 6]
        for who, digger, watcher, at in (("host", h, c, spot), ("client", c, h, [spot[0], spot[1], spot[2] + 4])):
            digger.call("dig", pos=at, radius=2.5)
            seen = 0
            for _ in range(8):
                time.sleep(0.25)
                seen = max(seen, _flight(watcher, at)["flying"])
            _log(f"{who} dug: watcher saw up to {seen} carrots in the air")
            if seen == 0:
                _log(f"FAIL: the other player saw no carrots fly after the {who}'s dig")
                ok = False
            a, b = _landed(digger, watcher, at)
            _log(f"after landing: digger={a} watcher={b}")
            if a["lying"] == 0 or (a["lying"], a["lying_hash"], a["ground_hash"]) != (b["lying"], b["lying_hash"], b["ground_hash"]):
                _log("FAIL: lying / in-ground carrots differ after the dig")
                ok = False
        # Each walks onto the landed carrots and picks some up with the tool.
        for who, taker, other, at in (("host", h, c, spot), ("client", c, h, [spot[0], spot[1], spot[2] + 4])):
            before = _flight(taker, at)["lying"]
            taker.call("teleport", pos=[at[0] - 1.5, at[1] + 0.5, at[2]])
            taker.call("look", yaw=90.0, pitch=55.0)
            time.sleep(1.0)
            Pad(taker).dig(lambda: _flight(taker, at)["lying"] < before)
            time.sleep(1.5)
            a = _flight(taker, at)
            _log(f"{who} picked up {before - a['lying']} landed carrots with the tool")
            if a["lying"] >= before:
                _log(f"FAIL: {who}'s tool picked up no landed carrots")
                ok = False
            deadline = time.time() + 8
            while time.time() < deadline:
                a, b = _flight(taker, at), _flight(other, at)
                if (a["lying"], a["lying_hash"]) == (b["lying"], b["lying_hash"]):
                    break
                time.sleep(0.5)
            _log(f"  taker={a} other={b}")
            if (a["lying"], a["lying_hash"]) != (b["lying"], b["lying_hash"]):
                _log(f"FAIL: landed carrots differ after the {who} picked some up")
                ok = False
        # A second blast into what lies there. Until the game launches them they are neither on the ground nor in the air, and the
        # mod looks just then ("dig" sees to that): it may not tell the others that they were picked up.
        # (One can really go: into a sell point, or into the bag.)
        def told(ctl) -> tuple:
            r = ctl.call("carrots", timeout_ms=15000)
            return r["blast_pickups_sent"] + r["harvests_sent"], r["gone_but_here"]

        for who, digger, watcher, at in (("host", h, c, spot), ("client", c, h, [spot[0], spot[1], spot[2] + 4])):
            before, bag = told(digger)[0], digger.call("state")["world"]["carrots"]
            waiting = digger.call("dig", pos=at, radius=2.5)["waiting"]
            time.sleep(1)
            gone, here = told(digger)[0] - before, told(digger)[1]
            a, b = _landed(digger, watcher, at)
            here += told(digger)[1] + told(watcher)[1]
            _log(f"{who} dug there again: {waiting} waited for their launch, {gone} told as gone ({digger.call('state')['world']['carrots'] - bag} more in the bag), {here} of those still there; digger={a} watcher={b}")
            if not waiting or here or gone > 2 or (a["lying"], a["lying_hash"], a["ground_hash"]) != (b["lying"], b["lying_hash"], b["ground_hash"]):
                _log("FAIL: a second blast into lying carrots")
                ok = False
        for i, tag in enumerate(("host", "client")):
            winshot.capture_png(winshot.main_window((hp, cp)[i].pid), str(qc.RUNS / tag / "flight.png"))
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _boxes(ctl) -> dict:
    return {b["id"]: b for b in ctl.call("entities", timeout_ms=15000)["net_boxes"]}


def _box_agree(h, c, bid, what, tol=0.3, timeout=8.0) -> bool:
    deadline = time.time() + timeout
    a = b = None
    while time.time() < deadline:
        a, b = _boxes(h).get(bid), _boxes(c).get(bid)
        if a and b and _dist(a["pos"], b["pos"]) < tol and a["owner"] == b["owner"] and a["amount"] == b["amount"]:
            _log(f"ok: box {bid:#x} {what}: host={a} client={b}")
            return True
        time.sleep(0.4)
    _log(f"FAIL: box {bid:#x} {what}: host={a} client={b}")
    return False


def _at_rest(ctl, *ids) -> None:
    """Waits until these boxes lie still."""
    time.sleep(0.5)  # one that was just let go begins to fall
    was = None
    for _ in range(20):
        now = [b["pos"] for i, b in _boxes(ctl).items() if i in ids]
        if was and all(_dist(a, b) < 0.02 for a, b in zip(was, now)):
            return
        was = now
        time.sleep(0.3)


def test_boxes(keep: bool = False) -> bool:
    """A carrot box spawned, carried, dropped and sold by different players is the same box for both."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        s = h.call("state")["player"]
        yaw = math.radians(s["yaw"])
        at = [s["pos"][0] + math.sin(yaw) * 3, s["pos"][1] + 1.5, s["pos"][2] + math.cos(yaw) * 3]
        bid = h.call("spawn_box", pos=at, amount=12)["id"]
        _log(f"host spawned box {bid:#x} at {at}")
        if bid < 0:
            return False
        _at_rest(h, bid)
        ok &= _box_agree(h, c, bid, "after the host spawned it")

        # Both grab it before either hears of the other, and one lets go at once: it mustn't stay frozen, nobody's, in the air.
        for who, first, second in (("host", h, c), ("client", c, h)):
            for ctl in (h, c):
                ctl.call("tune", sim_kbps=4000, sim_delay_ms=400)
            time.sleep(1.5)
            box = _boxes(h)[bid]
            h.call("teleport", pos=[box["pos"][0] - 1.5, box["pos"][1] + 0.5, box["pos"][2]])
            c.call("teleport", pos=[box["pos"][0] + 1.5, box["pos"][1] + 0.5, box["pos"][2]])
            time.sleep(1.5)
            t0 = time.time()
            grabs = [ctl.call("box", id=bid, action="carry", animate=False).get("carried") for ctl in (first, second)]
            let_go = first.call("box", id=bid, action="drop").get("dropped")
            took = time.time() - t0
            ok &= _check(grabs == [True, True] and bool(let_go) and took <= 0.4,
                         f"both grab it at the same time: {grabs}, the {who} lets go: {let_go}, all within {took:.2f} s")
            time.sleep(1.5)  # each has heard of the other
            for ctl in (h, c):
                ctl.call("tune", sim_kbps=0, sim_delay_ms=0)
            ok &= _box_agree(h, c, bid, f"after both grabbed it and the {who} let go", timeout=12)
            for ctl in (h, c):
                if _boxes(ctl)[bid]["carried"]:
                    ctl.call("box", id=bid, action="drop")
            _at_rest(h, bid)
            ok &= _box_agree(h, c, bid, "lying again")

        # Client walks over, picks it up and carries it 6 m away.
        box = _boxes(c)[bid]
        c.call("teleport", pos=[box["pos"][0] - 1.5, box["pos"][1] + 0.5, box["pos"][2]])
        time.sleep(0.5)
        r = c.call("box", id=bid, action="carry")
        _log(f"client carry -> {r}")
        ok &= r.get("carried") is True
        time.sleep(0.7)
        cpos = c.call("state")["player"]["pos"]
        c.call("teleport", pos=[cpos[0] + 6, cpos[1] + 0.5, cpos[2]])
        time.sleep(1.5)
        a, b = _boxes(h)[bid], _boxes(c)[bid]
        cpos = c.call("state")["player"]["pos"]
        _log(f"while carried: owner host={a['owner']} client={b['owner']}, host sees box at {a['pos']}, client box {b['pos']}, client at {cpos}")
        if a["owner"] != 1 or _dist(a["pos"], b["pos"]) > 0.5:
            _log("FAIL: the host doesn't see the box in the client's hands")
            ok = False

        r = c.call("box", id=bid, action="drop")
        _log(f"client drop -> {r}")
        _at_rest(c, bid)
        ok &= _box_agree(h, c, bid, "after the client dropped it")

        # Only the owner (client) can sell it: the host's sell point must refuse, the client's pays once.
        coins0 = h.call("state")["world"]["coins"]
        r = h.call("box", id=bid, action="sell")
        _log(f"host (not owner) sell -> {r}")
        if r.get("sold"):
            _log("FAIL: a box was sold by a player who doesn't own it")
            ok = False
        r = c.call("box", id=bid, action="sell")
        _log(f"client (owner) sell -> {r}")
        deadline = time.time() + 10
        while time.time() < deadline and (bid in _boxes(h) or bid in _boxes(c)):
            time.sleep(0.5)
        if bid in _boxes(h) or bid in _boxes(c):
            _log(f"FAIL: sold box still exists: host={_boxes(h).get(bid)} client={_boxes(c).get(bid)}")
            ok = False
        time.sleep(4)  # sale animation pays out
        hc, cc = h.call("state")["world"]["coins"], c.call("state")["world"]["coins"]
        _log(f"coins before {coins0}, after: host={hc} client={cc}")
        if hc != cc:
            _log("FAIL: wallets differ after the sale")
            ok = False
        _log(f"host boxes: {h.call('entities')['box_sales_blocked']} sales blocked")
        for i, tag in enumerate(("host", "client")):
            winshot.capture_png(winshot.main_window((hp, cp)[i].pid), str(qc.RUNS / tag / "boxes.png"))
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_boxjoin(keep: bool = False) -> bool:
    """Boxes lying in the host's world when a client joins are the same boxes (ids, places) for the joiner."""
    from tests import DEFAULT_TUNE, _begin_client, _check, _start_host, _to_menu, _tune
    ok = True
    cp = None
    try:
        hp, h = _start_host(fresh=True)
        s = h.call("state")["player"]
        ids = []
        for i in range(3):
            ids.append(h.call("spawn_box", pos=[s["pos"][0] + 2 + i, s["pos"][1] + 1.5, s["pos"][2] + 2], amount=5 + i)["id"])
        _at_rest(h, *ids)
        _log(f"host boxes before join: {_boxes(h)}")
        cp, c = _begin_client()
        c.wait_for(_joined, "client joined", timeout=240)
        time.sleep(2)
        for bid in ids:
            ok &= _box_agree(h, c, bid, "after join")

        # On a heap, as drones put them down, and while they still fall and roll.
        _to_menu(c, "client")
        heap = [h.call("spawn_box", pos=[s["pos"][0] - 3 + i % 3 * 0.4, s["pos"][1] + 1 + i * 0.3, s["pos"][2] - 3 + i % 2 * 0.4], amount=20 + i)["id"] for i in range(18)]
        _begin_client()
        c.wait_for(_joined, "client joined", timeout=240)
        _at_rest(h, *heap)
        time.sleep(3)
        mine, theirs = ({i: b["amount"] for i, b in _boxes(ctl).items()} for ctl in (h, c))
        wrong = {i: (n, theirs.get(i)) for i, n in mine.items() if theirs.get(i) != n}
        ok &= _check(not wrong and len(theirs) == len(mine) >= 21, f"a heap of 18 boxes: each is the same one for the joiner" + (f", but {wrong}" if wrong else ""))
        far = {i: round(_dist(b["pos"], _boxes(c)[i]["pos"]), 1) for i, b in _boxes(h).items() if i in theirs and _dist(b["pos"], _boxes(c)[i]["pos"]) > 0.5}
        ok &= _check(not far, f"and lies at the same place{f', but not {far}' if far else ''}")
        # And they still sync: the joiner carries one away.
        _stand_up("client", cp, c)
        b = _boxes(c)[ids[0]]
        c.call("teleport", pos=[b["pos"][0] - 1.5, b["pos"][1] + 0.5, b["pos"][2]])
        time.sleep(0.5)
        _log(f"joiner carry -> {c.call('box', id=ids[0], action='carry')}")
        time.sleep(0.5)
        c.call("box", id=ids[0], action="drop")
        _at_rest(c, ids[0])
        ok &= _box_agree(h, c, ids[0], "after the joiner moved it")
        # Lying still they are only sent now and then.
        time.sleep(5)
        n = sum(1 for b in _boxes(h).values() if b["owner"] == 0)
        a = h.call("entities", timeout_ms=15000)["box_poses_sent"]
        time.sleep(6)
        sent = h.call("entities", timeout_ms=15000)["box_poses_sent"] - a
        ok &= _check(0 < sent <= 2 * n, f"in 6 s the host sent its {n} resting boxes {sent} times")
        # The end of a move gets lost: the box is still in the right place soon after.
        b = _boxes(h)[ids[1]]
        h.call("teleport", pos=[b["pos"][0] - 1.5, b["pos"][1] + 0.5, b["pos"][2]])
        time.sleep(0.5)
        h.call("box", id=ids[1], action="carry")
        time.sleep(0.7)
        at = h.call("state")["player"]["pos"]
        _tune(h, sim_kbps=100_000, sim_loss=1.0)
        h.call("teleport", pos=[at[0] + 3, at[1] + 0.5, at[2]])
        time.sleep(0.5)
        h.call("box", id=ids[1], action="drop")
        time.sleep(2)
        _tune(h, **DEFAULT_TUNE)
        ok &= _box_agree(h, c, ids[1], "after its last packets got lost", timeout=3)
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _robots(ctl) -> dict:
    e = ctl.call("entities", timeout_ms=15000)
    return {r["id"]: r for r in e["robots"] if r["id"]}, e


def test_robots(keep: bool = False) -> bool:
    """Robots bought by either player work on the host and are seen in the same place, doing the same thing, by the client."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        me = h.call("state")["player"]["pos"]
        hr, _ = _robots(h)
        near = sorted((r for r in hr.values() if not r["purchased"]), key=lambda r: _dist(r["pos"], me))[:4]
        # Bought the way players buy: E on the robot (Robot.Interact pays and buys without calling Robot.Purchase).
        h.call("earn", amount=500_000)
        time.sleep(1.5)
        for i, r in enumerate(near):
            buyer, who = (c, "client") if i % 2 else (h, "host")
            res = buyer.call("robot_call", id=r["id"], method="Interact")
            _log(f"{who} buys robot {r['id'][:8]} type {r['type']} at {r['pos']} with E: {res}")
            if not res.get("purchased"):
                _log(f"FAIL: {who} couldn't buy robot {r['id'][:8]}")
                ok = False
        _wait(lambda: all(x[r["id"]]["purchased"] for x in (_robots(h)[0], _robots(c)[0]) for r in near), 5)
        # Already bought elsewhere: pressing E on the other side mustn't sell it again.
        coins = _world(h)["coins"]
        for i, r in enumerate(near[:2]):
            (h if i % 2 else c).call("robot_call", id=r["id"], method="Interact")
        time.sleep(2)
        spent = coins - _world(h)["coins"]
        _log(f"pressing E on robots the other player bought cost {spent:.1f} coins")
        if abs(spent) > 0.5:
            _log("FAIL: a robot the other player bought could be bought again")
            ok = False
        hr, _ = _robots(h)
        cr, ce = _robots(c)
        for r in near:
            if not (hr[r["id"]]["purchased"] and cr[r["id"]]["purchased"]):
                _log(f"FAIL: robot {r['id'][:8]} purchased host={hr[r['id']]['purchased']} client={cr[r['id']]['purchased']}")
                ok = False
        moved = set()
        worst = 0.0
        for step in range(15):
            time.sleep(2)
            hr, _ = _robots(h)
            cr, ce = _robots(c)
            line = []
            for r in near:
                a, b = hr[r["id"]], cr[r["id"]]
                d = _dist(a["pos"], b["pos"])
                worst = max(worst, d)
                if _dist(a["pos"], r["pos"]) > 1.0:
                    moved.add(r["id"])
                line.append(f"{r['id'][:4]}:{a['state'][:-5]} d={d:.2f}")
            _log(f"t={2 * step + 2}s puppets={ce['robots_puppeted']} " + " ".join(line))
        _log(f"robots that moved on the host: {len(moved)}; worst host/client distance {worst:.2f} m")
        if not moved:
            _log("FAIL: no bought robot moved on the host (nothing to compare)")
            ok = False
        if worst > 2.0:
            _log("FAIL: client robots drift from the host's")
            ok = False
        for i, tag in enumerate(("host", "client")):
            winshot.capture_png(winshot.main_window((hp, cp)[i].pid), str(qc.RUNS / tag / "robots.png"))
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_robotrest(keep: bool = False) -> bool:
    """A robot that stands still is sent once a second instead of ten times. Someone who comes in then, and someone who missed
    its last steps, still sees it where it is."""
    from tests import DEFAULT_TUNE, _check, _start_client, _start_host, _tune
    ok = True
    try:
        hp, h = _start_host(fresh=True)
        me = h.call("state")["player"]["pos"]
        near = sorted((r for r in _robots(h)[0].values() if not r["purchased"]), key=lambda r: _dist(r["pos"], me))[:4]
        h.call("earn", amount=500_000)
        time.sleep(1.5)
        for r in near:
            h.call("robot_call", id=r["id"], method="Interact")

        def walked(start) -> list:
            now = _robots(h)[0]
            return [i for i, at in start.items() if _dist(now[i]["pos"], at) > 1.0]

        def places() -> dict:
            now = _robots(h)[0]
            return {r["id"]: now[r["id"]]["pos"] for r in near}

        def still(on: bool):
            for r in near:
                h.call("robot_still", id=r["id"], on=on)

        def apart() -> float:
            hr, cr = _robots(h)[0], _robots(c)[0]
            return max(_dist(hr[r["id"]]["pos"], cr[r["id"]]["pos"]) for r in near)

        def rate() -> float:
            a, t = _robots(h)[1]["robot_poses_sent"], time.time()
            time.sleep(6)
            return (_robots(h)[1]["robot_poses_sent"] - a) / (time.time() - t) / len(near)

        start = places()
        ok &= _check(_wait(lambda: walked(start), 40), "a bought robot walks")
        still(True)
        time.sleep(1)
        cp, c = _start_client()
        cr, ce = _robots(c)
        ok &= _check(ce["robots_puppeted"] >= len(near) and not any(cr[r["id"]]["agent_on"] for r in near),
                     f"the player who came in has all of them standing still ({ce['robots_puppeted']} follow the host)")
        ok &= _check(apart() < 0.3, f"and where they are ({apart():.2f} m off)")
        time.sleep(3)
        each = rate()
        ok &= _check(0.5 < each < 2, f"one that stands still is sent {each:.1f} times a second")

        # Their last steps get lost: nothing the host sends arrives until they stand again.
        still(False)
        start = places()
        ok &= _check(_wait(lambda: walked(start), 40), "a robot walks again")
        start = places()
        _tune(c, timeout=30)  # the client hears nothing for a while: that isn't a lost host
        _tune(h, sim_kbps=100_000, sim_loss=1.0)
        _wait(lambda: walked(start), 8)
        still(True)
        time.sleep(1.5)
        _log(f"while nothing arrives: up to {apart():.2f} m off")
        _tune(h, **DEFAULT_TUNE)
        time.sleep(2.5)
        _tune(c, **DEFAULT_TUNE)
        ok &= _check(apart() < 0.3, f"after that they are where they stand ({apart():.2f} m off)")
        still(False)
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _creatures(ctl) -> dict:
    return {m["id"]: m for m in ctl.call("entities", timeout_ms=15000)["live_creatures"]}


def test_robotbox(keep: bool = False) -> bool:
    """A hauler robot takes a box: it leaves the ground for everyone, also out of the hands of whoever holds it, and that
    player can carry the next one once the robot has sold it."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        me = h.call("state")["player"]["pos"]
        robot = min((r for r in _robots(h)[0].values() if not r["purchased"]), key=lambda r: _dist(r["pos"], me))
        h.call("earn", amount=500_000)
        time.sleep(1.5)
        h.call("robot_call", id=robot["id"], method="Interact")
        for held in (False, True):
            me = c.call("state")["player"]["pos"]
            bid = h.call("spawn_box", pos=[me[0] + 1.5, me[1] + 1.5, me[2]], amount=5)["id"]
            if not _wait(lambda: bid in _boxes(c), 10):
                _log("FAIL: the client has no box")
                return False
            time.sleep(1.5)
            if held:
                r = c.call("box", id=bid, action="carry")
                _log(f"client carries it: {r}")
                if not r.get("carried"):
                    _log("FAIL: the client can't carry it")
                    ok = False
                time.sleep(1.5)
            took = h.call("box", id=bid, action="robot")
            where = "in the client's hands" if held else "on the ground"
            _log(f"robot takes the box ({where}): {took}")
            time.sleep(1.5)
            if took.get("taken"):
                b = _boxes(c).get(bid)
                if b and (not b.get("hidden") or b.get("carried") and held):
                    _log(f"FAIL: the client still has it: {b}")
                    ok = False
                h.call("box", id=bid, action="despawn")  # as when the robot sells it
            elif held:  # a robot may as well leave alone what someone carries
                c.call("box", id=bid, action="drop")
                h.call("box", id=bid, action="despawn")
            else:
                _log("FAIL: the robot couldn't take it")
                ok = False
            if not _wait(lambda: bid not in _boxes(c), 10):
                _log("FAIL: the client keeps a box that is gone")
                ok = False
            nxt = h.call("spawn_box", pos=[me[0] + 1.5, me[1] + 1.5, me[2]], amount=5)["id"]
            _wait(lambda: nxt in _boxes(c), 10)
            time.sleep(1.5)
            r = c.call("box", id=nxt, action="carry")
            if not r.get("carried"):
                _log(f"FAIL: the client's hands are stuck: {r}")
                ok = False
            time.sleep(1.5)  # the game doesn't let go of a box it is still picking up
            put = c.call("box", id=nxt, action="drop")
            _log(f"next box carried and put down: {r} {put}")
            if not put.get("dropped"):
                _log("FAIL: the client can't put it down")
                ok = False
            time.sleep(1)
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return ok


def test_creatures(keep: bool = False) -> bool:
    """A mandragora woken, chased and caught by the client: the host runs it, the client sees the same creature, one catch."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        allm = h.call("entities", timeout_ms=15000)["mandragoras"]
        me = h.call("state")["player"]["pos"]
        target = min(allm, key=lambda m: _dist(m["pos"], me))
        _log(f"nearest mandragora at {target['pos']} ({_dist(target['pos'], me):.0f} m)")
        tp = target["pos"]
        h.call("teleport", pos=[tp[0] + 6, tp[1] + 1, tp[2]])
        c.call("teleport", pos=[tp[0] - 6, tp[1] + 1, tp[2]])
        deadline = time.time() + 20
        hm = cm = {}
        while time.time() < deadline:
            hm, cm = _creatures(h), _creatures(c)
            if hm and any(v["puppet"] for v in cm.values()):
                break
            time.sleep(1)
        _log(f"host live: {list(hm.values())}")
        _log(f"client live: {list(cm.values())}")
        shared = [i for i in hm if i in cm and cm[i]["puppet"]]
        if not shared:
            _log("FAIL: no creature the host drives shows up on the client")
            return False
        cid = min(shared, key=lambda i: _dist(hm[i]["pos"], tp))
        scared = lambda: [x.call("entities", timeout_ms=15000)["screamers_shown"] for x in (h, c)]
        had = scared()
        r = c.call("creature", id=cid, action="hit", damage=1)
        _log(f"client hits {cid[:8]}: {r}")
        time.sleep(1.5)
        scares = [b - a for a, b in zip(had, scared())]
        on = c.call("entities", timeout_ms=15000)["screamer_on"]
        _log(f"the scare was shown to host, client: {scares} (the game has it turned {'on' if on else 'off'})")
        if scares != [0, 1 if on else 0]:
            _log("FAIL: it is for whoever digs the mandragora up, and nobody else")
            ok = False
        worst = 0.0
        for step in range(8):
            time.sleep(1)
            a, b = _creatures(h).get(cid), _creatures(c).get(cid)
            if not a or not b:
                break
            d = _dist(a["pos"], b["pos"])
            worst = max(worst, d)
            _log(f"  t={step + 1}s host {a['state']} {a['pos']} client {b['state']} {b['pos']} d={d:.2f}")
        a = _creatures(h).get(cid)
        if a and a["sleeping"]:
            _log("FAIL: the client's hit didn't reach the host's creature")
            ok = False
        if worst > 2.5:
            _log("FAIL: the client's creature drifts from the host's")
            ok = False
        for _ in range(10):
            if _creatures(h).get(cid, {}).get("dead"):
                break
            c.call("creature", id=cid, action="hit", damage=1000)
            time.sleep(0.5)
        time.sleep(1.5)
        a, b = _creatures(h).get(cid), _creatures(c).get(cid)
        _log(f"after killing: host={a} client={b}")
        if not (a and a["dead"] and b and b["dead"]):
            _log("FAIL: the creature isn't dead for both")
            ok = False
        r = c.call("creature", id=cid, action="catch")
        _log(f"client catches it: {r}")
        _wait(lambda: cid not in _creatures(h) and cid not in _creatures(c), 6)
        time.sleep(0.5)  # and what it gives has arrived
        a, b = _creatures(h).get(cid), _creatures(c).get(cid)
        _log(f"after catching: host={a} client={b}")
        if a or b:
            _log("FAIL: the caught creature is still there")
            ok = False
        got = lambda ctl: ctl.call("inventory")["inventory"].get("mandragoras")
        if (got(h), got(c)) != (0, 1):
            _log(f"FAIL: one catch, but the host has {got(h)} mandragoras and the client {got(c)}")
            ok = False

        # Both catch the same one at the same moment: one of them gets it.
        left = [i for i in _creatures(h) if i in _creatures(c)]
        if left:
            cid = left[0]
            for _ in range(10):
                if _creatures(h).get(cid, {}).get("dead"):
                    break
                h.call("creature", id=cid, action="hit", damage=1000)
                time.sleep(0.5)
            time.sleep(1.5)
            import threading
            ts = [threading.Thread(target=lambda x=x: x.call("creature", id=cid, action="catch")) for x in (h, c)]
            [t.start() for t in ts]
            [t.join() for t in ts]
            time.sleep(4)
            _log(f"both catch {cid[:8]}: host has {got(h)}, client {got(c)}")
            if got(h) + got(c) != 2 or _creatures(h).get(cid) or _creatures(c).get(cid):
                _log("FAIL: both players got the same creature")
                ok = False
        else:
            _skip("both catch a creature at the same moment: there is no second one nearby")
        for i, tag in enumerate(("host", "client")):
            winshot.capture_png(winshot.main_window((hp, cp)[i].pid), str(qc.RUNS / tag / "creatures.png"))
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_fieldsettle(keep: bool = False) -> bool:
    """A field with every carrot pulled but two never sold (lost on the way) is finished by the host, for everyone."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        h.call("tune", field_settle=10)
        settled0 = _world(h).get("fields_settled", 0)
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        field = next(f for f in _world(h)["fields"] if f["unlocked"] and f["total"] > 0 and f["sold"] < f["total"] - 2)
        fid, total = field["id"], field["total"]
        h.call("field_add", id=fid, amount=total - field["pulled"], kind="pulled")
        h.call("field_add", id=fid, amount=total - 2 - field["sold"])
        _log(f"field {fid}: {total} pulled, {total - 2} sold (2 carrots lost)")
        deadline = time.time() + 40
        while time.time() < deadline:
            hf = next(f for f in _world(h)["fields"] if f["id"] == fid)
            cf = next(f for f in _world(c)["fields"] if f["id"] == fid)
            if hf["sold"] == total and cf["sold"] == total:
                break
            time.sleep(2)
        _log(f"host sold {hf['sold']}/{total} complete={hf['complete']}; client sold {cf['sold']}/{total} complete={cf['complete']}")
        if hf["sold"] != total or cf["sold"] != total:
            _log("FAIL: the stuck field wasn't finished on both sides")
            ok = False
        if _world(h).get("fields_settled", 0) - settled0 != 1:
            _log(f"FAIL: fields_settled = {_world(h).get('fields_settled')}")
            ok = False
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return ok


def test_creaturesfar(keep: bool = False) -> bool:
    """A mandragora far from the host, with only the client close to it: the host still runs it and it reacts to the client."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        me = h.call("state")["player"]["pos"]
        spawns = [s for s in h.call("creature_spawns", timeout_ms=15000)["spawns"] if s["in_field"] and not s["removed"]]
        far = sorted((s for s in spawns if _dist(s["pos"], me) > 180), key=lambda s: _dist(s["pos"], me))
        _log(f"{len(spawns)} creatures, {len(far)} far from the host")
        cid, tp = far[0]["id"], far[0]["pos"]
        if _creatures(h).get(cid):
            _log("(it was already up before anyone was close)")
        _log(f"client goes to {cid[:8]}, {_dist(tp, me):.0f} m from the host")
        a = b = None
        # A sleeping one only comes up for a player in its field, and it can lie at the edge of that.
        for x, z in ((7, 0), (-7, 0), (0, 7), (0, -7)):
            at = [tp[0] + x, tp[1] + 1.5, tp[2] + z]
            c.call("teleport", pos=at)
            deadline = time.time() + 10
            while time.time() < deadline and not (a and b and b["puppet"]):
                time.sleep(1)
                a, b = _creatures(h).get(cid), _creatures(c).get(cid)
            if a and b and b["puppet"]:
                break
        _log(f"host={a} client={b}")
        if not (a and b and b["puppet"]):
            _log("FAIL: the host doesn't run the creature next to the client")
            return False
        time.sleep(12)  # far longer than the game takes to let go of a sleeping creature nobody is close to
        if cid not in _creatures(h):
            _log("FAIL: the host let go of it with the client next to it")
            return False
        c.call("creature", id=cid, action="hit", damage=1, lethal=False)
        worst, moved = 0.0, 0.0
        for step in range(8):
            time.sleep(1)
            a, b = _creatures(h).get(cid), _creatures(c).get(cid)
            if not a or not b:
                break
            worst, moved = max(worst, _dist(a["pos"], b["pos"])), max(moved, _dist(a["pos"], tp))
            _log(f"  t={step + 1}s host {a['state']} {a['pos']} client {b['pos']} d={_dist(a['pos'], b['pos']):.2f}")
        if not a or a["sleeping"] or moved < 1:
            _log("FAIL: it didn't wake and run")
            ok = False
        if worst > 2.5:
            _log("FAIL: the client's creature drifts from the host's")
            ok = False
        for _ in range(10):
            if _creatures(h).get(cid, {}).get("dead"):
                break
            c.call("creature", id=cid, action="hit", damage=1000)
            time.sleep(0.5)
        time.sleep(1.5)
        c.call("creature", id=cid, action="catch")
        _wait(lambda: cid not in _creatures(h) and cid not in _creatures(c), 6)
        time.sleep(0.5)  # and what it gives has arrived
        got = [x.call("inventory")["inventory"].get("mandragoras") for x in (h, c)]
        _log(f"caught: host and client have {got}")
        if got != [0, 1] or cid in _creatures(h) or cid in _creatures(c):
            _log("FAIL: the client's catch isn't one catch for everyone")
            ok = False
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return ok


def _dug_by_world(ctl) -> dict:
    return {name: n for name, n, *_ in _carrots(ctl)}


def test_drops(keep: bool = False) -> bool:
    """Carrots a player knocks out without picking them up land for everyone; picking one up removes it everywhere."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        s = c.call("state")["player"]
        yaw = math.radians(s["yaw"])
        at = [s["pos"][0] + math.sin(yaw) * 4, s["pos"][1], s["pos"][2] + math.cos(yaw) * 4]
        res = c.call("pull_drop", pos=at, count=6, timeout_ms=30000)
        _log(f"client knocked out {res.get('pulled')} carrots without picking them up: {res}")
        a, b = _landed(c, h, at)
        _log(f"client={a} host={b}")
        if a["lying"] == 0 or (a["lying"], a["lying_hash"], a["ground_hash"]) != (b["lying"], b["lying_hash"], b["ground_hash"]):
            _log("FAIL: the client's dropped carrots don't lie on the host's side too")
            ok = False
        carrots = _world(c).get("carrots")
        _log(f"client carrots in inventory: {carrots}")
        # The host hits some with a tool that doesn't pick up: they're only launched again, and must land for both.
        # (Up to 1.1.3 the client was told they had been picked up, and only the host still saw them.)
        before = b["lying"]
        h.call("teleport", pos=[at[0] - 1.5, at[1] + 0.5, at[2]])
        time.sleep(1.0)
        _log(f"host knocks 3 away: {h.call('take_lying', pos=at, radius=4, max=3)}")
        a, b = _landed(c, h, at)
        _log(f"after the host knocked them away: client={a} host={b}")
        if b["lying"] != before or (a["lying"], a["lying_hash"]) != (b["lying"], b["lying_hash"]):
            _log("FAIL: carrots that were only knocked away don't lie there for both")
            ok = False
        # Carrots missing on one side only are found by the check: the host's world counts.
        for who, ctl in (("client", c), ("host", h)):
            _log(f"{who} loses: {ctl.call('lose_lying', pos=at, radius=6, max=2)}")
            good = False
            for _ in range(50):
                time.sleep(1)
                a, b = _flight(c, at), _flight(h, at)
                if (a["lying"], a["lying_hash"]) == (b["lying"], b["lying_hash"]):
                    good = True
                    break
            _log(f"after the check: client={a} host={b}")
            if not good or b["lying"] != before - (2 if who == "host" else 0):
                _log(f"FAIL: carrots lost by the {who} weren't put right")
                ok = False
        # Dug up for the client, while the host has them nowhere, neither in the ground nor dug up.
        gone, dug = h.call("lose_planted", pos=at, count=2)["lost"], c.call("lose_planted", pos=at, count=2, dug=True)["lost"]
        same = _wait(lambda: _dug_by_world(h) == _dug_by_world(c), 50)
        _log(f"nowhere at the host {gone}, dug up for the client {dug}: dug up now {_dug_by_world(h)} and {_dug_by_world(c)}")
        if len(gone) != 2 or gone != dug or not same:
            _log("FAIL: the host doesn't know that they were dug up")
            ok = False
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_robotcarry(keep: bool = False) -> bool:
    """A robot the host bought can be picked up, carried and put down by the client; the host follows and takes over.
    Meanwhile the other robots go on moving for the client."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        me = h.call("state")["player"]["pos"]
        _open_gates(h)  # a robot can only be put down in an unlocked zone ("Can't drop here")
        hr, _ = _robots(h)
        # A ground robot: a collector (type 2) hovers on its own flight NavMesh, so the ground under it isn't a spot
        # its agent can be put down on.
        free = sorted((r for r in hr.values() if not r["purchased"]), key=lambda r: _dist(r["pos"], me))
        robot = ([r for r in free if r.get("type") != 2] + free)[0]
        _log(f"robot {robot['id'][:8]} type {robot.get('type')}")
        rid = robot["id"]
        h.call("earn", amount=500_000)
        time.sleep(1.5)
        _log(f"host buys robot {rid[:8]} with E: {h.call('robot_call', id=rid, method='Interact')}")
        others = [r["id"] for r in free if r["id"] != rid][:3]
        for o in others:
            h.call("robot_call", id=o, method="Interact")
        # 1.0.8: the client must be able to lift a robot the host is busy running (its copy is a frozen puppet).
        busy = _wait(lambda: _robots(h)[0][rid]["state"] not in ("IdleState", ""), 30)
        _log(f"robot state on the host: {_robots(h)[0][rid]['state']} (busy: {busy}); client puppets {_robots(c)[1]['robots_puppeted']}")
        # Control: the host, who runs the robot, lifts it and puts it back down (the same commands the client uses).
        hpos = _robots(h)[0][rid]["pos"]
        h.call("teleport", pos=[hpos[0] + 2.0, hpos[1] + 0.5, hpos[2]])
        time.sleep(1.5)
        up = h.call("robot_carry", id=rid)
        time.sleep(1.5)
        down = h.call("robot_carry", place=hpos) if up.get("carried") else {}
        _log(f"control, the host lifts it {up} and puts it down: {down}")
        h.call("teleport", pos=[hpos[0] + 25, hpos[1] + 1, hpos[2] + 25])
        time.sleep(3)
        pos = _robots(c)[0][rid]["pos"]
        c.call("teleport", pos=[pos[0] + 1.5, pos[1] + 0.5, pos[2]])
        time.sleep(1.5)
        res = c.call("robot_carry", id=rid)
        _log(f"client picks it up: {res}")
        if not res.get("carried"):
            _log("FAIL: the client couldn't pick up the host's robot")
            ok = False
        far = [pos[0] + 12, pos[1] + 0.5, pos[2] + 6]
        c.call("teleport", pos=far)
        _wait(lambda: _dist((there := _robots(h)[0][rid]["pos"]), _robots(c)[0][rid]["pos"]) <= 2.0 and _dist(there, pos) >= 5, 6)
        cpos, hpos = _robots(c)[0][rid]["pos"], _robots(h)[0][rid]["pos"]
        _log(f"carried: client sees it at {cpos}, host at {hpos} ({_dist(cpos, hpos):.2f} m apart)")
        if _dist(cpos, hpos) > 2.0 or _dist(hpos, pos) < 5:
            _log("FAIL: the host's robot didn't follow the client carrying it")
            ok = False
        # The robots nobody carries: once one has walked a few metres on the host, the client must have seen it walk.
        seen, ran = _robots(c)[0], _robots(h)[0]

        def walked() -> list:
            now = _robots(h)[0]
            return [o for o in others if _dist(now[o]["pos"], ran[o]["pos"]) > 3]

        def follows() -> bool:
            here, there = _robots(c)[0][o]["pos"], _robots(h)[0][o]["pos"]
            return _dist(here, there) < 1.5 and _dist(here, seen[o]["pos"]) > 1

        if gone := _wait(walked, 60):
            o = gone[0]
            good = _wait(follows, 6)
            _log(f"meanwhile robot {o[:8]} is at {_robots(h)[0][o]['pos']} on the host and at {_robots(c)[0][o]['pos']} on the client")
            if not good:
                _log("FAIL: the other robots stand still for the client while it carries one")
                ok = False
        else:
            _log("FAIL: no other robot moved on the host (nothing to compare)")
            ok = False
        # Put it down back where the robot was walking (known ground on its navmesh), standing next to it.
        c.call("teleport", pos=[pos[0] + 2.0, pos[1] + 0.5, pos[2]])
        time.sleep(2.0)
        res, drop = {}, None
        for dx, dz in ((0, 0), (0.5, 1.0), (0.5, -1.0), (-1.0, 0), (1.0, 0), (0, 2.0)):
            drop = [pos[0] + dx, pos[1], pos[2] + dz]
            res = c.call("robot_carry", place=drop)
            if res.get("placed"):
                break
            time.sleep(0.5)
        _log(f"client puts it down at {drop}: {res}")
        if not res.get("placed"):
            # The game's own drop along the camera's aim, looking at the ground in front.
            tries = [(yaw, pitch) for yaw in range(0, 360, 45) for pitch in (30.0, 45.0, 60.0)]
            for yaw, pitch in tries:
                c.call("look", yaw=float(yaw), pitch=pitch)
                time.sleep(0.3)
                res = c.call("robot_carry", drop=True)
                if res.get("placed"):
                    _log(f"dropped along the camera's aim, yaw {yaw} pitch {pitch}: {res}")
                    time.sleep(1.5)
                    drop = _robots(c)[0][rid]["pos"]
                    break
            else:
                _log(f"no drop along the camera's aim in {len(tries)} directions: {res}")
        if not res.get("placed"):
            # As a player does: look at the ground in front and press the buttons (to use things, then the tool's).
            for how in ("x", "rt"):
                c.call("look", pitch=40.0)
                time.sleep(0.5)
                Pad(c).press(how)
                time.sleep(2.0)
                if not _robots(c)[0][rid].get("carried"):
                    res = {"placed": True, "by": how}
                    drop = _robots(c)[0][rid]["pos"]
                    break
            _log(f"put down with the controller: {res}")
        if not res.get("placed"):
            _log("FAIL: the game wouldn't let the client put the robot down anywhere nearby")
            ok = False
        for _ in range(12):
            time.sleep(1)
            cr, ce = _robots(c)
            hr, he = _robots(h)
            if he["robots_puppeted"] == 0:
                break
        _log(f"client sees carried={cr[rid].get('carried')}, releases sent {ce['robot_releases_sent']}; host carried={hr[rid].get('carried')}")
        cr, ce = _robots(c)
        hr, he = _robots(h)
        cpos, hpos = cr[rid]["pos"], hr[rid]["pos"]
        _log(f"put down: client {cpos}, host {hpos}; host puppets {he['robots_puppeted']}, client puppets {ce['robots_puppeted']}")
        if _dist(hpos, drop) > 3.0 or _dist(cpos, hpos) > 2.0:
            _log("FAIL: the robot isn't where the client put it down, on both sides")
            ok = False
        if he["robots_puppeted"] != 0:
            _log("FAIL: the host didn't take the robot back after it was put down")
            ok = False
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_pause(keep: bool = False) -> bool:
    """With another player in the game the pause menu doesn't stop time; alone it still pauses as usual."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        pad = Pad(h)

        def paused_menu(want: bool) -> bool:
            if pad.pause_menu(want):
                time.sleep(0.5)
                return True
            _log(f"note: the pause menu didn't {'open' if want else 'close'}")
            return False

        def report(what):
            w = _world(h)
            _log(f"{what}: time scale {w['time_scale']}, world paused {w.get('world_paused')}, pauses skipped {w.get('pauses_skipped')}, "
                 f"peers {[p['id'] for p in h.call('state')['net']['peers']]}")
            return w['time_scale']

        if not paused_menu(True):
            _log("FAIL: the host's pause menu didn't open")
            ok = False
        ts = report("host pause menu open with the client here")
        if ts != 1:
            _log("FAIL: the host's pause menu stopped time with another player in the game")
            ok = False
        if not paused_menu(False):
            ok = False
        report("menu closed")
        from tests_safety import _suspend
        _suspend(cp.pid, True)  # the client's PC hangs: the host drops it after the timeout
        try:
            h.wait_for(lambda s: not s["net"]["peers"], "client gone", 30)
            time.sleep(1)
            if not paused_menu(True):
                _log("FAIL: the pause menu didn't open the second time")
                ok = False
            ts = report("host pause menu open alone")
            if ts != 0:
                _log("FAIL: alone, the pause menu should stop time as usual")
                ok = False
            paused_menu(False)
        finally:
            _suspend(cp.pid, False)
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _lifts(ctl) -> dict:
    return {e["id"]: e for e in ctl.call("elevators", timeout_ms=15000)["elevators"]}


def test_elevator(keep: bool = False) -> bool:
    """Elevators: a call from either player moves the elevator for both, and both copies stop at the same place;
    two calls at once end with both players agreeing on the floor (the host decides)."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        lifts = _lifts(h)
        _log(f"host elevators: {json.dumps(lifts)}")
        usable = [e for e in lifts.values() if e["floors"] >= 2]
        if not usable:
            _log("FAIL: no elevator with two floors in this world")
            return False
        lift = sorted(usable, key=lambda e: not e["enabled"])[0]
        lid, floors = lift["id"], lift["floors"]
        if not lift["enabled"]:
            _skip("the way of the elevator: all are still switched off (their hatches are closed)")

        def agree(who: str, floor: int, timeout=45.0) -> bool:
            def same():
                a, b = _lifts(h)[lid], _lifts(c)[lid]
                if a["floor"] != floor or b["floor"] != floor:
                    return False
                return not lift["enabled"] or (not a["moving"] and not b["moving"] and _dist(a["pos"], b["pos"]) < 0.3)
            res = _wait(same, timeout)
            a, b = _lifts(h)[lid], _lifts(c)[lid]
            _log(f"after {who}'s call to floor {floor}: host floor {a['floor']} at {a.get('pos')}, "
                 f"client floor {b['floor']} at {b.get('pos')}")
            return res

        f1 = (lift["floor"] + 1) % floors
        _log(f"host calls elevator {lid} to floor {f1}: {h.call('elevator_call', id=lid, floor=f1)}")
        if not agree("the host", f1):
            _log("FAIL: the client's elevator didn't follow the host's call")
            ok = False
        f2 = (f1 + 1) % floors
        _log(f"client calls it to floor {f2}: {c.call('elevator_call', id=lid, floor=f2)}")
        if not agree("the client", f2):
            _log("FAIL: the host's elevator didn't follow the client's call")
            ok = False
        a, b = (f2 + 1) % floors, f2
        h.call("elevator_call", id=lid, floor=a)
        c.call("elevator_call", id=lid, floor=b)
        time.sleep(4)
        hf, cf = _lifts(h)[lid]["floor"], _lifts(c)[lid]["floor"]
        _log(f"both call at once (host {a}, client {b}): host floor {hf}, client floor {cf}")
        if not agree("both", hf):
            _log("FAIL: after two calls at once the players don't agree on the elevator")
            ok = False
        skip = ("elevators", "hatches")
        _log(f"counters: host {json.dumps({k: v for k, v in h.call('elevators').items() if k not in skip})}, "
             f"client {json.dumps({k: v for k, v in c.call('elevators').items() if k not in skip})}")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_elevatorjoin(keep: bool = False) -> bool:
    """An elevator called while someone is still loading the world goes where it was called: the one who joins doesn't send
    it back to the floor in their copy of the world."""
    from tests import _begin_client, _in_gameplay, _start_host  # defined after tests.py imports this module
    ok = True
    try:
        hp, h = _start_host(fresh=True)
        # One that is switched on: the levers of the others do nothing yet.
        lift = next((e for e in _lifts(h).values() if e["floors"] >= 2 and e["enabled"]), None)
        if lift is None:
            _log("FAIL: no elevator with two floors that is switched on in this world")
            return False
        lid, floor = lift["id"], (lift["floor"] + 1) % lift["floors"]
        sent = h.call("state")["net"]["join"]["worlds_sent"]
        cp, c = _begin_client()
        # The world is on its way, with the elevator at its old floor in it.
        ok &= _check(_wait(lambda: h.call("state")["net"]["join"]["worlds_sent"] > sent, 240), "the host sent its world")
        _log(f"host calls elevator {lid} from floor {lift['floor']} to {floor}: {h.call('elevator_call', id=lid, floor=floor)}")
        ok &= _check(_wait(lambda: _lifts(h)[lid]["floor"] == floor, 2), "the host's elevator is on its way there")
        early = c.call("state")
        ok &= _check(not _in_gameplay(early) or early["net"]["join"]["status"] != "joined", "the client is still loading then")
        calls = c.call("elevators", timeout_ms=60000)["calls_sent"]
        c.wait_for(_joined, "client joined", timeout=240)
        same = _wait(lambda: _lifts(c)[lid]["floor"] == floor, 15)
        time.sleep(3)
        hf, cf, more = _lifts(h)[lid]["floor"], _lifts(c)[lid]["floor"], c.call("elevators")["calls_sent"] - calls
        ok &= _check(same and hf == floor and cf == floor and more == 0,
                     f"it stays called to floor {floor}: host {hf}, client {cf}, calls the client made up: {more}")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_explosion(keep: bool = False) -> bool:
    """A grenade going off is seen and heard by everyone: each side's explosion plays once on the other, never echoed back, and not
    for someone who was still loading the world."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)

        start = [_blasts(x) for x in (h, c)]

        for name, a, b in (("host", h, c), ("client", c, h)):
            me = a.call("state")["player"]["pos"]
            sent0, shown0 = _blasts(a)["sent"], _blasts(b)["shown"]
            _log(f"{name} grenade goes off: {a.call('explode', pos=[me[0] + 4, me[1], me[2]])}")
            seen = _wait(lambda: _blasts(b)["shown"] == shown0 + 1, 8)
            time.sleep(1)
            sent, shown = _blasts(a)["sent"], _blasts(b)["shown"]
            _log(f"{name}: sent {sent - sent0}, the other side showed {shown - shown0}")
            if not seen or sent - sent0 != 1 or shown - shown0 != 1:
                _log(f"FAIL: the {name}'s explosion didn't show exactly once on the other side")
                ok = False
        (hs, host), (cs, client) = ((_blasts(x)["sent"] - s["sent"], _blasts(x)["played"] - s["played"]) for x, s in zip((h, c), start))
        if hs != 1 or cs != 1:
            _log(f"FAIL: explosions were sent back (host sent {hs}, client sent {cs})")
            ok = False
        ok &= _check(host == client == 2, f"two grenades, and each player saw both once: host {host}, client {client}")

        # What goes off while someone loads the world is over when they are in it.
        shown, sent = _blasts(c)["shown"], h.call("state")["net"]["join"]["worlds_sent"]
        _tune(c, auto_join=False)
        _to_menu(c, "client")
        _tune(c, auto_join=True)
        ok &= _check(_wait(lambda: h.call("state")["net"]["join"]["worlds_sent"] > sent, 60, 0.1), "the host sent its world")
        me = h.call("state")["player"]["pos"]
        for _ in range(5):
            h.call("explode", pos=[me[0] + 4, me[1], me[2]])
            time.sleep(0.1)
        ok &= _check(not _joined(c.call("state")), "the client is still loading when five grenades go off")
        c.wait_for(_joined, "client joined", timeout=120)
        time.sleep(3)
        late = _blasts(c)["shown"] - shown
        ok &= _check(late == 0, f"none of them goes off once more for the client when it is there: {late}")
        h.call("explode", pos=[me[0] + 4, me[1], me[2]])
        ok &= _check(_wait(lambda: _blasts(c)["shown"] - shown - late == 1, 8), "the next one does")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_blastpickup(keep: bool = False) -> bool:
    """A blast whose tool picks the carrots up (a grenade from the launcher) leaves nothing lying on the other side:
    before 1.0.6 the host replayed it without the tool, so every carrot the client had picked up lay there again."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        s = c.call("state")["player"]
        yaw = math.radians(s["yaw"])
        res, used = None, None
        for tool in range(0, 8):  # the first tool that picks the blasted carrots up (into the client's inventory)
            d = 5 + 4 * tool  # fresh ground for each try
            at = [s["pos"][0] + math.sin(yaw) * d, s["pos"][1], s["pos"][2] + math.cos(yaw) * d]
            before_h = _flight(h, at, radius=15)
            carrots0 = _world(c).get("carrots", 0)
            res = c.call("dig", pos=at, radius=2.5, tool=tool)
            if not res.get("ok"):
                continue
            if _wait(lambda: _world(c).get("carrots", 0) > carrots0, 3):
                used = tool
                res["picked_up"] = _world(c).get("carrots", 0) - carrots0
                break
        _log(f"client blast with pickup tool {used}: {res}")
        if used is None:
            _log("FAIL: no tool here picked up the blasted carrots (can't check)")
            return False
        a, b = _landed(c, h, at, radius=15)
        _log(f"before: host={before_h}; after: client={a} host={b}")
        # Whatever the blast's tool took is gone on both sides; what it only launched lies on both sides.
        if (a["lying"], a["lying_hash"]) != (b["lying"], b["lying_hash"]):
            _log("FAIL: the host and the client don't see the same carrots lying after the blast")
            ok = False
        hc = h.call("carrots", timeout_ms=15000)
        _log(f"host: taken remotely {hc.get('lying_taken_remotely')}, missed {hc.get('lying_taken_missed')}, "
             f"still waiting {hc.get('lying_taken_pending')}; client blast pickups sent {c.call('carrots', timeout_ms=15000).get('blast_pickups_sent')}")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_beacon(keep: bool = False) -> bool:
    """The robot beacon is one for everyone: whoever places it last, both games show only that one and the host's
    robots go to it."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        me = h.call("state")["player"]["pos"]
        hr, _ = _robots(h)
        near = sorted((r for r in hr.values() if not r["purchased"]), key=lambda r: _dist(r["pos"], me))[:3]
        h.call("earn", amount=500_000)
        time.sleep(1.5)
        for r in near:
            h.call("robot_call", id=r["id"], method="Interact")
        time.sleep(3)
        bought = [r["id"] for r in near]
        _log(f"bought {len(bought)} robots near {me}")
        started = {i: _robots(h)[0][i]["pos"] for i in bought}

        def beacon(ctl):
            return ctl.call("beacon")["beacon"]

        def close(a, b, d=2.0):
            return a is not None and b is not None and _dist(a, b) <= d

        def place_near(who, ctl, center, avoid=None):
            """Places the beacon on the first spot around center the game accepts (ground near the player)."""
            for radius in (3, 5, 8, 12):
                for k in range(8):
                    a = k * math.pi / 4
                    at = [center[0] + math.cos(a) * radius, center[1], center[2] + math.sin(a) * radius]
                    if avoid is not None and _dist(at, avoid) < 5:
                        continue
                    res = ctl.call("beacon_place", pos=at)
                    if res.get("placed"):
                        _log(f"{who} places the beacon at {[round(v, 1) for v in at]}: {res['beacon']}")
                        return res["beacon"]["pos"]
            _log(f"FAIL: the {who}'s game accepted no spot for the beacon around {center}")
            return None

        cme = c.call("state")["player"]["pos"]
        spot_a = spot_b = None
        for who, placer, center in (("host", h, me), ("client", c, cme), ("host", h, me)):
            mine = place_near(who, placer, center, avoid=spot_a if who == "client" else None)
            if mine is None:
                ok = False
                continue
            if who == "host" and spot_a is None:
                spot_a = mine
            elif who == "client":
                spot_b = mine
            last = mine

            def agree():
                hb, cb = beacon(h), beacon(c)
                return (close(hb.get("pos"), mine) and close(cb.get("pos"), mine)
                        and hb["lamps"] == 1 and cb["lamps"] == 1)
            got = _wait(agree, timeout=8)
            hb, cb = beacon(h), beacon(c)
            _log(f"  host={hb} client={cb}")
            ok &= _check(bool(got), f"after the {who} placed it, both games show one beacon, at the same spot")
            ok &= _check(hb.get("robots", 0) > 0, f"the host's robots were sent to the {who}'s beacon")
        if spot_a is None:
            raise RuntimeError("no beacon spot found")
        # Both place it before either hears of the other: the same one must be left for both, whoever was first.
        for first, second, one, two in ((h, c, spot_a, spot_b), (c, h, spot_b, spot_a)) if spot_b else ():
            for ctl in (h, c):
                ctl.call("tune", sim_kbps=4000, sim_delay_ms=400)
            t0 = time.time()
            placed = [first.call("beacon_place", pos=one).get("placed"), second.call("beacon_place", pos=two).get("placed")]
            took = time.time() - t0
            ok &= _check(placed == [True, True] and took < 0.4, f"both place it at the same time ({placed}, within {took:.2f} s)")
            time.sleep(2.5)  # there and back
            for ctl in (h, c):
                ctl.call("tune", sim_kbps=0, sim_delay_ms=0)
            same = _wait(lambda: close((hb := beacon(h)).get("pos"), (cb := beacon(c)).get("pos"), 1.0) and hb["lamps"] == cb["lamps"] == 1, timeout=8)
            _log(f"  host={beacon(h)} client={beacon(c)}")
            ok &= _check(bool(same), "both games show the same one")
        spot_a = place_near("host", h, me) or last
        # The crew sets off. Since December 2026 it can't reach the starting yard of a new game (it stops at the foot of
        # it, also with nobody else connected: diag_beacon.py), and the beacon takes only as many robots as it has room for.
        crew = beacon(h)["robots"]

        def going():
            rs = _robots(h)[0]
            return [i for i in bought if _dist(rs[i]["pos"], spot_a) <= 6
                    or (rs[i]["state"] == "BeaconArrivalState" and _dist(rs[i]["pos"], started[i]) > 4)]
        _wait(lambda: len(going()) >= crew, timeout=40, interval=1.0)
        ok &= _check(crew > 0 and len(going()) >= crew, f"the beacon's crew ({crew}) set off for it: {len(going())} on the way or there")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
