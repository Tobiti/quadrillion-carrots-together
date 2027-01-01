"""Worlds that change under a session, and what a player who goes away leaves behind (the review of December 2026).
Control port only: no real keys or mouse."""
from __future__ import annotations

import shutil
import time

import qc
import winshot
from pad import Pad
from tests import (HOST_CTRL, CLIENT_CTRL, SHARED_ENV, _all_landed, _dug, _sell_point, _begin_client, _carrots, _carrots_converge, _check, _converge, _dist,
                   _in_gameplay, _inv, _joined, _log, _mp, _new_game, _open_gates, _peer, _repaired, _skip, _sold, _start_client, _start_host, _to_menu, _tune, _wait, _world, start_pair)
from tests_movers import _boxes, _flight, _robots
from tests_safety import _mod_log


def _bag(inv: dict) -> dict:
    """The carrots in an inventory: how many of which field."""
    return {f: n for f, n in enumerate(inv.get("carrots_by_field", [])) if n}


def _pulled(ctl) -> dict:
    return {f["id"]: f["pulled"] for f in _world(ctl)["fields"] if f["pulled"]}


def _blast_into_bag(ctl, spots) -> list:
    """Blasts carrots out of the ground, at one spot after the other, until the player's first tool takes some of them into
    the bag. Returns where that was."""
    for spot in spots:
        at = ctl.call("pull_drop", pos=spot, radius=3, timeout_ms=30000).get("at")  # a carrot: as high as the ground is there
        had = _inv(ctl)["carrots"]
        if at and ctl.call("dig", pos=at, radius=2.5, tool=0).get("ok") and _wait(lambda: _inv(ctl)["carrots"] > had, 3):
            return at
    raise RuntimeError("no blasted carrots in the bag")


def _pull_lever(h) -> dict:
    """The host pulls the lever for lost carrots, again until it does something: the game wants some time between two pulls."""
    return _wait(lambda: (r := h.call("lever"))["worked"] and r, 40, 0.3) or {"worked": False, "back": -1}


def _lever(h, c) -> bool:
    """The lever for lost carrots: it plants what lies around and what is lost, but nothing that the friend carries, who gets
    the changed world. Both are in the host's world, and nothing is dug in it."""
    ok = True
    x, y, z = h.call("state")["player"]["pos"]
    loose = c.call("pull_drop", pos=[x, y, z], radius=10, count=3, timeout_ms=30000)["at"]  # nobody picks these up
    mine = _blast_into_bag(c, [[x, y, z - 6], [x - 6, y, z], [x - 6, y, z - 6]])
    theirs = _blast_into_bag(h, [[x + 6, y, z], [x, y, z + 6], [x + 6, y, z + 6]])
    _all_landed(h, c)
    kept, lost = _bag(_inv(c)), _bag(_inv(h))
    h.call("set_inv", carrots=0)
    pid = _inv(c)["player_id"]
    ok &= _check(bool(_wait(lambda: _bag(h.call("players")["players"].get(pid, {})) == kept)), f"the host knows what the friend carries: {kept}")
    out = sum(_pulled(h).values())
    lying = _flight(h, loose)["lying"]
    ok &= _check(not _bag(_inv(h)) and out > sum(kept.values()) and lying > 0, f"{out} carrots are out of the ground: some lie there, the host lost {lost}")

    ok &= _check(c.call("lever")["back"] == 0 and sum(_pulled(h).values()) == out, "nothing happens when the friend pulls the lever")
    before = c.call("state")["net"]["reconnects"]
    back = _pull_lever(h)["back"]
    ok &= _check(back == out - sum(kept.values()), f"the lever plants all but the friend's: {back} of {out}")
    ok &= _check(_pulled(h) == kept, f"only what the friend carries is out of the ground: {_pulled(h)}")
    ok &= _check(bool(_wait(lambda: not _joined(c.call("state")), 15, 0.1)), "the friend leaves the old world")
    again = _pull_lever(h)["back"]
    ok &= _check(again == 0 and not _joined(c.call("state")), f"pulled again while the friend is away: those carrots aren't planted either ({again})")

    c.wait_for(lambda s: s["net"]["reconnects"] > before and _joined(s), "the friend in the changed world", timeout=180)
    ok &= _check(bool(_wait(lambda: _bag(_inv(c)) == kept, 5)), f"the friend still has the same carrots: {_bag(_inv(c))}")
    time.sleep(8)  # several carrot checks: what is planted again must stay in the ground
    ok &= _check(_pulled(h) == kept and _pulled(c) == kept, f"still so in both games: {_pulled(h)} and {_pulled(c)}")
    for at in (loose, mine, theirs):
        a, b = _flight(h, at), _flight(c, at)
        same = all(a[k] == b[k] for k in ("in_ground", "ground_hash", "lying"))
        ok &= _check(same and a["lying"] == 0, f"the same carrots in the ground, none lying: {a['in_ground']} and {b['in_ground']}")
    ok &= _carrots_converge(h, c, "after the lever")
    was = c.call("state")["net"]["reconnects"]
    ok &= _check(_pull_lever(h)["back"] == 0, "nothing left to plant")
    time.sleep(3)
    s = c.call("state")
    return ok & _check(_joined(s) and s["net"]["reconnects"] == was, "then nobody has to load the world again")


def test_worlds(keep: bool = False) -> bool:
    """A friend who starts a world of its own while waiting for the host's, a host who starts another world while a friend
    plays, and one who changes it with the lever for lost carrots: nothing from the wrong world reaches the host's save, and
    both end up in the host's world."""
    ok = True
    qc.kill_all()
    time.sleep(1)
    for tag in ("host", "client"):
        shutil.rmtree(qc.RUNS / tag, ignore_errors=True)
    try:
        qc.launch("host", HOST_CTRL, "host", extra_env=SHARED_ENV)
        time.sleep(2)
        cp = qc.launch("client", CLIENT_CTRL, "client", extra_env=SHARED_ENV)
        h, c = qc.Ctl(HOST_CTRL).connect(120), qc.Ctl(CLIENT_CTRL).connect(120)
        winshot.move_window(winshot.main_window(cp.pid), 980, 40)
        for name, ctl in (("host", h), ("client", c)):
            ctl.wait_for(lambda s: s.get("scene") == "Menu", f"{name} main menu", timeout=120)
        c.wait_for(lambda s: (s.get("net") or {}).get("connected"), "client connected", timeout=30)

        # 1. The host is still at its menu; the friend gets bored and starts a game.
        time.sleep(2)
        c.call("new_game")
        c.wait_for(_in_gameplay, "client in a world of its own", timeout=120)
        c.call("earn", amount=1000)
        c.wait_for(lambda s: s.get("scene") == "Menu", "client taken back to the menu", timeout=60)
        _new_game(h, "host")
        c.wait_for(_joined, "client in the host's world", timeout=180)
        ok &= _check(_world(h)["coins"] < 1000, f"the coins of the friend's own world stayed there (host: {_world(h)['coins']})")
        ok &= _converge(h, c, lambda w: w.get("coins"), "coins after joining")
        ok &= _carrots_converge(h, c, "after joining")

        # 2. Something is dug, then the host starts a new world while the friend is in the old one.
        at = h.call("state")["player"]["pos"]
        c.call("dig", pos=[at[0], at[1], at[2] + 6.0], radius=2.5)
        _all_landed(h, c)
        ok &= _check(_dug(h) > 0, f"dug in the first world: {_dug(h)}")
        _to_menu(h, "host")
        ok &= _check(_joined(c.call("state")), "the friend plays on while the host is at its menu")
        _new_game(h, "host")
        c.wait_for(lambda s: s.get("scene") == "Menu", "client leaves the old world", timeout=60)
        c.wait_for(_joined, "client in the new world", timeout=180)
        time.sleep(8)  # several carrot checks: they used to dig up here what was dug in the old world
        ok &= _check(_dug(h) == 0, f"the new world is untouched: {_dug(h)} carrots dug")
        ok &= _carrots_converge(h, c, "in the new world")
        c.call("earn", amount=7)
        ok &= _converge(h, c, lambda w: w.get("coins"), "coins in the new world")

        # 3. The host changes that world with the lever for lost carrots.
        ok &= _lever(h, c)
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _carrots_out(ctl) -> dict:
    return {int(f): n for f, n in ctl.call("carrots_out", timeout_ms=15000)["fields"].items()}


def _take_half(ctl) -> dict:
    """Takes about half of the carrots out of a player's bag, and returns them by field."""
    had = _bag(_inv(ctl))
    ctl.call("set_inv", carrots=0)
    for f, n in had.items():
        ctl.call("collect", field=f, amount=n - n // 2)
    return {f: n // 2 for f, n in had.items() if n > 1}


def _buy_robot(h) -> str:
    """The host opens some gates and buys the nearest robot that works in the fields. Returns its id."""
    _open_gates(h)
    me = h.call("state")["player"]["pos"]
    h.call("earn", amount=500_000)
    time.sleep(1)
    free = [r for r in _robots(h)[0].values() if not r["purchased"] and r.get("type") != 2]
    rid = min(free, key=lambda r: _dist(r["pos"], me))["id"]
    h.call("robot_call", id=rid, method="Interact")
    return rid


def test_lever(keep: bool = False) -> bool:
    """The host pulls the lever for lost carrots while two friends play along: with a robot and a box in their hands, and
    with gifts on their way. All that is planted is what no player has, and in the end each carrot is there once."""
    from tests_emotes import GIVE, _em
    from tests_expansion import _start_three
    from tests_safety import _suspend
    ok = True
    ini = qc.GAME_DIR / "QCMP" / "qcmp.ini"
    before = ini.read_bytes()
    qc.kill_all()
    hung = []
    try:
        (_, _, h), (_, first, a), (_, _, b) = _start_three("lever")
        ctls, friends = [h, a, b], [a, b]
        x, y, z = h.call("state")["player"]["pos"]
        net = lambda ctl: ctl.call("state")["net"]
        joins = [net(ctl)["reconnects"] for ctl in friends]
        spots = iter([[x + dx, y, z + dz] for dx, dz in ((0, -6), (-6, 0), (-6, -6), (6, 0), (0, 6), (6, 6), (-6, 6), (6, -6), (0, -11), (-11, 0), (11, 0), (0, 11))])

        def players_have() -> dict:
            """The carrots in all three bags, by field."""
            res = {}
            for ctl in ctls:
                for f, n in _bag(_inv(ctl)).items():
                    res[f] = res.get(f, 0) + n
            return res

        def all_there() -> bool:
            """Of every field: what is out of the ground was sold, lies there, or somebody or something has it."""
            theirs = [_bag(_inv(ctl)) for ctl in friends]
            return all(n["out"] == n["sold"] + n["loose"] + n["cargo"] + sum(t.get(f, 0) for t in theirs) for f, n in _carrots_out(h).items())

        def pull(keeps: dict, what: str) -> bool:
            """The host pulls the lever: everything is planted but what the players keep, and their friends come back."""
            out = _carrots_out(h)
            total = sum(n["out"] - n["sold"] for n in out.values())
            back = _pull_lever(h)["back"]
            left = {f: n["out"] - n["sold"] for f, n in _carrots_out(h).items() if n["out"] > n["sold"]}
            good = _check(back == total - sum(keeps.values()), f"{what}: of {total} carrots {back} are planted again")
            good &= _check(left == keeps, f"{what}: only what the players have is out of the ground: {left}, they have {keeps}")
            while hung:
                _suspend(hung.pop(), False)
            for i, ctl in enumerate(friends):
                joins[i] = ctl.wait_for(lambda s: s["net"]["reconnects"] > joins[i] and _joined(s), "a friend in the changed world", timeout=120)["net"]["reconnects"]
            h.wait_for(lambda s: sum(p["in_game"] for p in s["net"]["peers"]) == 2, "the host sees both", timeout=30)
            good &= _check(bool(_wait(lambda: not any(_em(ctl)["open_gifts"] for ctl in ctls) and players_have() == keeps, 20)),
                           f"{what}: the players still have the same between them: {players_have()}")
            good &= _check(all(_pulled(ctl) == _pulled(h) for ctl in friends) and all_there(), f"{what}: the same for all three")
            return good

        # 1. The first friend holds a robot, the second a box. In both are carrots, as in the bags, and some lie around.
        rid = _buy_robot(h)
        for ctl in friends:
            _blast_into_bag(ctl, spots)
        _all_landed(*ctls)
        robot_has, box_has = [_take_half(ctl) for ctl in friends]
        for f, n in robot_has.items():
            h.call("robot_load", id=rid, field=f, amount=n)
        at = b.call("state")["player"]["pos"]
        bid = b.call("spawn_box", pos=[at[0] + 1.5, at[1] + 1.5, at[2]], fields=box_has)["id"]
        ok &= _check(bool(_wait(lambda: bid in _boxes(h), 5)), "the box is there for the host")
        time.sleep(1.5)
        ok &= _check(b.call("box", id=bid, action="carry").get("carried") is True, f"the second holds a box: {box_has}")
        p = _robots(a)[0][rid]["pos"]
        a.call("teleport", pos=[p[0] + 1.5, p[1] + 0.5, p[2]])
        time.sleep(1.5)
        ok &= _check(a.call("robot_carry", id=rid).get("carried") is True, f"the first holds a robot: {robot_has}")
        ok &= _check(bool(_wait(lambda: _robots(h)[0][rid]["carried"] or _robots(h)[1]["robots_puppeted"] == 1, 5)), "the host doesn't run it any more")
        ok &= _check(bool(_wait(all_there, 10)), f"before the lever every carrot is somewhere: {_carrots_out(h)}")
        _log(f"boxes: {_boxes(h)}")
        ok &= pull(players_have(), "a robot and a box in their hands")
        cargo = {f: n["cargo"] + n["loose"] for f, n in _carrots_out(h).items()}
        ok &= _check(not any(cargo.values()), f"nothing is left in robots and boxes or lying: {cargo}")
        _log(f"boxes: host {_boxes(h)}, first {_boxes(a)}, second {_boxes(b)}")
        ok &= _check(set(_boxes(h)) == set(_boxes(a)) == set(_boxes(b)), "the same boxes for all three")
        ok &= _check(bool(_wait(lambda: _robots(h)[1]["robots_puppeted"] == 0 and not any(_robots(ctl)[0][rid]["carried"] for ctl in ctls), 10)), "the host runs the robot again")
        spot = _robots(a)[0][rid]["pos"]
        a.call("teleport", pos=[spot[0] + 1.5, spot[1] + 0.5, spot[2]])
        time.sleep(1.5)
        ok &= _check(a.call("robot_carry", id=rid).get("carried") is True, "the first can lift it once more")
        time.sleep(1.5)
        put = [a.call("robot_carry", place=[spot[0] + dx, spot[1], spot[2] + dz]).get("placed") for dx, dz in ((0, 0), (0.5, 1), (-1, 0))]
        ok &= _check(any(put), "and put it down")
        at = b.call("state")["player"]["pos"]
        bid = h.call("spawn_box", pos=[at[0] + 1.5, at[1] + 1.5, at[2]], amount=1)["id"]
        time.sleep(3)
        ok &= _check(b.call("box", id=bid, action="carry").get("carried") is True, "the second can lift another box")
        time.sleep(1.5)
        b.call("box", id=bid, action="drop")
        h.call("box", id=bid, action="despawn")

        def meet(giver, dist: float, to) -> None:
            p = to.call("state")["player"]["pos"]
            giver.call("teleport", pos=[p[0] + dist, p[1] + 0.3, p[2]])

        # 2. The host and the second friend give theirs to the first, whose game hangs.
        for ctl in ctls:
            ctl.call("tweaks", set={"emotes": 1})
        a.call("teleport", pos=[x, y + 0.5, z])
        _blast_into_bag(h, spots)
        _all_landed(*ctls)
        ok &= _check(bool(_wait(lambda: all(_em(ctl)["ready"] for ctl in ctls), 20)), "gifts are possible")
        meet(h, 1.5, a), meet(b, -1.5, a)
        time.sleep(2)
        ok &= _check(all_there(), "before the gifts every carrot is somewhere")
        have, given = players_have(), {n: _bag(_inv(ctl)) for n, ctl in (("host", h), ("second", b))}
        hung.append(first.pid)
        _suspend(first.pid, True)
        to = next(p["id"] for p in net(h)["peers"] if p["id"] != net(b)["my_id"])
        for ctl in (h, b):
            ctl.call("emote", id=GIVE, target=to)
        ok &= _check(bool(_wait(lambda: _em(h)["open_gifts"] == _em(b)["open_gifts"] == 1 and _em(h)["deals"] == 2, 3, 0.2)), f"two gifts are on their way: {given}")
        time.sleep(0.7)  # the host hears that the second one's bag is empty
        ok &= pull(have, "gifts for a friend whose game hangs")

        # 3. The first gives to the second, but what one of them says takes three seconds to get to the host.
        for slow, what in ((a, "a gift the host hasn't heard of"), (b, "a gift that has arrived, but the host hasn't heard so")):
            loose = h.call("pull_drop", pos=[x, y, z], radius=20, count=3, timeout_ms=30000)["pulled"]
            ok &= _check(bool(_wait(lambda: all(_em(ctl)["ready"] for ctl in ctls), 20)), "gifts are possible")
            meet(b, 1.5, a)
            _all_landed(*ctls)
            have, mine, theirs, to = players_have(), _inv(a)["carrots"], _inv(b)["carrots"], net(b)["my_id"]
            ok &= _check(loose == 3 and mine > 0 and all_there(), f"{loose} carrots lie around, the first has {mine}, the second {theirs}")
            slow.call("tune", sim_kbps=10_000, sim_delay_ms=3000)
            a.call("emote", id=GIVE, target=to)
            if slow is b:
                ok &= _check(bool(_wait(lambda: _inv(b)["carrots"] == theirs + mine, 2, 0.1)), "the second has them already")
            ok &= _check(_em(a)["open_gifts"] == 1 and _em(h)["deals"] == (slow is b), "for the host the gift isn't finished")
            ok &= pull(have, what)
            slow.call("tune", sim_kbps=0, sim_delay_ms=0)

        time.sleep(8)  # several carrot checks: what is planted again must stay in the ground
        ok &= _check(all_there() and all(_pulled(ctl) == _pulled(h) for ctl in friends), f"still so after the carrot checks: {_pulled(h)}")
        ok &= _carrots_converge(h, a, "with the first") & _carrots_converge(h, b, "with the second")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        for pid in hung:
            _suspend(pid, False)
        if not keep:
            qc.kill_all()
        ini.write_bytes(before)
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _sale_goes_on(h, c) -> bool:
    """A friend joins while the host is selling, and a sale takes a while: for them the carrots are sold once, too."""
    c.call("tune", auto_join=False)
    _to_menu(c, "client")
    point = next(s for s in h.call("list2", kind="sellpoint")["items"] if s["unlocked"])
    p = point["pos"]
    h.call("teleport", pos=[p[0] + 2, p[1] + 1, p[2] + 2])
    h.call("set_inv", carrots=0)
    time.sleep(1)
    before, sales, sent = _sold(h), 0, h.call("state")["net"]["join"]["worlds_sent"]
    end = time.time() + 20
    while time.time() < end and h.call("state")["net"]["join"]["worlds_sent"] == sent:  # one after the other until the world is out
        h.call("collect", field=35, amount=5)
        h.call("use", kind="sellpoint", id=point["id"])  # takes the game half a second
        sales += 1
        if sales == 3:
            c.call("tune", auto_join=True)  # asks for the world at once
        time.sleep(0.1)
    now = before + 5 * sales
    ok = _check(_inv(h)["carrots"] == 0, f"the host sold five carrots {sales} times meanwhile")
    c.wait_for(_joined, "client in the host's world", timeout=90)
    same = _wait(lambda: _sold(h) == now == _sold(c), 15)
    ok &= _check("sale(s) go on" in _mod_log("client"), "some of the sales weren't done when the world was saved")
    return ok & _check(bool(same), f"sold: {now}, {_sold(h)} for the host, {_sold(c)} for the friend")


def test_race(keep: bool = False) -> bool:
    """A friend who presses New Game while the host's world is on its way to them ends up in the host's world."""
    ok = True
    try:
        hp, h = _start_host(fresh=True)
        me = h.call("state")["player"]["pos"]
        h.call("add_key", amount=30)
        gate = sorted(h.call("list", kind="gate")["items"], key=lambda g: _dist(g["pos"], me))[0]["id"]
        h.call("interact", kind="gate", id=gate)  # a new world has it closed
        opened = lambda ctl: next(g for g in ctl.call("list", kind="gate")["items"] if g["id"] == gate)
        time.sleep(1)
        _log(f"the host's gate: {opened(h)}")
        cp, c = _start_client()
        pressed = 0
        for delay in (0.2, 0.5):  # on its way, and about to be loaded
            c.call("tune", auto_join=False)
            _to_menu(c, "client")
            c.call("tune", auto_join=True)
            time.sleep(delay)
            was = c.call("state")["net"]["join"]["status"]
            r = c.call("new_game")
            pressed += "error" not in r
            _log(f"New Game {delay} s later, {was}: {r.get('error', 'pressed')}")
            time.sleep(4)
            c.wait_for(_joined, "client in the host's world", timeout=90)
            time.sleep(1)
            ok &= _check(opened(c).get("unlocked") == opened(h).get("unlocked"), "it is the host's world")
        ok &= _check(pressed == 2, f"New Game was pressed in time {pressed} times")
        ok &= _sale_goes_on(h, c)
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _take_over(hp, h, cp) -> bool:
    """The client left four carrots and two keys behind: the host takes them over in the Multiplayer screen, and the client
    starts with nothing when it is back."""
    from tests import _inv, _kill_proc, _mp
    take = "Take over an absent player's things"

    def buttons() -> list[str]:
        return _mp(h).get("panel_buttons") or []

    had = _inv(h)
    Pad(h).pause_menu(True)
    ok = _check(bool(_wait(lambda: take in buttons())), f"what the client had is on offer ({buttons()})")
    h.call("mp_button", label=take)  # opens the screen: the list is only there while that is
    ok &= _check(bool(_wait(lambda: _mp(h).get("panel_open"))), "the screen opens")
    h.call("mp_press", label=take)
    line = _wait(lambda: next((b for b in buttons() if "Carrots: 4, Keys: 2" in b), None))
    ok &= _check(bool(line), f"the list says what there is ({buttons()})")
    time.sleep(1)
    winshot.capture_png(winshot.main_window(hp.pid), str(qc.RUNS / "host" / "absent.png"))
    h.call("mp_press", label=line)
    i = _inv(h)
    of35 = lambda inv: dict(enumerate(inv["carrots_by_field"])).get(35, 0)  # empty until the first carrot
    ok &= _check((i["carrots"], i["keys"]) == (had["carrots"] + 4, had["keys"] + 2) and of35(i) == of35(had) + 4,
                 f"the host has them (carrots {had['carrots']} -> {i['carrots']}, keys {had['keys']} -> {i['keys']})")
    ok &= _check(bool(_wait(lambda: _mp(h).get("panel_open") and not {take, line} & set(buttons()))), f"nothing is left to take over ({buttons()})")
    _kill_proc(cp)
    i = _inv(_start_client()[1])  # its own file still has everything: the host's empty copy counts
    return ok & _check(i["source"] == "host" and i["carrots"] == 0 and i["keys"] == 0,
                       f"the client is back with nothing (source={i['source']} carrots={i['carrots']} keys={i['keys']})")


def test_handover(keep: bool = False) -> bool:
    """Boxes and robots in the hands of a player who goes away, what that player had, and a robot lifted by two at once."""
    from tests import _inv, _mp
    ok = True
    try:
        hp, h = _start_host(fresh=True)
        cp, c = _start_client()
        rid = _buy_robot(h)
        ok &= _check(bool(_wait(lambda: _robots(c)[1]["robots_puppeted"] > 0, 15)), "the client follows the host's robot")

        def beside(ctl):
            p = _robots(ctl)[0][rid]["pos"]
            ctl.call("teleport", pos=[p[0] + 1.5, p[1] + 0.5, p[2]])

        # 1. Both lift it within the same moment: the host keeps it.
        beside(h), beside(c)
        time.sleep(1.5)
        a, b = h.call("robot_carry", id=rid), c.call("robot_carry", id=rid)
        _log(f"both lift it: host {a}, client {b}")
        _wait(lambda: _robots(h)[0][rid]["carried"] and not _robots(c)[0][rid]["carried"], 5)
        hr, cr = _robots(h)[0][rid], _robots(c)[0][rid]
        ok &= _check(hr["carried"] and not cr["carried"], f"only the host has it (host {hr['carried']}, client {cr['carried']})")
        h.call("teleport", pos=[hr["pos"][0] + 6, hr["pos"][1] + 0.5, hr["pos"][2]])
        ok &= _check(bool(_wait(lambda: _dist(_robots(h)[0][rid]["pos"], _robots(c)[0][rid]["pos"]) < 1.5, 6)), "the client sees it in the host's hands")
        spot = hr["pos"]
        h.call("teleport", pos=[spot[0] + 2, spot[1] + 0.5, spot[2]])
        time.sleep(1.5)
        _log(f"host puts it down: {h.call('robot_carry', place=spot)}")
        time.sleep(3)

        # 2. The client carries the robot and holds a box, then goes back to its menu: both are the host's again.
        beside(c)
        time.sleep(1.5)
        ok &= _check(c.call("robot_carry", id=rid).get("carried") is True, "the client lifts the robot")
        ok &= _check(bool(_wait(lambda: _robots(h)[1]["robots_puppeted"] == 1, 5)), "the host stops running it")
        at = c.call("state")["player"]["pos"]
        bid = c.call("spawn_box", pos=[at[0] + 2, at[1] + 1.5, at[2] + 2], amount=9)["id"]
        ok &= _check(bool(_wait(lambda: bid in _boxes(h), 5)), f"the client's box {bid:#x} is there for the host")
        c.call("collect", field=35, amount=4)
        c.call("add_key", amount=2)
        pid = _inv(c)["player_id"]
        ok &= _check(bool(_wait(lambda: (p := h.call("players")["players"].get(pid)) and (p["carrots"], p["keys"]) == (4, 2), 5)), "the host knows what the client has")
        ok &= _check(not any("absent" in b for b in _mp(h).get("panel_buttons") or []), "nobody is absent")
        c.call("tune", auto_join=False)
        _to_menu(c, "client")
        c.call("mp_leave")
        ok &= _check(bool(_wait(lambda: _robots(h)[1]["robots_puppeted"] == 0, 10)), "the host runs the robot again")
        ok &= _check(bool(_wait(lambda: _boxes(h)[bid]["owner"] == 0, 5)), "the box is the host's now")
        # The nearest sell point may be one that isn't bought yet: take the box to an open one.
        p = next(s for s in h.call("list2", kind="sellpoint")["items"] if s["unlocked"])["pos"]
        b = _boxes(h)[bid]["pos"]
        h.call("teleport", pos=[b[0] + 1.5, b[1] + 0.5, b[2]])
        time.sleep(1)
        ok &= _check(h.call("box", id=bid, action="carry").get("carried") is True, "the host can lift it")
        for x, z in ((4, 4), (-4, 4), (4, -4), (-4, -4)):  # there isn't room for a box everywhere
            h.call("teleport", pos=[p[0] + x, p[1] + 1, p[2] + z])
            time.sleep(1)
            if h.call("box", id=bid, action="drop").get("dropped"):
                break
        time.sleep(1)
        ok &= _check(h.call("box", id=bid, action="sell").get("sold") is True, "and sell it")

        # 3. What the client had in its pockets.
        ok &= _take_over(hp, h, cp)
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_buysellpoint(keep: bool = False) -> bool:
    """A sell point sucks in what is around it when it's bought, only in the buyer's game. What it takes there is gone for both, also
    what was just in the air from the other player's blast."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        h.call("earn", amount=200_000)

        def on_sale() -> list:
            """Those that can be bought and have carrots around them, the ones with the most first."""
            items = [s for s in h.call("list2", kind="sellpoint")["items"] if not s["unlocked"] and not s["zone_locked"]]
            return sorted((s for s in ((_flight(h, i["pos"], 5.0)["in_ground"], i["pos"], i["id"]) for i in items) if s[0]), reverse=True)
        if not on_sale():
            _open_gates(h)
        n, at, point = on_sale()[0]
        for ctl, side in ((h, 8), (c, -8)):
            ctl.call("teleport", pos=[at[0] + side, at[1] + 2, at[2] + 8])
        time.sleep(2)
        told = lambda: h.call("carrots", timeout_ms=15000)["blast_pickups_sent"]  # the host has no blast of its own here
        before, start = told(), time.time()
        ok &= _check(bool(h.call("use", kind="sellpoint", id=point)["state"]["unlocked"]), f"the host buys a sell point with {n} carrots around it")
        while time.time() - start < 6:  # it starts after 2 s and goes on for 3, longer while it still has something to sell
            for dx, dz in ((3, 0), (-3, 0), (0, 3), (0, -3)):
                c.call("dig", pos=[at[0] + dx, at[1] - 0.3, at[2] + dz], radius=2.0, impulse=3)
            time.sleep(0.3)

        def still(ctl) -> tuple | None:
            """What is left there, once nothing moves and nothing is taken any more."""
            a = _flight(ctl, at)
            time.sleep(1)
            return (a["lying_hash"], a["ground_hash"]) if a["flying"] == 0 and a == _flight(ctl, at) else None
        _wait(lambda: still(h), 40)
        alike = _wait(lambda: (left := still(h)) and left == still(c), 8)
        # The carrot check may have put things right by now. This is what tells whether it had to:
        ok &= _check(told() > before, f"it took {told() - before} of the client's carrots out of the air")
        ok &= _check(bool(alike), f"the same carrots are left for both: {_flight(h, at)}, {_flight(c, at)}")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_alone(keep: bool = False) -> bool:
    """The host stops hosting: in the friend's copy, robots work again and nothing is left to a host that is gone.
    And carrots that a blast throws at a sell point are paid once, not once per player."""
    ok = True
    try:
        hp, h = _start_host(fresh=True)
        cp, c = _start_client()
        me = h.call("state")["player"]["pos"]
        spots = [(s, h.call("carrots", near=s["pos"], radius=5.0, timeout_ms=15000)) for s in h.call("list2", kind="sellpoint")["items"] if s["unlocked"]]
        spots = [(s, sum(m["in_ground_near"] for m in r["managers"])) for s, r in spots]
        _log(f"open sell points and the carrots around them: {[(s['id'][:8], n) for s, n in spots]}")
        s = max(spots, key=lambda x: x[1])[0] if spots else None
        if s:
            for ctl in (h, c):
                ctl.call("teleport", pos=[s["pos"][0] + 8, s["pos"][1] + 2, s["pos"][2] + 8])
            time.sleep(2)
            for dx, dz in ((3, 0), (-3, 0), (0, 3), (0, -3)):
                h.call("dig", pos=[s["pos"][0] + dx, s["pos"][1] - 0.3, s["pos"][2] + dz], radius=2.0, impulse=6)
                time.sleep(1)
            _all_landed(h, c)
            a, b = _robots(h)[1], _robots(c)[1]
            _log(f"thrown at the sell point: sold by the host {a['carrot_sales']}, by the client {b['carrot_sales']}, refused there {b['carrot_sales_blocked']}")
            ok &= _check(a["carrot_sales"] > 0 and b["carrot_sales_blocked"] > 0, "carrots landed on it on both sides")
            ok &= _check(b["carrot_sales"] == 0, "the client's copies of the host's carrots aren't sold again")
            ok &= _converge(h, c, lambda w: w.get("coins"), "coins")
        else:
            _skip("carrots thrown at a sell point: none is open")

        h.call("earn", amount=500_000)
        free = sorted((r for r in _robots(h)[0].values() if not r["purchased"]), key=lambda r: _dist(r["pos"], me))
        rid = free[0]["id"]
        time.sleep(1)
        h.call("robot_call", id=rid, method="Interact")
        ok &= _check(bool(_wait(lambda: _robots(c)[1]["robots_puppeted"] > 0, 15)), "the client follows the host's robot")
        # The client loads that world a few times more. The host's robot works all the while, which must not touch the
        # client's before the save is in it. The moment for that is short: once is often not enough to see it.
        log = max((qc.RUNS / "client").glob("qcmp*.log"), key=lambda p: p.stat().st_mtime)
        early = []
        for _ in range(4):
            seen = log.stat().st_size
            c.call("tune", auto_join=False)
            _to_menu(c, "client")
            c.call("tune", auto_join=True)
            c.wait_for(_joined, "client in the host's world again", timeout=180)
            lines = log.read_bytes()[seen:].decode(errors="replace").splitlines()
            start, end = (next(i for i, l in enumerate(lines) if what in l) for what in ("join: pressed Continue", "join: world loaded"))
            early += [l for l in lines[start:end] if "now follows" in l]
        ok &= _check(not early, f"no robot follows the host's before the world is loaded: {early}")
        ok &= _check(bool(_wait(lambda: _robots(c)[1]["robots_puppeted"] > 0, 15)), "but it does afterwards")
        # Without work that robot stands at its waiting place by now. A new one has to walk there first.
        rid = next(r for r in free if r["id"] != rid and r["type"] != 2)["id"]
        h.call("robot_call", id=rid, method="Interact")
        ok &= _check(bool(_wait(lambda: _robots(c)[1]["robots_puppeted"] > 1, 15)), "and so does the next one")
        bid = h.call("spawn_box", pos=[me[0] + 2, me[1] + 1.5, me[2] + 2], amount=9)["id"]
        ok &= _check(bool(_wait(lambda: bid in _boxes(c), 5)), "the host's box is there for the client")
        took = h.call("box", id=bid, action="robot")
        ok &= _check(bool(_wait(lambda: _boxes(c).get(bid, {}).get("hidden"), 5, 0.1)), f"the host's robot takes it, out of sight for the client: {took}")
        c.call("mp_leave")
        time.sleep(1)
        e = _robots(c)[1]
        ok &= _check(e["robots_puppeted"] == 0 and not e["net_boxes"], "after leaving nothing waits for the host any more")
        ok &= _check(e["boxes_hidden"] == 0, f"and the box is back in sight in the friend's copy ({e['boxes_hidden']} hidden)")
        before = _robots(c)[0][rid]["pos"]
        ok &= _check(bool(_wait(lambda: _dist(_robots(c)[0][rid]["pos"], before) > 0.5, 40)), f"the robot works on in the friend's copy ({_robots(c)[0][rid]['state']})")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_friendhosts(keep: bool = False) -> bool:
    """A friend goes on alone when the host stops, and then hosts that world without having loaded it again. What the old host
    knocked out is the new one's to sell now, and the old host can come in as a friend."""
    ok = True
    try:
        env = {"QCMP_PORT": str(qc.IP_PORT), "QCMP_TIMEOUT": "8"}
        games = []
        for n, tag in enumerate(("oldhost", "newhost")):
            shutil.rmtree(qc.RUNS / tag, ignore_errors=True)
            proc = qc.launch("steam", HOST_CTRL + n, tag, extra_env=env)
            games.append(qc.Ctl(HOST_CTRL + n))
            winshot.move_window(winshot.main_window(proc.pid), 980 * n, 40)
            time.sleep(2)
        a, b = games
        for ctl in games:
            ctl.connect(120).wait_for(lambda s: s.get("scene") == "Menu", "main menu", timeout=120)
        time.sleep(2)
        a.call("mp_host_ip")
        _new_game(a, "oldhost")
        b.call("mp_join_ip", address="127.0.0.1")
        b.wait_for(_joined, "the friend in the host's world", timeout=120)
        time.sleep(3)
        me = a.call("state")["player"]["pos"]
        p = _sell_point(a, me)["pos"]
        for ctl in games:
            ctl.call("teleport", pos=[p[0] + 8, p[1] + 2, p[2] + 8])
        time.sleep(2)

        # Where they fall into the sell point, tried out by the one whose carrots they are.
        name, ids = _knock_out(a, games, me, 25)
        grid = [[p[0] + dx, p[1] + 6, p[2] + dz] for dx in (0, -1, 1, -2, 2) for dz in (0, -1, 1, -2, 2)][:len(ids)]
        _where(a, name, ids, at=grid)
        time.sleep(4)
        spots = [at for at, w in zip(grid, _where(a, name, ids)) if w == "gone"]
        ok &= _check(bool(spots), f"{len(spots)} of {len(ids)} fell into the sell point")
        over = lambda ids: [spots[n % len(spots)] for n in range(len(ids))]
        name, ids = _knock_out(a, games, me, 12)
        ok &= _check(len(ids) >= 8, f"the host knocked out {len(ids)} more")
        mine, later = ids[:4], ids[4:]

        # As long as the host is there, its carrots are its own to sell.
        counts = lambda: (lambda r, w: {"sold here": r["carrot_sales"], "refused": r["carrot_sales_blocked"], "coins": w["coins"],
                                        "in the fields": sum(f["sold"] for f in w["fields"])})(_robots(b)[1], _world(b))
        was = counts()
        _where(b, name, mine, at=over(mine))
        time.sleep(3)
        now = counts()
        ok &= _check(now["sold here"] == was["sold here"] and now["refused"] > was["refused"], f"the friend's game doesn't sell the host's: {was} -> {now}")

        # The host stops, the friend stays in that world and hosts it.
        a.call("mp_leave")
        ok &= _check(bool(_wait(lambda: _mp(b).get("phase") == "Idle", 15)), "the friend hears that the host stopped")
        ok &= _check(_in_gameplay(b.call("state")), "and is still in that world")
        b.call("mp_host_ip")
        ok &= _check(bool(_wait(lambda: _mp(b).get("phase") == "Hosting", 10)) and _in_gameplay(b.call("state")), "and hosts it from there")
        ids = [i for i, w in zip(later, _where(b, name, later)) if w == "lying"]
        ok &= _check(len(ids) >= 4, f"{len(ids)} of the old host's carrots lie there")
        was = counts()
        _where(b, name, ids, at=over(ids))
        time.sleep(4)
        now, gone = counts(), _where(b, name, ids).count("gone")
        diff = {k: round(now[k] - was[k], 3) for k in now}
        ok &= _check(gone == len(ids) and diff["refused"] == 0 and diff["sold here"] == diff["in the fields"] == gone and diff["coins"] > 0,
                     f"{gone} of {len(ids)} were sold: {diff}")

        # The old host comes in.
        _to_menu(a, "oldhost")
        a.call("mp_join_ip", address="127.0.0.1")
        a.wait_for(_joined, "the old host in the new one's world", timeout=180)
        time.sleep(3)
        ok &= _converge(b, a, lambda w: w.get("coins"), "coins")
        ok &= _carrots_converge(b, a, "in the new host's world")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _where(ctl, name: str, ids: list, **kw) -> list:
    """Where these dug-up carrots are in one game: flying, lying, below (the world) or gone. at=[...]: throws them there first."""
    return ctl.call("loose", name=name, ids=ids, timeout_ms=15000, **kw)["where"]


def _knock_out(ctl, both, near, n: int) -> tuple:
    """One player knocks out carrots, which come to rest in both games: that player's game may sell them. Their manager and ids."""
    name, ids = max(ctl.call("pull_drop", pos=near, radius=60, count=n, timeout_ms=30000)["ids"].items(), key=lambda i: len(i[1]))
    _all_landed(*both)
    _wait(lambda: not any(x.call("carrots", timeout_ms=15000)["followed"] for x in both), 10)
    there = list(zip(*(_where(x, name, ids) for x in both)))
    return name, [i for i, w in zip(ids, there) if set(w) == {"lying"}]


def _paid(h, c) -> dict:
    """What was paid until now, and how many carrots each game sold that got into a sell point by themselves or fell out of the world."""
    a, b, w = _robots(h)[1], _robots(c)[1], _world(h)
    unsold = sum(x.call("carrots", timeout_ms=15000)["unsold"] for x in (h, c))
    return {"coins": w["coins"], "sold": sum(f["sold"] for f in w["fields"]), "host": a["carrot_sales"], "client": b["carrot_sales"],
            "refused_host": a["carrot_sales_blocked"], "refused_client": b["carrot_sales_blocked"], "unsold": unsold,
            "repaired": sum(_repaired(h, c).values())}


def _paid_once(h, c, what: str, was: dict, name: str, ids: list, price: float) -> tuple:
    """Those of these carrots that were sold are gone for both players, without the carrot check (repaired), and were paid
    and counted for their field once. Returns that, what has changed, the price of a carrot and the ones that are gone."""
    where = lambda: [_where(x, name, ids) for x in (h, c)]
    ok = _check(bool(_wait(lambda: (w := where())[0] == w[1] and "flying" not in w[0], 8)), f"{what}: the same for both: {where()}")
    ok &= _converge(h, c, lambda w: w.get("coins"), f"{what}: coins")
    now = _paid(h, c)
    diff = {k: round(now[k] - was[k], 3) for k in now}
    gone = [i for i, w in zip(ids, _where(h, name, ids)) if w == "gone"]
    price = price or diff["coins"] / max(1, len(gone))
    ok &= _check(len(gone) > 0 and diff["host"] + diff["client"] - diff["unsold"] == len(gone) == diff["sold"], f"{what}: {len(gone)} sold once: {diff}")
    ok &= _converge(h, c, lambda w: [(f["id"], f["sold"]) for f in w["fields"] if f["sold"]], f"{what}: what the fields count")
    ok &= _check(price > 0 and abs(diff["coins"] - price * len(gone)) < 0.05, f"{what}: {diff['coins']} coins for {len(gone)} carrots at {price}")
    return ok, diff, price, gone


def test_carrotcheck(keep: bool = False) -> bool:
    """Carrots that one game has lost, or only one has dug up, without telling: how long until both are the same again. And what
    the players really do is no business of the carrot check, also when everything takes long to arrive."""
    from tests_twice import DELAY_MS, _at_once, _delay
    ok = True
    try:
        hp, h = _start_host(fresh=True)
        cp, c = _start_client()
        both, took = (h, c), []
        me = h.call("state")["player"]["pos"]
        time.sleep(5)
        ok &= _carrots_converge(h, c, "at start")

        def lives(what: str, ctl, name: str, ids: list, then: str, counter: str) -> None:
            """One game forgets them: how long until both have the same, and that the check did it."""
            nonlocal ok
            was = _repaired(h, c)
            _where(ctl, name, ids, forget=True)
            t = time.time()
            same = _wait(lambda: all(set(_where(x, name, ids)) == {then} for x in both), 20, 0.1)
            took.append(time.time() - t)
            diff = {k: v - was[k] for k, v in _repaired(h, c).items() if v != was[k]}
            ok &= _check(bool(same) and took[-1] < 4, f"{what}: {len(ids)} carrots {then} for both after {took[-1]:.1f} s")
            ok &= _check(diff == {counter: len(ids)}, f"{what}: the carrot check did that and no more: {diff}")

        # Each kind at other moments between two looks.
        for n in range(3):
            for who, ctl, then, counter in (("the host", h, "gone", "ghosts"), ("the client", c, "lying", "missing")):
                name, ids = _knock_out(ctl, both, me, 3)
                time.sleep(2.3 + 0.3 * n)
                lives(f"lying ones that {who} lost", ctl, name, ids, then, counter)
            for who, ctl, counter in (("the host", h, "dug"), ("the client", c, "host_dug")):
                side = 12 if ctl is h else -12
                near = ctl.call("pull_drop", pos=[me[0] + side, me[1], me[2] + 5 * n], radius=60, look=True, timeout_ms=30000)["ids"]
                name, ids = next(iter(near.items()))
                time.sleep(0.3 * n)
                lives(f"a planted one that only {who} dug up", ctl, name, ids, "gone", counter)
        ok &= _check(sum(took) / len(took) < 3, f"{sum(took) / len(took):.1f} s on average, {max(took):.1f} at most")

        # Nothing is wrong here, only late: knocked out by both, picked up in the air and off the ground, with a slow line.
        was = _repaired(h, c)
        for ms in (0, DELAY_MS):
            _delay(h, c, ms)
            for n in range(4):
                _at_once(h, c, lambda ctl: ctl.call("pull_drop", pos=[me[0] + (6 if ctl is h else -6), me[1], me[2] + 4 * n], radius=60, count=8, timeout_ms=30000))
                time.sleep(1.7)
            name, ids = _knock_out(c, both, me, 6)
            _at_once(h, c, lambda ctl: _where(ctl, name, ids[::2] if ctl is h else ids[1::2], take=True))
            time.sleep(4)
        _delay(h, c, 0)
        _all_landed(h, c)
        ok &= _carrots_converge(h, c, "after all that")
        ok &= _check(_repaired(h, c) == was, f"the carrot check had nothing to put right: {was}, {_repaired(h, c)}")
        for who, ctl in (("host", h), ("client", c)):
            r = ctl.call("carrots", timeout_ms=15000)
            _log(f"{who}: {({k: r[k] for k in ('looks', 'look_ms', 'look_worst_ms', 'blocks_asked', 'blocks_sent')})}")
            ok &= _check(r["look_ms"] < 2, f"{who}: a look takes {r['look_ms']} ms")

        # If the game's own list can't be read any more, the check gives up after ten tries. The player has to hear of it, once.
        _tune(c, carrots_unreadable=True)
        said = lambda: [ln for ln in c.call("chat_state")["chat"]["lines"] if "can't compare the carrots" in ln["text"]]
        ok &= _check(bool(_wait(said, 40)), "the client's list can't be read: the player is told that the check is off")
        time.sleep(15)
        ok &= _check(len(said()) == 1 and not [ln for ln in h.call("chat_state")["chat"]["lines"] if "can't compare" in ln["text"]], "once, and the host isn't")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_soldonce(keep: bool = False) -> bool:
    """A carrot that gets into a sell point by itself, or falls out of the world, is paid once and gone for both: when it does so
    in one game only, in both at the same moment, while the other game's still flies, and while a friend joins."""
    from tests_twice import DELAY_MS, _at_once, _delay
    ok = True
    try:
        hp, h = _start_host(fresh=True)
        cp, c = _start_client()
        both, sold, price = (h, c), {}, 0.0

        def settled(what: str, was: dict, name: str, ids: list, right, then: str, repaired: int = 0) -> tuple:
            """_paid_once, and right(what has changed, how many are gone). Returns what has changed and the ones that are gone."""
            nonlocal ok, price
            good, diff, price, gone = _paid_once(h, c, what, was, name, ids, price)
            ok &= good & _check(right(diff, len(gone)), then)
            ok &= _check(diff["repaired"] <= repaired, f"{what}: the carrot check put {diff['repaired']} right")
            sold.setdefault(name, []).extend(gone)
            return diff, gone

        me = h.call("state")["player"]["pos"]
        p = _sell_point(h, me)["pos"]
        for ctl in both:
            ctl.call("teleport", pos=[p[0] + 8, p[1] + 2, p[2] + 8])
        time.sleep(2)

        # 1. In the host's game only. This also finds the places from where they fall into it.
        name, ids = _knock_out(h, both, me, 25)
        grid = [[p[0] + dx, p[1] + 6, p[2] + dz] for dx in (0, -1, 1, -2, 2) for dz in (0, -1, 1, -2, 2)][:len(ids)]
        was = _paid(h, c)
        _where(h, name, ids, at=grid)
        time.sleep(3)
        _, gone = settled("in the host's game only", was, name, ids, lambda d, n: d["client"] == 0 and d["sold"] == n, "and the host's game sold them")
        spots = [at for i, at in zip(ids, grid) if i in gone]
        _log(f"into the sell point from {[[round(a - b, 1) for a, b in zip(at, p)] for at in spots]}")
        over = lambda ids, up=0: [[x, y + up, z] for x, y, z in (spots[n % len(spots)] for n in range(len(ids)))]

        # 2. In the client's game only.
        name, ids = _knock_out(c, both, me, 5)
        was = _paid(h, c)
        _where(c, name, ids, at=over(ids))
        time.sleep(3)
        settled("in the client's game only", was, name, ids, lambda d, n: d["host"] == 0 and d["sold"] == n, "and the client's game sold them")

        # 3. In both games, before one hears of the other.
        name, ids = _knock_out(c, both, me, 5)
        was = _paid(h, c)
        _delay(h, c, DELAY_MS)
        time.sleep(1)
        _at_once(h, c, lambda ctl: _where(ctl, name, ids, at=over(ids), mine=True))
        time.sleep(3 + 2 * DELAY_MS / 1000)
        _delay(h, c, 0)
        settled("in both games at once", was, name, ids, lambda d, n: d["unsold"] > 0, "and one of the two was paid back")

        # 4. The client sells them while the host's are still in the air, on their way to the same place.
        name, ids = _knock_out(c, both, me, 5)
        was = _paid(h, c)
        _at_once(h, c, lambda ctl: _where(ctl, name, ids, at=over(ids, 8 if ctl is h else 0), mine=True))
        time.sleep(4)
        settled("while the host's still fly", was, name, ids, lambda d, n: d["host"] == 0 and d["sold"] == n, "and the host's game sold none")

        # 5. Out of the world: the game pays for those, too. In both games: the host's, as the host knocked them out.
        plane = h.call("loose", name=name, ids=[])["plane"]
        out = lambda ids: [[p[0] + 3000, plane + 2, p[2] + n] for n in range(len(ids))]
        name, ids = _knock_out(h, both, me, 4)
        was = _paid(h, c)
        _at_once(h, c, lambda ctl: _where(ctl, name, ids, at=out(ids)))
        time.sleep(3)
        settled("out of the world in both games", was, name, ids, lambda d, n: d["client"] == 0 and d["refused_client"] == len(ids) == n, "and the host's game was paid for all of them")
        # Only for the one who didn't knock them out: the client gets them back, the host is paid for them in the end.
        theirs, mine = _knock_out(h, both, me, 3), _knock_out(c, both, me, 3)
        was = _paid(h, c)
        _where(c, *theirs, at=out(theirs[1]))
        _where(h, *mine, at=out(mine[1]))
        time.sleep(2)
        a, b = _where(c, *theirs), _where(h, *mine)
        ok &= _check(set(a) == set(b) == {"below"}, f"they wait under the world: {a} {b}")
        time.sleep(12)
        settled("out of the world in the host's game only", was, *mine, lambda d, n: n == len(mine[1]), "all of them are sold", repaired=len(theirs[1]))  # the check brings theirs back
        ok &= _check(bool(_wait(lambda: set(_where(c, *theirs)) == {"lying"}, 40)), f"out of the client's only: they lie there again: {_where(c, *theirs)}")
        ok &= _check(set(_where(h, *theirs)) == {"lying"}, "as in the host's game")

        # The carrot check has looked several times since they were sold.
        time.sleep(5)
        back = {n: [w for x in both for w in _where(x, n, i) if w != "gone"] for n, i in sold.items()}
        ok &= _check(not any(back.values()), f"none of the sold ones came back: {back}")
        for who, ctl in (("host", h), ("client", c)):
            r = ctl.call("carrots", timeout_ms=15000)
            _log(f"{who}: {({k: v for k, v in r.items() if k.startswith('check_')})}")
            ok &= _check(r["gone_but_here"] == 0, f"{who}: what is told as gone isn't there any more")

        # 6. A friend joins while they fly towards the sell point: in the world that friend gets they are in the air as well.
        was = _paid(h, c)
        c.call("tune", auto_join=False)
        _to_menu(c, "client")
        name, ids = _knock_out(h, (h,), me, 5)
        sent = h.call("state")["net"]["join"]["worlds_sent"]
        gone_there = lambda: _robots(c)[1]["carrot_sales_blocked"] + c.call("carrots", timeout_ms=15000)["lying_taken_remotely"]
        before = gone_there()
        c.call("tune", auto_join=True)
        end = time.time() + 30
        while time.time() < end and h.call("state")["net"]["join"]["worlds_sent"] == sent:
            _where(h, name, ids, at=over(ids, 8))  # up again before they are down
            time.sleep(0.3)
        c.wait_for(_joined, "client in the host's world", timeout=90)
        time.sleep(6)
        settled("while a friend joins", was, name, ids, lambda d, n: d["client"] == 0 and d["sold"] == n, "and the friend's game sold none")
        ok &= _check(gone_there() > before, f"though they flew there as well: {gone_there() - before} were refused at the sell point or taken out of the air")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
