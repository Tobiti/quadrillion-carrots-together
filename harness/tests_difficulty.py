"""What Easy and Hard really change in the game: prices paid, damage, speeds, coins. Also a new look in the middle of a
game. Earns coins in its own save."""

import statistics
import time

import qc
import winshot
from pad import Pad, all_off
from tests import CLIENT_CTRL, HOST_CTRL, _check, _dist, _log, _new_game, _peer, _skip, _wait, _wait_intro, _world, start_pair
from tests_movers import _creatures, _robots

KEYS = ("coin_multiplier", "price_multiplier", "tool_damage", "creature_toughness", "player_speed", "robot_speed")
LEVELS = {"Normal": dict.fromkeys(KEYS, 1), "Easy": dict(zip(KEYS, (1.5, 0.75, 1.5, 0.75, 1.25, 1.25))),
          "Hard": dict(zip(KEYS, (0.75, 1.5, 0.75, 1.5, 1, 0.75)))}


def _toughness(h, c, level) -> bool:
    """c: a client whose hits must do the same as the host's."""
    level("Normal")
    base, ok = h.call("state")["player"]["pos"], True
    sleeper = min(h.call("entities", timeout_ms=15000)["mandragoras"], key=lambda m: _dist(m["pos"], base))["pos"]
    h.call("teleport", pos=[sleeper[0] + 6, sleeper[1] + 1, sleeper[2]])
    if not _check(bool(_wait(lambda: any(not m["puppet"] for m in _creatures(h).values()), 20)), "a mandragora is there"):
        return False
    c.call("teleport", pos=[sleeper[0] - 6, sleeper[1] + 1, sleeper[2]])
    alive = lambda: [i for i, m in _creatures(h).items() if not m["puppet"] and not m["dead"] and _creatures(c).get(i, {}).get("puppet")]
    if not _check(bool(_wait(alive, 20)), "the client sees the host's mandragora"):
        return False
    prey = alive()[0]
    # The first hit wakes it, and it can't be hurt until it has screamed. Then one hit counts at a time.
    h.call("creature", id=prey, action="hit", damage=0.1, lethal=False)
    ok &= _check(bool(_wait(lambda: _creatures(h)[prey]["state"].startswith("Run"), 10, 0.1)), "it woke up and runs")

    def hit(ctl, health, **how) -> float:
        """What a hit takes from it at this health. From time to time it screams: then it can't be hurt, and is whole again."""
        for _ in range(8):
            _wait(lambda: _creatures(h)[prey]["state"].startswith("Run"), 10, 0.1)
            time.sleep(0.6)  # the last hit must be over
            h.call("creature", id=prey, action="heal", health=health)
            ctl.call("creature", id=prey, action="hit", damage=60, **how)
            time.sleep(0.3)
            now = _creatures(h).get(prey)
            if not now or now["dead"]:
                return health
            if now["state"].startswith("Run"):
                return health - now["health"]
        return -1

    for name in LEVELS:
        level(name)
        want = 1 / LEVELS[name]["creature_toughness"]
        for who, ctl in (("host", h), ("client", c)):
            for kind, how in (("tool", {"short": True}), ("grenade", {"lethal": False})):
                lost = hit(ctl, 7, **how)
                ok &= _check(abs(lost - want) < 0.02, f"{name}: the {who}'s {kind} hit takes {lost:.3f} (expected {want:.3f})")
    left = 1.0  # of 7: at Hard that's one hit and a half
    lost = hit(c, left, short=True)
    ok &= _check(abs(lost - 0.667) < 0.02, "Hard: the last point doesn't go in one hit")
    ok &= _check(hit(c, left - lost, short=True) == left - lost and _creatures(h).get(prey, {"dead": True})["dead"], "Hard: the next one kills it")
    return ok


def _level(h, name) -> None:
    h.call("tweaks", set={"tweaks": 0 if name == "Normal" else 1, **LEVELS[name]})
    time.sleep(0.5)


def test_toughness(keep: bool = False) -> bool:
    """The mandragora part alone (both players stay on their chair)."""
    ok = False
    try:
        qc.kill_all()
        time.sleep(1)
        qc.launch("host", HOST_CTRL, "host")
        time.sleep(2)
        qc.launch("client", CLIENT_CTRL, "client", extra_env={"QCMP_JOIN": "0"})
        h, c = qc.Ctl(HOST_CTRL).connect(120), qc.Ctl(CLIENT_CTRL).connect(120)
        for name, ctl in (("host", h), ("client", c)):
            ctl.wait_for(lambda s: s.get("scene") == "Menu", f"{name} main menu", timeout=120)
            _new_game(ctl, name)
        for name, ctl in (("host", h), ("client", c)):
            _wait_intro(name, ctl)
        player = h.call("state")["player"]
        _log(f"sitting: {player['sitting']}, speed {player['speed']}, at most {[(n, _level(h, n), h.call('state')['player']['max_speed'])[::2] for n in LEVELS]}")
        ok = _toughness(h, c, lambda name: _level(h, name))
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_difficulty(keep: bool = False) -> bool:
    ok = True
    try:
        hp, cp, h, c = start_pair()
        win = winshot.main_window(hp.pid)
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        base = h.call("state")["player"]["pos"]

        def level(name):
            _level(h, name)

        def raw(key):
            return h.call("state")["tweaks"][key]

        def near(got, want, tolerance=0.02):
            return want and abs(got / want - 1) <= tolerance

        # A new look in the middle of a game.
        h.call("look", yaw=0, pitch=5)
        c.call("teleport", pos=[base[0], base[1] + 0.3, base[2] + 2.2])
        c.call("look", yaw=180, pitch=0)
        time.sleep(1.5)
        for i, look in enumerate(("0 0 0 0 0 0 0 0 0 0", "3 4 8 3 4 1 10 3 5 5", "6 2 4 2 6 2 4 7 4 4")):
            c.call("wear", look=look)
            ok &= _check(bool(_wait(lambda: (_peer(h.call("state"), 1) or {}).get("avatar_look") == look, 3, 0.05)), f"look {look}: worn in the host's game")
            time.sleep(0.4)
            winshot.capture_png(win, str(qc.RUNS / "host" / f"look{i}.png"))
        c.call("teleport", pos=[base[0] - 3, base[1] + 0.3, base[2] - 3])

        # Coins
        for name in LEVELS:
            level(name)
            before = _world(h)["coins"]
            h.call("earn", amount=100)
            time.sleep(0.5)
            got = _world(h)["coins"] - before
            ok &= _check(near(got, 100 * LEVELS[name]["coin_multiplier"]), f"{name}: 100 coins earned give {got:.1f}")
        level("Normal")
        h.call("earn", amount=2_000_000)
        time.sleep(1)

        # Upgrades: every price on the list, and what a purchase takes.
        price = lambda: {u["id"]: u["coins"] for u in h.call("upgrades")["items"] if u.get("coins")}
        normal = price()
        for name in ("Easy", "Hard"):
            level(name)
            now, want = price(), LEVELS[name]["price_multiplier"]
            wrong = {k: (v, now.get(k)) for k, v in normal.items() if not near(now.get(k, 0), v * want)}
            ok &= _check(normal and not wrong, f"{name}: {len(normal)} upgrade prices x{want} {wrong or ''}")
            before = _world(h)["coins"]
            r = h.call("buy_upgrade")
            time.sleep(0.7)
            paid = before - _world(h)["coins"]
            ok &= _check(near(paid, normal[r["id"]] * want), f"{name}: {r['id']} costs {normal[r['id']]:.0f}, paid {paid:.1f}")
            level("Normal")
            normal = price()

        # Robots and sell points, bought with E.
        robots = sorted((r for r in _robots(h)[0].values() if not r["purchased"]), key=lambda r: _dist(r["pos"], base))
        bought = []
        for name, robot in zip(("Easy", "Hard", "Normal"), robots):
            level(name)
            before = _world(h)["coins"]
            res = h.call("robot_call", id=robot["id"], method="Interact")
            time.sleep(0.7)
            paid, asked = before - _world(h)["coins"], raw("robot_price_raw")
            bought.append(robot["id"])
            ok &= _check(res["purchased"] and near(paid, asked * LEVELS[name]["price_multiplier"]), f"{name}: a robot costs {asked:.0f}, paid {paid:.1f}")
        spots = [s for s in h.call("list2", kind="sellpoint")["items"] if not s["unlocked"] and not s["zone_locked"]]
        for name, spot in zip(("Easy", "Hard"), spots):
            level(name)
            before = _world(h)["coins"]
            h.call("use", kind="sellpoint", id=spot["id"])
            time.sleep(0.7)
            paid, asked = before - _world(h)["coins"], raw("sell_point_price_raw")
            ok &= _check(near(paid, asked * LEVELS[name]["price_multiplier"]), f"{name}: a sell point costs {asked:.0f}, paid {paid:.1f}")
        if not spots:
            _skip("the price of a sell point: none is on sale here")

        # Robots on their way: the speed they keep for the faster half of the time they move.
        def robot_speed() -> float:
            speeds, last = [], {}
            for _ in range(80):
                now, seen = time.perf_counter(), _robots(h)[0]
                for i in bought:
                    if i in last and now - last[i][0] > 0.02:
                        speeds.append((_dist(seen[i]["pos"], last[i][1]) / (now - last[i][0])))
                    last[i] = (now, seen[i]["pos"])
                time.sleep(0.08)
            moving = sorted(v for v in speeds if v > 0.2)
            return statistics.median(moving[len(moving) // 2:]) if len(moving) > 20 else 0

        pace = {}
        for name in LEVELS:
            level(name)
            time.sleep(0.5)
            pace[name] = robot_speed()
        for name in ("Easy", "Hard"):
            want = LEVELS[name]["robot_speed"]
            ok &= _check(near(pace[name], pace["Normal"] * want, 0.12),
                         f"{name}: robots {pace['Normal']:.2f} -> {pace[name]:.2f} m/s, x{pace[name] / (pace['Normal'] or 1):.2f} (set: x{want})")

        # Walking, with the whole stick: the way that's free the furthest.
        def walk(yaw) -> float:
            h.call("teleport", pos=base)
            h.call("look", yaw=yaw, pitch=0)
            time.sleep(0.8)
            Pad(h).hold(1100, left=(0, 1))
            top, end = 0, time.time() + 1.1
            while time.time() < end:
                top = max(top, h.call("state")["player"]["speed"])
                time.sleep(0.02)
            return top

        level("Normal")
        ways = {yaw: walk(yaw) for yaw in (0, 90, 180, 270)}
        yaw = max(ways, key=ways.get)
        speed = {name: 0 for name in LEVELS}
        for name in LEVELS:
            level(name)
            speed[name] = statistics.median(walk(yaw) for _ in range(3))
        for name in ("Easy", "Hard"):
            want = LEVELS[name]["player_speed"]
            ok &= _check(near(speed[name], speed["Normal"] * want, 0.03),
                         f"{name}: walking {speed['Normal']:.2f} -> {speed[name]:.2f} m/s, x{speed[name] / (speed['Normal'] or 1):.2f} (set: x{want})")

        # Tools: the game asks for the tool's damage while one is really used.
        level("Easy")
        h.call("teleport", pos=[base[0] + 4, base[1] + 0.3, base[2] - 0.2])
        h.call("look", yaw=93, pitch=45)
        _log(f"host takes tool 1: {h.call('equip', tool=1)}")
        time.sleep(1)
        calls = raw("tool_damage_calls")
        Pad(h).hold(2000, rt=1)
        time.sleep(2)
        ok &= _check(raw("tool_damage_calls") > calls, f"using a tool asks for its damage ({raw('tool_damage_calls') - calls} times, {raw('tool_damage_raw')} each)")

        ok &= _toughness(h, c, level)
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        all_off(h)
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
