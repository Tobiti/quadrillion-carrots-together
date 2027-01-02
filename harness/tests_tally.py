"""What everyone did this evening (Tally.cs): what is counted and what isn't, in both games and with a second try after leaving.
Adding up, titles, the message and how the page fits: harness/tallycheck. Control port only: no real keys or mouse."""
from __future__ import annotations

import time

import qc
import winshot
from pad import Pad
from tests import (_all_landed, _check, _dist, _dug, _inv, _joined, _log, _mp, _new_game, _open_gates, _sell_point, _skip, _stand_up, _to_menu, _tune, _wait, _world,
                   two_players)
from tests_movers import _robots

PAGE = "This evening"


def test_tally(keep: bool = False) -> bool:
    ok = True
    out = qc.RUNS / "tally"
    out.mkdir(parents=True, exist_ok=True)
    own = lambda ctl: ctl.call("tally")["own"]
    rows = lambda ctl: {r["name"]: r for r in ctl.call("tally")["rows"]}
    buttons = lambda ctl: _mp(ctl)["panel_buttons"]
    at = lambda ctl: ctl.call("state")["player"]["pos"]

    def join() -> None:
        c.call("mp_join_ip", address="127.0.0.1")
        c.wait_for(_joined, "the client joined", timeout=120)
        time.sleep(2)

    def counted(ctl, what: str, do, **expected) -> bool:
        """What doing this adds to the player's own numbers. do may return some of the expected ones."""
        before = own(ctl)
        expected.update(do() or {})
        added = {}

        def right() -> bool:
            added.update({k: n - before[k] for k, n in own(ctl).items() if k in expected})
            return added == expected

        return _check(bool(_wait(right, 4)), f"{what}: {added}, expected {expected}")

    def same_page() -> bool:
        """Both pages say what each game counted for itself."""
        def right() -> bool:
            a, b = h.call("tally"), c.call("tally")
            return a["rows"] == b["rows"] and a["robots"] == b["robots"] and a["me"] != b["me"]
        return bool(_wait(right, 12))

    def picture(proc, name: str) -> None:
        time.sleep(1)
        winshot.capture_png(winshot.main_window(proc.pid), str(out / f"{name}.png"))

    def open_page(ctl) -> bool:
        ctl.call("mp_button", label="")
        _wait(lambda: _mp(ctl)["panel_open"])
        ctl.call("mp_press", label="Play")
        ctl.call("mp_press", label=PAGE)
        return _check(bool(_wait(lambda: buttons(ctl) == ["Back"])), f"the page opens ({buttons(ctl)})")

    try:
        hp, cp, h, c = two_players()
        h.call("mp_host_ip")
        h.wait_for(lambda s: s["mp"]["phase"] == "Hosting", "hosting by IP", timeout=10)
        ok &= _check(bool(_wait(lambda: PAGE not in buttons(h), 3)), "no page before anybody is there")  # the one of the test before goes
        _new_game(h, "host")
        _stand_up("host", hp, h)
        join()
        ok &= _check(bool(_wait(lambda: h.call("tally")["shown"] and c.call("tally")["shown"], 10)), "a page for both, once there are two")
        ok &= _check(not any(own(c)[k] for k in ("Pulled", "Collected", "Coins", "Blasted")), f"the client begins at zero ({own(c)})")

        # Each pulls out, blows up, and sells a known number, one after the other: nothing of it counts for the other one.
        for who, ctl, other, n in (("host", h, c, 5), ("client", c, h, 8)):
            others, harvested = own(other), ctl.call("tally")["harvested"]

            def pull() -> dict:
                r = ctl.call("pull_drop", pos=at(ctl), radius=40, count=n, timeout_ms=30000)
                return {"Pulled": r["pulled"], "Collected": r["picked_up"]}

            def blast() -> dict:
                before = _dug(ctl)
                spot = ctl.call("pull_drop", pos=at(ctl), radius=40, look=True, timeout_ms=30000)["at"]
                r = ctl.call("dig", pos=spot, radius=2.0, tool=3)
                if not r.get("ok"):
                    raise RuntimeError(f"no blast: {r}")
                _all_landed(h, c)
                dug = _dug(ctl) - before
                return {"Pulled": dug, "Blasted": dug}

            def sell() -> dict:
                point, before = _sell_point(ctl, at(ctl)), _world(ctl)["coins"]
                ctl.call("collect", field=35, amount=20)
                ctl.call("teleport", pos=[p + d for p, d in zip(point["pos"], (2, 1, 2))])
                time.sleep(1.5)
                ctl.call("use", kind="sellpoint", id=point["id"])
                _wait(lambda: (i := _inv(ctl))["carrots"] == 0 and i["selling"] == 0, 20)
                time.sleep(1.5)
                return {"Coins": int(_world(ctl)["coins"] - before + 0.5)}

            ok &= counted(ctl, f"the {who} pulls out {n}", pull, Blasted=0, Coins=0)
            _all_landed(h, c)
            ok &= counted(ctl, f"the {who}'s launcher", blast, Coins=0)
            ok &= counted(ctl, f"the {who} sells", sell, Pulled=0, Blasted=0)
            now = own(ctl)
            ok &= _check(now["Pulled"] > n and now["Blasted"] > 0 and now["Coins"] > 0, f"so the {who} has {now}")
            ok &= _check(ctl.call("tally")["harvested"] - harvested == now["Pulled"], "the contest's number grew as much")
            ok &= _check({k: v for k, v in own(other).items() if k != "Walked"} == {k: v for k, v in others.items() if k != "Walked"}, "nothing of it counts for the other one")

        # A blast that the mod plays for somebody else.
        before = [ctl.call("tally") for ctl in (h, c)]
        spot = h.call("pull_drop", pos=at(h), radius=40, look=True, timeout_ms=30000)["at"]
        for ctl in (h, c):
            ctl.call("dig", pos=spot, radius=2.0, tool=3, replay=True)
        _all_landed(h, c)
        after = [ctl.call("tally") for ctl in (h, c)]
        ok &= _check(all(a["harvested"] == b["harvested"] and a["own"]["Collected"] == b["own"]["Collected"] for a, b in zip(before, after)), "what is replayed for others counts for nobody")

        # On foot, by teleport, and an emote.
        here = at(c)
        before = own(c)["Walked"]
        c.call("teleport", pos=[here[0] + 40, here[1] + 1, here[2]])
        time.sleep(1)
        c.call("teleport", pos=[here[0], here[1] + 0.3, here[2]])
        time.sleep(1.5)
        ok &= _check(own(c)["Walked"] - before <= 2, f"a teleport of 40 m and back is no walk ({own(c)['Walked'] - before} m)")
        start, before, pad = at(c), own(c)["Walked"], Pad(c)
        for _ in range(4):
            pad.hold(1000, left=(0, 1))
            time.sleep(1)
        pad.off()
        time.sleep(0.5)
        went, walked = _dist(start, at(c)), own(c)["Walked"] - before
        ok &= _check(walked >= went - 1.5 and walked < 40 and went > 1, f"{went:.1f} m further on foot: {walked} m walked")
        ok &= counted(c, "an emote", lambda: c.call("emote", id=1, target=255) and None, Emotes=1)

        # Robots have a line of their own.
        h.call("earn", amount=500_000)
        _open_gates(h)
        time.sleep(1.5)
        before, dug = own(h), _dug(h)
        for r in sorted((r for r in _robots(h)[0].values() if not r["purchased"]), key=lambda r: _dist(r["pos"], at(h)))[:4]:
            h.call("robot_call", id=r["id"], method="Interact")
        _wait(lambda: own(h)["RobotsPulled"] > 0, 60, 1)
        now = own(h)
        if now["RobotsPulled"] == 0 and _dug(h) == dug:
            _skip("robots: none of them found a carrot within a minute")
        else:
            ok &= _check(now["RobotsPulled"] > 0 and now["Pulled"] == before["Pulled"], f"robots pulled {now['RobotsPulled']}, and the host none")
            ok &= _check(own(c)["RobotsPulled"] == 0, "they count once, in the host's game")

        _wait(lambda: rows(h)["client"]["counts"]["Emotes"] == own(c)["Emotes"], 10)
        ok &= _check(same_page(), f"both pages say the same: {rows(h)}")
        shown = rows(c)
        ok &= _check(set(shown) == {"host", "client"} and all(r["here"] for r in shown.values()), "both are in it")
        for name, ctl in (("host", h), ("client", c)):
            mine = own(ctl)
            ok &= _check(all(shown[name]["counts"][k] == mine[k] for k in ("Pulled", "Collected", "Coins", "Blasted", "Emotes")), f"the {name}'s line is what the {name}'s game counted")
        titles = [r["title"] for r in shown.values() if r["title"]]
        ok &= _check(titles and len(titles) == len(set(titles)), f"titles: {titles}")
        Pad(h).pause_menu(True)
        ok &= open_page(h)
        ok &= _check("client" in _mp(h)["panel_status"], "with the client's name")
        picture(hp, "game-en")
        _tune(h, lang="de")
        _wait(lambda: _mp(h)["language"] == "de")
        picture(hp, "game-de")
        _tune(h, lang="en")
        _wait(lambda: "Back" in buttons(h))  # the page is in English again
        h.call("mp_press", label="Back")
        ok &= _check(bool(_wait(lambda: PAGE in buttons(h))), "Back leads back")
        h.call("ui_show", id="")
        Pad(h).pause_menu(False)
        Pad(h).off()

        # The client leaves, and still sees it; then it comes back and goes on.
        before = rows(h)["client"]["counts"]
        c.call("mp_leave")
        _to_menu(c, "client")
        ok &= _check(bool(_wait(lambda: PAGE in buttons(c), 10)) and rows(c)["client"]["counts"]["Pulled"] == before["Pulled"], "at the main menu the client's page is still there")
        ok &= open_page(c)
        picture(cp, "over-en")
        ok &= _check(bool(_wait(lambda: not rows(h)["client"]["here"], 20)) and {**rows(h)["client"]["counts"], "Walked": 0} == {**before, "Walked": 0}, "the host keeps who left")
        c.call("ui_show", id="")
        join()
        ok &= _check(bool(_wait(lambda: rows(c).get("client", {}).get("here"), 15)) and own(c)["Pulled"] == 0, "back again, its game counts from zero")
        n = c.call("pull_drop", pos=at(c), radius=40, count=3, timeout_ms=30000)["pulled"]
        ok &= _check(n > 0 and bool(_wait(lambda: rows(h)["client"]["counts"]["Pulled"] == before["Pulled"] + n, 12)), f"and the page goes on: {before['Pulled']} + {n} = {rows(h)['client']['counts']['Pulled']}")
        ok &= _check(len(rows(h)) == 2, "it is one player, not two")
        ok &= _check(same_page(), "both pages still say the same")

        # The host stops: the page stays for both until the next session.
        last = rows(h)
        h.call("mp_leave")
        _to_menu(h, "host")
        c.call("mp_leave")
        _to_menu(c, "client")
        for name, ctl in (("host", h), ("client", c)):
            ok &= _check(bool(_wait(lambda: PAGE in buttons(ctl), 10)) and rows(ctl)["client"]["counts"]["Pulled"] == last["client"]["counts"]["Pulled"], f"the {name} still has it at the main menu")

        # How a full one looks.
        h.call("tally", fill=17)
        ok &= open_page(h)
        for lang in ("en", "de"):
            _tune(h, lang=lang)
            _wait(lambda: _mp(h)["language"] == lang)
            picture(hp, f"full-{lang}")
        _tune(h, lang="en")
        _wait(lambda: "Back" in buttons(h))  # the page is in English again
        h.call("mp_press", label="Back")
        h.call("ui_show", id="")
        h.call("mp_host_ip")
        ok &= _check(bool(_wait(lambda: not h.call("tally")["shown"] and PAGE not in buttons(h), 10)), "the next session begins without it")
        ok &= _check(not any(_mp(x)["panel_plain"] for x in (h, c)), "and it was drawn each time")
        _log(f"pictures: {out}")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
