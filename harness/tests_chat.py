"""Chat and versions: messages both ways, real typing in the game window, join/leave lines, an old mod turned away."""
from __future__ import annotations

import re
import socket
import time

import qc
import winshot
from tests import _check, _dist, _log, _peer, _wait, start_pair

VK_RETURN, VK_ESCAPE, VK_SPACE = 0x0D, 0x1B, 0x20
PROTOCOL = int(re.search(r"ProtocolVersion = (\d+);", (qc.ROOT / "src" / "qcmp" / "Net.cs").read_text(encoding="utf-8")).group(1))


def _chat(ctl) -> dict:
    return ctl.call("chat_state").get("chat") or {}


def _has_line(ctl, text: str, who: str | None = None) -> bool:
    return any(l["text"] == text and (who is None or l["who"] == who) for l in _chat(ctl).get("lines", []))


def _count(ctl, text: str) -> int:
    return sum(l["text"] == text for l in _chat(ctl).get("lines", []))


def _type(hwnd: int, text: str, hold: float = 0.06) -> None:
    for ch in text:
        winshot.key(hwnd, VK_SPACE if ch == " " else ord(ch.upper()), hold=hold)


def other_versions_turned_away(ctl, port: int) -> bool:
    """Players with other versions knock. The answer names the version they need, with nothing behind it: 1.0.2 would take that for
    the host's mods. The host's player hears of it too."""
    text = lambda t: bytes([len(t)]) + t.encode()
    want = bytes([9, PROTOCOL]) + text(f"{qc.mod_version()} (github.com/{qc.repository().split('/')[0]})")
    ok = True
    for version, hello in (("1.0.2", bytes([1, 17]) + text("Old Ben") + text("1.0.2") + bytes(32) + bytes(4)),
                           ("1.0.2.3", bytes([1, 17]) + text("Bea") + text("1.0.2.3") + bytes(32) + bytes(4) + bytes([0, 1])),
                           ("0.x", bytes([1, 2]) + text("Kim")),
                           ("the original's next", bytes([1, 18]) + text("Lou") + text("1.0.3"))):
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            s.settimeout(3)
            try:
                s.sendto(hello, ("127.0.0.1", port))
                got = s.recvfrom(2048)[0]
            except OSError as e:
                got = repr(e).encode()
        ok &= _check(got == want, f"{version} is told which version it needs ({got})")
    line = f"Old Ben couldn't join: their multiplayer mod is version 1.0.2, yours is {qc.mod_version()}. Everyone needs the newest QCMP-Setup.exe from github.com/{qc.repository()}."
    return _check(bool(_wait(lambda: _has_line(ctl, line), 5)), "and the host reads who couldn't join and why") and ok


def test_chat(keep: bool = False) -> bool:
    ok = True
    hp, cp, h, c = start_pair()
    try:
        h.wait_for(lambda s: (p := _peer(s, 1)) is not None and p["in_game"], "host sees client", 30)
        c.wait_for(lambda s: (p := _peer(s, 0)) is not None and p["in_game"], "client sees host", 30)
        version = qc.mod_version()
        hs, cs = h.call("state"), c.call("state")
        ok &= _check(hs.get("version") == version and cs.get("version") == version, f"both copies run {version}")
        ok &= _check(cs["net"].get("host_version") == version, "the client knows the host's version")
        ok &= _check((_peer(hs, 1) or {}).get("version") == version, "the host knows the client's version")
        ok &= _check(bool(_wait(lambda: _has_line(h, "client joined the game."), 10)), "host: 'client joined' line")

        # Messages both ways, through the control port. Tags and odd characters arrive as typed.
        ok &= _check(h.call("chat_send", text="hello from the host")["sent"], "host sends")
        ok &= _check(bool(_wait(lambda: _has_line(c, "hello from the host", "host"), 5)), "client got the host's line")
        tricky = "<b>not bold</b> é ü ñ " + "x" * 250
        c.call("chat_send", text=tricky)
        want = tricky[:200].strip()
        ok &= _check(bool(_wait(lambda: _has_line(h, want, "client"), 5)), "host got the client's line, as typed, cut at 200")
        ok &= _check(not c.call("chat_send", text="   ")["sent"], "an empty line isn't sent")

        # Real typing in the client's window: Enter, letters, Enter. Typing w must not walk the player.
        hwnd = winshot.main_window(cp.pid)
        winshot.key(hwnd, VK_RETURN)
        st = _wait(lambda: (x := _chat(c)).get("open") and x.get("input_off") and x, 3) or {}
        ok &= _check(bool(st.get("open")) and bool(st.get("input_off")), "Enter opens the chat and the game's input goes off")
        before = c.call("state")["player"]["pos"]
        _type(hwnd, "www hi", hold=0.25)
        time.sleep(0.5)
        after = c.call("state")["player"]["pos"]
        ok &= _check(_chat(c).get("draft") == "www hi", f"the line reads 'www hi' (got '{_chat(c).get('draft')}')")
        ok &= _check(_dist(before, after) < 0.2, f"typing didn't move the player ({_dist(before, after):.2f} m)")
        out = qc.RUNS / "client" / "chat.png"
        winshot.capture_png(hwnd, str(out))
        _log(f"screenshot {out}")
        winshot.key(hwnd, VK_RETURN)
        ok &= _check(bool(_wait(lambda: _has_line(h, "www hi", "client"), 5)), "Enter sent the typed line to the host")
        st = _wait(lambda: (x := _chat(c)) and not x.get("open") and not x.get("input_off") and x, 3) or {}
        ok &= _check(st != {} and not st.get("open"), "the chat closed and the game's input is back")
        time.sleep(0.5)
        ok &= _check(_chat(c).get("input_text") == "", "the typing line ('Say: ...') is gone after sending")
        out = qc.RUNS / "client" / "chat_sent.png"
        winshot.capture_png(hwnd, str(out))
        _log(f"screenshot {out}")
        # Names in each player's colour: the host's and the client's differ, and every game agrees on them.
        lines = _chat(c).get("lines", []) + _chat(h).get("lines", [])
        host_colors = {l.get("color") for l in lines if l["who"] == "host"}
        client_colors = {l.get("color") for l in lines if l["who"] == "client"}
        ok &= _check(len(host_colors) == 1 and len(client_colors) == 1 and host_colors != client_colors
                     and None not in host_colors | client_colors,
                     f"chat names are coloured per player (host {host_colors}, client {client_colors})")

        # Esc cancels: nothing sent, and the pause menu doesn't open.
        winshot.key(hwnd, VK_RETURN)
        _wait(lambda: _chat(c).get("open"), 3)
        _type(hwnd, "no")
        winshot.key(hwnd, VK_ESCAPE)
        time.sleep(1.0)
        ok &= _check(not _chat(c).get("open"), "Esc closes the chat")
        ok &= _check(not _has_line(h, "no", "client"), "Esc didn't send")
        ok &= _check(not c.call("state")["mp"]["panel_visible"] and _chat(c).get("can_open"),
                     "Esc didn't open the pause menu (the cursor is still locked)")

        # The player walks again.
        before = c.call("state")["player"]["pos"]
        winshot.key(hwnd, winshot.at("W"), hold=0.8)
        time.sleep(0.5)
        moved = _dist(before, c.call("state")["player"]["pos"])
        ok &= _check(moved > 0.5, f"W walks again after chatting ({moved:.2f} m)")

        ok &= other_versions_turned_away(h, 1234)

        # The client goes away (its PC hangs past the timeout): the host gets a line.
        from tests_safety import _mod_log, _suspend

        # Counted in the log: the chat keeps 60 lines, and in a long run an older line like this one goes for each new one.
        left0 = _mod_log("host").count("chat: * client left the game.")
        _suspend(cp.pid, True)
        try:
            ok &= _check(bool(_wait(lambda: _mod_log("host").count("chat: * client left the game.") > left0, 20)), "host: 'client left' line")
            ok &= _check(_has_line(h, "client left the game."), "and it is in the chat")
        finally:
            _suspend(cp.pid, False)
        ok &= _check("chat: client: www hi" in _mod_log("host"), "the host's log has the chat")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
