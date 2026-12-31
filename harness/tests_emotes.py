"""Emotes, interactions and giving carrots, between a host and a client that joined its world."""
from __future__ import annotations

import time

import qc
import winshot
from tests import _check, _inv, _log, _start_client, _start_host, _wait, _world
from tests_chat import _chat, _has_line

WAVE, DANCE, SIT, HIGH_FIVE, PAT, HUG, GIVE, PATTED = 1, 2, 5, 8, 9, 10, 11, 12
VK_RETURN, VK_ESCAPE = 0x0D, 0x1B


def _em(ctl) -> dict:
    return ctl.call("emote_state")


def _shown(ctl, player: int):
    return _em(ctl)["shown"].get(str(player))


def _face(h, c, dist: float = 1.5) -> None:
    """The client in front of the host, looking at each other."""
    h.call("look", yaw=0, pitch=0)
    p = h.call("state")["player"]["pos"]
    c.call("teleport", pos=[p[0], p[1] + 0.3, p[2] + dist])
    c.call("look", yaw=180, pitch=0)
    time.sleep(1.2)  # the fall, and the host hears where the client is; also clears the limit of 3 a second


def _carried(ctl) -> tuple[int, int]:
    i = _inv(ctl)
    return i["carrots"], sum(i["carrots_by_field"])


def _settled(h, c) -> bool:
    return bool(_wait(lambda: all(_em(x)["open_gifts"] == 0 for x in (h, c)) and _em(h)["deals"] == 0, 20))


def _fill(ctl) -> int:
    """Carrots until the game says there's no room for more: how many that is."""
    for _ in range(1000):
        if not _em(ctl)["room"]:
            break
        ctl.call("collect", field=0, amount=1)
    return _inv(ctl)["carrots"]


def test_emotes(keep: bool = False) -> bool:
    from tests_safety import _joined, _net, _suspend
    ok = True
    hp = cp = h = c = None
    try:
        qc.kill_all()
        hp, h = _start_host(fresh=True)
        cp, c = _start_client()
        for ctl in (h, c):
            ctl.call("tweaks", set={"emotes": 1, "chat": 1})
        ok &= _check(bool(_wait(lambda: _em(h)["ready"] and _em(c)["ready"], 20)), "both inventories and their gifts are known")
        key = _em(c)["key"]
        used = c.call("emote_bindings")["keys"]
        ok &= _check("w" in used and key.lower() not in used, f"the game itself doesn't use {key} (it uses {used})")
        _face(h, c)
        ok &= _check(_em(h)["in_front"] == 1 and _em(c)["in_front"] == 0, "each has the other in front")

        # The wheel: opens and closes, the game's input is off meanwhile and comes back.
        ok &= _check(bool(_wait(lambda: _em(c)["free"], 5)), "the client may open the wheel")
        vk = _em(c)["vk"]
        c.call("emote_key", vk=vk)
        ok &= _check(bool(_wait(lambda: _em(c)["open"] and _chat(c)["input_off"], 3)), f"{key} opens the wheel, the game's input is off")
        c.call("emote_point", slot=8)
        time.sleep(0.3)
        text = _em(c)["wheel_text"]
        ok &= _check("Hug" in text and "with host" in text, f"it offers interactions with the host: {text!r}")
        time.sleep(0.5)
        winshot.capture_png(winshot.main_window(cp.pid), str(qc.RUNS / "client" / "emote_wheel.png"))
        for close, name in ((VK_ESCAPE, "Esc"), (vk, key)):
            if not _em(c)["open"]:
                c.call("emote_key", vk=vk)
            c.call("emote_key", vk=close)
            ok &= _check(bool(_wait(lambda: not _em(c)["open"] and not _chat(c)["input_off"] and _em(c)["free"], 3)), f"{name} closes it, the input and the mouse are back")
        c.call("emote_key", vk=vk, away=True)
        ok &= _check(bool(_wait(lambda: not _em(c)["open"] and not _chat(c)["input_off"], 3)), f"switching to another window with {key} down closes it")
        c.call("emote_key", vk=vk)
        ok &= _check(bool(_wait(lambda: _em(c)["open"], 3)), f"back in the game, the first press of {key} opens it again")
        c.call("emote_key", vk=VK_ESCAPE)
        _wait(lambda: not _em(c)["open"] and _em(c)["free"], 3)
        c.call("emote_key", vk=vk)
        time.sleep(0.2)
        c.call("emote_point", slot=0, click=True)
        ok &= _check(bool(_wait(lambda: _shown(h, 1) == WAVE and _shown(c, 1) == WAVE, 3)), "a click on the first slice waves, on both")
        ok &= _check(not _em(c)["open"] and "You wave." in _em(c)["text"], "the wheel closed and confirms it")
        c.call("emote_key", vk=VK_RETURN)
        time.sleep(0.3)
        c.call("emote_key", vk=vk)
        ok &= _check(_chat(c)["open"] and not _em(c)["open"], "no wheel while the chat line is open")
        c.call("emote_key", vk=VK_ESCAPE)
        _wait(lambda: not _chat(c)["open"] and not _chat(c)["input_off"], 3)

        # Looping emotes end when the player moves.
        time.sleep(1)
        c.call("emote", id=SIT)
        ok &= _check(bool(_wait(lambda: _em(h)["looping"].get("1") == SIT and _em(c)["looping"].get("1") == SIT, 3)), "the client sits")
        time.sleep(1.5)
        ok &= _check(_em(h)["looping"].get("1") == SIT, "and stays seated while standing still")
        _face(h, c, 2.0)
        ok &= _check(bool(_wait(lambda: not _em(h)["looping"] and not _em(c)["looping"], 3)), "moving ends it for both")

        # Pat, high five, hug.
        c.call("emote", id=PAT, target=0)
        ok &= _check(bool(_wait(lambda: _shown(h, 1) == PAT and _shown(h, 0) == PATTED and _shown(c, 0) == PATTED, 3)), "the client pats the host")
        ok &= _check(_has_line(h, "client pats your head."), "the host reads who did")
        h.call("emote", id=HIGH_FIVE, target=1)
        ok &= _check(bool(_wait(lambda: _em(c)["asked_by"] == 0 and "wants to high five" in _em(c)["text"], 3)), f"asked first: {_em(c)['text']!r}")
        ok &= _check(_shown(h, 0) != HIGH_FIVE, "nothing plays before the answer")
        c.call("emote_key", vk=vk)
        ok &= _check(bool(_wait(lambda: all(_shown(x, p) == HIGH_FIVE for x in (h, c) for p in (0, 1)), 3)), f"{key} agrees: both play it")
        time.sleep(1)
        c.call("emote", id=HUG, target=0)
        ok &= _check(bool(_wait(lambda: _em(h)["asked_by"] == 1, 3)), "the client asks for a hug")
        time.sleep(7)
        ok &= _check(_em(h)["asked_by"] == -1 and _shown(h, 1) != HUG, "without an answer it goes away")

        # Too far, and switched off.
        _face(h, c, 8.0)
        c.call("emote", id=PAT, target=0)
        ok &= _check(bool(_wait(lambda: "too far away" in _em(c)["text"], 2)), "too far away to pat")
        _face(h, c)
        h.call("tweaks", set={"emotes": 0})
        time.sleep(1)
        before = _inv(c)["carrots"]
        c.call("emote", id=HUG, target=0)
        ok &= _check(bool(_wait(lambda: "busy" in _em(c)["text"], 2)) and _em(h)["asked_by"] == -1 and _inv(c)["carrots"] == before,
                     "switched off by the host's player: requests are refused")
        h.call("tweaks", set={"emotes": 1})
        time.sleep(1)

        # Giving carrots. The total and the fields' progress never change.
        for ctl in (h, c):
            ctl.call("set_inv", carrots=0)
        time.sleep(1)
        c.call("emote", id=GIVE, target=0)
        ok &= _check("no carrots" in _em(c)["text"], "nothing to give")
        ok &= _check(_em(h)["room"], "an empty host has room")
        cap = _fill(h)
        _log(f"a player carries {cap} carrots")
        h.call("set_inv", carrots=0)
        h.call("collect", field=35, amount=min(4, cap - 1))
        h.call("collect", field=0, amount=1)
        c.call("collect", field=35, amount=1)
        progress = [_world(x)["fields"] for x in (h, c)]
        want = {}

        def count() -> None:
            hi, ci = _inv(h), _inv(c)
            want.update(total=hi["carrots"] + ci["carrots"], h=hi["carrots"], c=ci["carrots"],
                        fields=[a + b for a, b in zip(hi["carrots_by_field"], ci["carrots_by_field"])])

        def same(what: str) -> bool:
            good = _check(_settled(h, c), f"{what}: finished on both sides")
            hi, ci = _inv(h), _inv(c)
            sums = [a + b for a, b in zip(hi["carrots_by_field"], ci["carrots_by_field"])]
            good &= _check(hi["carrots"] + ci["carrots"] == want["total"] and sums == want["fields"],
                           f"{what}: host {hi['carrots']} + client {ci['carrots']} = {want['total']}, by field too")
            return good & _check(all(a == b for a, b in (_carried(h), _carried(c))), f"{what}: totals and fields agree")

        count()
        moved = min(10, want["h"], cap - want["c"])
        h.call("emote", id=GIVE, target=1)
        ok &= same("the host gives")
        ok &= _check(_inv(c)["carrots"] == want["c"] + moved and _shown(c, 0) == GIVE, f"the client got {moved} and saw it")
        ok &= _check(_has_line(c, f"host gives you {'a carrot' if moved == 1 else f'{moved} carrots'}."), "the client reads it")
        count()
        moved = min(10, want["c"], cap - want["h"])
        c.call("emote", id=GIVE, target=0)
        ok &= same("the client gives")
        ok &= _check(_inv(h)["carrots"] == want["h"] + moved, f"the host got {moved}")
        ok &= _check([_world(x)["fields"] for x in (h, c)] == progress, "the fields' progress didn't move")

        # A full receiver.
        _fill(h)
        if _inv(c)["carrots"] == 0:
            c.call("collect", field=0, amount=1)
        count()
        time.sleep(1)
        c.call("emote", id=GIVE, target=0)
        ok &= same("a full receiver")
        ok &= _check(_inv(c)["carrots"] == want["c"], "the client kept its carrots")

        # Cut off halfway: the client gives while the host hangs, then joins again.
        h.call("set_inv", carrots=sum(_inv(h)["carrots_by_field"][1:]))  # room again: set_inv takes them from field 0
        time.sleep(1)
        count()
        r0 = _net(c).get("reconnects", 0)
        _face(h, c)
        _suspend(hp.pid, True)
        try:
            c.call("emote", id=GIVE, target=0)
            ok &= _check(_inv(c)["carrots"] == max(0, want["c"] - 10) and _em(c)["open_gifts"] == 1, "given while the host hangs: on their way")
            c.call("emote_key", vk=vk)
            c.wait_for(lambda s: (s.get("net") or {}).get("lost"), "the client notices the host is gone", timeout=30)
        finally:
            _suspend(hp.pid, False)
        c.wait_for(lambda s: (s.get("net") or {}).get("reconnects", 0) > r0 and _joined(s), "the client is back", timeout=240)
        ok &= same("after the host hung")
        ok &= _check(bool(_wait(lambda: not _em(c)["open"] and not _chat(c)["input_off"], 5)), "the wheel that was open didn't stay, the input is back")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        for p in (hp, cp):
            if p is not None:
                try:
                    _suspend(p.pid, False)
                except OSError:
                    pass
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
