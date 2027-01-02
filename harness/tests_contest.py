"""The harvest contest, between a host and a client that joined its world. harness/contestcheck has its rules, without the game."""
from __future__ import annotations

import time

import qc
import winshot
from pad import Pad
from tests import _check, _log, _mp, _peer, _start_client, _start_host, _tune, _wait
from tests_chat import _chat, _has_line
from tests_safety import _line

STARTS, STOPS = "Harvest contest", "Stop the harvest contest"
STOPPED = "The host stopped the harvest contest."
SECONDS = 20  # how long the one goes on that is played to its end


def _ct(ctl) -> dict:
    return ctl.call("contest")


def _sums(ctl) -> list:
    return [(e["place"], e["name"], e["sum"]) for e in _ct(ctl)["ranking"]]


def test_contest(keep: bool = False) -> bool:
    """The host starts it on the Multiplayer screen and stops it there. One of 20 seconds to its end: both see the same countdown, ranking and
    winner, in two languages, not over the pause menu, and it is gone afterwards. Then one with a connection that is away for a while."""
    ok = True
    hp = cp = h = c = None

    def shot(name: str) -> None:
        for tag, p in (("host", hp), ("client", cp)):
            winshot.capture_png(winshot.main_window(p.pid), str(qc.RUNS / tag / f"contest_{name}.png"))

    try:
        qc.kill_all()
        hp, h = _start_host(fresh=True)
        ok &= _check(not _ct(h)["can_start"] and not h.call("contest_start", seconds=SECONDS)["started"], "nobody else is there: there is no contest")
        cp, c = _start_client()
        both = (h, c)
        host, client = _peer(c.call("state"), 0)["name"], _peer(h.call("state"), c.call("state")["net"]["my_id"])["name"]

        # 1. The page.
        pads = Pad(h), Pad(c)
        buttons = lambda ctl: _mp(ctl)["panel_buttons"]
        ok &= _check(all(pad.pause_menu(True) for pad in pads), "both pause menus open")
        ok &= _check(bool(_wait(lambda: STARTS in buttons(h), 5)) and STARTS not in buttons(c), f"only the host can start one ({buttons(h)})")
        h.call("mp_button", label="")  # opens the screen: without it a page is closed again at once
        _wait(lambda: _mp(h)["panel_open"], 3)
        h.call("mp_press", label=STARTS)
        ok &= _check(bool(_wait(lambda: buttons(h) == ["3 minutes", "5 minutes", "10 minutes", "Back"], 5)), f"three to choose from ({buttons(h)})")
        time.sleep(1)
        shot("page")
        h.call("mp_press", label="3 minutes")
        ok &= _check(bool(_wait(lambda: STOPS in buttons(h), 5)) and _ct(h)["left"] in range(178, 186), f"it is on ({_ct(h)['left']} s to go)")
        ok &= _check("close this menu" in _mp(h)["panel_status"], "and the menu says that it begins in a moment")
        ok &= _check(bool(_wait(lambda: _ct(c)["phase"] == "On", 3)), "the client knows")
        ok &= _check(not any(_ct(x)["on_screen"] for x in both), "nothing of it over the menus")
        h.call("mp_press", label=STOPS)
        ok &= _check(bool(_wait(lambda: all(_ct(x)["phase"] == "None" and _has_line(x, STOPPED) for x in both), 3)), "stopped: for both at once, and both are told")
        for _ in range(3):  # our screen, and then the menu
            if not _mp(h)["panel_open"]:
                break
            h.call("ui_show", id="")
            time.sleep(0.7)
        ok &= _check(all(pad.pause_menu(False) for pad in pads), "both menus are closed again")

        # 2. One to its end.
        ok &= _check(h.call("contest_start", seconds=SECONDS)["started"], f"a contest of {SECONDS} s")
        c.call("contest_add", count=1000)  # too early
        ok &= _check(bool(_wait(lambda: all((s := _ct(x))["on_screen"] and "It begins in" in s["texts"] for x in both), 3)), "both count down")
        shot("countdown")
        ok &= _check(bool(_wait(lambda: all(_ct(x)["starts_in"] == 0 for x in both), 8, 0.05)), "it begins")
        time.sleep(0.3)  # the games look ten times a second whether it has begun, and count from then
        h.call("contest_add", count=12)
        c.call("contest_add", count=30)
        want = [(1, client, 30), (2, host, 12)]
        ok &= _check(bool(_wait(lambda: all(_sums(x) == want for x in both), 4)), f"both see the same ranking ({_sums(h)}, {_sums(c)})")
        ok &= _check(abs(_ct(h)["left"] - _ct(c)["left"]) <= 1, "and the same time left")
        _tune(c, lang="de")
        c.call("locale", code="en")  # looks at the language again
        ok &= _check(bool(_wait(lambda: "Erntewettbewerb" in _ct(c)["texts"] and "Harvest contest" in _ct(h)["texts"], 3)), f"each in their language ({_ct(c)['texts']!r})")
        shot("running")
        ok &= _check(pads[1].pause_menu(True) and bool(_wait(lambda: not _ct(c)["on_screen"], 2)) and _ct(h)["on_screen"], "it hides behind the pause menu")
        ok &= _check(pads[1].pause_menu(False) and bool(_wait(lambda: _ct(c)["on_screen"], 2)), "and is back after it")
        h.call("contest_add", count=18)
        want = [(1, client, 30), (1, host, 30)]
        ok &= _check(bool(_wait(lambda: all(sorted(_sums(x)) == want for x in both), 4)), f"the same number is the same place ({_sums(h)}, {_sums(c)})")
        _wait(lambda: _ct(c)["left"] in range(2, 7), SECONDS + 5, 0.05)
        shot("last")
        _wait(lambda: _ct(c)["left"] == 1, SECONDS + 5, 0.05)
        c.call("contest_add", count=5)
        ok &= _check(bool(_wait(lambda: all(_ct(x)["phase"] == "Over" for x in both), 8, 0.1)), "over for both")
        over = time.time()
        c.call("contest_add", count=500)  # too late
        want = [(1, client, 35), (2, host, 30)]
        ok &= _check(all(_sums(x) == want for x in both), f"what came in the last second counts ({_sums(h)}, {_sums(c)})")
        ok &= _check(_has_line(h, f"{client} wins the harvest contest! Carrots: 35") and _has_line(c, f"{client} gewinnt den Erntewettbewerb! Karotten: 35"),
                     f"the chat says who won ({_chat(h)['lines'][-1]['text']!r}, {_chat(c)['lines'][-1]['text']!r})")
        ok &= _check(f"{client} wins!" in _ct(h)["texts"] and f"{client} gewinnt!" in _ct(c)["texts"], "and so does the ranking")
        shot("over")
        ok &= _check(bool(_wait(lambda: not any(_ct(x)["on_screen"] for x in both), 25)) and 12 < time.time() - over < 18, f"gone again after {time.time() - over:.0f} s")
        ok &= _check(all(_sums(x) == want for x in both), "nothing was added any more")
        _tune(c, lang="en")
        c.call("locale", code="en")

        # 3. The client isn't heard for a while, but keeps its place.
        for ctl in both:
            _tune(ctl, timeout=4, hold=120)
        h.call("contest_start", seconds=300)
        _wait(lambda: (s := _ct(c))["phase"] == "On" and s["starts_in"] == 0, 8, 0.1)  # asked once: it may begin between two questions
        time.sleep(0.3)  # see above
        c.call("contest_add", count=7)
        ok &= _check(bool(_wait(lambda: _sums(h)[0] == (1, client, 7), 4)), "the next one begins at zero")
        pulled = h.call("pull_drop", pos=h.call("state")["player"]["pos"], radius=40, count=3, timeout_ms=30000)["pulled"]
        ok &= _check(pulled == 3 and bool(_wait(lambda: all(_sums(x) == [(1, client, 7), (2, host, 3)] for x in both), 4)),
                     f"carrots that the host really pulls out count, for the host only ({pulled} pulled: {_sums(h)}, {_sums(c)})")
        _line(False, *both)
        c.call("contest_add", count=4)
        ok &= _check(bool(_wait(lambda: not _ct(c)["on_screen"], 20)), "without a connection it is out of sight")
        away = _ct(h)["ranking"][0]
        ok &= _check(away["name"] == client and away["sum"] == 7 and not away["here"] and _ct(h)["on_screen"], f"the host sees the client greyed ({away})")
        time.sleep(1)
        shot("away")
        _line(True, *both)
        ok &= _check(bool(_wait(lambda: _ct(c)["on_screen"] and all(_sums(x)[0] == (1, client, 11) for x in both), 20)), f"back again, and all of it counts ({_sums(h)}, {_sums(c)})")

        # 4. Stopped while it is on the screen.
        said = len([l for l in _chat(c)["lines"] if l["text"] == STOPPED])
        h.call("contest_stop")
        ok &= _check(bool(_wait(lambda: not any(_ct(x)["on_screen"] for x in both), 3)) and len([l for l in _chat(c)["lines"] if l["text"] == STOPPED]) == said + 1, "stopped")
        ok &= _check(not any(_mp(x)["panel_broken"] or _mp(x)["panel_plain"] for x in both), "no menu broke")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
