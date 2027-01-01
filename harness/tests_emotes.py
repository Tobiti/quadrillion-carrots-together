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


def test_emotepad(keep: bool = False) -> bool:
    """The wheel with a controller (pad.py): the game gets nothing of what the sticks and buttons do on it, neither while it is open
    nor just after, and everything again then."""
    from pad import AIRBORNE, CROUCHED, Pad
    ok = True
    hp = cp = h = c = None
    try:
        qc.kill_all()
        hp, h = _start_host(fresh=True)
        cp, c = _start_client()
        for ctl in (h, c):
            ctl.call("tweaks", set={"emotes": 1, "chat": 1})
        ok &= _check(bool(_wait(lambda: _em(h)["ready"] and _em(c)["ready"], 20)), "both inventories and their gifts are known")
        used = set(c.call("emote_bindings")["pad"])
        walking = {b.split("/", 1)[1] for b in used if b.split("/")[0] in ("Player", "HUD")}
        taken = walking & {"dpad/up", "dpad/left", "dpad/right", "rightStickPress", "leftTrigger", "dpad"}
        ok &= _check("rightTrigger" in walking and not taken, f"the game uses none of the buttons offered for it: {sorted(walking)}")
        _face(h, c)
        pad = Pad(c)
        pad.let_go()
        me = lambda: c.call("state")["player"]
        turned = lambda a, b: abs((b["yaw"] - a["yaw"] + 180) % 360 - 180) + abs(b["pitch"] - a["pitch"])
        back = lambda what: _check(bool(_wait(lambda: not _em(c)["actions_off"] and not _chat(c)["input_off"] and _em(c)["free"], 3)), f"{what}: the game has the controller back")
        ok &= _check(bool(_wait(lambda: _em(c)["free"], 5)), "the client may open the wheel")

        # Pressed shortly: it stays open.
        was = me()
        pad.press("up")
        s = _em(c)
        ok &= _check(s["open"] and s["by_pad"] and s["actions_off"], f"up opens the wheel, the game's own actions are off: {s['wheel_text']!r}")
        ok &= _check("and press A" in s["wheel_text"], "it says which button chooses")
        slices = max(6, len(s["on_page"]))
        pad.hold(400, right=(1, 0))
        time.sleep(0.2)
        s = _em(c)
        ok &= _check(s["point"] == round(slices / 4), f"the right stick points at slice {s['point']} of {slices}")
        time.sleep(0.5)
        ok &= _check(_em(c)["point"] == s["point"], "which stays when the stick goes back")
        pad.hold(400, left=(0, 1), buttons=["rb"])
        time.sleep(0.6)
        s, now = _em(c), me()
        ok &= _check(s["point"] in (0, -1) and s["open"], f"the left one points too: {s['point']}")
        ok &= _check(turned(was, now) < 0.5 and abs(now["pos"][0] - was["pos"][0]) + abs(now["pos"][2] - was["pos"][2]) < 0.1 and now["tool"] == was["tool"],
                     f"the player neither turned, walked nor changed the tool: {was} {now}")
        winshot.capture_png(winshot.main_window(cp.pid), str(qc.RUNS / "client" / "emote_wheel_pad.png"))
        pad.hold(300, left=(0, 1))  # on the first slice again, whatever RB did
        time.sleep(0.5)
        pad.press("a", 300)
        ok &= _check(bool(_wait(lambda: _shown(h, 1) == WAVE and _shown(c, 1) == WAVE, 3)), "A waves, on both")
        ok &= back("after A")
        ok &= _check(not _em(c)["open"] and not me()["flags"] & AIRBORNE, "the wheel is closed, and the player didn't jump")

        # B closes it, and so does the button that opened it.
        for button in ("b", "up"):
            pad.press("up")
            ok &= _check(_em(c)["open"], "up opens it again")
            pad.press(button, 300)
            ok &= _check(not _em(c)["open"] and not me()["flags"] & CROUCHED, f"{button} closes it, and the player doesn't crouch")
            ok &= back(f"after {button}")

        # Held: point and let go. The stick is still pushed as the wheel closes, and the view doesn't turn with it.
        time.sleep(1)
        was = me()
        for _ in range(4):
            pad.hold(400, ["up"], right=(0, 1))
            time.sleep(0.15)
        open_then = _em(c)["open"]
        pad.hold(400, right=(0, 1))
        time.sleep(0.25)
        now, s = me(), _em(c)
        ok &= _check(open_then and not s["open"] and turned(was, now) < 0.5, f"held and let go it closes, and the view stays while the stick is pushed: {turned(was, now):.1f} degrees")
        ok &= _check("You wave." in s["text"], f"it chose what the stick pointed at: {s['text']!r}")
        ok &= back("once the stick is let go")
        was = me()
        pad.hold(300, right=(1, 0))
        time.sleep(0.5)
        ok &= _check(turned(was, me()) > 5, f"and the stick turns the view: {turned(was, me()):.0f} degrees")
        pad.press("a")
        ok &= _check(bool(_wait(lambda: not me()["flags"] & AIRBORNE, 3)), "back on the ground")

        # Asked for a high five: the same button agrees, and opens no wheel.
        _face(h, c)
        h.call("emote", id=HIGH_FIVE, target=1)
        ok &= _check(bool(_wait(lambda: _em(c)["asked_by"] == 0, 3)), "the host asks for a high five")
        s = _em(c)
        ok &= _check("D-pad up" in s["text"], f"the question names the button: {s['text']!r}")
        pad.press("up")
        ok &= _check(bool(_wait(lambda: all(_shown(x, p) == HIGH_FIVE for x in (h, c) for p in (0, 1)), 3)) and not _em(c)["open"], "up agrees: both play it")

        # In a menu it is the menu's.
        for button, menu in (("start", "the pause menu"), ("select", "the map")):
            pad.press(button)
            ok &= _check(bool(_wait(lambda: not _em(c)["walks"], 4)), f"{button} opens {menu}")
            time.sleep(0.5)
            pad.press("up")
            s = _em(c)
            ok &= _check(not s["open"], f"up opens no wheel there (the chat would take the player for walking: {s['free']})")
            for close in ("b", button):
                if not _em(c)["walks"]:
                    pad.press(close)
                    _wait(lambda: _em(c)["walks"], 3)
            ok &= _check(_em(c)["walks"], f"{menu} is closed again")

        # While the player types, the controller is the chat's: nothing of it gets to the game, and B closes the line like Esc.
        ok &= _check(bool(_wait(lambda: _em(c)["free"] and me()["flags"] & AIRBORNE == 0, 5)), "walking again")
        was = me()
        c.call("emote_key", vk=VK_RETURN)
        ok &= _check(bool(_wait(lambda: _chat(c)["open"] and _em(c)["actions_off"], 3)), "Enter opens the chat, and the game's own actions are off")
        pad.hold(600, left=(0, 1), right=(1, 0))
        time.sleep(0.7)
        for button in ("a", "up", "lb"):
            pad.press(button)
        now = me()
        ok &= _check(turned(was, now) < 0.5 and abs(now["pos"][0] - was["pos"][0]) + abs(now["pos"][2] - was["pos"][2]) < 0.1 and not now["flags"] & AIRBORNE and now["tool"] == was["tool"],
                     f"the player neither walked, turned, jumped nor changed the tool: {was} {now}")
        ok &= _check(_chat(c)["open"] and not _em(c)["open"], "the line is still open, and no wheel")
        pad.press("b", 300)
        ok &= _check(not _chat(c)["open"] and not me()["flags"] & CROUCHED, "B closes it, and the player doesn't crouch")
        ok &= back("after B in the chat")
        was = me()
        pad.hold(300, right=(1, 0))
        time.sleep(0.5)
        ok &= _check(turned(was, me()) > 5, f"and the stick turns the view: {turned(was, me()):.0f} degrees")
        c.call("emote_key", vk=VK_RETURN)
        _wait(lambda: _chat(c)["open"], 3)
        c.call("emote_key", vk=VK_ESCAPE)
        ok &= back("after Esc in the chat")

        # The keyboard as before, with a controller there.
        c.call("emote_key", vk=_em(c)["vk"])
        ok &= _check(bool(_wait(lambda: _em(c)["open"] and not _em(c)["by_pad"], 3)) and "and click" in _em(c)["wheel_text"], "the key still opens the wheel for the mouse")
        c.call("emote_key", vk=VK_ESCAPE)
        ok &= back("after Esc")
    except Exception as e:  # noqa: BLE001
        import traceback
        _log(f"FAIL: {e}\n{traceback.format_exc()}")
        ok = False
    finally:
        try:
            if c:
                c.call("pad", on=False)
        except OSError as e:
            _log(f"note: {e!r}")
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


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
