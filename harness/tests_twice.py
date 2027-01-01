"""Two players buy, open or feed the same thing at the same moment: it is paid once (src/qcmp/Twice.cs). Or they take the same
carrot, or sell the same box: one of them has it (src/qcmp/Taken.cs)."""
from __future__ import annotations

import time
from concurrent.futures import ThreadPoolExecutor

import qc
from tests import (_check, _comes_back, _converge, _dist, _finish_field, _inv, _log, _objects, _peer, _repaired, _sell_point, _skip, _tune,
                   _wait, _world, start_pair)
from tests_interactables import _ic

DELAY_MS = 400  # each way: what one player does reaches the other long after they did the same


def _at_once(h, c, call) -> tuple:
    """The same call in both games, within a few hundredths of a second."""
    with ThreadPoolExecutor(2) as pool:
        return tuple(pool.map(call, (h, c)))


def _delay(h, c, ms: int) -> None:
    """What is on the way between the two takes that long, each way (0: no longer than it does)."""
    for ctl in (h, c):
        _tune(ctl, sim_kbps=4000 if ms else 0, sim_delay_ms=ms)  # the delay is part of the simulated link: none without a speed


def _settled(h, c, what: str) -> bool:
    """Everything has arrived, the host's total has gone round, and both wallets agree."""
    time.sleep(2 * DELAY_MS / 1000 + 2.5)
    return _converge(h, c, lambda w: w.get("coins"), f"wallet after {what}", timeout=8)


def _bought_once(h, c, what: str, call, there=None) -> bool:
    """Both buy it at once: the client gets its coins back, and the wallet has paid the price once. All must be settled."""
    ok = True
    hw, cw = _world(h), _world(c)
    _at_once(h, c, call)
    if there:
        ok &= _check(bool(_wait(lambda: there(h) and there(c), timeout=8)), f"{what}: both have it")
    ok &= _settled(h, c, what)
    price, own = _world(h)["coins_paid"] - hw["coins_paid"], _world(c)["coins_paid"] - cw["coins_paid"]
    ok &= _check(price > 0 and abs(own - price) < 0.01, f"{what}: both paid ({price} and {own})")
    ok &= _check(_world(c)["payments_returned"] == cw["payments_returned"] + 1, f"{what}: the client took its payment back")
    paid = hw["coins"] - _world(h)["coins"]
    return ok & _check(abs(paid - price) < 0.01, f"{what}: {paid} coins gone for a price of {price}")


def _stuff(ctl) -> dict:
    i = _inv(ctl)
    return {k: i[k] for k in ("keys", "mandragoras", "ultimate_points")}


def _changed(what: str, who: str, before: dict, after: dict, **want) -> bool:
    diff = {k: after[k] - before[k] for k in before if after[k] != before[k]}
    return _check(diff == want, f"{what}: {who}'s own things changed by {diff} (should be {want})")


def test_paytwice(keep: bool = False) -> bool:
    """Upgrades, tools, sell points, robots, gates, keys, stones, chests, coin piles and the giant carrot, taken by both players at once."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        me = h.call("state")["player"]["pos"]
        near = lambda items: sorted(items, key=lambda i: _dist(i["pos"], me))
        _delay(h, c, DELAY_MS)

        # ---- coins
        h.call("earn", amount=200_000)  # not more: float coins lose cents above ~1e6
        ok &= _settled(h, c, "earning")
        ok &= _bought_once(h, c, "an upgrade", lambda ctl: ctl.call("buy_upgrade"))
        ok &= _check(_objects(h)["upgrades"] == _objects(c)["upgrades"], "same upgrade levels")
        slots = near(s for s in h.call("slots")["items"] if not s["purchased"])
        ok &= _bought_once(h, c, f"tool {slots[0]['tool']}", lambda ctl: ctl.call("buy_tool", tool=slots[0]["tool"]),
                           there=lambda ctl: slots[0]["tool"] in _objects(ctl)["tools_unlocked"])
        robots = near(r for r in h.call("entities", timeout_ms=15000)["robots"] if not r["purchased"])
        if robots:
            ok &= _bought_once(h, c, "a robot", lambda ctl: ctl.call("robot_call", id=robots[0]["id"], method="Interact"))
        else:
            _skip("a robot")
        points = near(s for s in h.call("list2", kind="sellpoint")["items"] if not s["unlocked"] and not s["zone_locked"])
        if points:
            ok &= _bought_once(h, c, "a sell point", lambda ctl: ctl.call("use", kind="sellpoint", id=points[0]["id"]))
        else:
            _skip("a sell point")

        # ---- a tool the other one gets while it still flies to this player's hand
        if len(slots) > 1:
            _delay(h, c, 0)
            hw = _world(h)
            h.call("buy_tool", tool=slots[1]["tool"])
            time.sleep(0.3)
            c.call("buy_tool", tool=slots[1]["tool"])
            ok &= _check(bool(_wait(lambda: slots[1]["tool"] in _objects(c)["tools_unlocked"], timeout=8)), "the second tool is there")
            ok &= _settled(h, c, "a tool bought a moment later")
            price, paid = _world(h)["coins_paid"] - hw["coins_paid"], hw["coins"] - _world(h)["coins"]
            ok &= _check(price > 0 and abs(paid - price) < 0.01, f"a tool bought a moment later: {paid} coins gone for a price of {price}")
            _delay(h, c, DELAY_MS)
        else:
            _skip("a tool bought a moment later")

        # ---- not enough for two: what the wallet didn't have must not come back as new money.
        r = h.call("buy_upgrade", look=True)
        cost = r["cost"]
        h.call("spend", amount=_world(h)["coins"] - cost * 1.5)
        ok &= _settled(h, c, "spending all but one and a half times the price")
        rh, rc = _at_once(h, c, lambda ctl: ctl.call("buy_upgrade", id=r["id"]))
        ok &= _check(all(x.get("level") == x.get("level_before", -1) + 1 for x in (rh, rc)), f"both bought it: {rh} {rc}")
        ok &= _settled(h, c, "an upgrade there was money for once")
        ok &= _check(abs(_world(h)["coins"] - cost * 0.5) < 0.1, f"{_world(h)['coins']} coins left of {cost * 1.5}, price {cost}")

        # ---- a gate: one key
        gate = near(g for g in h.call("list", kind="gate")["items"] if not g["unlocked"])[0]
        for ctl in (h, c):
            ctl.call("add_key", amount=1)
        hs, cs = _stuff(h), _stuff(c)
        _at_once(h, c, lambda ctl: ctl.call("interact", kind="gate", id=gate["id"]))
        ok &= _settled(h, c, "a gate")
        ok &= _check(gate["id"] in _objects(h)["gates_unlocked"] and gate["id"] in _objects(c)["gates_unlocked"], "the gate is open for both")
        ok &= _changed("gate", "the host", hs, _stuff(h), keys=-1)
        ok &= _changed("gate", "the client", cs, _stuff(c))

        # ---- an ancient stone: one mandragora, one ultimate point (it comes a second later)
        for ctl in (h, c):
            ctl.call("add_mandragora", amount=1)
        hs, cs = _stuff(h), _stuff(c)
        for stone in near(s for s in h.call("list2", kind="tstone")["items"] if not s["active"])[:5]:
            _at_once(h, c, lambda ctl: ctl.call("use", kind="tstone", id=stone["id"]))
            if _ic(h)["tstone"][stone["id"]]["active"]:
                break
        ok &= _settled(h, c, "a stone")
        ok &= _changed("stone", "the host", hs, _stuff(h), mandragoras=-1, ultimate_points=1)
        ok &= _changed("stone", "the client", cs, _stuff(c))

        # ---- what's in a chest or a pile goes into the wallet once
        for kind, listed, use in (("chest", "list", "interact"), ("coinpile", "list2", "use")):
            item = near(i for i in h.call(listed, kind=kind)["items"] if not i.get("open") and not i.get("collected"))[0]
            coins = _world(h)["coins"]
            _at_once(h, c, lambda ctl: ctl.call(use, kind=kind, id=item["id"]))
            time.sleep(0.2)  # the client's hasn't reached the host yet
            got = _world(h)["coins"] - coins
            ok &= _settled(h, c, f"a {kind}")
            ok &= _check(got > 0 and abs(_world(h)["coins"] - coins - got) < 0.01, f"{kind}: {_world(h)['coins'] - coins} coins for {got} in it")

        # ---- the giant carrot: both pull at it, and then both get it out
        props = [i for i, left in h.call("objectives", timeout_ms=20000)["prop"].items() if left]
        if props:
            pull = lambda damage: _at_once(h, c, lambda ctl: ctl.call("once_use", kind="prop", id=props[0], damage=damage))
            coins, returned = _world(h)["coins"], _world(c)["payments_returned"]
            pull(100)  # the same from both, and both count
            ok &= _settled(h, c, "pulling at the giant carrot")
            ok &= _check(_world(h)["coins"] == coins and _world(c)["payments_returned"] == returned, "giant carrot: nothing paid or taken back before it's out")
            pull(1e6)
            time.sleep(0.2)
            got = _world(h)["coins"] - coins
            ok &= _settled(h, c, "the giant carrot")
            ok &= _check(got > 0 and abs(_world(h)["coins"] - coins - got) < 0.01, f"giant carrot: {_world(h)['coins'] - coins} coins for {got} in it")
            ok &= _check(_world(c)["payments_returned"] == returned + 1, "giant carrot: the client gave its coins back")
        else:
            _skip("the giant carrot")

        # ---- the key of a finished field: one player has it
        ok &= _finish_field(h, c)
        hs, cs = _stuff(h), _stuff(c)
        _at_once(h, c, lambda ctl: ctl.call("claim_pillar", field=35))
        ok &= _settled(h, c, "a field key")
        ok &= _changed("field key", "the host", hs, _stuff(h), keys=1)
        ok &= _changed("field key", "the client", cs, _stuff(c))
    except Exception as e:  # noqa: BLE001
        import traceback
        _log(f"FAIL: {e}\n{traceback.format_exc()}")
        ok = False
    finally:
        _delay(h, c, 0)
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_takenonce(keep: bool = False) -> bool:
    """Two players take the same ordinary carrot before one hears of the other: off the ground, out of it, one picks up what the
    other sells or only knocks out. One of them has it, whatever the other did with it since (still in the bag, sold with it), and
    also if the connection breaks before they hear of it. Bags, coins and what the fields count agree."""
    from tests import _start_client, _start_host
    from tests_worlds import _bag, _carrots_out, _knock_out, _where
    ok = True
    n = 4
    try:
        hp, h = _start_host(fresh=True)
        cp, c = _start_client()
        both = (h, c)
        me = h.call("state")["player"]["pos"]
        point = _sell_point(h, me)
        p, price = point["pos"], 0.0

        def beside() -> None:
            for ctl in both:
                ctl.call("teleport", pos=[p[0] + 2, p[1] + 1, p[2] + 2])
            time.sleep(1.5)

        def look() -> dict:
            hw, cw = _world(h), _world(c)
            x, y = (ctl.call("carrots", timeout_ms=15000) for ctl in both)
            return {"host": hw["carrots"], "client": cw["carrots"], "coins": hw["coins"], "sold": sum(f["sold"] for f in hw["fields"]),
                    "too_late": x["too_late"], "given_back": x["given_back"] + y["given_back"], "unsold": x["unsold"] + y["unsold"]}

        def adds_up() -> bool:
            """Every carrot that is out of the ground is somewhere, once, and both games say the same of the fields."""
            a, b, theirs = _carrots_out(h), _carrots_out(c), _bag(_inv(c))
            return all(f["out"] == f["sold"] + f["loose"] + f["cargo"] + theirs.get(i, 0) for i, f in a.items()) \
                and all(a[i][k] == b.get(i, {}).get(k) for i in a for k in ("out", "sold", "loose"))

        def once(what: str, was: dict, name: str, ids: list, **want) -> None:
            """The carrots are gone for both, one player has each or was paid for it, and what else is wanted has changed by that."""
            nonlocal ok, price
            time.sleep(2 * DELAY_MS / 1000 + 1)
            ok &= _check(bool(_wait(lambda: all(set(_where(x, name, ids)) == {"gone"} for x in both), 8)), f"{what}: gone for both: {[_where(x, name, ids) for x in both]}")
            ok &= _check(bool(_wait(adds_up, 8)), f"{what}: each is somewhere once: {_carrots_out(h)}, with the client {_bag(_inv(c))}")
            ok &= _converge(h, c, lambda w: w.get("coins"), f"{what}: coins", timeout=8)
            now = look()
            diff = {k: round(now[k] - was[k], 3) for k in now}
            price = price or (diff["coins"] / diff["sold"] if diff["sold"] else 0)
            ok &= _check(diff["host"] + diff["client"] + diff["sold"] == len(ids), f"{what}: {len(ids)} carrots, had once: {diff}")
            ok &= _check(abs(diff["coins"] - price * diff["sold"]) < 0.05, f"{what}: {diff['coins']} coins for {diff['sold']} sold at {price}")
            for k, v in want.items():
                ok &= _check(v(diff[k]) if callable(v) else diff[k] == v, f"{what}: {k} {diff[k]}")

        take = lambda ctl, name, ids: ctl.call("loose", name=name, ids=ids, take=True, timeout_ms=15000)["where"]
        sell = lambda ctl: ctl.call("use", kind="sellpoint", id=point["id"])

        def empty() -> None:
            """At first only five fit into a bag."""
            nonlocal ok
            _delay(h, c, 0)
            beside()
            for ctl in both:
                if _inv(ctl)["carrots"]:
                    sell(ctl)
            ok &= _check(bool(_wait(lambda: not any(_inv(x)["carrots"] for x in both), 10)), "both bags are empty")
            time.sleep(1)

        # 1. Both pick up the same ones off the ground. The host's player is first, wherever the message is.
        name, ids = _knock_out(c, both, me, n)
        _delay(h, c, DELAY_MS)
        was = look()
        _at_once(h, c, lambda ctl: take(ctl, name, ids))
        bags = [_inv(x)["carrots"] for x in both]
        ok &= _check(bags == [was["host"] + len(ids), was["client"] + len(ids)], f"at first both have them: {bags}")
        once("both pick them up", was, name, ids, host=len(ids), client=0, too_late=len(ids), given_back=len(ids), unsold=0)

        # 2. Out of the ground.
        empty()
        _delay(h, c, DELAY_MS)
        for dx, dz in ((0, 0), (6, 0), (0, 6)):
            r = h.call("pull_drop", pos=[me[0] + dx, me[1], me[2] + dz], radius=60, count=1, look=True, timeout_ms=30000)
            name, ids = next(iter(r["ids"].items()))
            ok &= _check(_where(c, name, ids) == ["planted"], f"carrot {ids} is in the ground for both")
            was = look()
            _at_once(h, c, lambda ctl: take(ctl, name, ids))
            once("both pull it", was, name, ids, host=1, client=0, given_back=1)

        # 3. One pulls it into the bag, for the other it only falls on the ground.
        for who, other in ((h, c), (c, h)):
            r = h.call("pull_drop", pos=me, radius=60, count=1, look=True, timeout_ms=30000)
            name, ids = next(iter(r["ids"].items()))
            was = look()
            _at_once(h, c, lambda ctl: take(ctl, name, ids) if ctl is who else ctl.call("pull_drop", pos=me, radius=60, count=1, timeout_ms=30000))
            once("one takes what the other knocks out", was, name, ids, sold=0, given_back=0)

        # 4. The client picks them up while they fall into a sell point in the host's game: too late for those that are sold by then.
        before = look()["given_back"]
        for late in (0.5, 0.8, 1.1):
            empty()
            name, ids = _knock_out(h, both, me, n)
            _delay(h, c, DELAY_MS)
            was = look()
            _where(h, name, ids, at=[[p[0] + d, p[1] + 6, p[2]] for d in (0, 0.5, -0.5, 1)][:len(ids)], mine=True)
            time.sleep(late)
            take(c, name, ids)
            time.sleep(2)
            once(f"picked up {late} s after they were thrown at a sell point", was, name, ids)
        ok &= _check(look()["given_back"] > before, "some of them were sold first")

        # 5. Too late, and sold with the whole bag before the client hears of it: paid back.
        empty()
        name, ids = _knock_out(h, both, me, n)
        _delay(h, c, DELAY_MS)
        time.sleep(1)
        was = look()
        _at_once(h, c, lambda ctl: take(ctl, name, ids))
        sell(c)
        time.sleep(0.8)
        ok &= _check(_inv(c)["carrots"] == 0 and _world(c)["coins"] > was["coins"], "the client has sold them by then")
        once("both pick them up and the client sells", was, name, ids, host=len(ids), client=-was["client"], sold=was["client"], unsold=len(ids))

        # 6. The connection breaks before the client hears that it was too late, with the carrots in the bag or sold.
        pid = _inv(c)["player_id"]
        for sells in (False, True):
            empty()
            name, ids = _knock_out(h, both, me, n)
            _delay(h, c, DELAY_MS)
            for ctl in both:
                _tune(ctl, timeout=4)
            time.sleep(1)
            was, back = look(), c.call("state")["net"]["reconnects"]
            _at_once(h, c, lambda ctl: take(ctl, name, ids))
            if sells:
                sell(c)
            time.sleep(0.6)
            _tune(h, sim_loss=1)  # the answer is on its way
            time.sleep(1 if sells else 0.3)  # a sale takes the game half a second
            _tune(c, sim_loss=1)
            held = h.call("players")["players"][pid]["carrots"]
            ok &= _check(held == (0 if sells else was["client"]), f"what the host stores for the client goes without them: {held}")
            c.wait_for(lambda s: s["net"].get("lost"), "client notices", timeout=30)
            for ctl in both:
                _tune(ctl, sim_kbps=0, sim_loss=0, sim_delay_ms=0)
            _comes_back(c, back)
            once("cut off" + (" after selling" if sells else ""), was, name, ids, host=len(ids), too_late=len(ids))

        # Nothing is left open, and the carrot check has nothing to put right.
        was = _repaired(h, c)
        time.sleep(5)  # several looks
        ok &= _check(_repaired(h, c) == was, f"the carrot check has nothing to put right: {was}, {_repaired(h, c)}")
        for who, ctl in (("host", h), ("client", c)):
            r = ctl.call("carrots", timeout_ms=15000)
            _log(f"{who}: {({k: v for k, v in r.items() if k.startswith('check_') or k.startswith('lying_taken')})}")
            ok &= _check(r["gone_but_here"] == 0 and r["late_open"] == 0 and r["lying_taken_pending"] == 0, f"{who}: nothing is left open")
        ok &= _check(adds_up(), f"and it all still adds up: {_carrots_out(h)}")
    except Exception as e:  # noqa: BLE001
        import traceback
        _log(f"FAIL: {e}\n{traceback.format_exc()}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_boxonce(keep: bool = False) -> bool:
    """Two players grab the same carrot box and sell it before one hears of the other: it is paid once, and its carrots count once
    for their field. If only one of them sells it, it leaves the other's hands."""
    from tests_movers import _boxes
    ok = True
    n, field, price = 4, 35, 0.0
    hp, cp, h, c = start_pair()
    try:
        both = (h, c)
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        me = h.call("state")["player"]["pos"]
        point = _sell_point(h, me)
        sold = lambda w: next(f["sold"] for f in w["fields"] if f["id"] == field)

        def look() -> dict:
            w = _world(h)
            return {"coins": w["coins"], "sold": sold(w), "unsold": h.call("carrots", timeout_ms=15000)["unsold"]}

        for what, sell, grab in (("one sells it", (c,), ()), ("both sell it", both, ()), ("the host sells it, the client only grabs it", (h,), (c,)),
                                 ("the client sells it, the host only grabs it", (c,), (h,))):
            _delay(h, c, 0)
            bid = h.call("spawn_box", pos=[me[0] + 1.5, me[1] + 1.5, me[2]], fields={str(field): n})["id"]
            ok &= _check(bool(_wait(lambda: all(bid in _boxes(x) for x in both), 8)), f"{what}: both have box {bid:#x}")
            time.sleep(2)  # it falls and settles
            at = _boxes(h)[bid]["pos"]
            for ctl, dx in ((h, -1.5), (c, 1.5)):
                ctl.call("teleport", pos=[at[0] + dx, at[1] + 0.5, at[2]])
            _delay(h, c, DELAY_MS)
            time.sleep(1.5)
            was = look()

            def act(ctl) -> list:
                done = []
                if ctl in sell + grab:
                    done.append(ctl.call("box", id=bid, action="carry", animate=False).get("carried"))
                if ctl in sell:
                    done.append(ctl.call("use", kind="sellpoint", id=point["id"]).get("ok"))
                return done

            t0 = time.time()
            did = _at_once(h, c, act)
            took = time.time() - t0
            ok &= _check(all(all(d) for d in did) and took < DELAY_MS / 1000, f"{what}: {did} within {took:.2f} s")
            ok &= _settled(h, c, what)
            ok &= _converge(h, c, sold, f"{what}: what the field counts")
            diff = {k: round(v - was[k], 3) for k, v in look().items()}
            price = price or diff["coins"]
            ok &= _check(price > 0 and abs(diff["coins"] - price) < 0.05, f"{what}: {diff['coins']} coins for a box worth {price}")
            ok &= _check(diff["sold"] == n and diff["unsold"] == (n if len(sell) > 1 else 0), f"{what}: the field counts its {n} carrots once: {diff}")
            left = [[b for i, b in _boxes(x).items() if i == bid or b["carried"]] for x in both]
            ok &= _check(left == [[], []], f"{what}: it is gone, and nobody holds a box: {left}")
    except Exception as e:  # noqa: BLE001
        import traceback
        _log(f"FAIL: {e}\n{traceback.format_exc()}")
        ok = False
    finally:
        _delay(h, c, 0)
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_lastpickup(keep: bool = False) -> bool:
    """What a player took just before the connection broke is in their bag when they come back, also if the host never got a report of
    that bag. The same goes for a world that is saved, or changed by the lever, in that moment. What they had sold by then is sold."""
    from tests import _start_client, _start_host
    from tests_worlds import _bag, _carrots_out, _knock_out, _pull_lever, _where
    ok = True
    try:
        hp, h = _start_host(fresh=True)
        cp, c = _start_client()
        both = (h, c)
        me = h.call("state")["player"]["pos"]
        point = _sell_point(h, me)
        pid = _inv(c)["player_id"]
        stored = lambda: h.call("players")["players"][pid]
        unreported = lambda: h.call("carrots", timeout_ms=15000)["unreported"]
        reconnects = lambda: c.call("state")["net"]["reconnects"]

        def take(n: int) -> int:
            """The client picks up so many. The host hears of that, but gets no report of the bag: as if the connection broke before."""
            nonlocal ok
            name, ids = _knock_out(h, both, me, n)
            had = stored()["carrots"]
            _tune(c, hold_reports=True)
            c.call("loose", name=name, ids=ids, take=True, timeout_ms=15000)
            ok &= _check(bool(_wait(lambda: set(_where(h, name, ids)) == {"gone"}, 8, 0.2)), f"the client has {len(ids)} carrots, gone for the host")
            ok &= _check(len(ids) > 0 and stored()["carrots"] == had and unreported() == len(ids), f"not in the bag the host stores: {stored()['carrots']}, {unreported()} open")
            return len(ids)

        def back_in(was: int) -> None:
            _tune(c, hold_reports=False)
            _comes_back(c, was)

        def cut() -> dict:
            """The connection breaks, and the client comes back. Returns what the host had stored for it meanwhile."""
            nonlocal ok
            was = reconnects()
            for ctl in both:
                _tune(ctl, timeout=4, sim_kbps=4000, sim_loss=1)
            c.wait_for(lambda s: s["net"].get("lost"), "client notices", timeout=30)
            ok &= _check(bool(_wait(lambda: not any(p["in_game"] for p in h.call("state")["net"]["peers"] if p["id"]), 15)), "so does the host")
            time.sleep(0.5)
            held = stored()
            for ctl in both:
                _tune(ctl, sim_kbps=0, sim_loss=0)
            back_in(was)
            return held

        # 1. Carrots, and the connection breaks.
        n = take(3)
        bag = _bag(_inv(c))
        held = cut()
        ok &= _check(held["carrots"] == n and _bag(held) == bag, f"the host puts them into the bag: {_bag(held)}, they had {bag}")
        ok &= _check(_bag(_inv(c)) == bag and unreported() == 0, f"the client has them again: {_bag(_inv(c))}")

        # 2. One more, and all are sold: once the coins are there, the host knows that the bag is empty.
        name, ids = _knock_out(h, both, me, 1)
        c.call("teleport", pos=[point["pos"][0] + 2, point["pos"][1] + 1, point["pos"][2] + 2])
        time.sleep(1.5)
        coins = _world(h)["coins"]
        c.call("loose", name=name, ids=ids, take=True, timeout_ms=15000)
        c.call("use", kind="sellpoint", id=point["id"])
        ok &= _check(bool(_wait(lambda: _world(h)["coins"] > coins, 8, 0.05)), "the host hears of the sale")
        now, open_ = stored()["carrots"], unreported()
        ok &= _check(now == 0 and open_ == 0, f"and at once that the bag is empty: {now}, {open_} open")
        coins = _world(h)["coins"]
        held = cut()
        ok &= _check(held["carrots"] == 0 and _inv(c)["carrots"] == 0, f"nothing comes back: {held['carrots']} and {_inv(c)['carrots']}")
        ok &= _check(_world(h)["coins"] == coins and _world(c)["coins"] == coins, f"the coins stay: {_world(h)['coins']} and {_world(c)['coins']}")

        # 3. The host saves: what goes with that save has them. The report then doesn't add them again.
        n = take(2)
        h.call("save")
        ok &= _check(bool(_wait(lambda: stored()["carrots"] == n and unreported() == 0, 15)), f"saved with the carrots in the bag: {stored()['carrots']}")
        _tune(c, hold_reports=False)
        time.sleep(1.5)
        ok &= _check(stored()["carrots"] == n == _inv(c)["carrots"], f"and once it is reported: {stored()['carrots']}")

        # 4. The lever: it plants what lies there, but not what the client has just picked up.
        _knock_out(h, both, me, 2)
        take(2)
        bag, was = _bag(_inv(c)), reconnects()
        ok &= _check(_pull_lever(h)["worked"], "the lever works")
        back_in(was)
        ok &= _check(_bag(_inv(c)) == bag, f"the client has the same carrots: {_bag(_inv(c))}, before {bag}")
        adds_up = lambda: all(f["out"] == f["sold"] + bag.get(i, 0) and f["loose"] == 0 for i, f in _carrots_out(h).items())
        ok &= _check(bool(_wait(adds_up, 8)), f"and no others are out of the ground: {_carrots_out(h)}")

        # 5. The key of a finished field: with the news that it is taken comes the report that the client has it.
        ok &= _finish_field(h, c)
        keys = stored()["keys"]
        c.call("claim_pillar", field=35)
        taken = lambda: next(p for p in h.call("pillars")["items"] if p["field"] == 35).get("collected")
        ok &= _check(bool(_wait(taken, 8, 0.02)), "the host sees that the key is taken")
        ok &= _check(stored()["keys"] == keys + 1, f"and knows who has it: {keys} -> {stored()['keys']}")
        held = cut()
        ok &= _check(held["keys"] == _inv(c)["keys"] == keys + 1, f"the client still has it: {_inv(c)['keys']}")
    except Exception as e:  # noqa: BLE001
        import traceback
        _log(f"FAIL: {e}\n{traceback.format_exc()}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
