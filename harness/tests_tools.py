"""Every tool as a player uses it, with the controller of pad.py: by the host, by a friend, and by both at once with upgrades and the
tool's ultimate. What they pull out, push around and pick up has to be the same in both worlds without anything for the checks to put
right (carrots, fields and the wallet each have one). And the drones of the air strike's ultimate (src/qcmp/Drones.cs)."""
from __future__ import annotations

import math
import time
from typing import NamedTuple

import qc
import winshot
from pad import Pad
from tests import (_all_landed, _begin_client, _blasts, _check, _dist, _inv, _joined, _kill_proc, _log, _objects, _open_gates, _repaired, _see_each_other,
                   _side_by_side, _skip, _start_client, _to_menu, _tune, _wait, _world, start_pair)
from tests_movers import _boxes
from tests_worlds import _bag, _carrots_out


class Tool(NamedTuple):
    name: str
    upgrades: str          # their ids begin with that
    stand: float           # m from the carrots
    seconds: float         # upgraded: until its ultimate has come, which takes some hits or a while in one place
    lying: bool = False    # works on carrots that lie there
    late: float = 2        # seconds until what flies has come down
    far: float = 0         # m from the carrots once it is upgraded, if that is another place


AIR_STRIKE = 4
TOOLS = {  # by the game's ToolType. What explodes comes last: after that there is hardly a carrot left nearby
    0: Tool("the hands", "HandsUpgrades/", 1.6, 10),
    1: Tool("the fork", "ForkUpgrades/", 2, 10),
    2: Tool("the vacuum", "VacuumUpgrades/", 3, 5, lying=True),
    6: Tool("the rake", "RakeUpgrades/", 3, 8, lying=True),
    7: Tool("the boomerang", "BoomerangUpgrades/", 6, 5, late=4),
    3: Tool("the grenade launcher", "GrenadeUpgrades/", 8, 4, late=7),
    AIR_STRIKE: Tool("the air strike", "AirStrikeUpgrades/", 4, 1, late=5, far=12),  # upgraded, the first bombs fall 10 m ahead, and its drones are there
}


def _patches(h, large: bool = False):
    """Level places where carrots are planted, one after the other: around the host as it stands now, and when that field is empty, which is
    small, on the large ones below it. On a slope a player would throw into the ground. large: only on those."""
    x, y, z = h.call("state")["player"]["pos"]
    near = lambda pos, radius: h.call("pull_drop", pos=pos, radius=radius, look=True, timeout_ms=30000).get("at")
    level = lambda at: all((n := near([at[0] + dx, at[1], at[2] + dz], 6)) and abs(n[1] - at[1]) < 1 for dx, dz in ((3, 0), (-3, 0), (0, 3), (0, -3)))
    had = []
    for far, down, radius, turns in (*(() if large else ((14, 0, 15, 1800), (9, 0, 15, 720))), *((far, 15, 8, 720) for far in range(36, 90, 9))):
        for turn in range(0, turns, 50):
            at = near([x + math.sin(math.radians(turn)) * far, y - down, z + math.cos(math.radians(turn)) * far], radius)
            if at and abs(at[1] - y + down) < 5 and level(at) and (not down or all(math.dist(at, other) > 7 for other in had)):
                had.append(at)
                yield at


def _stand_at(ctl, tool: int, at: list, home: list, aside: float = 0, upgraded: bool = False) -> None:
    """The player stands before the carrots with the tool in hand and sees them: between them and home, or so many degrees further round. On
    the fields below home it is the other side, away from the rocks. If there is one, somewhere else around them."""
    ctl.call("equip", tool=tool)
    far, turn = upgraded and TOOLS[tool].far or TOOLS[tool].stand, math.atan2(home[0] - at[0], home[2] - at[2]) + math.radians(aside + (180 if at[1] < home[1] - 5 else 0))
    for more in (0, 60, -60, 120, -120, 180):
        way = turn + math.radians(more)
        ctl.call("teleport", pos=[at[0] + math.sin(way) * far, at[1] + 1 + far / 4, at[2] + math.cos(way) * far])
        time.sleep(1)
        Pad(ctl).look_at(at)
        time.sleep(0.15)
        aim = ctl.call("ping_state")["aim"]
        if aim and math.dist(aim, at) < max(2.5, far / 2):
            return


def _did(ctl, tool: int) -> int:
    """Grows with everything this player does to carrots, and not with what the other does."""
    r = ctl.call("carrots", timeout_ms=15000)
    n = sum(r[k] for k in ("dropped_sent", "harvests_sent", "blast_pickups_sent", "moved_sent")) + _world(ctl)["carrots"]
    return n + (_blasts(ctl)["sent"] if tool in (3, AIR_STRIKE) else 0)


def _use(ctl, tool: int, at: list, seconds: float) -> bool:
    """Uses what is in the hand for so long, and until it did something: in turns with quick presses and with the trigger held."""
    pad, was, began = Pad(ctl), _did(ctl, tool), time.time()
    done = lambda: time.time() - began > seconds and _did(ctl, tool) > was
    me = ctl.call("state")["player"]["pos"]
    near = TOOLS[tool].stand < 4 and not TOOLS[tool].lying  # what is planted there is soon out of the ground: on to the next
    while time.time() - began < seconds + 40 and not done():  # an air strike needs 30 s between two
        if near:
            middle = [(a + b) / 2 for a, b in zip(me, at)]
            at = ctl.call("pull_drop", pos=middle, radius=4, look=True, timeout_ms=30000).get("at") or at
        pad.look_at(at)
        pad.dig(done, 6)
    pad.let_go()
    return _did(ctl, tool) > was


def _put_right(h, c) -> dict:
    """What the checks for carrots, fields and the wallet have put right until now, and what is still wrong."""
    res = {"carrots": sum(_repaired(h, c).values()), "restored": 0, "gone but there": 0, "fields": 0, "wallet": 0}
    for ctl in (h, c):
        r, w = ctl.call("carrots", timeout_ms=15000), _world(ctl)
        for k, n in (("restored", r["check_restored"]), ("gone but there", r["gone_but_here"]), ("fields", w["fields_settled"]), ("wallet", w["wallet_fixes"])):
            res[k] += n
    return res


def _state(ctl) -> dict:
    """What has to be the same in both worlds: which carrots are dug up and which lie there, the fields, the wallet, the boxes."""
    w = _world(ctl)
    bits = {name: {k: b[:2] for k, b in blocks.items()} for name, blocks in ctl.call("carrot_bits", timeout_ms=20000).items() if isinstance(blocks, dict)}
    return {"carrots": bits, "fields": [(f["id"], f["pulled"], f["sold"]) for f in w["fields"]], "coins": w["coins"],
            "boxes": {i: b["amount"] for i, b in _boxes(ctl).items()}}


def _unaccounted(h, theirs: dict) -> dict:
    """Carrots that are out of the ground, but were neither sold nor lie there nor have a place in a bag, a robot or a box. Negative: there
    twice. theirs: what the friend has."""
    left = {f: n["out"] - n["sold"] - n["loose"] - n["cargo"] - theirs.get(f, 0) for f, n in _carrots_out(h).items()}
    return {f: n for f, n in left.items() if n}


def _drones(ctl) -> tuple:
    """This player's own, and the others' as they are shown."""
    e = ctl.call("entities", timeout_ms=15000)
    return e["drones"], e["drones_shown"]


def _same(h, c, what: str, was: dict) -> bool:
    """Everything has come to rest: both worlds are the same, no carrot is lost or there twice, and no check had to see to that."""
    _wait(lambda: not any(any(_drones(ctl)) for ctl in (h, c)), 40)
    _all_landed(h, c)
    _wait(lambda: not any(ctl.call("carrots", timeout_ms=15000)["followed"] for ctl in (h, c)), 10)

    def differ() -> list:
        a, b = _state(h), _state(c)
        return [k for k in a if a[k] != b[k]]
    _wait(lambda: not differ(), 10)
    wrong = differ()
    if "boxes" in wrong:
        a, b = _state(h)["boxes"], _state(c)["boxes"]
        wrong.append({i: (a.get(i), b.get(i)) for i in a.keys() | b.keys() if a.get(i) != b.get(i)})
    ok = _check(not wrong, f"{what}: the same in both worlds" + (f", but not {wrong}" if wrong else ""))
    _wait(lambda: not _unaccounted(h, _bag(_inv(c))), 5)
    left = _unaccounted(h, _bag(_inv(c)))
    ok &= _check(not left, f"{what}: every carrot is there once" + (f", but by field there are too few (or too many) {left}" if left else ""))
    now = _put_right(h, c)
    return ok & _check(now == was, f"{what}: nothing had to be put right" + (f", but {was} -> {now}" if now != was else ""))


def _upgrade(h, c, which: str, levels: int = 20, ultimate: bool = False) -> bool:
    """So many levels of every upgrade whose id begins like that, for both. The ultimate is for whoever has all levels of the others."""
    for _ in range(levels):
        left = [u for u in h.call("upgrades", timeout_ms=15000)["items"]
                if u["id"].startswith(which) and ("coins" in u or "Ultimate" in u["id"] and not u["level"])]  # without a price: as far as it goes
        if not left:
            break
        for u in left:
            h.call("upgrade", id=u["id"])
    mine = lambda ctl: {k: n for k, n in _objects(ctl)["upgrades"].items() if k.startswith(which)}
    _wait(lambda: mine(h) == mine(c), 5)
    has = mine(c)
    return _check(has and has == mine(h) and all(has.values()) and (not ultimate or any("Ultimate" in k for k in has)), f"both have {has}")


def _start():
    """The friend joins, as most play it: only then the host knows what is in their bag. And the gates around are open: what grows behind a
    closed one takes no damage."""
    hp, cp, h, c = start_pair()
    _to_menu(c, "client")
    for _ in range(3):  # behind some there are others
        _open_gates(h, 15)
    _tune(c, auto_join=True)
    c.wait_for(_joined, "client in the host's world", timeout=180)
    time.sleep(1.5)
    _see_each_other(h, c)
    return hp, cp, h, c


def test_alltools(keep: bool = False) -> bool:
    """Each tool as it is bought, in the host's hands and in the friend's, and then in both's at the same carrots, upgraded and with its ultimate."""
    ok = True
    hp, cp, h, c = _start()
    try:
        home = h.call("state")["player"]["pos"]
        # What digs needs the carrots around home as long as it isn't upgraded: those on the other fields are tougher. Where carrots lie, any do.
        planted, lying = _patches(h), _patches(h, large=True)
        ok &= _upgrade(h, c, "PlayerUpgrades/InventoryUpgrade", 5)  # room for many carrots
        for tool, t in TOOLS.items():
            for who, users in (("the host", (h,)), ("the friend", (c,)), ("both, upgraded", (h, c))):
                seconds = 1.0
                if len(users) == 2:
                    ok &= _upgrade(h, c, t.upgrades)
                    seconds = t.seconds
                what, was = f"{t.name}, {who}", _put_right(h, c)
                for _ in range(3):  # carrots roll away on a slope, and not every place is one to stand at
                    at, did = next(lying if t.lying or len(users) == 2 else planted), {}
                    for n, ctl in enumerate(users):
                        _stand_at(ctl, tool, at, home, 90 * n, len(users) == 2)
                    time.sleep(2)  # the fall, and the tool is in the hand
                    if t.lying:
                        users[0].call("pull_drop", pos=at, radius=8, count=12 * len(users), timeout_ms=30000)
                        _all_landed(h, c)
                    _side_by_side(*(lambda ctl=ctl: did.update({ctl: _use(ctl, tool, at, seconds)}) for ctl in users))
                    if all(did.values()):
                        break
                    _log(f"{what}: nothing came of it at {[round(v, 1) for v in at]}: another place")
                ok &= _check(all(did.values()), f"{what}: used on the carrots at {[round(v, 1) for v in at]}")
                if t.late:  # so long at most until what was fired or thrown is no longer in the air, but the plane comes first
                    time.sleep(t.late if tool == AIR_STRIKE else 1)
                    _wait(lambda: not any(ctl.call(ask)["own"] for ctl in (h, c) for ask in ("shots", "throws")), t.late, 0.2)
                ok &= _same(h, c, what, was)
        for i, tag in enumerate(("host", "client")):
            winshot.capture_png(winshot.main_window((hp, cp)[i].pid), str(qc.RUNS / tag / "alltools.png"))
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_drones(keep: bool = False) -> bool:
    """The drones after an air strike: the other player sees them, and what they collect is gone for both, lies in the same boxes for both, and
    is there once, also for somebody who comes or goes while they fly."""
    ok = True
    hp, cp, h, c = _start()
    try:
        home, patches = h.call("state")["player"]["pos"], _patches(h, large=True)
        for ctl in (h, c):
            ctl.call("equip", tool=AIR_STRIKE)
        ok &= _upgrade(h, c, "AirStrikeUpgrades/", ultimate=True)

        def strike(ctl, places) -> bool:
            """Until this player's drones fly with something in them. Under a tree or a rock the game calls no plane, and not every bomb falls
            where carrots are: then at the next place."""
            called = lambda: ctl.call("throws")["planes_sent"]
            pad = Pad(ctl)
            for at in places:
                _stand_at(ctl, AIR_STRIKE, at, home, upgraded=True)
                time.sleep(2)
                pad.look_at(at)
                was = called()
                pad.dig(lambda: called() > was, 10)
                pad.let_go()
                why = "no plane comes"
                if called() > was:
                    # Some seconds until the first bomb, as long until they are there, and up to 20 in which they look for carrots.
                    why = "the drones find nothing" if _wait(lambda: _drones(ctl)[0], 20, 0.1) else "no drone comes"
                    if _wait(lambda: not (now := _drones(ctl)[0]) or any(d["carrots"] for d in now), 40, 0.1) and _drones(ctl)[0]:
                        return True
                _log(f"{why} at {[round(v, 1) for v in at]}: another place")
            return False

        def watch(what: str, *pairs) -> bool:
            """Until they have flown away: how the others see them."""
            looks, off = {owner: [] for owner, _ in pairs}, []
            end = time.time() + 45
            while time.time() < end:
                flying = 0
                for owner, other in pairs:
                    own, theirs = _drones(owner)[0], _drones(other)[1]
                    flying += len(own)
                    looks[owner].append((time.time(), len(own), len(theirs)))
                    if own:
                        off += [min(_dist(d["pos"], o["pos"]) for o in own) for d in theirs]
                if not flying:
                    break
                time.sleep(0.1)
            off = sorted(off)[len(off) // 2] if off else 999
            # One after the other they fly away, and the other one sees that a moment later.
            wrong = [(own, theirs) for seen in looks.values() for at, own, theirs in seen[3:] if not own <= theirs <= max(n for t, n, _ in seen if at - 0.6 < t <= at)]
            most = [max(own for _, own, _ in seen) for seen in looks.values()]
            good = _check(all(most) and len(wrong) < 3, f"{what}: {most} drones at last, and the other sees as many" + (f", but {wrong}" if wrong else ""))
            good &= _check(off < 5, f"{what}: where they are, give or take {off:.1f} m")  # they fly 20 m/s, and the two games are asked one after the other
            return good & _check(bool(_wait(lambda: not any(any(_drones(x)) for x in (h, c)), 10)), f"{what}: and they are gone for both")

        for what, owners in (("the host's", (h,)), ("the friend's", (c,)), ("both's", (h, c))):
            was, boxes = _put_right(h, c), set(_boxes(h))
            took = lambda: sum(ctl.call("entities", timeout_ms=15000)["drone_carrots"] for ctl in (h, c))
            before, did = took(), {}
            places = {ctl: [next(patches) for _ in range(4)] for ctl in owners}
            _side_by_side(*(lambda ctl=ctl: did.update({ctl: strike(ctl, places[ctl])}) for ctl in owners))
            if not _check(all(did.values()), f"{what} drones collect carrots"):
                ok = False
                continue
            i = owners == (h,)
            winshot.capture_png(winshot.main_window((hp, cp)[i].pid), str(qc.RUNS / ("host", "client")[i] / "drones.png"))
            ok &= watch(what, *((ctl, c if ctl is h else h) for ctl in owners))
            ok &= _same(h, c, f"{what} drones", was)
            new = {i: b["amount"] for i, b in _boxes(h).items() if i not in boxes}
            ok &= _check(new and sum(new.values()) == took() - before, f"{what} drones took {took() - before} carrots, and put down {list(new.values())}")

        # Somebody joins: the save they get has a box for what each drone carries, and the drones put down theirs later.
        _kill_proc(cp)
        boxes = set(_boxes(h))
        if _check(strike(h, patches), "the host's drones collect carrots again"):
            cp, c = _begin_client()
            left_out = c.call("entities", timeout_ms=15000).get("drone_boxes_left_out", 0)
            c.wait_for(_joined, "client joined", timeout=240)
            e = c.call("entities", timeout_ms=15000)
            if e["drone_boxes_left_out"] == left_out:
                _skip("somebody joins while drones carry something")
            time.sleep(1.5)
            was = _put_right(h, c)
            ok &= _same(h, c, "joined while they flew", was)
            ok &= _check(set(_boxes(h)) - boxes and len(c.call("entities", timeout_ms=15000)["boxes"]) == len(_boxes(c)), "every box the friend sees is one of the host's")
        else:
            ok = False
            cp, c = _start_client()

        # The friend goes while theirs fly. What those had is in the host's world or in the bag that it keeps for the friend, not in both.
        if _check(strike(c, patches), "the friend's drones collect carrots again"):
            # The host's world has them nowhere else: when the friend goes, they are in the bag that it keeps. That is told four times a second.
            looks = []
            look = lambda: looks.append((max((sum(_bag(p).values()) for p in h.call("players")["players"].values()), default=0), _inv(c)["carrots"])) or looks[-1][0] > looks[-1][1]
            ok &= _check(bool(_wait(look, 3, 0.1)), f"the host counts what they carry as the friend's (there, and in the bag here: {looks[-1]})")
            _kill_proc(cp)
            _all_landed(h)
            h.call("save")  # what they took last, and didn't report any more, is in the bag from here on
            theirs = lambda: next((_bag(p) for p in h.call("players")["players"].values()), {})  # there is only this friend
            _wait(lambda: not _unaccounted(h, theirs()), 10)
            ok &= _check(not _unaccounted(h, theirs()), f"every carrot is there once after the friend has left: {_unaccounted(h, theirs())}")
            cp, c = _start_client()
            ok &= _same(h, c, "the friend is back", _put_right(h, c))
        else:
            ok = False
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
