"""A friend goes on hosting when the host's game crashes, and the host takes the world back later (CarryOn.cs).
Which worlds are offered, and the copies: harness/emotecheck. That the game's own code saves to where it should:
harness/names/savecheck. Control port only: no real keys or mouse."""
from __future__ import annotations

import json
import shutil
import time

import qc
from tests import (_carrots_converge, _check, _converge, _in_gameplay, _inv, _joined, _log, _mp, _new_game, _stand_up, _to_menu, _tune, _wait, _world,
                   restart_one_of_three, three_games)


def test_carryon(keep: bool = False) -> bool:
    """Three players. The host's game is killed, the first friend goes on hosting, the second comes in, then the old host, who takes the
    world back when the friend stops. Everyone keeps what they had, and nobody's own save changes but the host's, which is copied."""
    ok = True
    saves = [qc.RUNS / f"three-{tag}" / "saves" for tag in ("host", "first", "second")]
    game = lambda folder: {p.name: p.read_bytes() for p in (folder / "Game").glob("*") if p.name == "World.bin" or p.name.startswith("qcmp-players-")}
    bag = lambda ctl: {k: _inv(ctl)[k] for k in ("carrots", "keys", "mandragoras", "ultimate_points", "carrots_by_field")}
    below = lambda folder: sorted(p for p in folder.iterdir() if p.is_dir()) if folder.is_dir() else []

    def steam(ctl) -> None:
        """As most players have it, and as they have it with the folders too: what they join is saved apart from their own world."""
        ctl.call("mp_start", role="steam", port=qc.IP_PORT, host="127.0.0.1", apart=True)

    def save(ctl, world) -> None:
        before = world.stat().st_mtime_ns if world.exists() else 0
        ctl.call("save")
        if not _wait(lambda: world.exists() and world.stat().st_mtime_ns != before, 20):
            raise RuntimeError(f"{world} wasn't saved")
        time.sleep(1)

    def join(ctl, name: str) -> None:
        _to_menu(ctl, name)
        ctl.call("mp_join_ip", address="127.0.0.1")
        ctl.wait_for(_joined, f"{name} joined", timeout=180)
        time.sleep(2)

    def same(what: str, host, *others) -> bool:
        good = True
        for ctl in others:
            good &= _converge(host, ctl, lambda w: w.get("coins"), f"coins, {what}")
            good &= _carrots_converge(host, ctl, what)
        return good

    def settled(ctl) -> bool:
        return bool(_wait(lambda: not _mp(ctl)["moving"], 40))

    try:
        (_, hp, h), (_, _, a), (_, _, b) = three_games()
        for ctl, folder in zip((h, a, b), saves):
            for name in ("client-save", "friends-worlds", "world-copies", "qcmp-inventory"):
                shutil.rmtree(folder / name, ignore_errors=True)
            for p in (folder / "Game").glob("qcmp-players-*.json"):  # of the worlds of earlier tests
                p.unlink()
            steam(ctl)
            _tune(ctl, hold=120)  # as players have it: after a crash the host's place is kept for a while

        # 1. The first friend has a world of their own. The host doesn't allow anything yet.
        _new_game(a, "first")
        save(a, saves[1] / "Game" / "World.bin")
        _to_menu(a, "first")
        own = game(saves[1])
        h.call("mp_host_ip")
        _new_game(h, "host")
        _stand_up("host", None, h)
        for ctl, name in ((a, "first"), (b, "second")):
            join(ctl, name)
        time.sleep(7)
        ok &= _check(not _mp(a)["world_of"] and not list((saves[1] / "client-save" / "Game").glob("qcmp-players-*")), "off at first: the friends hear nothing of what the others have")
        h.call("tweaks", set={"friends_may_host": 1})
        ok &= _check(bool(_wait(lambda: _mp(a)["world_of"] == _mp(b)["world_of"] == "three-host", 15)), "the host allows it: both friends hear it")
        h.call("earn", amount=40)
        h.call("set_inv", carrots=5, keys=3)
        for ctl, field, n in ((a, 35, 4), (b, 35, 2)):
            ctl.call("collect", field=field, amount=n)
        b.call("add_key", amount=1)
        save(h, saves[0] / "Game" / "World.bin")
        h.call("earn", amount=3)  # after the host's last save: the friends' games have it
        time.sleep(8)
        ok &= same("before the crash", h, a, b)
        had, coins = [bag(ctl) for ctl in (h, a, b)], _world(a)["coins"]
        ok &= _check(had[0]["carrots"] == 5 and had[1]["carrots"] == 4 and had[2]["carrots"] == 2 and had[2]["keys"] >= 1, f"they have {[(x['carrots'], x['keys']) for x in had]}")

        # 2. The host's game crashes. The first friend goes on.
        qc.kill(hp.pid)
        hp.wait(20)
        last = game(saves[0])
        ok &= _check(bool(_wait(lambda: _mp(a)["can_go_on"] and _mp(b)["can_go_on"], 30)) and not _mp(a)["can_go_home"], "the host is gone: both friends may go on")
        ok &= _check(a.call("state")["net"]["away"], "and needn't wait until the host is given up")
        a.call("mp_go_on")
        ok &= _check(settled(a) and _mp(a)["phase"] == "Hosting" and _in_gameplay(a.call("state")), f"the first one hosts it, without leaving the world ({_mp(a)['error']})")
        folders = below(saves[1] / "friends-worlds")
        ok &= _check(len(folders) == 1 and len(game(folders[0])) == 2 and _mp(a)["save_redirect"] == str(folders[0]), f"it is saved in its own folder: {folders}")
        theirs = json.loads(next((folders[0] / "Game").glob("qcmp-players-*.json")).read_text(encoding="utf-8"))
        ids = [(folder / "qcmp-player-id.txt").read_text().strip() for folder in saves if (folder / "qcmp-player-id.txt").exists()]
        ok &= _check(theirs["world_of"] == "three-host" and len(ids) == 3 and not any(i in json.dumps(theirs) for i in ids), "with whose it is, and nobody's id")
        ok &= _check(game(saves[1]) == own, "the friend's own save is as it was")

        # 3. The second friend comes in, and the old host.
        ok &= _check(abs(_world(a)["coins"] - coins) < 0.01, "nothing is lost of what the host never saved")
        b.call("mp_leave")
        join(b, "second")
        ok &= _check(bag(b) == had[2], f"the second has what they had: {bag(b)['carrots']} carrots, {bag(b)['keys']} keys")
        hp, h = restart_one_of_three(0)
        steam(h)
        join(h, "the old host")
        ok &= _check(bag(h) == had[0], f"and so has the old host: {bag(h)['carrots']} carrots, {bag(h)['keys']} keys")
        ok &= _check(bag(a) == had[1], "and the one who went on")
        ok &= same("in the friend's game", a, h, b)
        ok &= _check(game(saves[0]) == last, "the old host's own save is as it was")
        a.call("earn", amount=50)
        for ctl in (a, h, b):
            ctl.call("collect", field=35, amount=1)
        ok &= _check(bool(_wait(lambda: _mp(h)["world_of"] == "three-host", 15)), "the world is handed on, whatever the friend's options say")
        time.sleep(8)
        had, coins = [bag(ctl) for ctl in (h, a, b)], _world(h)["coins"]

        # 4. The friend stops, and the old host takes the world back.
        a.call("mp_leave")
        ok &= _check(bool(_wait(lambda: _mp(h)["can_go_home"], 30)), "the friend stopped: the old host can take it back")
        h.call("mp_go_home")
        ok &= _check(settled(h) and _mp(h)["phase"] == "Hosting" and _mp(h)["save_redirect"] == str(saves[0]) and not _mp(h)["world_of"], f"it is their own world again, and hosted ({_mp(h)['error']})")
        copies = [game_files(c) for c in below(saves[0] / "world-copies" / "replaced")]
        ok &= _check(last in copies, f"the save that was there before is in one of {len(copies)} copies")
        ok &= _check(game(saves[0])["World.bin"] != last["World.bin"] and abs(_world(h)["coins"] - coins) < 0.01, "and the new one in its place")
        save(a, folders[0] / "Game" / "World.bin")
        _to_menu(a, "first")
        ok &= _check(game(saves[1]) == own and not _mp(a)["carried"], "at the main menu the friend's own save is back, as it was")
        kept = game(folders[0])
        for ctl, name in ((a, "first"), (b, "second")):
            join(ctl, name)
        ok &= _check([bag(ctl) for ctl in (h, a, b)] == had, f"everyone has what they had: {[(bag(c)['carrots'], bag(c)['keys']) for c in (h, a, b)]}, before {[(x['carrots'], x['keys']) for x in had]}")
        ok &= same("home again", h, a, b)
        ok &= _check(game(folders[0]) == kept, "joining again didn't touch the friend's folder")

        # 5. The friend goes on with it another day, from the main menu.
        a.call("mp_leave")
        _to_menu(a, "first")
        ok &= _check(bool(_wait(lambda: folders[0].name in _mp(a)["friends_worlds"], 20)), f"it is on the list at the main menu: {_mp(a)['friends_worlds']}")
        a.call("mp_open_world", folder=folders[0].name)
        a.wait_for(_in_gameplay, "first in the friend's world", timeout=120)
        ok &= _check(bool(_wait(lambda: _mp(a)["save_redirect"] == str(folders[0]) and _mp(a)["world_of"] == "three-host", 10)) and bag(a)["carrots"] == had[1]["carrots"], "opened from there, with what the friend had")
        a.call("mp_host_ip")  # the old host still has the port of this PC: what counts is that nothing breaks
        _to_menu(a, "first")
        ok &= _check(bool(_wait(lambda: _mp(a)["phase"] == "Idle" and _mp(a)["save_redirect"] == str(saves[1]), 10)) and game(saves[1]) == own, "and back: saves are the friend's own again")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def game_files(folder) -> dict:
    return {p.name: p.read_bytes() for p in folder.iterdir()}
