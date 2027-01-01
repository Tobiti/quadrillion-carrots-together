"""What mods add to a game between two players: emotes on a wheel with pages, with their sounds and texts, and code that
talks to the same mod on the other side. Needs examples/build.cmd's HornExample.zip. Pictures go to runs/."""
from __future__ import annotations

import ctypes
import hashlib
import importlib.util
import shutil
import time

import qc
import winshot
from tests import HOST_CTRL, _check, _log, _start_client, _start_host, _wait
from tests_chat import _chat, _has_line
from tests_emotes import _em, _face, _shown

VK_RIGHT, VK_LEFT, WM_MOUSEWHEEL = 0x27, 0x25, 0x20A
NAME = "EmotesExample"


def _maker():
    spec = importlib.util.spec_from_file_location("make_emotes", qc.ROOT / "examples" / "emotes" / "make.py")
    m = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(m)
    return m


def test_modemotes(keep: bool = False) -> bool:
    folder = qc.MODS
    horn = qc.ROOT / "build" / "examples" / "HornExample.zip"
    if not horn.exists():
        _log(f"FAIL: build {horn} first (examples/build.cmd horn HornExample)")
        return False
    if qc.own_mods():
        _log(f"FAIL: {folder} isn't empty; this test doesn't touch your own mods")
        return False
    if (folder / "data" / "HornExample" / "honks.txt").exists():
        _log("FAIL: HornExample has data here already")
        return False
    folder.mkdir(parents=True, exist_ok=True)
    zips = [folder / f"{NAME}.zip", folder / horn.name]
    ok = True
    try:
        qc.kill_all()
        time.sleep(1)
        # 12 of the game's ("Point here" is no emote, but on the wheel), 4 of the example and 10 more: pages of 12, 12 and 2.
        _maker().make(zips[0], {f"emotes/x{i}.json": (f'{{"name": "Extra {i}", "loop": true, "seconds": 2, "feet": "free", '
                                                      f'"keys": [{{"at": 0, "body": [0, {i}, 0]}}]}}').encode() for i in range(10)})
        shutil.copy2(horn, zips[1])
        (folder / "enabled.txt").write_text("".join(f"{hashlib.sha256(z.read_bytes()).hexdigest()} {z.name}\n" for z in zips))
        hp, h = _start_host(fresh=True)
        cp, c = _start_client()
        for ctl in (h, c):
            ctl.call("tweaks", set={"emotes": 1, "chat": 1})
        ok &= _check(bool(_wait(lambda: _em(h)["ready"] and _em(c)["ready"], 20)), "both have the mods and are ready")
        ids = _em(c)["mod_emotes"]
        ok &= _check(ids == _em(h)["mod_emotes"] and len(ids) == 14, f"the same emotes with the same numbers on both: {len(ids)}")
        bow, cheer, boop, bump = (ids[f"{NAME}/{n}"] for n in ("bow", "cheer", "boop", "fistbump"))
        hwin, cwin = (winshot.main_window(p.pid) for p in (hp, cp))

        def shot(win, name):
            winshot.capture_png(win, str(qc.RUNS / "host" / f"modemotes_{name}.png"))

        # The wheel makes its pages by itself.
        _face(h, c)
        vk = _em(c)["vk"]
        ok &= _check(bool(_wait(lambda: _em(c)["free"], 5)), "the client may open the wheel")
        c.call("emote_key", vk=vk)
        time.sleep(0.5)
        s = _em(c)
        ok &= _check(s["pages"] == 3 and s["page"] == 0 and len(s["on_page"]) == 12 and s["on_page"][11] == "point" and "Page 1 of 3" in s["wheel_text"], f"26 slices: {s['pages']} pages, {s['on_page']}")
        shot(cwin, "page1")
        ctypes.windll.user32.PostMessageW(cwin, WM_MOUSEWHEEL, ctypes.c_size_t((-120 & 0xFFFF) << 16), 0)  # one step towards the player
        ok &= _check(bool(_wait(lambda: _em(c)["page"] == 1, 2, 0.1)), "the mouse wheel turns the page")
        first = _em(c)["on_page"]
        ok &= _check({f"{NAME}/{n}" for n in ("bow", "cheer", "boop", "fistbump")} <= set(first), f"all of the example's are there: {first}")
        c.call("emote_point", slot=first.index(f"{NAME}/bow"))
        time.sleep(0.4)
        text = _em(c)["wheel_text"]
        ok &= _check("Bow" in text and "A deep, polite bow" in text, f"a mod's emote says what it is: {text!r}")
        shot(cwin, "page2")
        c.call("emote_key", vk=VK_RIGHT)
        time.sleep(0.4)
        shot(cwin, "page3")
        ok &= _check(len(_em(c)["on_page"]) == 2, "the last page has the two that are left")
        c.call("emote_point", slot=4, click=True)
        ok &= _check(_em(c)["open"], "a slice without an emote does nothing")
        c.call("emote_key", vk=VK_RIGHT)
        ok &= _check(_em(c)["page"] == 0, "after the last page comes the first")
        c.call("emote_key", vk=VK_LEFT)
        c.call("emote_key", vk=VK_LEFT)
        c.call("emote_point", slot=first.index(f"{NAME}/bow"), click=True)
        ok &= _check(bool(_wait(lambda: _shown(h, 1) == bow and _shown(c, 1) == bow, 3)) and "You bow." in _em(c)["text"], "a click on the second page: the client bows, on both")
        time.sleep(1)
        shot(hwin, "bow")

        # One that goes on, with a sound that does too.
        time.sleep(1.5)
        c.call("emote", id=cheer)
        sounds = lambda ctl: [(v["name"], v["owner"]) for v in _em(ctl)["sounds"]]
        ok &= _check(bool(_wait(lambda: all((f"{NAME}/cheer", 1) in sounds(x) for x in (h, c)), 3)), f"cheering is heard on both: {sounds(h)} {sounds(c)}")
        ok &= _check(all(v["mixer"] for v in _em(h)["sounds"]), "through the game's own volume settings")
        for i in range(3):
            time.sleep(0.27)
            shot(hwin, f"cheer{i}")
        time.sleep(1)
        ok &= _check(_em(h)["looping"].get("1") == cheer and bool(sounds(h)), "and goes on")
        _face(h, c, 2.0)
        ok &= _check(bool(_wait(lambda: not (_em(h)["looping"] or sounds(h) or sounds(c)), 3)), "moving ends both")

        # With another player: at once, or after a yes.
        _face(h, c, 1.7)
        c.call("emote", id=boop, target=0)
        ok &= _check(bool(_wait(lambda: _shown(h, 1) == boop and _shown(h, 0) == boop + 1 and _shown(c, 0) == boop + 1, 3)), "the client boops the host, who has a part of its own")
        time.sleep(0.35)
        shot(hwin, "boop")
        ok &= _check(_has_line(h, "client boops your nose!") and _has_line(c, "You boop host's nose."), "each reads its own line")
        time.sleep(2)
        c.call("emote", id=bump, target=0)
        ok &= _check(bool(_wait(lambda: "client holds out a fist: press" in _em(h)["text"], 3)), f"the host is asked: {_em(h)['text']!r}")
        time.sleep(0.4)
        shot(hwin, "asked")
        h.call("emote_key", vk=_em(h)["vk"])
        ok &= _check(bool(_wait(lambda: all(_shown(x, 1) == bump and _shown(x, 0) == bump + 1 for x in (h, c)), 3)), "accepted: both play it")
        time.sleep(0.4)
        shot(hwin, "bump")
        time.sleep(2)

        # Code: a key here is a sound and a line there.
        _wait(lambda: _em(c)["free"], 5)
        c.call("emote_key", vk=ord("G"))
        ok &= _check(bool(_wait(lambda: _has_line(h, "client honks!"), 3, 0.1)), "G on the client: the host's copy of the mod is told")
        ok &= _check("HornExample/files/horn.wav" in str(sounds(h)) + str(sounds(c)), f"and plays the horn: {sounds(h)} {sounds(c)}")
        ok &= _check((folder / "data" / "HornExample" / "honks.txt").read_text() == "1", "the mod keeps its own file")
        c.call("chat_send", text="/honks")
        c.call("chat_send", text="hello there")
        ok &= _check(bool(_wait(lambda: _has_line(h, "hello there", "client"), 3)) and _has_line(c, "You honked 1 times.") and not _has_line(h, "/honks") and not _has_line(c, "/honks"),
                     "a command in the chat goes to the mod only, other lines go through")
        ok &= _check(not any(_em(x)["sounds_broken"] for x in (h, c)) and not _chat(h)["broken"], "nothing broke")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
            time.sleep(1)
            for f in (*zips, folder / "enabled.txt", folder / "data" / "HornExample" / "honks.txt"):
                f.unlink(missing_ok=True)
            shutil.rmtree(folder / ".cache", ignore_errors=True)
            for d in (folder / "data" / "HornExample", folder / "data"):
                if d.exists() and not any(d.iterdir()):
                    d.rmdir()
    _log("PASS" if ok else "FAIL")
    return ok
