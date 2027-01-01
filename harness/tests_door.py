"""Who may come into a game hosted by IP address: its password, and players the host removed."""
import hashlib
import hmac
import socket
import time

import qc
import winshot
from pad import Pad
from tests import CLIENT_CTRL, HOST_CTRL, _check, _continue_game, _in_gameplay, _kill_proc, _log, _mp, _new_game, _real_click, _skip, _stand_up, _to_menu, _wait, _wait_for_field
from tests_chat import PROTOCOL, other_versions_turned_away
from tests_safety import _joined, _mod_log

PORT, PASSWORD = qc.IP_PORT, "Möhre 7!"
TURNED_AWAY, OTHER_MODS, PASSWORD_ASKED, WRONG_PASSWORD = 11, 2, 3, 4  # Net.MsgType and Net.Refusal
SETS, CHANGES, TYPES = "Set a password", "Change the password", "Type the password"
REMOVES, BACK = "Remove a player", "Let removed players back in"


class Stranger:
    """Someone else's PC, as far as the first message goes."""

    def __init__(self):
        self.s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.s.settimeout(1.5)

    def hello(self, answer: bytes = b"") -> bytes:
        """The host's answer ("" = none)."""
        text = lambda t: bytes([len(t)]) + t.encode()
        data = bytes([1, PROTOCOL]) + text("Stranger") + text("1.0.2") + bytes([7] * 32) + (1234).to_bytes(4, "little")
        self.s.sendto(data + bytes([len(answer)]) + answer, ("127.0.0.1", PORT))
        try:
            return self.s.recvfrom(2048)[0]
        except OSError:
            return b""


def _signed(password: str, asked: bytes) -> bytes:
    return hmac.new(password.encode(), asked[2:], hashlib.sha256).digest()


def _strangers(h) -> bool:
    ok = other_versions_turned_away(h, PORT)  # not asked for a password: 1.0.2 knows nothing about those
    who = Stranger()
    asked = who.hello()
    ok &= _check(asked[:2] == bytes([TURNED_AWAY, PASSWORD_ASKED]) and len(asked) == 18, f"asked for the password ({asked.hex()})")
    ok &= _check(PASSWORD.encode() not in asked, "which isn't in the question")
    wrong = who.hello(_signed(PASSWORD.lower(), asked))
    ok &= _check(wrong[:2] == bytes([TURNED_AWAY, WRONG_PASSWORD]), "a wrong one is refused")
    ok &= _check(who.hello(_signed(PASSWORD, asked)) == b"", "and no other is looked at right after it")
    ok &= _check(Stranger().hello(_signed(PASSWORD, asked))[:2] != bytes([TURNED_AWAY, OTHER_MODS]), "an answer meant for someone else doesn't open it")
    time.sleep(2.2)
    # With the right one the next thing is the mods, and these are made up.
    reply = _wait(lambda: who.hello(_signed(PASSWORD, asked)), 6) or b""
    ok &= _check(reply[:2] == bytes([TURNED_AWAY, OTHER_MODS]), f"the right one gets past the door ({reply[:2].hex()}, {len(reply)} bytes)")
    ok &= _check(not h.call("state")["net"]["peers"], "none of them is in the game")
    return ok


def _older_host(proc, c, status) -> bool:
    """Our player joins a host with 1.0.2, as far as that one's answer goes."""
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as host:
        host.bind(("127.0.0.1", PORT + 1))
        host.settimeout(5)
        c.call("mp_join_ip", address=f"127.0.0.1:{PORT + 1}")
        try:
            hello, who = host.recvfrom(2048)
            host.sendto(bytes([9, 17, 5]) + b"1.0.2", who)
        except OSError as e:
            hello = repr(e).encode()
        ok = _check(hello[:2] == bytes([1, PROTOCOL]), f"a host with 1.0.2 sees another version ({hello[:12].hex()})")
        want = (f"127.0.0.1:{PORT + 1} has multiplayer mod version 1.0.2 and you have {qc.mod_version()}: everyone needs the same version. "
                f"Update with the newest QCMP-Setup.exe from github.com/{qc.repository()}.")
        ok &= _check(bool(_wait(lambda: want in status(c), 5)), f"and our player is told what to do ({status(c)!r})")
        winshot.capture_png(winshot.main_window(proc.pid), str(qc.RUNS / "client" / "other-version.png"))
    c.call("mp_leave")
    c.wait_for(lambda s: (s.get("mp") or {}).get("phase") == "Idle", "left that one", timeout=10)
    return ok


def _type(proc, ctl, line: str, text: str) -> None:
    """Clicks the line for a password and types, with the real mouse and keyboard where that works."""
    try:
        _real_click(proc, ctl, line)
        if _wait_for_field(ctl):
            hwnd = winshot.main_window(proc.pid)
            winshot.type_text(hwnd, text)
            time.sleep(0.5)
            if ctl.call("chat_state")["chat"]["draft"] == text:
                winshot.key(hwnd, 0x0D)
                _log(f"typed with the real keyboard in '{line}'")
                return
    except Exception as e:  # noqa: BLE001
        _log(f"real input on '{line}' failed: {e}")
    _skip(f"typing with the real keyboard in '{line}'")
    ctl.call("mp_type_password", text=text, enter=True)


def test_door(keep: bool = False) -> bool:
    ini = qc.GAME_DIR / "QCMP" / "qcmp.ini"
    before = ini.read_bytes()
    ok = True
    status = lambda ctl: _mp(ctl).get("panel_status") or ""
    buttons = lambda ctl: _mp(ctl).get("panel_buttons") or []
    env = {"QCMP_PORT": str(PORT), "QCMP_TIMEOUT": "4"}

    def at_menu(proc, port: int, x: int):
        ctl = qc.Ctl(port).connect(120)
        ctl.wait_for(lambda s: s.get("scene") == "Menu" and (s.get("mp") or {}).get("panel_visible"), "menu", timeout=120)
        win = winshot.main_window(proc.pid)
        winshot.move_window(win, x, 40)
        winshot.focus(win)
        winshot.click(win, 480, 470)  # Unity swallows the first click after launch
        return ctl

    try:
        hp, cp = qc.launch("steam", HOST_CTRL, "host", extra_env=env), qc.launch("steam", CLIENT_CTRL, "client", extra_env=env)
        h, c = at_menu(hp, HOST_CTRL, 0), at_menu(cp, CLIENT_CTRL, 960)
        time.sleep(1)

        # A controller doesn't get at the menu while an address is typed. B closes the box like Esc, and then the menu has it back.
        press = lambda *b, **kw: (c.call("pad", ms=150, buttons=list(b), **kw), time.sleep(0.5))
        press()
        c.call("mp_button", label="Join by IP address")
        ok &= _check(bool(_wait(lambda: _mp(c).get("panel_open"))), "the screen opens")
        c.call("mp_type_address", text="10.0.0.1")
        off = lambda: c.call("chat_state")["chat"]["actions_off"]
        ok &= _check(bool(_wait(off, 4)), "while an address is typed, the menu gets nothing of a controller")
        was = buttons(c)
        press("a")
        press("down")
        ok &= _check(_mp(c).get("panel_open") and buttons(c) == was and c.call("chat_state")["chat"]["draft"] == "10.0.0.1", f"the box is still open ({buttons(c)})")
        press("b")
        ok &= _check(bool(_wait(lambda: not c.call("chat_state")["chat"]["open"] and not off(), 4)) and _mp(c).get("panel_open"), "B closes the box, but not the screen")
        press("b")
        ok &= _check(bool(_wait(lambda: not _mp(c).get("panel_open"), 4)), "the next B closes the screen: the menu has the controller back")
        c.call("pad", on=False)

        h.call("mp_button", label="Host a game")
        ok &= _check(bool(_wait(lambda: _mp(h).get("panel_open"))), "the host's screen opens")
        h.call("mp_press", label="Host a game")
        ok &= _check(bool(_wait(lambda: SETS in buttons(h))) and "No password" in status(h), f"a password can be set before hosting ({buttons(h)})")
        # In UTF-8 the last letter ends with a byte that is a space elsewhere: all of it has to go for the next password.
        _type(hp, h, SETS, "Voilà")
        ok &= _check(bool(_wait(lambda: CHANGES in buttons(h))), f"then it can be changed ({buttons(h)})")
        _type(hp, h, CHANGES, PASSWORD)
        ok &= _check(bool(_wait(lambda: f"Password for your friends: {PASSWORD}" in status(h))), f"the host sees it ({status(h)!r})")
        line = next((x.strip() for x in ini.read_bytes().split(b"\n") if x.startswith(b"password")), b"")
        ok &= _check(line.split(b"  ")[0].rstrip(b" ") == f"password = {PASSWORD}".encode(), f"it is in qcmp.ini for next time ({line})")
        h.call("mp_press", label="Host by IP address")
        h.wait_for(lambda s: (s.get("mp") or {}).get("phase") == "Hosting", "hosting by IP", timeout=10)
        ok &= _check(bool(_wait(lambda: PASSWORD in status(h))), "and while hosting")
        winshot.capture_png(winshot.main_window(hp.pid), str(qc.RUNS / "host" / "password.png"))
        ok &= _strangers(h)
        ok &= _older_host(cp, c, status)
        _new_game(h, "host")
        _stand_up("host", hp, h)

        c.call("mp_join_ip", address="127.0.0.1")
        ok &= _check(bool(_wait(lambda: "The host set a password" in status(c) and TYPES in buttons(c), 10)), f"the client is asked for it ({status(c)!r})")
        _wait(lambda: _mp(c).get("panel_open"))
        _type(cp, c, TYPES, "Karotte")
        ok &= _check(bool(_wait(lambda: "That's not the password." in status(c), 6)), f"a wrong one is refused ({status(c)!r})")
        winshot.capture_png(winshot.main_window(cp.pid), str(qc.RUNS / "client" / "password.png"))
        _type(cp, c, TYPES, PASSWORD)
        c.wait_for(_joined, "the client joined with the password", timeout=120)
        ok &= _check(bool(_wait(lambda: h.call("state")["net"]["peers"], 10)), "with the right one it is in the host's world")

        # A break in the connection: nobody has to type it again.
        reconnects = c.call("state")["net"].get("reconnects")
        c.call("tune", sim_kbps=1000, sim_loss=1.0)  # until the host has given it up too
        lost = _wait(lambda: not c.call("state")["net"]["connected"] and not h.call("state")["net"]["peers"], 25)
        c.call("tune", sim_kbps=0, sim_loss=0)
        c.wait_for(_joined, "the client is back after a break", timeout=120)
        ok &= _check(bool(lost) and not _mp(c).get("error"), f"after a lost connection it is back without being asked (reconnects {reconnects} -> {c.call('state')['net'].get('reconnects')})")

        # The host's game crashes and comes back, with the password from qcmp.ini.
        h.call("save")
        time.sleep(1)
        _kill_proc(hp)
        c.wait_for(lambda s: s["net"]["lost"], "the client misses the host", timeout=20)
        hp = qc.launch("steam", HOST_CTRL, "host", extra_env=env)
        h = at_menu(hp, HOST_CTRL, 0)
        h.call("mp_host_ip")
        _continue_game(h)
        shown = set()
        back = _wait(lambda: _joined(c.call("state")) or shown.add(status(c)), 60)
        ok &= _check(bool(back) and not any("password" in s for s in shown), f"after a crash of the host it is back without being asked ({shown})")

        name = _wait(lambda: next((p["name"] for p in h.call("state")["net"]["peers"] if p.get("name")), None), 10)
        Pad(h).pause_menu(True)
        ok &= _check(bool(_wait(lambda: REMOVES in buttons(h))), f"the host can remove a player ({buttons(h)})")
        h.call("mp_button", label=REMOVES)
        _wait(lambda: _mp(h).get("panel_open"))
        h.call("mp_press", label=REMOVES)
        ok &= _check(bool(_wait(lambda: name in buttons(h))), f"and chooses who ({buttons(h)})")
        winshot.capture_png(winshot.main_window(hp.pid), str(qc.RUNS / "host" / "remove.png"))
        h.call("mp_press", label=name)
        ok &= _check(bool(_wait(lambda: not h.call("state")["net"]["peers"], 5)), "the client is out")
        ok &= _check(bool(_wait(lambda: _mp(c)["phase"] == "Idle" and "removed you from the game" in _mp(c)["error"], 8)), f"it is told why ({_mp(c)['error']!r})")
        ok &= _check(_in_gameplay(c.call("state")), "and can play on alone")
        ok &= _check(bool(_wait(lambda: BACK in buttons(h) and REMOVES not in buttons(h))), f"the host could let it back in ({buttons(h)})")

        _to_menu(c, "client")
        c.call("mp_join_ip", address="127.0.0.1")
        ok &= _check(bool(_wait(lambda: _mp(c)["phase"] == "Idle" and "removed you from the game" in _mp(c)["error"], 10)), f"it doesn't get in again ({_mp(c)['error']!r})")
        ok &= _check(not h.call("state")["net"]["peers"], "the host is still alone")
        h.call("mp_press", label=BACK)
        c.call("mp_join_ip", address="127.0.0.1")
        ok &= _check(bool(_wait(lambda: TYPES in buttons(c), 10)), "let back in: it is asked for the password like anyone")
        h.call("mp_type_password", text="", enter=True)
        ok &= _check(bool(_wait(lambda: "No password" in status(h))), "the host takes the password away")
        c.wait_for(_joined, "the client is back in the host's world", timeout=120)
        ok &= _check(True, "and the client, still waiting, comes in without one")
        for tag in ("host", "client"):
            text = _mod_log(tag)
            ok &= _check(bool(text) and PASSWORD not in text, f"no password in the log of the {tag}")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
        ini.write_bytes(before)
    _log("PASS" if ok else "FAIL")
    return bool(ok)
