"""The copies of a host's world from before friends come in (WorldCopies.cs), and putting one back as README.md says.
Which ones are kept, full disks and the like: harness/emotecheck. Control port only: no real keys or mouse."""
from __future__ import annotations

import json
import shutil
import struct
import time

import qc
import tests
from tests import _check, _continue_game, _inv, _kill_proc, _log, _mp, _sold, _start_client, _start_host, _wait, _world, restart_host
from tests_chat import _chat


def test_copies(keep: bool = False) -> bool:
    """Host, change the world, save, put the copy back, load: world and inventories are those of the copy. A guest makes none,
    and a copy that can't be made stops nobody."""
    ok = True
    saves, guests = (qc.RUNS / tag / "saves" for tag in ("host", "client"))
    game, folder = saves / "Game", saves / "world-copies"
    files = lambda d: {p.name: p.read_bytes() for p in d.iterdir()} if d.is_dir() else {}
    copies = lambda: sorted(folder.iterdir()) if folder.is_dir() else []
    # Coins, carrots sold, and what the host has on them.
    seen = lambda h: (round(_world(h)["coins"], 3), _sold(h), *(_inv(h)[k] for k in ("carrots", "keys", "carrots_by_field")))
    hp = cp = None

    def save(h) -> None:
        before = (game / "World.bin").stat().st_mtime_ns if (game / "World.bin").exists() else 0
        h.call("save")
        if not _wait(lambda: (game / "World.bin").exists() and (game / "World.bin").stat().st_mtime_ns != before, 20):
            raise RuntimeError("the host's world wasn't saved")
        time.sleep(1)

    try:
        qc.kill_all()
        if tests.SHARED:
            tests._shared_reset()  # at the main menu: nothing is being copied
        for d in (folder, saves / "moved", guests / "world-copies"):
            shutil.rmtree(d, ignore_errors=True)
        # 1. A new game: a copy as soon as there is something to copy, and not one for each save.
        hp, h = _start_host(fresh=True)
        save(h)
        ok &= _check(bool(_wait(copies, 40)) and [*files(copies()[0])] == ["World.bin"], f"a new game, saved: {[p.name for p in copies()]}, the world alone")
        h.call("set_inv", carrots=5, keys=3)
        h.call("earn", amount=20)
        cp, c = _start_client()
        said = _mp(c).get("world_copy")
        pid = _inv(c)["player_id"]
        c.call("collect", field=35, amount=4)
        c.call("add_key", amount=2)
        of_client = lambda: {k: h.call("players")["players"].get(pid, {}).get(k) for k in ("carrots", "keys")}
        ok &= _check(bool(_wait(lambda: of_client() == {"carrots": 4, "keys": 2})), "the host knows what the client has")
        save(h)
        ok &= _check(len(copies()) == 1, "no copy for each save")

        # 2. Hosting that world again: a copy with what belongs to the others.
        _kill_proc(cp)
        _kill_proc(hp)
        saved = files(game)
        hp, h = _start_host(fresh=False)
        ok &= _check(bool(_wait(lambda: len(copies()) == 2, 40)), f"hosting again: a second copy ({_mp(h).get('world_copy')})")
        copy = copies()[-1]
        # The game saves as soon as it goes on with a world. Each file may be of either save, as long as they belong together: the time
        # played is in both, and is what the mod goes by when it loads them.
        held, now = files(copy), files(game)
        ok &= _check([n[:13] for n in sorted(held)] == ["World.bin", "qcmp-players-"] and all(d in (saved[n], now[n]) for n, d in held.items()), f"both files, as they were saved: {sorted(held)}")
        played = json.loads(held[max(held)])["saves"][0]["play_seconds"]
        ok &= _check(struct.pack("<d", played) in held["World.bin"], f"and they belong together: {played:.1f} s played")
        then = seen(h)
        _log(f"coins, sold, carrots, keys: {then}")
        cp, c = _start_client()
        ok &= _check(_inv(c)["carrots"] == 4, "the client is back with its carrots")

        # 3. It goes wrong: coins, field and inventories change, and that is saved until the game's own older states have it too.
        h.call("field_add", id=35, amount=7)
        h.call("earn", amount=500)
        h.call("set_inv", carrots=1, keys=0)
        c.call("collect", field=35, amount=3)
        for _ in range(5):
            h.call("earn", amount=1)
            save(h)
        ok &= _check(bool(_wait(lambda: of_client() == {"carrots": 7, "keys": 2})) and all(a != b for a, b in zip(seen(h)[:4], then)), f"changed and saved: {seen(h)}")
        older = [p.read_bytes() for p in (saves / "recovery" / "Game" / "World.bin").glob("*.bak")]
        ok &= _check(len(older) == 3 and files(copy)["World.bin"] not in older, f"the game's {len(older)} older states are all from after the copy")
        ok &= _check(not (guests / "world-copies").exists() and _mp(c).get("world_copy") == said, "the guest's game made no copy")

        # 4. As in README.md, with the game closed.
        _kill_proc(cp)
        qc.kill(hp.pid)
        hp.wait(20)
        for p in game.glob("qcmp-players-*.json"):
            p.unlink()
        shutil.copytree(copy, game, dirs_exist_ok=True)
        hp, h = restart_host()
        _continue_game(h)
        ok &= _check(seen(h) == then, f"the copy put back: {seen(h)}, as it was")
        ok &= _check(of_client() == {"carrots": 4, "keys": 2}, f"and what the client had then: {of_client()}")
        ok &= _check(bool(_wait(lambda: _mp(h).get("world_copy") == "same as " + copy.name, 40)) and len(copies()) == 2, f"that world has its copy already ({_mp(h).get('world_copy')})")
        cp, c = _start_client()
        ok &= _check(_inv(c)["carrots"] == 7 and _inv(c)["keys"] == 2, f"the client keeps what it picked up since ({_inv(c)['carrots']})")
        save(h)
        ok &= _check((game / "World.bin").read_bytes() != files(copy)["World.bin"], "the world goes on from there")

        # 5. No copy can be made: the player is told, and friends come in all the same.
        _kill_proc(cp)
        _kill_proc(hp)
        folder.rename(saves / "moved")
        folder.write_text("a file where the folder should be")
        hp, h = _start_host(fresh=False)
        told = lambda: any("couldn't be copied" in ln["text"] for ln in _chat(h).get("lines", []))
        ok &= _check(bool(_wait(told, 60)) and "couldn't be copied" in _mp(h)["error"] and "IO_" not in _mp(h)["error"], f"the host is told: {_mp(h)['error']}")
        cp, c = _start_client()
        ok &= _check(_inv(c)["carrots"] == 7, "and hosts as always")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
        if folder.is_file():
            folder.unlink()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
