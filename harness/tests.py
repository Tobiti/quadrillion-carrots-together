"""End-to-end tests: real game instances driven through the mod's control port."""
from __future__ import annotations

import contextlib
import itertools
import json
import shutil
import time
from concurrent.futures import ThreadPoolExecutor

import groups
import qc
import winshot
from pad import Pad

HOST_CTRL, CLIENT_CTRL = qc.CTRL, qc.CTRL + 1

# ---------------------------------------------------------------- one host and one client for every test
#
# With `qc.py suite` and `test all` the game is launched once as host and once as client, and every test starts from a fresh
# world: both go back to the main menu and start a new game (or the host starts one and the client joins it). Only those of
# qc.SAME_WORLD go on in the world of the one before. A player "leaving" is the client going back to the menu; a crash or a hung
# PC is the process frozen for longer than the 4 s timeout. Tests never kill the shared games. The few that need a game to start
# anew (a crash, or what is only done at the start) use restart_host. Another role, port or host in qcmp.ini needs no start:
# see as_started. Tests of what one player sees share one big game (one_game), those with three players three small ones.

import os  # noqa: E402

SHARED = False  # test_all sees to that
_S: dict = {}  # the running games: hp, cp, h and c for two, which of qc.SHARED they are, and where the players stood at the start of their world
_real_kill_all, _real_launch = qc.kill_all, qc.launch
SHARED_ENV = {"QCMP_TIMEOUT": "4"}
DEFAULT_TUNE = {"timeout": 4, "hold": 0, "field_settle": 120, "field_settle_big": 300, "sim_kbps": 0, "sim_delay_ms": 0,
                "sim_loss": 0, "join_pad_kb": 0, "save_slow_ms": 0, "bundles": True, "hold_reports": False, "carrots_unreadable": False,
                "skip_intro": True, "lang": "en"}
GAMEPLAY = ("coin_multiplier", "price_multiplier", "tool_damage", "creature_toughness", "player_speed", "robot_speed")  # the host's count for everyone
DEFAULT_TWEAKS = {**dict.fromkeys(GAMEPLAY, 1), "tweaks": 0, "max_players": 17, "boss_players": 17, "name_tags": 1, "chat": 1, "emotes": 1, "own_body": 1, "update_check": 1,
                  "friends_may_host": 0}


def _shared_kill_all() -> None:
    """Tests call qc.kill_all() at their start and end; in a shared run the games stay up."""


def _shared_launch(*a, **kw):
    raise RuntimeError("a test tried to launch another game copy in a shared run")


def _alive(proc) -> bool:
    return proc is not None and proc.poll() is None


def shared_games():
    """Launch the host and the client once (again only if one of them died). Returns (hp, cp, h, c)."""
    if _alive(_S.get("hp")) and _alive(_S.get("cp")):
        return _S["hp"], _S["cp"], _S["h"], _S["c"]
    if "hp" in _S and SHARED:
        _log("a shared game copy died: launching both again")
    _S.pop("start", None)
    _real_kill_all()
    time.sleep(1)
    for tag in ("host", "client"):
        shutil.rmtree(qc.RUNS / tag, ignore_errors=True)
    hp = _real_launch("host", HOST_CTRL, "host", extra_env=SHARED_ENV)
    time.sleep(2)
    cp = _real_launch("client", CLIENT_CTRL, "client", extra_env={**SHARED_ENV, "QCMP_JOIN": "0"})
    h, c = _at_menu(hp, "host"), _at_menu(cp, "client")
    _S.update(hp=hp, cp=cp, h=h, c=c)
    return hp, cp, h, c


def _at_menu(proc, tag: str):
    """The control of a game just launched, once it is at the main menu. Host and client side by side, so that a human (or a screenshot) sees both."""
    n = tag == "client"
    ctl = qc.Ctl(HOST_CTRL + n).connect(120)
    winshot.move_window(winshot.main_window(proc.pid), 980 * n, 40)
    ctl.wait_for(lambda s: s.get("scene") == "Menu", f"{tag} main menu", timeout=120)
    return ctl


def restart_host(role: str = "host", env: dict | None = None):
    """The host's game crashes, if it still runs, and starts again. Returns (hp, h)."""
    if _alive(_S.get("hp")):
        qc.kill(_S["hp"].pid)
        _S["hp"].wait(20)
    hp = _real_launch(role, HOST_CTRL, "host", extra_env={**SHARED_ENV, **(env or {})})
    _S.update(hp=hp, h=_at_menu(hp, "host"))
    return hp, _S["h"]


def one_game(role: str):
    """One big window at the main menu, its session as after starting the game with this role: for what the player sees of their own. Returns (p, h)."""
    if not _alive(_S.get("p")):
        _real_kill_all()
        time.sleep(1)
        shutil.rmtree(qc.RUNS / "one", ignore_errors=True)
        # The mouse is off the window before the game starts: later the game puts it back to the middle, and the line there is selected.
        winshot.user32.SetCursorPos(0, 10_000)
        p = _real_launch("steam", HOST_CTRL, "one", width=1280, height=720)
        _S.update(p=p, ctl=_at_menu(p, "one"))
    _clean(_S["ctl"], "one")
    as_started(_S["ctl"], role)
    return _S["p"], _S["ctl"]


# How the three are dressed when they start, for test_looks.
THREE = {"host": "1 0 3 0 0 0 0 0 0 0", "first": "2 1 0 0 0 0 0 0 0 0", "second": "5 0 0 0 0 0 0 0 0 0"}


def _launch_one_of_three(n: int) -> tuple:
    tag, look = list(THREE.items())[n]
    return tag, _real_launch("steam", HOST_CTRL + n, f"three-{tag}", width=480, height=270, extra_env={"QCMP_LOOK": look}), qc.Ctl(HOST_CTRL + n)


def restart_one_of_three(n: int) -> tuple:
    """This one's game crashes, if it still runs, and starts again with the saves it has. Returns (process, control)."""
    _, p, _ = _S["three"][n]
    if _alive(p):
        qc.kill(p.pid)
    p.wait(20)
    tag, p, ctl = _S["three"][n] = _launch_one_of_three(n)
    ctl.connect(120).wait_for(lambda s: s.get("scene") == "Menu", f"{tag} main menu", timeout=120)
    _tune(ctl, **DEFAULT_TUNE)
    _tune(ctl, auto_join=True, timeout=8)
    return p, ctl


def three_games() -> list:
    """Three small windows at the main menu: (tag, process, control) of each. Nobody hosts or joins on their own yet."""
    games = _S.get("three")
    if not games or not all(_alive(p) for _, p, _ in games):
        _real_kill_all()
        time.sleep(1)
        games = []
        for n, tag in enumerate(THREE):
            shutil.rmtree(qc.RUNS / f"three-{tag}", ignore_errors=True)
            games.append(_launch_one_of_three(n))
            time.sleep(2)
        for tag, _, ctl in games:
            ctl.connect(120).wait_for(lambda s: s.get("scene") == "Menu", f"{tag} main menu", timeout=120)
        _S["three"] = games
    _side_by_side(*(lambda ctl=ctl, tag=tag: _clean(ctl, tag) for tag, _, ctl in games))
    for _, _, ctl in games:
        _tune(ctl, auto_join=True, timeout=8)  # three games on one PC stutter
        as_started(ctl, "steam", qc.IP_PORT)
    return games


def _tune(ctl, **kw) -> dict:
    return ctl.call("tune", **kw)


def _not_busy(ctl, name: str, timeout: float = 90) -> dict:
    """Until the game takes New Game, Continue and the way to the menu: it ignores them while it goes from one to the other, which
    includes the intro and sitting down, and while the main menu looks for saves."""
    return ctl.wait_for(lambda s: not s["busy"], f"{name}, which goes from one world to another", timeout=timeout, interval=0.1)


def _reset(ctl) -> None:
    """What tests change in a running game is as it was at its start."""
    _tune(ctl, **DEFAULT_TUNE)
    ctl.call("tweaks", set=DEFAULT_TWEAKS)
    ctl.call("pad", on=False)  # real controllers on again


def _clean(ctl, name: str) -> None:
    """The same, at the main menu."""
    _reset(ctl)
    _to_menu(ctl, name)
    for _ in range(3):  # a test that failed there may have left our screen open
        if not _mp(ctl)["panel_open"]:
            break
        ctl.call("ui_show", id="")
        time.sleep(0.5)


def _to_menu(ctl, name: str) -> None:
    for attempt in range(9):
        if _not_busy(ctl, name).get("scene") == "Menu":
            time.sleep(0.3)  # the mod sees it too, and puts the saves back after a friend's world
            return
        ctl.call("to_menu")
        if not _wait(lambda: ctl.call("state").get("busy"), 5, 0.1):
            _log(f"{name}: to_menu {attempt + 1} did nothing, retrying")
    raise TimeoutError(f"{name} never got back to the main menu")


def as_started(ctl, role: str, port: int = 0, host: str = "127.0.0.1", **more) -> None:
    """The session that a game has after starting it with these in qcmp.ini, in one that runs."""
    ctl.call("mp_start", role=role, port=port or qc.PORT, host=host, **more)


def _joining(ctl) -> bool:
    """It has asked for the host's world and isn't there yet."""
    net = ctl.call("state").get("net") or {}
    return bool(net.get("connected")) and net.get("join", {}).get("status") in ("requested", "receiving", "loading")


def _shared_reset():
    """Both copies at the main menu as if just started, one hosting and the other its client, which doesn't join on its own: whatever
    the test before did with the session."""
    hp, cp, h, c = shared_games()
    _tune(c, auto_join=False)
    _wait(lambda: not _joining(c), 30)  # from the main menu it would still go into the host's world
    _side_by_side(lambda: _clean(h, "host"), lambda: _clean(c, "client"))
    for ctl, role in ((h, "host"), (c, "client")):
        s = ctl.call("state")
        if s["mp"]["steam_mode"] or s["mp"]["ip_session"] or s["mp"]["error"] or (s.get("net") or {}).get("role") != role:
            as_started(ctl, role)
    return hp, cp, h, c


def two_players():
    """Both copies at the main menu as most players have it (role = steam): nobody hosts or joins yet. By IP address they do on qc.IP_PORT."""
    hp, cp, h, c = _shared_reset()
    _tune(c, auto_join=True)
    for tag, ctl in (("host", h), ("client", c)):
        (qc.RUNS / tag / "saves" / "last-address.txt").unlink(missing_ok=True)
        as_started(ctl, "steam", qc.IP_PORT)
    return hp, cp, h, c


def _log(msg: str) -> None:
    print(f"[{time.strftime('%H:%M:%S')}] {msg}", flush=True)


SKIPPED: list[str] = []  # of the test that runs


def _skip(what: str) -> None:
    """There is nothing to test that with, or it was done in another way: the results say so instead of passing over it."""
    SKIPPED.append(what)
    _log(f"SKIPPED: {what}")


def _check(cond, msg: str) -> bool:
    _log(("ok: " if cond else "FAIL: ") + msg)
    return bool(cond)


def _wait(pred, timeout: float = 10.0, interval: float = 0.3):
    """Asks until the answer is a good one, and returns that; or the last one, when the time is over."""
    deadline = time.time() + timeout
    last = None
    while time.time() < deadline:
        last = pred()
        if last:
            return last
        time.sleep(interval)
    return last


def _dist(a, b) -> float:
    return sum((x - y) ** 2 for x, y in zip(a, b)) ** 0.5


def _peer(state: dict, pid: int) -> dict | None:
    for p in (state.get("net") or {}).get("peers", []):
        if p["id"] == pid:
            return p
    return None


def _see_each_other(h, c) -> None:
    c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
    h.wait_for(lambda s: (p := _peer(s, 1)) is not None and p["in_game"], "host sees client", 30)


def _stand(ctl, pos: list, yaw: float, pitch: float) -> None:
    ctl.call("teleport", pos=pos)
    ctl.call("look", yaw=yaw, pitch=pitch)


def _side_by_side(*steps) -> None:
    """Runs the same step for the host and the client (or more) side by side; what goes wrong in any is raised here."""
    with ThreadPoolExecutor(len(steps)) as pool:
        for step in [pool.submit(s) for s in steps]:
            step.result()


def _new_games(hp, cp, h, c) -> None:
    """A new game in both copies. It starts seated on a chair; E stands up (input is ignored until the intro finishes)."""
    _side_by_side(lambda: (_new_game(h, "host"), _stand_up("host", hp, h)), lambda: (_new_game(c, "client"), _stand_up("client", cp, c)))


def start_pair(fresh: bool = True):
    """Launch host + client, get both into gameplay. Returns (host_proc, client_proc, host_ctl, client_ctl).
    In a shared run: both copies back to the menu and into a new game each (the same fresh world)."""
    if SHARED:
        if start := _S.get("start"):
            hp, cp, h, c = shared_games()
            _log("in the world of the test before")
            for ctl, pos in zip((h, c), start):
                _reset(ctl)
                ctl.call("teleport", pos=[pos[0], pos[1] + 0.3, pos[2]])
            _tune(c, auto_join=False)
            time.sleep(1.5)  # the fall, and the others hear of it
            return hp, cp, h, c
        hp, cp, h, c = _shared_reset()
        _new_games(hp, cp, h, c)
        _S["start"] = [ctl.call("state")["player"]["pos"] for ctl in (h, c)]
        return hp, cp, h, c
    qc.kill_all()
    time.sleep(1)
    for tag in ("host", "client"):
        d = qc.RUNS / tag
        if fresh and d.exists():
            shutil.rmtree(d, ignore_errors=True)
    hp = qc.launch("host", HOST_CTRL, "host")
    time.sleep(2)
    cp = qc.launch("client", CLIENT_CTRL, "client", extra_env={"QCMP_JOIN": "0"})
    h, c = _at_menu(hp, "host"), _at_menu(cp, "client")
    _new_games(hp, cp, h, c)
    return hp, cp, h, c


def test_presence(keep: bool = False) -> bool:
    """Both players see each other's avatar at the right place after moving."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        h.wait_for(lambda s: (p := _peer(s, 1)) is not None and p["in_game"], "host sees client", 30)
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        _log("both connected and see each other in game")

        for mover, watcher, mover_id, label, off in ((h, c, 0, "host->client", (4.0, 2.0)),
                                                     (c, h, 1, "client->host", (-3.0, 4.0))):
            start = mover.call("state")["player"]["pos"]
            target = [start[0] + off[0], start[1] + 1.0, start[2] + off[1]]
            mover.call("teleport", pos=target)
            time.sleep(1.5)  # land + a few network ticks
            actual = mover.call("state")["player"]["pos"]
            _log(f"{label}: mover teleported {start} -> {actual}")
            if _dist(actual, start) < 1.0:
                _log(f"FAIL {label}: mover did not move (still seated?)")
                ok = False
            s = watcher.call("state")
            p = _peer(s, mover_id)
            d_net = _dist(p["pos"], actual)
            d_avatar = _dist(p.get("avatar_pos", [1e9] * 3), actual)
            _log(f"{label}: watcher sees pos={p['pos']} avatar={p.get('avatar_pos')} (net err {d_net:.3f}, avatar err {d_avatar:.3f})")
            if d_net > 0.5 or d_avatar > 0.5:
                _log(f"FAIL {label}: position not synced")
                ok = False

        # What they send comes several messages to a packet, or one by one.
        for on in (False, True):
            _tune(h, bundles=on)
            _tune(c, bundles=on)
            time.sleep(0.5)
            h.call("teleport", pos=[p + d for p, d in zip(h.call("state")["player"]["pos"], (2.0, 1.0, 0.0))])
            a = [ctl.call("state")["net"] for ctl in (h, c)]
            time.sleep(3)
            (hs, cs), at = [ctl.call("state") for ctl in (h, c)], h.call("state")["player"]["pos"]
            out, got = hs["net"]["bundles_out"] - a[0]["bundles_out"], cs["net"]["bundles_in"] - a[1]["bundles_in"]
            back = hs["net"]["bundles_in"] - a[0]["bundles_in"]
            off = _dist(_peer(cs, 0)["pos"], at)
            _log(f"bundles {'on' if on else 'off'}: {out} sent, {got} received, {back} from the client, the host is seen {off:.3f} m off")
            if (out > 0) != on or (got > 0) != on or (back > 0 and not on) or off > 0.5:
                _log("FAIL: bundles")
                ok = False

        for i, tag in enumerate(("host", "client")):
            out = qc.RUNS / tag / "presence.png"
            winshot.capture_png(winshot.main_window((hp, cp)[i].pid), str(out))
            _log(f"screenshot {out}")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return ok


def _world(ctl) -> dict:
    return ctl.call("state")["world"]


def _blasts(ctl) -> dict:
    """How many explosions this game told the others, showed for another player, and played in all (its own, theirs, and those of every game)."""
    e = ctl.call("entities", timeout_ms=15000)
    return {k: e[f"explosions_{k}"] for k in ("sent", "shown", "played")}


def _sold(ctl) -> int:
    """How many carrots of the first field (35) are sold in this game's world."""
    return sum(f["sold"] for f in _world(ctl)["fields"] if f["id"] == 35)


def _converge(h, c, key_fn, what: str, timeout: float = 5.0) -> bool:
    deadline = time.time() + timeout
    while time.time() < deadline:
        a, b = key_fn(_world(h)), key_fn(_world(c))
        if a == b:
            _log(f"ok: {what} converged: {a}")
            return True
        time.sleep(0.25)
    _log(f"FAIL: {what} differs: host={a} client={b}")
    return False


def test_economy(keep: bool = False) -> bool:
    """Shared wallet and shared field progress, driven through the game's own methods."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        h.wait_for(lambda s: (p := _peer(s, 1)) is not None and p["in_game"], "host sees client", 30)
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        coins = lambda w: w.get("coins")
        ok &= _converge(h, c, coins, "starting coins")
        h.call("earn", amount=25)
        ok &= _converge(h, c, coins, "coins after host earns 25")
        c.call("earn", amount=7.5)
        ok &= _converge(h, c, coins, "coins after client earns 7.5")
        r = c.call("spend", amount=10)
        _log(f"client spend 10 -> {r}")
        ok &= _converge(h, c, coins, "coins after client spends 10")
        expected = None
        hw = _world(h)
        if hw.get("coins") is not None:
            _log(f"wallet now {hw['coins']}")

        fields = hw["fields"]
        _log(f"fields: {[(f['id'], f['unlocked'], f['collected'], f['total']) for f in fields]}")
        target = next((f for f in fields if f["unlocked"]), fields[0] if fields else None)
        if target is None:
            _log("FAIL: no fields found")
            return False
        fid = target["id"]
        field = lambda w: next(((f["sold"], f["pulled"]) for f in w["fields"] if f["id"] == fid), None)
        ok &= _converge(h, c, field, f"field {fid} start")
        h.call("field_add", id=fid, amount=3)
        ok &= _converge(h, c, field, f"field {fid} after host collects 3")
        c.call("field_add", id=fid, amount=2)
        ok &= _converge(h, c, field, f"field {fid} after client collects 2")
        # Both at once: deltas must add up regardless of ordering.
        for _ in range(5):
            h.call("field_add", id=fid, amount=1)
            c.call("field_add", id=fid, amount=1)
            h.call("earn", amount=1)
            c.call("spend", amount=1)
        ok &= _converge(h, c, field, f"field {fid} after concurrent updates")
        ok &= _converge(h, c, coins, "coins after concurrent updates")
        # A copy whose wallet drifted (float rounding, a lost delta) is put right by the host's total.
        fixes = _world(c)["wallet_fixes"]
        c.call("wallet_poke", coins=_world(c)["coins"] + 1234)
        ok &= _converge(h, c, coins, "coins after the client's wallet drifted", timeout=8)
        ok &= _check(_world(c)["wallet_fixes"] > fixes, f"client took the host's total ({_world(c)['wallet_fixes'] - fixes} fixes)")
        _log(f"host world: { {k: v for k, v in _world(h).items() if k != 'fields'} }")
        _log(f"client world: { {k: v for k, v in _world(c).items() if k != 'fields'} }")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


NEAR = None  # set by the carrot test: compare in-ground carrots around the dig site


def _carrots(ctl) -> list:
    kw = {"near": NEAR, "radius": 25.0} if NEAR else {}
    r = ctl.call("carrots", timeout_ms=15000, **kw)
    return sorted((m["name"], m["collected"], m.get("in_ground_near"), m.get("in_ground_hash")) for m in r["managers"])


def _repaired(*ctls) -> dict:
    """What the carrot check has put right until now, in all these games together."""
    all_ = [ctl.call("carrots", timeout_ms=15000) for ctl in ctls]
    return {k[6:]: sum(r[k] for r in all_) for k in ("check_ghosts", "check_missing", "check_dug", "check_host_dug")}


def _carrots_converge(h, c, what: str, timeout: float = 10.0) -> bool:
    deadline = time.time() + timeout
    while time.time() < deadline:
        a, b = _carrots(h), _carrots(c)
        if a == b:
            _log(f"ok: carrots {what}: {[(n, col, ig) for n, col, ig, _ in a]}")
            return True
        time.sleep(0.5)
    _log(f"FAIL: carrots {what} differ: host={a} client={b}")
    return False


def _dug(ctl) -> int:
    return sum(m["collected"] for m in ctl.call("carrots")["managers"])


def _all_landed(*ctls) -> None:
    """Waits until no carrot flies any more."""
    time.sleep(1)  # a blast launches them one after the other
    _wait(lambda: not any(m["flying"] for ctl in ctls for m in ctl.call("carrots", timeout_ms=15000)["managers"]), 10)


def test_carrots(keep: bool = False) -> bool:
    """Carrots dug up in one world disappear from the other; pulled counters match."""
    import math
    global NEAR
    ok = True
    hp, cp, h, c = start_pair()
    try:
        h.wait_for(lambda s: (p := _peer(s, 1)) is not None and p["in_game"], "host sees client", 30)
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        NEAR = h.call("state")["player"]["pos"]
        ok &= _carrots_converge(h, c, "at start")
        before = _carrots(h)
        for who, ctl, ahead in (("host", h, 6.0), ("client", c, 7.0)):
            s = ctl.call("state")["player"]
            yaw = math.radians(s["yaw"])
            p = s["pos"]
            spot = [p[0] + math.sin(yaw) * ahead, p[1], p[2] + math.cos(yaw) * ahead]
            if who == "client":
                spot[2] += 3.0  # a patch next to the host's hole
            ctl.call("dig", pos=spot, radius=2.0)
            _log(f"{who} dug at {[round(v, 1) for v in spot]}")
            _log(f"  {who} now: {[(m['name'], m['collected']) for m in ctl.call('carrots')['managers']]}")
            _all_landed(h, c)  # before that they don't count as dug up
            ok &= _carrots_converge(h, c, f"after {who} digs")
        # A blast that every game plays for itself, as those of the boss's carrots: a little apart, each digs up some the other
        # doesn't. They are told: nothing for the carrot check to do.
        yaw = math.radians(h.call("state")["player"]["yaw"])
        spots = iter([(yaw + turn, ahead, up) for ahead in (6, 10, 14) for turn in (0.8, -0.8, 1.6, -1.6, 2.4, -2.4) for up in (0, -2, 2)])
        was = _repaired(h, c)
        for what, ctls in (("the host alone", (h,)), ("the client alone", (c,)), ("both, a metre apart", (h, c))):
            for turn, ahead, up in spots:  # not everywhere do carrots grow
                for d, ctl in enumerate(ctls, ahead):
                    ctl.call("dig", pos=[NEAR[0] + math.sin(turn) * d, NEAR[1] + up, NEAR[2] + math.cos(turn) * d], radius=2.0, replay=True)
                x, y = _carrots(h), _carrots(c)
                if x != y:
                    break
            _log(f"a blast of its own for {what}: {sum(m[1] for m in x)} and {sum(m[1] for m in y)} dug up")
            ok &= _check(x != y, "other ones in each game at first")
            ok &= _carrots_converge(h, c, "a moment later", timeout=5)
        ok &= _check(_repaired(h, c) == was, f"and the carrot check did nothing: {was}, {_repaired(h, c)}")
        after = _carrots(h)
        dug = sum(a[1] for a in after) - sum(b[1] for b in before)
        _log(f"carrots dug in total: {dug}")
        if dug <= 0:
            _log("FAIL: nothing was dug (test spot had no carrots?)")
            ok = False
        hw, cw = _world(h), _world(c)
        f35 = lambda w: next((f["pulled"] for f in w["fields"] if f["id"] == 35), None)
        _log(f"field 35 pulled: host={f35(hw)} client={f35(cw)}")
        ok &= f35(hw) == f35(cw)
        for i, tag in enumerate(("host", "client")):
            out = qc.RUNS / tag / "carrots.png"
            winshot.capture_png(winshot.main_window((hp, cp)[i].pid), str(out))
        r = c.call("carrots")
        _log(f"client removed_remotely={r['removed_remotely']} not_found={r['not_found']}")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_tool(keep: bool = False) -> bool:
    """Each player uses the starting tool on carrots, the host with the real mouse, the client by controller; both worlds must agree."""
    global NEAR
    ok = True
    hp, cp, h, c = start_pair()
    try:
        h.wait_for(lambda s: (p := _peer(s, 1)) is not None and p["in_game"], "host sees client", 30)
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        NEAR = h.call("state")["player"]["pos"]
        ok &= _carrots_converge(h, c, "at start")
        # Walk each player up to a different part of the carrot ring around the starting yard.
        import math
        centre = h.call("state")["player"]["pos"]
        for ctl, yaw in ((h, 93.0), (c, 0.0)):
            d = 4.0
            ctl.call("teleport", pos=[centre[0] + math.sin(math.radians(yaw)) * d, centre[1] + 0.3,
                                      centre[2] + math.cos(math.radians(yaw)) * d])
            ctl.call("look", yaw=yaw, pitch=45.0)
        time.sleep(1.5)
        for who, proc, ctl in (("host", hp, h), ("client", cp, c)):
            time.sleep(0.3)
            before = _dug(ctl)
            inv_before = _world(ctl).get("carrots")
            # The starting hand pulls one carrot slowly; keep going in bursts until one comes out.
            if ctl is c:
                Pad(c).dig(lambda: _dug(c) > before)
                time.sleep(1.5)
            else:
                for burst in range(6):
                    winshot.mash(winshot.main_window(proc.pid), 30) if burst % 2 == 0 else winshot.hold_mouse(winshot.main_window(proc.pid), 3.0)
                    time.sleep(1.5)
                    if _dug(ctl) > before:
                        break
                _log(f"{who}: {burst + 1} mouse bursts (last: {'clicks' if burst % 2 == 0 else 'hold'})")
            after, inv_after = _dug(ctl), _world(ctl).get("carrots")
            _log(f"{who} pulled with the tool: dug {after - before}, inventory carrots {inv_before} -> {inv_after}")
            winshot.capture_png(winshot.main_window(proc.pid), str(qc.RUNS / who / "tool.png"))
            if after == before:
                _log(f"FAIL: {who}'s tool pulled nothing")
                ok = False
            ok &= _carrots_converge(h, c, f"after {who} used the tool")
        hw, cw = _world(h), _world(c)
        _log(f"inventories (personal): host={hw.get('carrots')} client={cw.get('carrots')}; wallet host={hw.get('coins')} client={cw.get('coins')}")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _stand_up(name, proc, ctl) -> None:
    """Since December 2026 a new game shows the world, then plays an intro (its own scene) that ignores input and ends with the
    player back on the chair. A continued or joined world has none."""
    _not_busy(ctl, name)
    for attempt in range(20):
        if not ctl.call("state")["player"]["sitting"]:
            break
        ctl.call("stand")  # without the real key, so the PC stays free
        time.sleep(1.5)  # not seated from now on, but still on the way off the chair
    _log(f"{name}: {'STILL SEATED' if ctl.call('state')['player']['sitting'] else 'standing'}")


def _in_gameplay(s) -> bool:
    return s.get("player") is not None and s.get("scene") not in ("Bootstrap", "Menu")


def _joined(s) -> bool:
    """In the world of the host."""
    return _in_gameplay(s) and (s.get("net") or {}).get("join", {}).get("status") == "joined"


def _open_gates(h, n: int = 6) -> None:
    """The host opens the gates nearest to it: robots work, and can be put down, only in fields that are open."""
    h.call("add_key", amount=30)
    me = h.call("state")["player"]["pos"]
    for g in sorted(h.call("list", kind="gate")["items"], key=lambda g: _dist(g["pos"], me))[:n]:
        h.call("interact", kind="gate", id=g["id"])
        time.sleep(0.2)


def _open_gate(ctl, gates: list) -> dict | None:
    """The player opens the first of these gates that opens, and it is returned. Many lie between two zones that are both closed, and
    one only opens from the side of a zone that is open."""
    for gate in gates:
        for x, z in ((0, 0), (4, 0), (-4, 0), (0, 4), (0, -4)):
            if x or z:
                ctl.call("teleport", pos=[gate["pos"][0] + x, gate["pos"][1] + 1, gate["pos"][2] + z])
                time.sleep(0.5)
            ctl.call("interact", kind="gate", id=gate["id"])
            if next(g for g in ctl.call("list", kind="gate")["items"] if g["id"] == gate["id"])["unlocked"]:
                _log(f"gate {gate['id']} opened from {x}, {z}")
                return gate
    return None


def _new_game(ctl, name: str) -> None:
    """Press New Game, until the load starts."""
    for attempt in range(6):
        _not_busy(ctl, name)
        # new_game skips the "overwrite save?" popup that appears when a world save exists; older builds lack it.
        r = ctl.call("new_game")
        if not r.get("ok") and "unknown cmd" in str(r.get("error", "")):
            ctl.call("call", **{"class": "QuadrillionCarrots.UI.MenuScreen", "method": "OnNewGameButton"})
        try:
            ctl.wait_for(lambda s: s.get("scene") != "Menu", f"{name} leaving the menu", timeout=20, interval=0.1)
            break
        except Exception:  # noqa: BLE001
            _log(f"{name}: New Game press {attempt + 1} ignored, retrying")
    ctl.wait_for(_in_gameplay, f"{name} in gameplay", timeout=180)
    _log(f"{name}: in game")


def test_join(keep: bool = False) -> bool:
    """A client that starts later loads the host's world (with progress already made) and stays in sync, also when the
    host's game saves by itself just before and just after the save made for the client."""
    global NEAR
    ok = True
    qc.kill_all()
    time.sleep(1)
    if not SHARED:
        for tag in ("host", "client"):
            shutil.rmtree(qc.RUNS / tag, ignore_errors=True)
    cp = None
    try:
        hp, h = _start_host(fresh=True)

        # Progress the client must see when it joins.
        NEAR = h.call("state")["player"]["pos"]
        h.call("earn", amount=50)
        h.call("field_add", id=35, amount=4)
        h.call("dig", pos=[NEAR[0], NEAR[1], NEAR[2] + 6.0], radius=2.5)
        _all_landed(h)
        hw = _world(h)
        _log(f"host progress before join: coins={hw['coins']} carrots={_carrots(h)}")

        cp, c = _begin_client()
        # Something happens on the host while the world is in flight: it must not be lost or doubled.
        c.wait_for(lambda s: (s.get("net") or {}).get("join", {}).get("status") in ("receiving", "loading", "joined"),
                   "client receiving the world", timeout=180)
        h.call("earn", amount=5)
        h.call("field_add", id=35, amount=1)
        _log("host earned 5 and sold 1 during the join")
        s = c.wait_for(_joined,
                       "client joined", timeout=180)
        _log(f"client joined: {s['net']['join']} pos={s['player']['pos']}")
        f35 = lambda w: next(((f["sold"], f["pulled"]) for f in w["fields"] if f["id"] == 35), None)
        ok &= _converge(h, c, lambda w: w.get("coins"), "coins after join", timeout=10)
        ok &= _converge(h, c, f35, "field 35 after join", timeout=10)
        ok &= _carrots_converge(h, c, "after join")
        if _world(c).get("coins") != 55 and _world(h).get("coins") != 55:
            _log(f"note: coins are {_world(h).get('coins')} (expected start + 55)")

        # Still in sync afterwards.
        _stand_up("client", cp, c)
        c.call("earn", amount=3)
        ok &= _converge(h, c, lambda w: w.get("coins"), "coins after client earns 3")
        c.call("dig", pos=[NEAR[0] + 3.0, NEAR[1], NEAR[2] + 6.0], radius=2.0)
        _all_landed(h, c)
        ok &= _carrots_converge(h, c, "after client digs")
        for i, (tag, proc) in enumerate((("host", hp), ("client", cp))):
            winshot.capture_png(winshot.main_window(proc.pid), str(qc.RUNS / tag / "join.png"))

        # Again, while an autosave is being written: the client must not get that one, what is sold after it is missing there.
        # And when the client's own is being written, the next one waits already: it must not get that either, what is sold
        # in between is in there and also comes as an event.
        _tune(c, auto_join=False)
        _to_menu(c, "client")
        sold = f35(_world(h))[0]
        _tune(h, save_slow_ms=3000)
        h.call("save")
        c.call("join")
        h.call("field_add", id=35, amount=1)
        c.wait_for(lambda s: s["net"]["join"]["status"] == "receiving", "the save made for the client", timeout=30, interval=0.1)
        h.call("save")
        h.call("field_add", id=35, amount=2)
        time.sleep(0.5)  # the client's is on its slow way to the disk, the next one goes fast
        _tune(h, save_slow_ms=0)
        c.wait_for(_joined, "client joined again", timeout=180)
        ok &= _check(f35(_world(h))[0] == sold + 3, f"field 35 on the host: {sold} and 3 more")
        ok &= _converge(h, c, f35, "field 35 after a join between two autosaves", timeout=10)
        _tune(c, auto_join=True)
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _objects(ctl) -> dict:
    return ctl.call("world_objects", timeout_ms=15000)


def _world_table(ctl) -> dict:
    """What is open, taken or lit in the world, without the state each player has for themselves."""
    return {k: sorted(v, key=str) if isinstance(v, list) else v for k, v in _objects(ctl).items() if k not in ("ok", "tools_unlocked", "loose_keys", "world_events_applied")}


def _objects_converge(h, c, key, what: str, timeout: float = 8.0) -> bool:
    deadline = time.time() + timeout
    while time.time() < deadline:
        a, b = _objects(h)[key], _objects(c)[key]
        if a == b:
            _log(f"ok: {what}: {a}")
            return True
        time.sleep(0.5)
    _log(f"FAIL: {what} differs: host={a} client={b}")
    return False


def test_world(keep: bool = False) -> bool:
    """Gates, chests and upgrades done by one player show up for the other."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        me = h.call("state")["player"]["pos"]
        gates = sorted(h.call("list", kind="gate")["items"], key=lambda g: _dist(g["pos"], me))
        gate = gates[0]
        _log(f"host opens gate {gate['id']} at {gate['pos']} with a key")
        h.call("add_key", amount=1)
        r = h.call("interact", kind="gate", id=gate["id"])
        _log(f"  interact -> {r}")
        time.sleep(1)
        ok &= _objects_converge(h, c, "gates_unlocked", "unlocked gates")
        if gate["id"] not in _objects(c)["gates_unlocked"]:
            _log("FAIL: the gate didn't unlock")
            ok = False

        chests = sorted(c.call("list", kind="chest")["items"], key=lambda g: _dist(g["pos"], me))
        chest = chests[0]
        coins0 = _world(c)["coins"]
        _log(f"client opens chest {chest['id']}")
        c.call("interact", kind="chest", id=chest["id"])
        time.sleep(3)  # long enough for the host's total, which takes back what the host never heard of
        ok &= _objects_converge(h, c, "chests_open", "open chests")
        ok &= _converge(h, c, lambda w: w.get("coins"), "coins after the chest", timeout=10)
        paid = _world(c)["coins"] - coins0
        _log(f"chest paid {paid} coins")
        if paid <= 0:
            _log("FAIL: the client's chest paid nothing into the shared wallet")
            ok = False

        for who, ctl, uid in (("client", c, "PlayerUpgrades/SprintUpgrade"), ("host", h, "PlayerUpgrades/JumpUpgrade"),
                              ("host", h, "PlayerUpgrades/SprintUpgrade")):
            r = ctl.call("upgrade", id=uid)
            _log(f"{who} buys {uid} -> {r}")
        ok &= _objects_converge(h, c, "upgrades", "upgrade levels")
        _log(f"world: {_objects(c)}")
        winshot.capture_png(winshot.main_window(cp.pid), str(qc.RUNS / "client" / "world.png"))
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _run_on(games: str) -> None:
    """The next tests take turns with these games (qc.SHARED: "two", "one" or "three"), which the first of them starts. "": each has its own."""
    global SHARED
    if _S.get("games", "") == games:
        return
    _real_kill_all()
    _S.clear()
    _S["games"], SHARED = games, bool(games)
    qc.kill_all, qc.launch = (_shared_kill_all, _shared_launch) if SHARED else (_real_kill_all, _real_launch)


def _mod_errors(read: dict) -> list[str]:
    """What the mod wrote down as an error in any game since the last time. A part that breaks switches itself off, and a test of another one
    wouldn't notice. Some tests make errors on purpose, so this is only told."""
    res = []
    for log in qc.RUNS.glob("*/qcmp-*.log"):
        if (size := log.stat().st_size) > read.get(log, 0):
            with open(log, "rb") as f:
                f.seek(read.get(log, 0))
                res += [f"{log.parent.name}: {x[:230]}" for x in f.read(size - read.get(log, 0)).decode("utf-8", "replace").splitlines() if "[ERR ]" in x]
            read[log] = size
    return res


def test_all(keep: bool = False, names: list[str] | None = None, more=()) -> bool:
    """Every test in one go, and then those from more, which may be shared out between two groups while they run (groups.Rest). Those
    of qc.SHARED take turns with the same games. A test that found nothing at all to test returns None: that is no pass. What one left out
    (_skip) stands behind its result."""
    os.environ["QC_SHARED"] = "1"  # qc.say_heard
    results, before, read = {}, "", {}
    _mod_errors(read)  # those of earlier runs
    try:
        for name in itertools.chain(qc.GAME_TESTS + qc.OFFLINE_TESTS if names is None else names, more):
            _run_on(next((games for games, tests in qc.SHARED.items() if name in tests), ""))
            if not {name, before} <= set(qc.SAME_WORLD):
                _S.pop("start", None)
            before = name
            _log(f"===== {name}")
            SKIPPED.clear()
            t0 = time.time()
            try:
                if name in qc.SHARED["two"]:
                    shared_games()  # before this test takes the hands: the other group needs them for a moment to start its own
                with groups.HANDS if name in qc.ONLY_ONE else contextlib.nullcontext():
                    passed = globals()["test_" + name](keep=False)
            except Exception as e:  # noqa: BLE001
                _log(f"FAIL: {name} raised {e!r}")
                passed = False
            results[name] = "SKIP" if passed is None else "PASS" if passed else "FAIL"
            if not passed:
                _S.pop("start", None)
            for line in _mod_errors(read):
                _log(f"MOD ERROR {line}")
            _log(f"RESULT {name} {results[name]} {time.time() - t0:.0f}s" + (f" (skipped: {'; '.join(SKIPPED)})" if SKIPPED else ""))
    finally:
        if not keep:
            _real_kill_all()
    _log("SUMMARY: " + ", ".join(f"{k}={v}" for k, v in results.items()))
    return "FAIL" not in results.values()


def test_popup(keep: bool = False) -> bool:
    """New Game over an existing world save: the "overwrite?" popup must not block the harness."""
    if SHARED:
        # The shared host has saved worlds by now: back to the menu and New Game over it.
        hp, cp, h, c = _shared_reset()
        has = (qc.RUNS / "host" / "saves" / "Game" / "World.bin").exists()
        try:
            _new_game(h, "host")
            _log(f"PASS: got past the main menu with an existing save ({has})")
            return has
        except Exception as e:  # noqa: BLE001
            _log(f"FAIL: {e}")
            winshot.capture_png(winshot.main_window(hp.pid), str(qc.RUNS / "host" / "popup.png"))
            return False
    tag = "popup"
    run = qc.RUNS / tag
    shutil.rmtree(run, ignore_errors=True)
    seed = next((p for p in (qc.RUNS / "host" / "saves", qc.MAIN_ROOT / "runs" / "host" / "saves")
                 if (p / "Game" / "World.bin").exists()), None)
    if seed is None:
        _log("no World.bin to seed from: run another test first (e.g. test presence)")
        return False
    shutil.copytree(seed, run / "saves")
    _log(f"seeded {run / 'saves'} from {seed}")
    qc.kill_all()
    time.sleep(1)
    ok = True
    p = qc.launch("host", HOST_CTRL, tag)
    try:
        h = qc.Ctl(HOST_CTRL).connect(120)
        h.wait_for(lambda s: s.get("scene") == "Menu", "main menu", timeout=120)
        _new_game(h, tag)
        _log("PASS: got past the main menu with an existing save")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        winshot.capture_png(winshot.main_window(p.pid), str(run / "popup.png"))
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    return ok


def _mp(ctl) -> dict:
    return ctl.call("state").get("mp") or {}


def _save(ctl, world) -> None:
    """The game saves, and has written the file (World.bin)."""
    before = world.stat().st_mtime_ns if world.exists() else 0
    ctl.call("save")
    if not _wait(lambda: world.exists() and world.stat().st_mtime_ns != before, 20):
        raise RuntimeError(f"{world} wasn't saved")
    time.sleep(1)


def _files(folder) -> dict:
    """What is in a folder: the names, and the bytes in them."""
    return {p.name: p.read_bytes() for p in folder.iterdir()} if folder.is_dir() else {}


def first_click(proc) -> None:
    """Unity swallows the first click on a window after its game was started: where there is nothing to press."""
    win = winshot.main_window(proc.pid)
    winshot.focus(win)
    winshot.click(win, 480, 470)


def _real_click(proc, ctl, label: str) -> None:
    """Click a Multiplayer panel button with the real mouse (exercises the uGUI path, not just the action)."""
    r = ctl.call("mp_button", label=label)
    for _ in range(8):  # it may have just opened the screen: until the button is there and stays in its place
        time.sleep(0.5)
        before, r = r, ctl.call("mp_button", label=label)
        if r.get("ok") and before.get("ok") and abs(r["y"] - before["y"]) < 1:
            break
    if not r.get("ok"):
        raise RuntimeError(f"no '{label}' button: {r}")
    hwnd = winshot.main_window(proc.pid)
    _log(f"clicking '{label}' at {r['x']:.0f},{r['y']:.0f} of client {winshot.client_size(hwnd)}")
    winshot.focus(hwnd)
    # Hover first, like a person would: the menus only switch to mouse mode once the pointer moves.
    import ctypes
    from ctypes import wintypes
    for dx in (-30, -15, 0):
        pt = wintypes.POINT(int(r["x"]) + dx, int(r["y"]))
        ctypes.windll.user32.ClientToScreen(hwnd, ctypes.byref(pt))
        ctypes.windll.user32.SetCursorPos(pt.x, pt.y)
        time.sleep(0.15)
    winshot.click(hwnd, int(r["x"]), int(r["y"]))


def _click_or_press(proc, ctl, label: str, phase: str, check) -> dict:
    """Real click; if it didn't land, press through the control port so the rest of the test still runs."""
    _real_click(proc, ctl, label)
    try:
        s = ctl.wait_for(lambda s: (s.get("mp") or {}).get("phase") == phase, f"'{label}' by mouse", timeout=8)
        check(True, f"real mouse click on '{label}' works")
        return s
    except TimeoutError:
        check(False, f"real mouse click on '{label}' works")
        ctl.call("mp_press", label=label)
        return ctl.wait_for(lambda s: (s.get("mp") or {}).get("phase") == phase, f"'{label}' pressed", timeout=30)


def test_steam(keep: bool = False) -> bool:
    """One copy in Steam mode: the Multiplayer panel shows on the main and pause menus, hosting creates a Steam
    lobby (with our lobby data and the relay network up), a new one when that one is lost, invites open, and stopping cleans up.
    A second copy can't join: it's the same Steam account, so the real join needs a friend."""
    tag = "steam"
    run = qc.RUNS / tag
    shutil.rmtree(run, ignore_errors=True)
    qc.kill_all()
    time.sleep(1)
    ok = True

    def check(cond: bool, what: str) -> None:
        nonlocal ok
        _log(("PASS: " if cond else "FAIL: ") + what)
        ok &= bool(cond)

    p = qc.launch("steam", HOST_CTRL, tag)
    try:
        h = qc.Ctl(HOST_CTRL).connect(120)
        win = winshot.main_window(p.pid)
        winshot.move_window(win, 0, 40)
        h.wait_for(lambda s: s.get("scene") == "Menu", "main menu", timeout=120)
        s = h.wait_for(lambda s: (s.get("mp") or {}).get("steam_ready") and (s.get("mp") or {}).get("panel_visible"),
                       "Steam ready and panel shown", timeout=60)
        mp = s["mp"]
        _log(f"menu panel: {mp['panel_status']!r} buttons={mp['panel_buttons']} steam_id={mp['my_steam_id']}")
        check("Host a game" in mp["panel_buttons"], "panel offers Host a game on the main menu")
        time.sleep(1)
        winshot.capture_png(win, str(run / "menu.png"))
        first_click(p)
        time.sleep(1)

        # 1.0.11: "Host a game" asks how: on Steam or by IP address.
        _real_click(p, h, "Host a game")
        try:
            h.wait_for(lambda s: "Host on Steam (invite friends)" in (s.get("mp") or {}).get("panel_buttons", []), "host choice", timeout=8)
        except TimeoutError:
            h.call("mp_press", label="Host a game")
        s = _click_or_press(p, h, "Host on Steam (invite friends)", "Hosting", check)
        mp = s["mp"]
        _log(f"hosting: lobby={mp['lobby']} members={mp.get('lobby_members')} relay={mp['relay_status']} "
             f"callbacks={mp['steam_callbacks']}")
        data = mp.get("lobby_data") or {}
        check(mp["lobby"] != "0" and mp.get("lobby_in") and data.get("qcmp") == "1" and data.get("host_id") == mp["my_steam_id"], f"Steam lobby created with its data: {sorted(data)}")
        check(mp.get("lobby_members") == 1, "we are the only lobby member")
        check(mp["steam_callbacks"] > 0, "our dispatch hook sees Steam callbacks")
        check("Invite friends" in mp["panel_buttons"] and "Stop hosting" in mp["panel_buttons"], "panel switches to Invite / Stop")
        check(s["net"]["role"] == "host", "net is hosting")
        relay = h.wait_for(lambda s: (s.get("mp") or {}).get("relay_status") == 100, "relay network", timeout=30)
        check(relay["mp"]["relay_status"] == 100, "Steam relay network available")
        time.sleep(1)
        winshot.capture_png(win, str(run / "hosting.png"))

        _new_game(h, tag)
        _stand_up(tag, p, h)
        time.sleep(2)
        winshot.key(win, 0x1B, hold=0.1)  # Escape: pause menu
        s = h.wait_for(lambda s: (s.get("mp") or {}).get("panel_visible"), "panel on the pause menu", timeout=15)
        check("Invite friends" in s["mp"]["panel_buttons"], "pause menu shows the panel while hosting")
        time.sleep(1)
        winshot.capture_png(win, str(run / "pause.png"))

        # Steam has the host out of its lobby and doesn't say so, as it can be after its connection broke. Nobody else was in it, so it is
        # gone: the real Steam refuses to let the host in again, and there has to be a new one, in which a friend would find the same.
        first = s["mp"]
        h.call("mp_lose_lobby")
        s = h.wait_for(lambda s: not s["mp"]["lobby_in"] and "Invite friends" not in s["mp"]["panel_buttons"], "the loss of the lobby noticed", timeout=25)
        check("Steam can't be reached" in s["mp"]["panel_status"] and not s["mp"]["error"], "only the Multiplayer screen says so")
        s = h.wait_for(lambda s: s["mp"]["lobby_in"] and "Invite friends" in s["mp"]["panel_buttons"], "another lobby", timeout=70)
        check(s["mp"]["lobby"] != first["lobby"] and s["mp"]["lobby_data"] == data and s["mp"]["lobby_members"] == 1, "a new lobby with the same data, and we are in it")
        check(s["mp"]["phase"] == "Hosting" and s["net"]["role"] == "host" and "Stop hosting" in s["mp"]["panel_buttons"], "hosting went on all the time")
        h.call("mp_press", label="Invite friends")  # opens the Steam overlay (only visible when launched by Steam)

        s = _click_or_press(p, h, "Stop hosting", "Idle", check)
        check(s["mp"]["lobby"] == "0" and "net" not in s, "stop hosting leaves the lobby and closes the session")
        winshot.key(win, 0x1B, hold=0.1)
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        try:
            winshot.capture_png(winshot.main_window(p.pid), str(run / "fail.png"))
        except Exception:  # noqa: BLE001
            pass
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    return ok


def test_ipjoin(keep: bool = False) -> bool:
    """1.0.11: in the normal (Steam) setup, "Host a game" offers hosting by IP address, and a friend joins by typing
    the host's address in the panel's box (real clicks and keys). They play together, and the friend hears it when
    the host stops. Works without Steam too."""
    ok = True

    def check(cond: bool, what: str) -> None:
        nonlocal ok
        _log(("ok: " if cond else "FAIL: ") + what)
        ok &= bool(cond)

    def mp(ctl) -> dict:
        return ctl.call("mp_state").get("mp", {})

    def click(proc, ctl, label):
        try:
            _real_click(proc, ctl, label)
            return True
        except Exception as e:  # noqa: BLE001
            _skip(f"a real click on '{label}': {e}")
            ctl.call("mp_press", label=label)
            return False

    try:
        hp, cp, h, c = two_players()
        for ctl, proc, tag in ((h, hp, "host"), (c, cp, "client")):
            ctl.wait_for(lambda s: s.get("scene") == "Menu" and (s.get("mp") or {}).get("panel_visible"), f"{tag} menu panel", timeout=120)
            first_click(proc)
            time.sleep(1)

        # Host: Host a game -> Host by IP address.
        click(hp, h, "Host a game")
        h.wait_for(lambda s: "Host by IP address" in (s.get("mp") or {}).get("panel_buttons", []), "host choice offers IP", timeout=8)
        m = mp(h)
        _log(f"host choice: {m['panel_buttons']} / {m['panel_status']!r}")
        click(hp, h, "Host by IP address")
        h.wait_for(lambda s: (s.get("mp") or {}).get("phase") == "Hosting", "hosting by IP", timeout=10)
        s = h.wait_for(lambda s: "Stop hosting" in (s.get("mp") or {}).get("panel_buttons", []), "panel shows the hosting", timeout=10)
        time.sleep(0.5)
        m = mp(h)
        _log(f"hosting: {m['panel_status']!r} buttons {m['panel_buttons']}")
        check(m.get("ip_session") and m.get("lobby") == "0", "hosting over UDP, no Steam lobby")
        check(f"port {qc.IP_PORT}" in m["panel_status"] and "type:" in m["panel_status"], "the panel shows the port and this PC's addresses")
        winshot.capture_png(winshot.main_window(hp.pid), str(qc.RUNS / "host" / "hosting.png"))
        _new_game(h, "host")
        _stand_up("host", hp, h)
        h.call("earn", amount=321)

        # Client: Join by IP address -> click the box -> type 127.0.0.1 -> Enter.
        click(cp, c, "Join by IP address")
        c.wait_for(lambda s: any(b.startswith("IP:") for b in (s.get("mp") or {}).get("panel_buttons", [])), "address box", timeout=8)
        box = next(b for b in mp(c)["panel_buttons"] if b.startswith("IP:"))
        real = click(cp, c, box)
        cw = winshot.main_window(cp.pid)
        typed_real = False
        if real and _wait_for_field(c):
            winshot.type_text(cw, "127.0.0.1")
            time.sleep(0.5)
            draft = c.call("chat_state")["chat"]["draft"]
            _log(f"typed with the keyboard: {draft!r}")
            typed_real = draft == "127.0.0.1"
            check(typed_real, "typing in the address box with the real keyboard")
            winshot.capture_png(cw, str(qc.RUNS / "client" / "typing.png"))
            winshot.key(cw, 0x0D)
        else:
            _skip("typing the address with the real keyboard")
        if not typed_real:
            c.call("mp_type_address", text="127.0.0.1", enter=True)
        s = c.wait_for(lambda s: (s.get("mp") or {}).get("phase") == "Client", "client connecting by IP", timeout=10)
        check(s["mp"].get("last_address") == "127.0.0.1", "the address is remembered for next time")
        s = c.wait_for(lambda s: (s.get("net") or {}).get("connected") and (s.get("net") or {}).get("join", {}).get("status") == "joined"
                       and _in_gameplay(s), "client joined the host's world by IP", timeout=120)
        check(True, "the client joined by IP and loaded the host's world")
        check(bool(_wait(lambda: abs(_world(h)["coins"] - _world(c)["coins"]) < 0.5, 20)), "wallet in sync")
        check(bool(_wait(lambda: (p := _peer(h.call("state"), 1)) and p["in_game"], 20)), "the host sees the client in its world")
        time.sleep(1)
        winshot.capture_png(winshot.main_window(hp.pid), str(qc.RUNS / "host" / "together.png"))

        # The client goes to the main menu: it leaves and stays there, and can join again.
        _to_menu(c, "client")
        c.wait_for(lambda s: (s.get("mp") or {}).get("phase") == "Idle", "client left by going to the menu", timeout=10)
        time.sleep(8)
        s = c.call("state")
        check(s["scene"] == "Menu" and s["mp"]["phase"] == "Idle", "the client stays at the main menu, out of the game")
        check(bool(_wait(lambda: _peer(h.call("state"), 1) is None, 10)), "the host sees the client leave")
        c.call("mp_join_ip", address="127.0.0.1")
        c.wait_for(_joined, "client joined again", timeout=120)

        # The host stops hosting: the client hears it and keeps playing alone.
        h.call("mp_leave")
        s = c.wait_for(lambda s: (s.get("mp") or {}).get("phase") == "Idle", "client sees the host stop", timeout=15)
        _log(f"client after the host stopped: {s['mp']['error']!r}")
        check("stopped hosting" in s["mp"]["error"], "the client is told the host stopped hosting")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _wait_for_field(ctl, timeout: float = 4) -> bool:
    return bool(_wait(lambda: ctl.call("chat_state")["chat"]["input_off"], timeout))


from tests_movers import *  # noqa: E402,F401,F403  robots, drones, creatures, boxes, flying carrots
from tests_shots import *  # noqa: E402,F401,F403  the other player's grenades in the air
from tests_toolfx import *  # noqa: E402,F401,F403  how the other players' tools sound and look
from tests_throws import *  # noqa: E402,F401,F403  their boomerangs, and the planes of their air strikes
from tests_lang import *  # noqa: E402,F401,F403  the mod in every language
from tests_expansion import *  # noqa: E402,F401,F403  the December 2026 expansion, the boss
from tests_interactables import *  # noqa: E402,F401,F403  doors, coin piles, sell points, teleports, great gates, safes




# ---------------------------------------------------------------- per-player inventories

def _inv(ctl) -> dict:
    # Right after a scene load the inventory can be missing for a frame or two: ask again.
    for _ in range(20):
        inv = ctl.call("inventory")["inventory"]
        if "carrots" in inv:
            return inv
        time.sleep(0.25)
    return inv


def _kill_proc(proc) -> None:
    if SHARED:
        # The player quits to the main menu instead (the client stops joining on its own).
        hp, cp, h, c = shared_games()
        if proc.pid == cp.pid:
            _tune(c, auto_join=False)
            _to_menu(c, "client")
        else:
            _to_menu(h, "host")
        time.sleep(1)
        return
    qc.kill(proc.pid)
    time.sleep(2)


def _start_host(fresh: bool):
    """Host to gameplay: a new game, or Continue its existing save. In a shared run the client waits at the menu."""
    if SHARED:
        hp, _, h, _ = _shared_reset()
    else:
        hp = qc.launch("host", HOST_CTRL, "host")
        h = _at_menu(hp, "host")
    if fresh:
        _new_game(h, "host")
        _stand_up("host", hp, h)
    else:
        _continue_game(h)
    return hp, h


def _continue_game(h) -> None:
    """The host presses Continue at the main menu, until it is in its saved world."""
    for attempt in range(6):
        _not_busy(h, "host")
        h.call("call", **{"class": "QuadrillionCarrots.UI.MenuScreen", "method": "OnContinueButton"})
        try:
            h.wait_for(lambda s: s.get("scene") != "Menu", "host leaving the menu", timeout=20, interval=0.1)
            break
        except Exception:  # noqa: BLE001
            _log(f"host: Continue press {attempt + 1} ignored, retrying")
    h.wait_for(_in_gameplay, "host in gameplay", timeout=180)
    _log("host: continued its saved world")


def _begin_client():
    """Client on its way into the host's world (auto-join from the main menu); returns at once."""
    if SHARED:
        hp, cp, h, c = shared_games()
        _to_menu(c, "client")
        _tune(c, auto_join=True)
        if not (c.call("state").get("net") or {}).get("connected"):  # it has left the game, or the host's game is another one
            as_started(c, "client")
        return cp, c
    cp = qc.launch("client", CLIENT_CTRL, "client")
    c = qc.Ctl(CLIENT_CTRL).connect(120)
    winshot.move_window(winshot.main_window(cp.pid), 980, 40)
    return cp, c


def _start_client():
    """Client (auto-join from the main menu) until it has loaded the host's world."""
    cp, c = _begin_client()
    s = c.wait_for(_joined,
                   "client joined", timeout=240)
    time.sleep(1.5)  # inventory applied and first report sent
    return cp, c


def _sell_point(ctl, near) -> dict:
    """The nearest sell point that is open."""
    return min((s for s in ctl.call("list2", kind="sellpoint")["items"] if s["unlocked"]), key=lambda s: _dist(s["pos"], near))


def _comes_back(c, was: int) -> None:
    """Until the client is in the host's world again; was: its reconnects before."""
    c.wait_for(lambda s: s["net"]["reconnects"] > was and _joined(s), "client is back", timeout=240)
    time.sleep(1.5)


def _finish_field(h, c, fid: int = 35) -> bool:
    """Everything of this field is sold, and its key pillar is up."""
    at = lambda ctl: next(f for f in _world(ctl)["fields"] if f["id"] == fid)
    h.call("field_add", id=fid, amount=max(0, at(h)["total"] - at(h)["sold"]))
    done = _check(bool(_wait(lambda: at(h)["complete"] and at(c)["complete"], 10)), f"field {fid} complete for both")
    time.sleep(1.5)
    return done


def test_inventory(keep: bool = False) -> bool:
    """Each player keeps their own carrots/keys: stored in the host's save, restored on rejoin, safe if the host quits. A key
    whose gate is closed again in the world they come back to is there again."""
    ok = True
    qc.kill_all()
    time.sleep(1)
    if not SHARED:
        for tag in ("host", "client"):
            shutil.rmtree(qc.RUNS / tag, ignore_errors=True)
    hp = cp = None
    try:
        hp, h = _start_host(fresh=True)
        h.call("set_inv", carrots=5, keys=3)
        h.call("earn", amount=20)
        hi = _inv(h)
        _log(f"host inventory before the client joins: carrots={hi['carrots']} keys={hi['keys']}")

        # 1. A new player starts with nothing of their own, not a copy of the host's stuff.
        cp, c = _start_client()
        ci = _inv(c)
        _log(f"client after first join: {ci}")
        ok &= _check(ci["source"] in (("fresh", "host") if SHARED else ("fresh",)) and ci["carrots"] == 0 and ci["keys"] == 0,
                     f"new client starts empty (source={ci['source']} carrots={ci['carrots']} keys={ci['keys']})")
        ok &= _converge(h, c, lambda w: w.get("coins"), "shared wallet after join", timeout=10)
        pid = ci["player_id"]
        run = ci["run_id"]
        ok &= _check(bool(run) and run == _inv(h)["run_id"], f"client and host agree on the run id ({run})")

        # 2. The client's own changes are kept per player on the host; the host's inventory is untouched.
        r = c.call("collect", field=35, amount=4)
        _log(f"client collected 4 carrots of field 35: {r.get('inventory')}")
        c.call("add_key", amount=2)
        stored = _wait(lambda: (p := h.call("players")["players"].get(pid)) and p["keys"] == 2 and p["carrots"] == 4 and p)
        _log(f"host's stored copy for the client: {stored}")
        ok &= _check(bool(stored), "host stored the client's carrots=4 keys=2")
        hi = _inv(h)
        ok &= _check(hi["carrots"] == 5 and hi["keys"] == 3, f"host keeps its own carrots=5 keys=3 (has {hi['carrots']}/{hi['keys']})")
        path = h.call("players")["path"]
        ok &= _check(bool(path) and (qc.RUNS / "host" / "saves" / "Game").exists(), f"sidecar in the host's save: {path}")

        # 3. Rejoin from another PC (no local copy): the host's stored inventory comes back.
        _kill_proc(cp)
        shutil.rmtree(qc.RUNS / "client" / "saves" / "qcmp-inventory", ignore_errors=True)
        cp, c = _start_client()
        ci = _inv(c)
        ok &= _check(ci["source"] == "host" and ci["carrots"] == 4 and ci["keys"] == 2,
                     f"rejoin restores the host's copy (source={ci['source']} carrots={ci['carrots']} keys={ci['keys']})")
        ok &= _check(ci["player_id"] == pid, "same player id after restarting")
        ok &= _check(sum(ci["carrots_by_field"]) == 4, f"carrots per field restored too: {ci['carrots_by_field']}")

        # 4. The host quits before its copy is up to date: on the next join the client has the most of both copies.
        c.call("add_key", amount=1)
        ok &= _check(bool(_wait(lambda: h.call("players")["players"].get(pid, {}).get("keys") == 3)), "host saw keys=3")
        _kill_proc(hp)
        import json as _json
        from pathlib import Path as _P
        sp = _P(path)
        data = _json.loads(sp.read_text(encoding="utf-8"))
        # As if the host died before writing the last changes: carrots picked up, and a key used. In the form of 1.0.2.
        data = {"run_id": data["run_id"], "players": data["saves"][0]["players"]}
        data["players"][pid].update(keys=4, carrots=0, carrots_by_field=[], rev=1)
        sp.write_text(_json.dumps(data))
        _kill_proc(cp)
        hp, h = _start_host(fresh=False)
        cp, c = _start_client()
        ci = _inv(c)
        ok &= _check(ci["source"] == "both" and ci["carrots"] == 4 and ci["keys"] == 4 and sum(ci["carrots_by_field"]) == 4,
                     f"the client's carrots and the host's keys (source={ci['source']} carrots={ci['carrots']} keys={ci['keys']})")
        kept = [_json.loads(p.read_text()) for p in sp.parent.glob(sp.name + ".*.old")]
        ok &= _check(data in kept and "saves" in _json.loads(sp.read_text(encoding="utf-8")), "the file of 1.0.2 was converted, and is kept")
        stored = _wait(lambda: (p := h.call("players")["players"].get(pid)) and p["keys"] == 4 and p["carrots"] == 4 and p)
        ok &= _check(bool(stored), f"host's copy repaired from the client: {stored}")
        hi = _inv(h)
        ok &= _check(hi["carrots"] == 5 and hi["keys"] == 3, f"host still has its own carrots=5 keys=3 ({hi['carrots']}/{hi['keys']})")

        # 5. The connection breaks while the client goes on: nothing it does from then on reaches the host's world.
        def is_open(ctl) -> bool:
            return gate in _objects(ctl)["gates_unlocked"]

        def comes_back(r0: int) -> None:
            """The client notices that it is cut off, and gets through again."""
            c.wait_for(lambda s: s["net"].get("lost"), "client notices", timeout=30)
            _tune(c, sim_kbps=0, sim_loss=0)
            _comes_back(c, r0)

        me = h.call("state")["player"]["pos"]
        gate = sorted((g for g in h.call("list", kind="gate")["items"] if not g["unlocked"]), key=lambda g: _dist(g["pos"], me))[0]["id"]
        r0 = c.call("state")["net"]["reconnects"]
        for ctl in (h, c):
            _tune(ctl, timeout=4)
        _tune(c, sim_kbps=100_000, sim_loss=1)
        c.call("interact", kind="gate", id=gate)
        time.sleep(1)  # written to the client's own file
        c.call("collect", field=35, amount=2)
        time.sleep(0.5)
        ci = _inv(c)
        ok &= _check(is_open(c) and ci["keys"] == 3 and not is_open(h), f"cut off, the client opens a gate and picks up carrots (keys={ci['keys']} carrots={ci['carrots']})")
        comes_back(r0)
        ci = _inv(c)
        ok &= _check(not is_open(h) and not is_open(c), "the gate is closed again")
        ok &= _check(ci["source"] == "host" and ci["keys"] == 4 and ci["carrots"] == 4, f"and its key is back (source={ci['source']} keys={ci['keys']} carrots={ci['carrots']})")

        # The connection breaks in the middle of a sale: out of the bag, not paid yet. The carrots are back, or they are sold.
        point = _sell_point(h, me)
        beside = [p + d for p, d in zip(point["pos"], (2, 1, 2))]
        hosts_copy = lambda: h.call("players")["players"][pid]["carrots"]
        c.call("teleport", pos=beside)
        time.sleep(1.5)
        c.call("collect", field=35, amount=20)
        ok &= _check(bool(_wait(lambda: hosts_copy() == 24)), "the host knows about 20 more")
        before, r0 = _sold(h), c.call("state")["net"]["reconnects"]
        c.call("use", kind="sellpoint", id=point["id"])
        time.sleep(0.3)  # the next report has gone out
        ci = _inv(c)
        _tune(c, sim_kbps=100_000, sim_loss=1)
        ok &= _check(ci["carrots"] == 0 and ci["selling"] == 24, f"cut off in the middle of a sale ({ci['carrots']} in the bag, {ci['selling']} being sold)")
        comes_back(r0)
        ci, paid = _inv(c), _sold(h) - before
        ok &= _check(ci["carrots"] + paid == 24 and sum(ci["carrots_by_field"]) == ci["carrots"], f"back with {ci['carrots']} carrots, {paid} sold: none is lost ({ci['carrots_by_field']})")
        # With the connection up it is paid once, and the host's copy follows.
        before, coins = _sold(h), _world(h)["coins"]
        c.call("teleport", pos=beside)
        time.sleep(1.5)
        n = _inv(c)["carrots"]
        c.call("use", kind="sellpoint", id=point["id"])
        ok &= _check(bool(_wait(lambda: _sold(h) - before == n and hosts_copy() == 0)) and n > 0,
                     f"sold again: {_sold(h) - before} of {n}, {_world(h)['coins'] - coins:.1f} coins, {hosts_copy()} left in the host's copy")
        c.call("collect", field=35, amount=4)
        ok &= _check(bool(_wait(lambda: hosts_copy() == 4)), "four new ones for what follows")

        # 6. The host crashes after the gate was opened: its world is the last saved one. The client keeps what it picked up,
        # and has its key again if the gate is closed.
        if not SHARED:
            c.call("interact", kind="gate", id=gate)
            c.call("collect", field=35, amount=2)
            ok &= _check(bool(_wait(lambda: is_open(h) and (p := h.call("players")["players"][pid])["keys"] == 3 and p["carrots"] == 6)),
                         "opened again, the host knows about gate, key and carrots")
            _kill_proc(hp)
            _kill_proc(cp)
            hp, h = _start_host(fresh=False)
            cp, c = _start_client()
            ci, opened = _inv(c), is_open(h)
            ok &= _check(ci["keys"] == (3 if opened else 4) and ci["carrots"] == 6,
                         f"the key fits the gate after the crash, and the carrots are still there (source={ci['source']} open={opened} keys={ci['keys']} carrots={ci['carrots']})")
            ok &= _check(is_open(c) == opened, "the same gate for both")
        for tag, proc in (("host", hp), ("client", cp)):
            winshot.capture_png(winshot.main_window(proc.pid), str(qc.RUNS / tag / "inventory.png"))
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


# ---------------------------------------------------------------- buying and picking up

def _press_x_at(ctl, target, stand_dist: float = 1.8, eye: float = 1.6):
    """Stands next to target, looks at it and presses the controller's button to use things, from one of four sides at a time."""
    import math
    for side in range(4):
        a = math.radians(side * 90)
        stand = [target[0] - math.sin(a) * stand_dist, target[1] + 0.2, target[2] - math.cos(a) * stand_dist]
        ctl.call("teleport", pos=stand)
        time.sleep(0.8)
        p = ctl.call("state")["player"]["pos"]
        dx, dz = target[0] - p[0], target[2] - p[2]
        yaw = math.degrees(math.atan2(dx, dz))
        pitch = math.degrees(math.atan2(p[1] + eye - target[1], math.hypot(dx, dz)))
        ctl.call("look", yaw=yaw, pitch=pitch)
        time.sleep(0.3)
        Pad(ctl).press("x", 120)
        yield side


def test_purchases(keep: bool = False) -> bool:
    """Buying a tool, buying an upgrade and picking up a loose key, with the game's own interactions."""
    ok = True
    hp, cp, h, c = start_pair()
    try:
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        me = h.call("state")["player"]["pos"]
        h.call("earn", amount=1_000_000)
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after earning", timeout=10)

        # ---- tool: the host buys the nearest tool slot it hasn't got.
        slots = [s for s in h.call("slots")["items"] if not s["purchased"]]
        _log(f"tool slots: {[(s['tool'], [round(v) for v in s['pos']], s.get('can_interact')) for s in slots]}")
        slot = sorted(slots, key=lambda s: _dist(s["pos"], me))[0]
        coins0 = _world(h)["coins"]
        tools0 = _objects(h)["tools_unlocked"]
        how = None
        for side in _press_x_at(h, slot["interact_pos"]):
            if _wait(lambda: slot["tool"] in _objects(h)["tools_unlocked"], timeout=4):
                how = f"the button to use things (side {side})"
                break
        if how is None:
            _skip("buying a tool with the button (blocked view?): the slot's Interact")
            h.call("buy_tool", tool=slot["tool"])
            if _wait(lambda: slot["tool"] in _objects(h)["tools_unlocked"], timeout=6):
                how = "Interact call"
        ok &= _check(how is not None, f"host bought tool {slot['tool']} via {how}")
        winshot.capture_png(winshot.main_window(hp.pid), str(qc.RUNS / "host" / "tool_bought.png"))
        ok &= _check(bool(_wait(lambda: sorted(_objects(h)["tools_unlocked"]) == sorted(_objects(c)["tools_unlocked"]), timeout=8)),
                     f"unlocked tools match: host={sorted(_objects(h)['tools_unlocked'])} client={sorted(_objects(c)['tools_unlocked'])}")
        bought = [s for s in c.call("slots")["items"] if s["tool"] == slot["tool"]]
        ok &= _check(all(s["purchased"] for s in bought), "the client's slot shows the tool as bought")
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after the tool", timeout=10)
        paid = coins0 - _world(c)["coins"]
        ok &= _check(paid > 0, f"tool cost {paid} coins, charged once to the shared wallet")
        _log(f"tools: {tools0} -> {_objects(c)['tools_unlocked']}")

        # ---- upgrade: the client buys one through the upgrade screen's button logic.
        coins0 = _world(c)["coins"]
        r = c.call("buy_upgrade")  # the first coin upgrade on sale
        _log(f"client buys an upgrade: {r}")
        ok &= _check(r.get("ok") and r["level"] == r["level_before"] + 1, "upgrade level went up")
        ok &= _objects_converge(h, c, "upgrades", "upgrade levels")
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after the upgrade", timeout=10)
        if r.get("ok"):
            paid = coins0 - _world(h)["coins"]
            ok &= _check(abs(paid - r["cost"]) < 0.01, f"upgrade charged {paid} (price {r['cost']}) once")

        # ---- keys: the game's keys come from field key pillars once a field is complete (loose keys can't appear
        # in this game version: GameConfig.KeyPrefab is empty). Complete a field together, then the client takes the key.
        ok &= _finish_field(h, c)
        pillar = next((p for p in c.call("pillars")["items"] if p["field"] == 35), None)
        _log(f"field 35 key pillar on the client: {pillar}")
        if pillar is None:
            ok &= _check(False, "field 35 has a key pillar")
        else:
            hk0, ck0 = _world(h)["keys"], _world(c)["keys"]
            how = None
            for side in _press_x_at(c, pillar["interact_pos"], stand_dist=1.6):
                if _wait(lambda: _world(c)["keys"] > ck0, timeout=4):
                    how = f"the button to use things (side {side})"
                    break
            if how is None:
                _skip("taking the field key with the button: the pillar's Interact")
                c.call("claim_pillar", field=35)
                if _wait(lambda: _world(c)["keys"] > ck0, timeout=6):
                    how = "Interact call"
            ok &= _check(how is not None, f"client took the field key via {how}")
            winshot.capture_png(winshot.main_window(cp.pid), str(qc.RUNS / "client" / "key_taken.png"))
            ok &= _check(_world(c)["keys"] == ck0 + 1, f"client keys {ck0} -> {_world(c)['keys']}")
            time.sleep(1)
            ok &= _check(_world(h)["keys"] == hk0, f"host's own keys unchanged ({hk0} -> {_world(h)['keys']})")
            hp_ = next((p for p in h.call("pillars")["items"] if p["field"] == 35), {})
            ok &= _check(hp_.get("collected") is True, "the host's pillar shows the key as taken")
            h.call("claim_pillar", field=35)
            time.sleep(3)
            ok &= _check(_world(h)["keys"] == hk0, "the host can't take the same key again")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


from tests_safety import *  # noqa: E402,F401,F403  reconnecting, bad settings, mod off, install/uninstall
from tests_chat import *  # noqa: E402,F401,F403  chat and versions
from tests_release import *  # noqa: E402,F401,F403  propellers, robots collecting drops, big joins, big field gaps, hatches
from tests_twice import *  # noqa: E402,F401,F403  both players buy or open the same thing at once
from tests_avatar import *  # noqa: E402,F401,F403  other players' figures, scene probe
from tests_emotes import *  # noqa: E402,F401,F403  emotes, interactions, giving carrots
from tests_pings import *  # noqa: E402,F401,F403  pointing at places
from tests_menu import *  # noqa: E402,F401,F403  the Multiplayer screen with real keys and clicks, the figures
from tests_difficulty import *  # noqa: E402,F401,F403  what Easy and Hard change
from tests_ownbody import *  # noqa: E402,F401,F403  the player's own animal in first person
from tests_content import *  # noqa: E402,F401,F403  pictures, models and sounds from mods
from tests_modemotes import *  # noqa: E402,F401,F403  emotes, sounds and messages of mods, with a second player
from tests_tools import *  # noqa: E402,F401,F403  every tool, upgraded and with its ultimate, and the air strike's drones
from tests_mods import *  # noqa: E402,F401,F403  the Mods page, same-mods check
from tests_worlds import *  # noqa: E402,F401,F403  worlds that change under a session, players who go away
from tests_door import *  # noqa: E402,F401,F403  the password of a game hosted by IP address, removing players
from tests_pad import *  # noqa: E402,F401,F403  both play by controller, without a window in front
from tests_update import *  # noqa: E402,F401,F403  "Update now", and the setup that the game starts
from tests_copies import *  # noqa: E402,F401,F403  the copies of a host's world, putting one back
from tests_restore import *  # noqa: E402,F401,F403  taking one back with the button at the main menu
from tests_parts import *  # noqa: E402,F401,F403  a part of the mod is missing after an update of the game
from tests_map import *  # noqa: E402,F401,F403  the friends on the game's map
from tests_carryon import *  # noqa: E402,F401,F403  a friend goes on hosting, and the host takes the world back
from tests_contest import *  # noqa: E402,F401,F403  the harvest contest
from tests_tally import *  # noqa: E402,F401,F403  what everyone did this evening
from tests_ui import *  # noqa: E402,F401,F403  how the pages that the mod draws itself look
