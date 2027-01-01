"""The December 2026 expansion: rafts, balloon bridges, targets, exploding carrots, and the boss.

Run through qc.py: python harness/qc.py test expansion|objectives|trio|boss|bossloot|bossjoin
"""
import time
from concurrent.futures import ThreadPoolExecutor

import qc
import tests
import winshot
from tests import _blasts, _check, _dist, _log, _peer, _skip, _wait, start_pair


def _things(ctl) -> dict:
    return ctl.call("expansion", timeout_ms=20000)


def test_objectives(keep: bool = False) -> bool:
    """The objectives go on for both, whoever does them; collectables, tools lying around, zones and the giant carrot are gone or open for both."""
    ok = True
    hp, cp, h, c = start_pair()
    get = lambda ctl: ctl.call("objectives", timeout_ms=20000)
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        time.sleep(2)

        def same(what: str) -> None:
            nonlocal ok
            time.sleep(1.5)
            a, b = get(h), get(c)
            wrong = {k: (a[k], b[k]) for k in ("steps", "current", "collectable", "toolpickup", "zone", "prop") if a[k] != b[k]}
            ok &= not wrong
            _log(f"{'FAIL' if wrong else 'ok'}: {what}: {wrong or 'the same, at ' + repr(a['current'])}")

        same("at the start")
        for who, tag, condition in ((c, "client", 0), (h, "host", 0), (c, "client", 1), (h, "host", 2), (c, "client", 4)):
            before = get(who)["steps"]
            who.call("objective_report", condition=condition, amount=1)
            _log(f"{tag} did {condition}: {before} -> {get(who)['steps']}")
            same(f"objective {condition} by the {tag}")
        # A real gate, opened by the client with a key: the objective is done for the host too.
        c.call("add_key")
        me = c.call("state")["player"]["pos"]

        def opened(gate) -> bool:
            for x, z in ((0, 0), (4, 0), (-4, 0), (0, 4), (0, -4)):  # it only opens from the side of a zone that is open
                if x or z:
                    c.call("teleport", pos=[gate["pos"][0] + x, gate["pos"][1] + 1, gate["pos"][2] + z])
                    time.sleep(0.5)
                c.call("interact", kind="gate", id=gate["id"])
                if next(g for g in c.call("list", kind="gate")["items"] if g["id"] == gate["id"])["unlocked"]:
                    _log(f"gate {gate['id']} opened from {x}, {z}, client: {get(c)['steps']}")
                    return True
            return False

        # Many gates lie between two zones that are both closed: those near the start don't.
        gates = sorted((g for g in c.call("list", kind="gate")["items"] if not g["unlocked"]), key=lambda g: _dist(g["pos"], me))
        if not any(opened(g) for g in gates[:6]):
            _log("FAIL: none of the six nearest gates opens")
            ok = False
        same("a gate opened by the client")
        if get(h)["steps"].get("unlock-gate") != 1:
            _log("FAIL: opening a gate didn't count")
            ok = False
        for kind in ("collectable", "toolpickup", "zone"):
            there = [i for i, v in get(h)[kind].items() if v == 0]
            for tag in ("client", "host")[len(there):]:
                _skip(f"{kind} by the {tag}")
            for (who, tag), i in zip(((c, "client"), (h, "host")), there):
                who.call("once_use", kind=kind, id=i)
                if get(who)[kind][i] != 1:
                    _log(f"FAIL: the {tag}'s own {kind} {i} didn't change")
                    ok = False
                same(f"{kind} by the {tag}")
        if not get(h)["prop"]:
            _skip("the giant carrot")
        for i, health in get(h)["prop"].items():
            coins = h.call("state")["world"]["coins"]
            for who, tag, damage in ((c, "client", 500), (h, "host", 500), (c, "client", 1e6)):
                who.call("once_use", kind="prop", id=i, damage=damage)
                same(f"giant carrot pulled by the {tag}, {health} at first")
            now = [x.call("state")["world"]["coins"] for x in (h, c)]
            _log(f"coins {coins} -> {now}")
            if abs(now[0] - now[1]) > 1 or now[0] <= coins:
                _log("FAIL: its coins aren't shared")
                ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return ok


def _state(ctl, kind, i) -> str:
    v = _things(ctl)[kind].get(i)
    return "gone" if v is None else str(v["state"])


def _since(before: list, *ctls) -> tuple[list, list]:
    """How many explosions each game told the others, and how many it played, since then."""
    now = [_blasts(x) for x in ctls]
    return tuple([n[k] - b[k] for n, b in zip(now, before)] for k in ("sent", "played"))


def test_expansion(keep: bool = False) -> bool:
    """A raft dropped, a bridge's balloons popped, a target shattered and an exploding carrot set off by one player: for both. What goes
    off is seen once by each."""
    ok = there = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        a, b = _things(h), _things(c)
        _log("in this world: " + ", ".join(f"{len(a[k])} {k}s" for k in ("raft", "bridge", "target", "wild")))
        _log(f"rafts: {a['raft']}")
        there = any(x[kind] for x in (a, b) for kind in ("raft", "bridge", "target", "wild"))
        burst = 0
        for kind in ("raft", "bridge", "target"):
            if not a[kind] and not b[kind]:
                _skip(f"{kind}s")
                continue
            ids = [i for i, v in a[kind].items() if v["state"] == 0]
            if set(a[kind]) != set(b[kind]) or len(ids) < 2:
                _log(f"FAIL: {kind}: the two games don't know the same ones ({len(a[kind])}, {len(b[kind])})")
                ok = False
                continue
            hits = [(c, "client", ids[0]), (h, "host", ids[1])]
            if kind == "raft":  # more of them, until one bursts for both
                hits += [(c, "client", i) for i in ids[2:]]
            for n, (who, tag, i) in enumerate(hits):
                if n >= 2 and burst:
                    break
                before = [_blasts(x) for x in (h, c)]
                who.call("expansion_hit", kind=kind, id=i)
                if kind == "raft":
                    for t in range(6):  # its fall, in both games
                        time.sleep(0.25)
                        _log("  " + " / ".join(str(_things(x)[kind].get(i)) for x in (h, c)))
                time.sleep(1.5)
                x, y = _state(h, kind, i), _state(c, kind, i)
                _log(f"{kind} hit by the {tag}: host {x}, client {y}")
                if kind == "raft" and "0" not in (x, y) and x != y:  # it fell in both, and each lets it fall by itself
                    _log("it burst in one of them only")
                elif x == "0" or x != y:
                    _log(f"FAIL: the {tag}'s {kind} isn't shared")
                    ok = False
                if kind == "raft" and x == y == "gone":  # it burst when it landed; others stay as a platform or in the water
                    burst += 1
                    sent, played = _since(before, h, c)
                    ok &= _check(played == [1, 1] and sent == [0, 0], f"its blast is seen once by each: host and client played {played}, told {sent}")
            if kind == "raft" and not burst:
                _skip("a raft that bursts")
            if kind == "bridge":  # the other end, by the other player
                h.call("expansion_hit", kind=kind, id=ids[0])
                time.sleep(1.5)
                x, y = _state(h, kind, ids[0]), _state(c, kind, ids[0])
                if x != y:
                    _log(f"FAIL: the second end: host {x}, client {y}")
                    ok = False
        wild = [i for i, v in a["wild"].items() if not v["removed"] and "field" in v]
        if not wild:
            _skip("exploding carrots")
        else:
            at = a["wild"][wild[0]]["field"]
            h.call("teleport", pos=[at[0] + 200, at[1] + 60, at[2]])  # each game brings up those near its own player
            c.call("teleport", pos=[at[0] - 3, at[1] + 2, at[2]])
            if not _wait(lambda: _things(c)["wild"][wild[0]]["live"], 10):
                _log("FAIL: no exploding carrot for a client far from the host")
                ok = False
            for ctl, dx in ((h, 3), (c, -3)):
                ctl.call("teleport", pos=[at[0] + dx, at[1] + 2, at[2]])

            def up() -> list:
                x, y = _things(h)["wild"], _things(c)["wild"]
                return [i for i in wild if x[i]["live"] and y[i]["live"]]
            _log(f"exploding carrots up for both: {len(_wait(up, 10))}")
            for who, tag in ((c, "client"), (h, "host")):
                both = [i for i in up() if not any(_things(x)["wild"][i].get("awake") for x in (h, c))]  # one that is awake runs at somebody
                if not both:
                    _skip(f"the {tag} sets off an exploding carrot that is up for both")
                    continue
                before = [_blasts(x) for x in (h, c)]
                who.call("expansion_hit", kind="wild", id=both[0])
                _wait(lambda: not _things(h)["wild"][both[0]]["live"] and not _things(c)["wild"][both[0]]["live"], 5)
                x, y = _things(h)["wild"][both[0]], _things(c)["wild"][both[0]]
                _log(f"set off by the {tag}: host {x} client {y}")
                if x["live"] or y["live"]:
                    _log(f"FAIL: both had the carrot the {tag} set off, and one still has it")
                    ok = False
                time.sleep(1)
                sent, played = _since(before, h, c)  # it may wake another one, which goes off as well
                ok &= _check(sum(sent) >= 1 and played == [sum(sent)] * 2, f"its blast is seen once by each: host and client played {played}, told {sent}")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("FAIL" if not ok else "PASS" if there else "SKIP: none of them in this world")
    return bool(ok) if there or not ok else None


def _start_three():
    """A host and two friends who joined its world by IP, in small windows: (tag, process, control) of each."""
    games = tests.three_games()
    h = games[0][2]
    h.call("mp_host_ip")
    tests._new_game(h, "host")
    tests._stand_up("host", None, h)  # a friend who joins stands: for them that objective is done
    for tag, _, ctl in games[1:]:
        ctl.call("mp_join_ip", address="127.0.0.1")
        ctl.wait_for(tests._joined, f"{tag} joined", timeout=120)
    for _, _, ctl in games:
        ctl.wait_for(lambda s: sum(p["in_game"] for p in s["net"]["peers"]) == 2, "sees the two others", timeout=30)
    time.sleep(3)
    return games


def test_trio(keep: bool = False) -> bool:
    """Three players, two of them joined by IP into the host's world in small windows. Each in turn wakes a mandragora and an
    exploding carrot and takes, opens and does things: the two others, close but not in its field, get the same."""
    from tests_movers import _creatures
    ok = True

    def check(good, what: str) -> None:
        nonlocal ok
        ok &= bool(good)
        _log(("ok: " if good else "FAIL: ") + what)

    def until(cond, timeout: float) -> bool:
        deadline = time.time() + timeout
        while time.time() < deadline:
            if cond():
                return True
            time.sleep(0.4)
        return False

    try:
        players = [(tag, ctl) for tag, _, ctl in _start_three()]
        ctls = [ctl for _, ctl in players]
        h = ctls[0]
        hits_told = lambda: [ctl.call("heard")["events"].get("67", 0) for ctl in ctls]  # MandraDamage
        told0 = hits_told()

        x = [_things(ctl)["wild"] for ctl in ctls]
        off = [i for i, v in x[0].items() if not v["removed"] and any(i not in o or _dist(v["place"], o[i]["place"]) > 1 for o in x[1:])]
        check(not off, f"{len(x[0])} exploding carrots sleep at the same places for all three (elsewhere: {len(off)})")
        spawns = [s for s in h.call("creature_spawns", timeout_ms=15000)["spawns"] if s["in_field"] and not s["removed"]]
        wild = [(i, v["place"]) for i, v in x[0].items() if not v["removed"] and "field" in v]
        for n, (tag, who) in enumerate(players):
            others = [p for p in players if p[1] is not who]

            i, at = spawns[n * 3]["id"], spawns[n * 3]["pos"]
            for x, z in ((5, 0), (-5, 0), (0, 5), (0, -5)):  # it only comes up for a player in its field, and may lie at the edge
                who.call("teleport", pos=[at[0] + x, at[1] + 1.5, at[2] + z])
                time.sleep(2)  # one that is still there from before goes, if this isn't in its field
                if until(lambda: i in _creatures(who), 6):
                    break
            check(i in _creatures(who), f"{tag} finds mandragora {i[-6:]}")
            apart = [(t, ctl) for t, ctl in others if ctl is not h]  # the host has it as long as any of them does: it runs it
            for x, z in ((95, 0), (-95, 0), (0, 95), (0, -95)):  # near it, not in its field: their games don't bring it up themselves
                for far in (True, False):
                    for _, ctl in others:
                        ctl.call("teleport", pos=[at[0] + (400 if far else x), at[1] + 20, at[2] + (0 if far else z)])
                    until(lambda: far and all(i not in _creatures(ctl) for _, ctl in apart), 6 if far else 1.5)
                out = [t for t, ctl in apart if i in _creatures(ctl)]  # past 90 m a sleeping one stays away
                if not out:
                    break
            scares = lambda: [ctl.call("entities", timeout_ms=15000)["screamers_shown"] for ctl in ctls]
            had = scares()
            who.call("creature", id=i, action="hit", damage=1, lethal=False)
            for _, ctl in others:  # past 100 m the game lets go of it, and it may run away from them
                ctl.call("teleport", pos=[at[0] + x * 0.6, at[1] + 20, at[2] + z * 0.6])
            same, unlike = {t: 0 for t, _ in others}, []
            for _ in range(6):
                time.sleep(0.6)
                a = _creatures(who).get(i)
                for t, ctl in others:
                    b = _creatures(ctl).get(i)
                    if a and b and not a["sleeping"] and not b["sleeping"] and a["anim"] == b["anim"] and _dist(a["pos"], b["pos"]) < 4:
                        same[t] += 1
                    else:
                        me = ctl.call("state")["player"]["pos"]
                        unlike.append(f"{t} {_dist(me, a['pos']) if a else -1:.0f} m from it: " + " / ".join(f"{v['anim']}{' asleep' * v['sleeping']} {v['pos']}" if v else "none" for v in (a, b)))
            check(min(same.values()) >= 4, f"a mandragora woken by the {tag} runs for the others too: {same} of 6 (out there before: {out}) {'; '.join(unlike)}")

            got = [b - a for a, b in zip(had, scares())]
            on = who.call("entities", timeout_ms=15000)["screamer_on"]
            check(got == [int(on and ctl is who) for ctl in ctls], f"the jump scare is for the {tag} alone: {got} (the game has it turned {'on' if on else 'off'})")

            if who is not h:  # the host runs it, wherever it is itself
                t, away = next(p for p in others if p[1] is not h)
                # It only comes up for a player in its field, and may lie at the edge. Now and then one doesn't: the next.
                for spawn, x, z in [(s, x, z) for s in spawns[n * 3 + 1:n * 3 + 3] for x, z in ((5, 0), (-5, 0), (0, 5), (0, -5))]:
                    i, at, up = spawn["id"], spawn["pos"], 0
                    far = next(s["pos"] for s in spawns if _dist(s["pos"], at) > 200)
                    away.call("teleport", pos=[far[0], far[1] + 1.5, far[2]])
                    who.call("teleport", pos=[at[0] + x, at[1] + 1.5, at[2] + z])
                    apart = until(lambda: i in _creatures(who) and i not in _creatures(away), 6)
                    if apart:
                        break
                    _log(f"  {i[-6:]}: there for the {tag} {i in _creatures(who)}, for the {t} {i in _creatures(away)}")
                for _ in range(10 if apart else 0):
                    who.call("creature", id=i, action="hit", damage=0.1, lethal=False)
                    time.sleep(0.1)
                    up += i in _creatures(away)
                told = [b - a for a, b in zip(told0, hits_told())]
                check(told[0] and not any(told[1:]), f"the friends' hits are told to the host and nobody else: {told}")
                check(apart and not up, f"a mandragora hit by the {tag} doesn't come up for the {t}, who is far away: {f'{up} of 10 times' if apart else 'none came up for the ' + tag + ' alone'}")

            i, at = wild[n * 5]
            who.call("teleport", pos=[at[0] + 14, at[1] + 2, at[2]])
            for (_, ctl), x in zip(others, (70, -70)):
                ctl.call("teleport", pos=[at[0] + x, at[1] + 20, at[2]])
            check(until(lambda: _things(who)["wild"][i]["live"], 15), f"{tag} finds exploding carrot {i[-20:]}")
            out = [t for t, ctl in others if _things(ctl)["wild"][i]["live"]]
            who.call("expansion_hit", kind="wild", id=i, wake=True)
            seen, far = {t: 0 for t, _ in others}, 0.0
            for _ in range(100):
                a = _things(who)["wild"][i]
                if not a["live"]:
                    break
                for t, ctl in others:
                    b = _things(ctl)["wild"][i]
                    if b.get("awake"):
                        seen[t], far = seen[t] + 1, max(far, _dist(a["pos"], b["pos"]))
                time.sleep(0.2)
            time.sleep(1.5)
            left = [t for t, ctl in players if _things(ctl)["wild"][i]["live"]]
            check(min(seen.values()) >= 2 and far < 6 and not left, f"an exploding carrot woken by the {tag}: seen {seen} times, at most {far:.1f} m apart, still there for {left} (out there before: {out})")

            who.call("objective_report", condition=n, amount=1)
            state = who.call("objectives", timeout_ms=20000)
            for kind in ("collectable", "toolpickup", "zone"):
                free = [k for k, v in state[kind].items() if v == 0]
                if free:
                    who.call("once_use", kind=kind, id=free[0])
                else:
                    _skip(f"{kind} by the {tag}")
            who.call("add_key")
            gate = next((g for g in who.call("list", kind="gate")["items"] if not g["unlocked"]), None)
            if gate:
                who.call("teleport", pos=[gate["pos"][0], gate["pos"][1] + 1, gate["pos"][2]])
                who.call("interact", kind="gate", id=gate["id"])
            else:
                _skip(f"a gate by the {tag}")
            time.sleep(2.5)
            for what, get in (("objectives, collectables, tools, zones", lambda c: {k: v for k, v in c.call("objectives", timeout_ms=20000).items() if k != "ok"}),
                              ("gates, chests, stones, safes", tests._world_table), ("coins", lambda c: c.call("state")["world"]["coins"])):
                until(lambda: all(get(ctl) == get(h) for ctl in ctls[1:]), 6)
                got = [get(ctl) for ctl in ctls]
                diff = "" if got[0] == got[1] == got[2] else (
                    str({k: [g.get(k) for g in got] for k in got[0] if not got[0][k] == got[1].get(k) == got[2].get(k)}) if isinstance(got[0], dict) else str(got))
                check(not diff, f"{what} the same for all three after the {tag}'s turn {diff[:600]}")

        # The boss's carrots for everyone: whoever hits it, all three see them; whoever picks some up, they go for the two others.
        home = h.call("boss")["home"]
        for (_, ctl), x in zip(players, (14, -14, 20)):
            ctl.call("teleport", pos=[home[0] + x, home[1] + 2, home[2]])
        time.sleep(2)
        h.call("boss_wake")
        check(until(lambda: _loot(h)["sharers"] == 2 and h.call("boss")["phase"] == "Fighting", 40), "both ask for the boss's carrots")
        for tag, who in players:
            until(lambda: h.call("boss")["phase"] == "Fighting", 40)
            who.call("boss_hit", damage=150)
            time.sleep(1.5)
        lie = _shared_landed(*ctls)
        check(lie[0] and lie[0].keys() == lie[1].keys() == lie[2].keys(), f"the boss's carrots: {[len(x) for x in lie]} after a hit of each")
        for n, (tag, who) in enumerate(players):
            pick = sorted(lie[0])[n * 2:n * 2 + 2]
            who.call("set_inv", carrots=0)
            who.call("loot_take", pids=pick, timeout_ms=15000)
            check(_gone(pick, *ctls) and who.call("state")["world"]["carrots"] == len(pick), f"{tag} picks up {len(pick)} of them: gone for all three")
    except Exception as e:  # noqa: BLE001
        check(False, repr(e))
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return ok


def test_boss(keep: bool = False) -> bool:
    """The boss, run by the host: the same for both, after either player, tougher with two, beaten for both."""
    ok = True

    def fail(why):
        nonlocal ok
        ok = False
        _log("FAIL: " + why)

    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        b, was = h.call("boss"), c.call("boss")
        _log(f"boss: {b}")
        home, full = b["home"], b["max_health"]
        if abs(b["scale"] - 1.5) > 0.001:
            fail(f"two players should make its health x1.5, not x{b['scale']}")
        for limit in (5, 1, 17):  # the host's boss_players; with 17 it never stops
            h.call("tweaks", set={"boss_players": limit})
            want = [1.5 ** (min(n, limit) - 1) for n in range(1, 8)]
            scales = h.call("boss")["scales"]
            if any(abs(s - w) > 0.001 for s, w in zip(scales, want, strict=True)):
                fail(f"boss_players {limit}: health for 1 to 7 players: {scales}")
            if not _wait(lambda: all(abs(ctl.call("boss")["scale"] - want[1]) < 0.001 for ctl in (h, c)), interval=0.2):
                fail(f"boss_players {limit}: the two in the game have x{h.call('boss')['scale']} and x{c.call('boss')['scale']}")
        h.call("teleport", pos=[home[0] + 14, home[1] + 2, home[2]])
        c.call("teleport", pos=[home[0] - 14, home[1] + 2, home[2]])
        time.sleep(1.5)
        h.call("boss_wake")
        phases, targets, worst, far = set(), set(), 0.0, 0
        before = [_blasts(x) for x in (h, c)]
        start = time.time()
        while time.time() - start < 38:
            time.sleep(0.4)
            x, y = h.call("boss"), c.call("boss")
            phases.add((x["phase"], y["phase"]))
            if x["phase"] == "Fighting":
                targets.add(x["target"])
                d = _dist(x["pos"], y["pos"])
                worst = max(worst, d)
                far += d > 4
        for i, tag in enumerate(("host", "client")):
            winshot.capture_png(winshot.main_window((hp, cp)[i].pid), str(qc.RUNS / tag / "boss.png"))
        _log(f"phases seen (host, client): {sorted(phases)}")
        _log(f"it went for players {sorted(targets)}; client's boss at most {worst:.1f} m off, {far} times beyond 4 m")
        x, y = h.call("boss"), c.call("boss")
        _log(f"host {x}")
        _log(f"client {y}")
        if ("Fighting", "Fighting") not in phases:
            fail("the fight didn't start for both")
        if targets != {0, 1}:
            fail("it should go for both players")
        if far > 6:
            fail("the client's boss isn't where the host's is")
        sent, felt = x["waves_sent"] - b["waves_sent"], y["waves_felt"] - was["waves_felt"]
        if not sent or felt != sent:
            fail(f"shock waves: {sent} sent, {felt} felt")
        out = x["carrots_out"] - b["carrots_out"], y["carrots_out"] - was["carrots_out"]
        if out[0] != out[1]:
            fail(f"exploding carrots: {out[0]} on the host, {out[1]} on the client")
        # Every game plays their blasts itself, and tells nobody. (One may be going off right now.)
        def once():
            sent, played = _since(before, h, c)
            return sent == [0, 0] and played[0] == played[1] and (sent, played)
        same = _wait(once, 5)
        sent, played = same or _since(before, h, c)
        _log(f"its exploding carrots: host and client played {played} blasts, told {sent}")
        if not same:
            fail("a blast of the boss's carrots isn't seen once by each")
        elif played == [0, 0]:
            _skip("one of the boss's exploding carrots goes off")

        # A hit by the client: on the host's boss, divided by 1.5.
        for _ in range(40):
            x = h.call("boss")
            if x["phase"] == "Fighting":
                break
            time.sleep(0.5)
        for who, tag in ((c, "client"), (h, "host")):
            before = h.call("boss")
            dealt = sum(who.call("boss_hit", damage=150).get("dealt", 0) for _ in range(20))
            time.sleep(1)
            after = h.call("boss")
            lost = before["health"] - after["health"]
            _log(f"{tag} deals {dealt:.1f}: health {before['health']} -> {after['health']} of {full}")
            if not dealt or abs(lost * 1.5 - dealt) > 0.05 * dealt + 2:
                fail(f"{dealt:.1f} dealt should take {dealt / 1.5:.1f}, took {lost}")
        y = c.call("boss")
        if y["health"] != h.call("boss")["health"]:
            fail("the client shows another health")

        # Stunned (a raft fell on it): hits count double, for both, and it gets up again.
        h.call("boss_stun")
        time.sleep(1.5)
        x, y = h.call("boss"), c.call("boss")
        hurt = c.call("boss_hit", damage=150).get("dealt", 0)
        _log(f"stunned: host {x['phase']}, client {y['phase']}, one hit deals {hurt} instead of {dealt / 20:.1f}")
        if (x["phase"], y["phase"]) != ("Stunned", "Stunned") or abs(hurt - dealt / 10) > 0.5:
            fail("the stun isn't the same for both")
        seen, deadline = set(), time.time() + 25
        while time.time() < deadline and ("Fighting", "Fighting") not in seen:
            time.sleep(0.4)
            seen.add((h.call("boss")["phase"], c.call("boss")["phase"]))
        _log(f"then: {sorted(seen)}")
        if ("Fighting", "Fighting") not in seen:
            fail("it didn't get up for both")

        # The host leaves: it stays in the fight with the client.
        h.call("teleport", pos=[home[0] + 250, home[1] + 40, home[2]])
        time.sleep(4)
        x, y = h.call("boss"), c.call("boss")
        _log(f"host away: {x['phase']}, after player {x['target']}, health bar: host {x['bar']}, client {y['bar']}")
        if x["phase"] not in ("Fighting", "Healing") or x["target"] != 1:
            fail("the boss gave up on the client when the host left")
        if x["bar"] or not y["bar"]:
            fail("the health bar is for those in the arena")

        # Beaten by the client, in mid-jump: it falls where it jumped off, for both.
        _wait(lambda: (b := c.call("boss"))["flying"] and b["pos"][1] > home[1] + 6, 60, 0.02)
        deadline = time.time() + 25
        while time.time() < deadline and h.call("boss")["phase"] != "Defeated":
            for _ in range(10):
                c.call("boss_hit", damage=1e6)
            h.call("boss_health", health=min(40, h.call("boss")["health"]))
            time.sleep(0.3)
        time.sleep(1)
        x, y = h.call("boss"), c.call("boss")
        _log(f"beaten: on the host at {x['pos']}, on the client at {y['pos']}")
        if _dist(x["pos"], y["pos"]) > 0.5:
            fail("it lies elsewhere for the client")
        time.sleep(7)
        x, y = h.call("boss"), c.call("boss")
        _log(f"end: host {x}")
        _log(f"end: client {y}")
        if (x["phase"], y["phase"]) != ("Defeated", "Defeated") or not x["rewarded"] or not y["rewarded"]:
            fail("it isn't beaten for both")
        if x.get("field_pulled") != y.get("field_pulled"):
            fail(f"its field: {x.get('field_pulled')} pulled on the host, {y.get('field_pulled')} on the client")
        hb, cb = (len(ctl.call("entities", timeout_ms=15000)["boxes"]) for ctl in (h, c))
        _log(f"boxes: host {hb}, client {cb}")
        if hb != cb or not hb:
            fail("its boxes aren't there for both")
    except Exception as e:  # noqa: BLE001
        fail(str(e))
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return ok


def _loot(ctl) -> dict:
    return ctl.call("loot", timeout_ms=15000)


def _pids(ctl) -> set[int]:
    """The boss's shared carrots in this game."""
    return {s["pid"] for s in _loot(ctl)["shared"]}


def _gone(pids, *ctls) -> bool:
    """These shared carrots are gone in all of these games, at once or a little later."""
    return bool(_wait(lambda: not any(_pids(ctl) & set(pids) for ctl in ctls), 5, 0.1))


def _shared_landed(*ctls) -> list[dict]:
    """Each game's shared carrots (id -> place), once none flies anywhere and all have the same ones."""
    def look():
        got = [_loot(ctl) for ctl in ctls]
        ids = [{s["pid"] for s in g["shared"]} for g in got]
        return all(i == ids[0] for i in ids) and not any(s["flies"] for g in got for s in g["shared"])
    if not _wait(look, 25, 0.5):
        _log(f"still flying or not the same: {[(len(g['shared']), sum(s['flies'] for s in g['shared'])) for g in map(_loot, ctls)]}")
    time.sleep(0.6)  # where they came to rest has been told by then
    return [{s["pid"]: s["pos"] for s in _loot(ctl)["shared"]} for ctl in ctls]


def test_bossloot(keep: bool = False) -> bool:
    """Whoever hits the boss, everyone sees the same carrots fall, and each can be picked up once."""
    ok = True

    def check(good, what):
        nonlocal ok
        ok &= bool(good)
        _log(f"{'ok' if good else 'FAIL'}: {what}")

    hp, cp, h, c = start_pair()
    carried = lambda ctl: ctl.call("state")["world"]["carrots"]

    def hits(ctl):
        """Knocks carrots out of the boss. Returns how many its field counts for it."""
        _wait(lambda: all(g.call("boss")["phase"] == "Fighting" for g in (h, c)), 40)
        before = h.call("boss")["field_pulled"]
        dealt = sum(ctl.call("boss_hit", damage=150).get("dealt", 0) for _ in range(6))
        time.sleep(1)
        after = h.call("boss")["field_pulled"]
        _log(f"{dealt:.0f} dealt, its field counts {after - before} more")
        return after - before

    def calmed_down():
        """Everyone out of the arena: the boss calms down and nobody hits it. Returns where the carrots lie then, for both."""
        for ctl, side in ((h, 1), (c, -1)):
            ctl.call("teleport", pos=[home[0] + 250, home[1] + 40, home[2] + side * 5])
        _wait(lambda: h.call("boss")["phase"] not in ("Fighting", "Healing", "Stunned", "Roaring", "RecoveringFromStun"), 40)
        return _shared_landed(h, c)

    def most(places):
        """Where most of them lie together."""
        return max(places.values(), key=lambda p: sum(_dist(p, q) < 2 for q in places.values()))

    def same_places(a, b, what):
        off = [_dist(a[p], b[p]) for p in a.keys() & b.keys()]
        check(a and a.keys() == b.keys(), f"{what}: {len(a)} and {len(b)} shared carrots, {len(a.keys() & b.keys())} the same")
        check(off and max(off) < 0.3, f"{what}: at most {max(off, default=-1):.2f} m apart")

    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        home = h.call("boss")["home"]
        h.call("teleport", pos=[home[0] + 14, home[1] + 2, home[2]])
        c.call("teleport", pos=[home[0] - 14, home[1] + 2, home[2]])
        time.sleep(1.5)
        h.call("boss_wake")

        check(_wait(lambda: _loot(h)["sharers"] == 1, 5, 0.2), "the client asks for them")
        for who, tag in ((c, "client"), (h, "host")):
            before = _pids(h)
            pulled = hits(who)
            time.sleep(1.5)
            a, b = (_pids(ctl) - before for ctl in (h, c))
            check(a and len(a ^ b) <= len(a) // 10, f"the {tag} hits: {len(a)} new ones on the host, {len(b)} on the client (field: {pulled})")
        check(not any(_loot(ctl)["own"] for ctl in (h, c)), "none fell for one of them alone")

        a, b = calmed_down()
        same_places(a, b, "at rest")

        # Picked up by one: gone for the other.
        for who, other, tag in ((c, h, "client"), (h, c, "host")):
            pick = sorted(_shared_landed(who)[0])[:3]
            n, m = carried(who), carried(other)
            who.call("loot_take", pids=pick, timeout_ms=15000)
            check(_gone(pick, who, other), f"the {tag} picks up {len(pick)}: {len(_pids(other) & set(pick))} still there for the other")
            check(carried(who) == n + 3 and carried(other) == m, f"the {tag} carries {carried(who) - n} more, the other {carried(other) - m} more")

        # Both grab the same ones, with the messages on their way for a while.
        for ctl in (h, c):
            ctl.call("tune", sim_kbps=4000, sim_delay_ms=300)
        time.sleep(1)
        pick = sorted(_shared_landed(h)[0])[:5]
        for ctl in (h, c):
            ctl.call("set_inv", carrots=0)  # room for them
        given = lambda: c.call("carrots", timeout_ms=15000)["given_back"]
        n, m, before = carried(h), carried(c), given()
        with ThreadPoolExecutor(2) as pool:
            grabbed = [r.result() for r in [pool.submit(ctl.call, "loot_take", pids=pick, timeout_ms=15000) for ctl in (h, c)]]
        both = (carried(h) - n, carried(c) - m)
        time.sleep(3)
        for ctl in (h, c):
            ctl.call("tune", sim_kbps=0, sim_delay_ms=0)
        got = (carried(h) - n, carried(c) - m)
        check([g["taken"] for g in grabbed] == [5, 5] and both == (5, 5), f"both grab the same 5 at once: they have {both} more at first")
        check(sum(got) == 5 and given() - before == 5, f"then {got}, the client gave {given() - before} back")
        check(_gone(pick, h, c), "they are gone for both")

        # Only knocked away: it lies there for both, and can still be picked up.
        for who, tag in ((c, "client"), (h, "host")):
            before = _shared_landed(h, c)[0]
            pick = sorted(before)[:3]
            who.call("loot_take", pids=pick, knock=True, timeout_ms=15000)
            time.sleep(1)
            a, b = _shared_landed(h, c)
            check(set(pick) <= a.keys() and set(pick) <= b.keys(), f"the {tag} knocks 3 away: all still there")
            same_places(a, b, f"the {tag} knocked them {[round(_dist(before[p], a[p]), 1) for p in pick if p in a]} m away")

        # A blast throws them about, in every game on its own. Until a game has launched them they are neither on the ground nor in
        # the air, and "dig" makes the mod look just then: they aren't picked up, but for those that a tool picks up at once.
        for who, tag, tool in ((c, "client", {}), (h, "host", {}), (c, "client", {"tool": 0}), (h, "host", {"tool": 0})):
            before = _shared_landed(h, c)[0]
            at = most(before)
            for ctl, side in ((h, 4), (c, -4)):
                ctl.call("set_inv", carrots=0)
                ctl.call("teleport", pos=[at[0] + side, at[1] + 1, at[2]])  # far away the game doesn't launch any
            time.sleep(0.5)
            waiting = who.call("dig", pos=at, radius=2.5, **tool)["waiting"]
            time.sleep(0.5)
            picked = carried(who)
            a, b = calmed_down()
            what = f"a blast of the {tag}" + (" that picks some up" if tool else "")
            check(waiting and (len(before) - picked <= len(a) < len(before) if tool else a.keys() == before.keys()),
                  f"{what}: {waiting} waited for their launch, {picked} picked up, {len(a)} of {len(before)} shared ones left")
            same_places(a, b, what)

        # Someone comes while a blast waits on the host: they get those carrots too, once they are in the air.
        before = _shared_landed(h, c)[0]
        at = most(before)
        for ctl, side in ((h, 4), (c, -4)):
            ctl.call("teleport", pos=[at[0] + side, at[1] + 1, at[2]])
        time.sleep(0.5)
        c.call("loot", drop=True, timeout_ms=15000)
        none = _pids(c)
        untold = h.call("dig", pos=at, radius=2.5, ask=True)["untold"]
        time.sleep(0.5)
        a, b = calmed_down()
        check(not none and untold and a.keys() == before.keys(), f"a client asks while {untold} wait for their launch")
        same_places(a, b, "then")

        x, y = h.call("boss"), c.call("boss")
        check(x["field_pulled"] == y["field_pulled"], f"its field: {x['field_pulled']} pulled on the host, {y['field_pulled']} on the client")
        x, y = _loot(h), _loot(c)
        check(x["known"] == len(x["shared"]) and y["known"] == len(y["shared"]), f"every one is looked after: {x['known']} and {y['known']}")
    except Exception as e:  # noqa: BLE001
        check(False, repr(e))
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return ok


def test_bossjoin(keep: bool = False) -> bool:
    """A player joins in the middle of the boss's fight, then leaves: their boss follows the host's, then goes on alone.
    They get its carrots that lie there, each once."""
    ok = True

    def fail(why):
        nonlocal ok
        ok = False
        _log("FAIL: " + why)

    qc.kill_all()
    time.sleep(1)
    try:
        hp, h = tests._start_host(fresh=True)
        home = h.call("boss")["home"]
        h.call("teleport", pos=[home[0] + 14, home[1] + 2, home[2]])
        time.sleep(1.5)
        h.call("boss_wake")
        _wait(lambda: h.call("boss")["phase"] == "Fighting", 40)
        for _ in range(4):
            h.call("boss_hit", damage=150)
        cp, c = tests._begin_client()
        before = c.call("boss")
        loading, early = 0, 0  # looks at the host while the client is connected but not in the world yet

        def in_world(s):
            nonlocal loading, early
            scale = h.call("boss")["scale"]
            others = [p for p in h.call("state")["net"]["peers"] if p["id"] != 0]
            if others and not any(p["in_game"] for p in others):
                loading += 1
                early += scale != 1
            return tests._in_gameplay(s) and s["net"]["join"]["status"] == "joined"

        c.wait_for(in_world, "client joined", timeout=180)
        joined = {k: v - before.get(k, 0) for k, v in c.call("boss").items() if k in ("waves_felt", "carrots_out")}
        _log(f"while the client was loading: {loading} looks, {early} with more health")
        if early:
            fail("a player who isn't in the world yet makes the boss tougher")
        tests._stand_up("client", cp, c)
        c.call("teleport", pos=[home[0] - 14, home[1] + 2, home[2]])
        time.sleep(6)
        x, y = h.call("boss"), c.call("boss")
        _log(f"host: {x}")
        _log(f"client: {y}, on joining: waves felt {joined['waves_felt']}, carrots {joined['carrots_out']}")
        if x["phase"] != y["phase"] or _dist(x["pos"], y["pos"]) > 6 or y["agent"]:
            fail("the joiner's boss doesn't follow the host's")
        if joined["waves_felt"] > 1 or joined["carrots_out"] > 5:
            fail("the joiner got the blows from before they joined")

        a, b = _shared_landed(h, c)
        near = [_dist(a[p], b[p]) for p in a.keys() & b.keys()]
        extra = _loot(c)["own"]
        _log(f"the boss's carrots: {len(a)} on the host, {len(b)} for the joiner, at most {max(near, default=-1):.2f} m apart, {extra} more only there")
        if not a or a.keys() != b.keys() or max(near) > 0.3 or extra:
            fail("the joiner doesn't have the host's carrots of the boss, each once")
        n, pick = h.call("state")["world"]["carrots"], sorted(a)[:2]
        c.call("loot_take", pids=pick, timeout_ms=15000)
        if not _gone(pick, h) or h.call("state")["world"]["carrots"] != n:
            fail("what the joiner picks up is still there for the host")

        def look(b):
            return (f"{b['phase']}, {_dist(b['pos'][::2], home[::2]):.1f} m from home, {b['pos'][1] - home[1]:.1f} m above it, "
                    f"agent {b['agent']}, on the ground {b['on_ground']}, fights {b['fighting']}")

        def leave(how, when, then):
            """The client leaves the moment `when` holds; `then` is what the boss has to do in the client's own game."""
            if not _wait(lambda: when(c.call("boss")), 90, 0.02):
                fail(f"no chance to leave {how}")
            c.call("mp_leave")
            _log(f"the client leaves {how}: {look(c.call('boss'))}")
            done = _wait(lambda: then(c.call("boss")), 60)
            b = c.call("boss")
            _log(f"then: {look(b)}, health x{b['scale']}")
            if not done or not b["agent"] or not b["on_ground"] or b["scale"] != 1:
                fail(f"the boss of the player who left {how} is stuck")

        # Away from the arena, with the boss high up in a jump at the host: in their own game it goes home.
        c.call("teleport", pos=[home[0] + 250, home[1] + 40, home[2]])
        time.sleep(3)
        leave("in mid-jump, far away", lambda b: b["flying"] and b["pos"][1] > home[1] + 8, lambda b: b["phase"] == "Waiting")
        if h.call("boss")["scale"] != 1:
            fail("the host's boss still counts the player who left")
        c.call("teleport", pos=[home[0] - 14, home[1] + 2, home[2]])
        fights = lambda b: b["phase"] == "Fighting" and b["fighting"]
        if not _wait(lambda: fights(c.call("boss")), 20):
            fail("the boss of the player who left doesn't fight them")

        # Once more next to it, while it is stunned: it gets up and fights on. Far from home it goes back there first, and then fights
        # whoever comes into the arena.
        tests._to_menu(c, "client")
        c.call("mp_join_ip", address="127.0.0.1")
        c.wait_for(tests._joined, "client joined again", timeout=180)
        c.call("teleport", pos=[home[0] - 14, home[1] + 2, home[2]])
        time.sleep(3)
        h.call("boss_stun")
        leave("while it is stunned", lambda b: b["phase"] == "Stunned", lambda b: fights(b) or b["phase"] == "Waiting")
        if c.call("boss")["phase"] == "Waiting":
            c.call("teleport", pos=[home[0] + 250, home[1] + 40, home[2]])
            time.sleep(3)
            c.call("teleport", pos=[home[0] - 14, home[1] + 2, home[2]])
            if not _wait(lambda: fights(c.call("boss")), 20):
                fail("gone home after the stun, the boss of the player who left doesn't fight them")
    except Exception as e:  # noqa: BLE001
        fail(str(e))
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return ok
