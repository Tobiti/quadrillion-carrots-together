"""Two players buy, open or feed the same thing at the same moment: it is paid once (src/qcmp/Twice.cs)."""
from __future__ import annotations

import time
from concurrent.futures import ThreadPoolExecutor

import qc
from tests import _check, _converge, _dist, _inv, _log, _objects, _peer, _tune, _wait, _world, start_pair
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
    """Upgrades, tools, sell points, robots, gates, keys, stones, chests and coin piles, taken by both players at once."""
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
        points = near(s for s in h.call("list2", kind="sellpoint")["items"] if not s["unlocked"] and not s["zone_locked"])
        if points:
            ok &= _bought_once(h, c, "a sell point", lambda ctl: ctl.call("use", kind="sellpoint", id=points[0]["id"]))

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

        # ---- the key of a finished field: one player has it
        f = next(f for f in _world(h)["fields"] if f["id"] == 35)
        h.call("field_add", id=35, amount=max(0, f["total"] - f["sold"]))
        ok &= _check(bool(_wait(lambda: all(next(x for x in _world(ctl)["fields"] if x["id"] == 35)["complete"] for ctl in (h, c)), timeout=10)),
                     "field 35 complete for both")
        time.sleep(1.5)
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
