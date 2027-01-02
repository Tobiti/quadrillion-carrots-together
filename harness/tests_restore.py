"""A copy of the world taken back with the button at the main menu (Restore.cs, RestorePage.cs), and the world that was there after it.
That every step may fail: harness/emotecheck (RestoreChecks.cs). Control port only: no real keys or mouse. Pictures go to runs/restore."""
from __future__ import annotations

import shutil
import time

import qc
import winshot
from tests import (_check, _continue_game, _files, _in_gameplay, _inv, _joined, _log, _mp, _new_game, _save, _shared_reset, _sold, _stand_up, _to_menu, _tune,
                   _wait, _world, as_started)

BUTTON, TAKE = "Copies of your world", "Take this copy back"


def test_restore(keep: bool = False) -> bool:
    """Host with a friend, save, a copy is there; earn more, save, back to the menu. The copy is taken back and loaded: coins, field and
    what both have are as they were. Then the same with the state that it replaced, and a copy that is broken changes nothing."""
    ok = True
    saves, out = qc.RUNS / "host" / "saves", qc.RUNS / "restore"
    game, folder = saves / "Game", saves / "world-copies"
    out.mkdir(parents=True, exist_ok=True)
    below = lambda d: sorted(p for p in d.iterdir() if p.is_dir() and p.name != "replaced") if d.is_dir() else []
    save = lambda: {n: d for n, d in _files_of(game).items() if n == "World.bin" or n.startswith("qcmp-")}
    # Coins, carrots sold, and what the host has on them.
    seen = lambda: (round(_world(h)["coins"], 3), _sold(h), *(_inv(h)[k] for k in ("carrots", "keys", "carrots_by_field")))

    def host(fresh: bool) -> None:
        h.call("mp_host_ip")
        h.wait_for(lambda s: s["mp"]["phase"] == "Hosting", "hosting", timeout=20)
        if fresh:
            _new_game(h, "host")
            _stand_up("host", None, h)
        else:
            _continue_game(h)

    def join() -> str:
        c.call("mp_join_ip", address="127.0.0.1")
        c.wait_for(_joined, "client joined", timeout=180)
        time.sleep(1.5)
        return _inv(c)["player_id"]

    def leave() -> None:
        """Both are at the main menu, and nobody hosts."""
        c.call("mp_leave")
        _to_menu(c, "client")
        _to_menu(h, "host")
        h.call("mp_leave")
        h.wait_for(lambda s: s["mp"]["phase"] == "Idle", "not hosting any more", timeout=20)
        time.sleep(2)  # what the game saves on the way out is on the disk

    def picture(name: str) -> None:
        """The page as it is now, in German and in English."""
        for lang in ("de", "en"):
            _tune(h, lang=lang)
            h.wait_for(lambda s: s["mp"]["language"] == lang, f"the mod in {lang}", timeout=10)
            time.sleep(0.7)
            winshot.capture_png(winshot.main_window(hp.pid), str(out / f"{name}-{lang}.png"))

    def page() -> list:
        """Opens the list. Returns the copies, in its order."""
        h.call("mp_button", label="")  # opens the screen
        h.call("mp_press", label="Play")
        if not _wait(lambda: BUTTON in _mp(h)["panel_buttons"], 15):
            raise RuntimeError(f"no button for the copies: {_mp(h)['panel_buttons']}")
        h.call("mp_press", label=BUTTON)
        return _wait(lambda: _mp(h)["copies"], 15) or []

    def choose(copy: str) -> None:
        """A line has the time in it that the copy's folder is named after."""
        day, clock = copy.split("\\")[-1].split("_")
        line = [b for b in _mp(h)["panel_buttons"] if b.startswith(f"{day} {clock[:2]}:{clock[3:5]}, ") and ("(replaced then)" in b) == copy.startswith("replaced")]
        if len(line) != 1 or not h.call("mp_press", label=line[0]).get("ok") or not _wait(lambda: TAKE in _mp(h)["panel_buttons"], 5):
            raise RuntimeError(f"{copy} can't be chosen: {_mp(h)['panel_buttons']}")

    def take() -> dict:
        h.call("mp_press", label=TAKE)
        _wait(lambda: not _mp(h)["restoring"] and (_mp(h)["taken_back"] or _mp(h)["error"]), 60, 0.1)
        return _mp(h)

    def close() -> None:
        h.call("ui_show", id="")
        _wait(lambda: not _mp(h)["panel_open"], 5)
        time.sleep(0.5)  # the menu looks every few frames whether it was left

    try:
        hp, _, h, c = _shared_reset()
        _tune(c, auto_join=True)
        had = folder.is_dir()  # from the test before, and the menu has seen them already
        shutil.rmtree(folder, ignore_errors=True)
        for p in game.glob("qcmp-*"):  # of the worlds of earlier tests
            p.unlink()
        for ctl in (h, c):  # as most players have it
            as_started(ctl, "steam", qc.IP_PORT, apart=True)

        # 1. A world with a friend in it, and a copy with what both have.
        h.call("mp_button", label="")
        h.call("mp_press", label="Play")
        time.sleep(1.5)
        ok &= had or _check(BUTTON not in _mp(h)["panel_buttons"], "no copies: no button")
        close()
        host(fresh=True)
        pid = join()
        h.call("earn", amount=20)
        h.call("set_inv", carrots=5, keys=3)
        c.call("collect", field=35, amount=4)
        c.call("add_key", amount=2)
        of_client = lambda: {k: h.call("players")["players"].get(pid, {}).get(k) for k in ("carrots", "keys")}
        ok &= _check(bool(_wait(lambda: of_client() == {"carrots": 4, "keys": 2})), "the host knows what the friend has")
        _save(h, game / "World.bin")
        ok &= _check(bool(_wait(lambda: below(folder), 40)), "the first copy")
        first = below(folder)[0].name
        ok &= _check(BUTTON not in _mp(h)["panel_buttons"], "no button while hosting")
        leave()
        _wait(lambda: time.strftime("%Y-%m-%d_%H-%M") != first[:16], 70)  # the lines on the page differ by the minute
        host(fresh=False)
        ok &= _check(bool(_wait(lambda: len(below(folder)) == 2, 40)), f"hosting again: {[p.name for p in below(folder)]}")
        copy = below(folder)[-1]
        then = seen()
        _log(f"coins, sold, carrots, keys: {then}")

        # 2. It goes wrong, and that is saved until the game's own older states have it too.
        join()
        h.call("field_add", id=35, amount=7)
        h.call("earn", amount=500)
        h.call("set_inv", carrots=1, keys=0)
        c.call("collect", field=35, amount=3)
        for _ in range(4):
            h.call("earn", amount=1)
            _save(h, game / "World.bin")
        ok &= _check(bool(_wait(lambda: of_client() == {"carrots": 7, "keys": 2})) and all(a != b for a, b in zip(seen()[:4], then)), f"changed: {seen()}")
        _save(h, game / "World.bin")
        later = seen()
        leave()
        before = save()

        # 3. The copy is taken back.
        copies = page()
        ok &= _check(copies == [copy.name, first], f"the page has both, the newest first: {copies}")
        picture("list")
        choose(copy.name)
        picture("choose")
        ok &= _check(save() == before, "until then nothing is touched")
        told = take()
        ok &= _check(told["taken_back"] == copy.name and not told["error"], f"taken back: {told['panel_status']!r} {told['error']}")
        picture("done")
        kept = below(folder / "replaced")
        ok &= _check(save() == _files(copy), f"the files are those of the copy: {sorted(save())}")
        ok &= _check(len(kept) == 1 and _files(kept[0]) == before, f"and what was there is in 'replaced': {[p.name for p in kept]}")
        close()
        host(fresh=False)
        ok &= _check(seen() == then, f"Continue loads it: {seen()}, as it was")
        ok &= _check(of_client() == {"carrots": 4, "keys": 2}, f"with what the friend had then: {of_client()}")
        h.call("earn", amount=2)
        _save(h, game / "World.bin")
        ok &= _check(save()["World.bin"] != _files(copy)["World.bin"], "and the game saves from there")
        leave()

        # 4. And the other one again.
        between = save()
        copies = page()
        ok &= _check(copies[0] == "replaced\\" + kept[0].name, f"the replaced one is at the top: {copies}")
        choose(copies[0])
        told = take()
        ok &= _check(told["taken_back"] == kept[0].name and save() == before, f"taken back too, every file as it was ({told['error']})")
        ok &= _check(between in [_files(p) for p in below(folder / "replaced")], "and the one before it is kept")
        close()
        host(fresh=False)
        ok &= _check(seen() == later and of_client() == {"carrots": 7, "keys": 2}, f"Continue loads that one: {seen()}, the friend has {of_client()}")
        leave()

        # 5. A copy breaks after it was chosen.
        before = save()
        page()
        choose(first)
        (folder / first / "World.bin").write_bytes(b"not a world")
        told = take()
        ok &= _check("damaged" in told["error"] and not told["taken_back"] and save() == before, f"a broken copy: {told['error']!r}, and the save is as it was")
        ok &= _check(bool(_wait(lambda: (m := _mp(h))["copies"] and TAKE not in m["panel_buttons"], 10)), "and it isn't asked for any more")
        picture("broken")
        close()
        ok &= _check(first not in page() and not _mp(h)["panel_plain"], "it isn't offered any more")
        close()
        _continue_game(h)
        _wait(lambda: seen() == later, 10)  # the game puts the coins in a moment after the player is there
        ok &= _check(_in_gameplay(h.call("state")) and seen() == later, f"and Continue works: {seen()}")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _files_of(folder) -> dict:
    """Like _files, where the game may be writing one beside the others."""
    for _ in range(20):
        try:
            return _files(folder)
        except OSError:
            time.sleep(0.2)
    return _files(folder)
