"""The mod in every language of the game: its texts, the letters they need, and how they fit.

Run through qc.py: python harness/qc.py test lang   (pictures go to runs/lang)
"""
import json
import os
import time

import langcheck
import qc
import winshot
from tests import _log, _new_game, _stand_up, _tune, one_game

TABS = ["Play", "Character", "Difficulty", "Options", "Mods"]


def test_lang(keep: bool = False) -> bool:
    # QC_LANG_WHEEL=1: only the wheel (a minute less)
    wheel_only = os.environ.get("QC_LANG_WHEEL") == "1"
    ok = langcheck.main() == 0
    out = qc.RUNS / "lang"
    out.mkdir(parents=True, exist_ok=True)
    first = None
    try:
        p, h = one_game("steam")
        _tune(h, lang="")  # the game's
        s = h.wait_for(lambda s: (s.get("mp") or {}).get("panel_visible"), "main menu", timeout=120)
        time.sleep(4)
        first = h.call("state")["mp"]["language"]
        _log(f"the game is in '{first}'")
        win = winshot.main_window(p.pid)
        codes = {p.stem: {"es": "es-ES", "pt": "pt-BR"}.get(p.stem, p.stem) for p in sorted(langcheck.LANG.glob("*.json"))}
        for file, game in ({} if wheel_only else codes).items():  # our button in the main menu
            h.call("locale", code=game)
            time.sleep(0.7)
            winshot.capture_png(win, str(out / f"{file}-Menu.png"))
        if not wheel_only:
            h.call("mp_button", label="")  # opens the screen
        for file, game in ({} if wheel_only else codes).items():
            texts = json.loads((langcheck.LANG / f"{file}.json").read_text(encoding="utf-8"))
            h.call("locale", code=game)
            s = h.wait_for(lambda s: s["mp"]["language"] == game, f"the mod in {game}", timeout=15)
            time.sleep(1.5)
            missing = h.call("glyphs", text="".join(sorted(set("".join(texts.values())) - {"\n"}))).get("missing", "?")
            for tab in TABS:
                h.call("mp_press", label=tab)
                time.sleep(0.5)
                winshot.capture_png(win, str(out / f"{file}-{tab}.png"))
                shown = h.call("state")["mp"]["panel_buttons"]
                english = [b for b in shown if b.split(":")[0] in texts and texts[b.split(":")[0]] != b.split(":")[0] and b.split(":")[0] not in texts.values()]
                if english:
                    _log(f"FAIL: {game} {tab}: still English: {english}")
                    ok = False
            _log(f"{game}: letters the font hasn't got: {missing or 'none'}")
            ok &= not missing
        # The emote wheel, in a game.
        h.call("mp_host_ip")
        _new_game(h, "lang")
        _stand_up("lang", p, h)
        deadline = time.time() + 15
        while time.time() < deadline and not h.call("emote_state")["free"]:
            time.sleep(0.5)
        h.call("emote_key", vk=66)
        time.sleep(1)
        if not h.call("emote_state")["open"]:
            _log(f"FAIL: the wheel doesn't open: {h.call('emote_state')}")
            ok = False
        for file, game in codes.items():
            h.call("locale", code=game)
            time.sleep(0.6)
            h.call("locale", code=game)  # the game has changed the letters by now
            h.call("emote_point", slot=7)
            time.sleep(0.6)
            winshot.capture_png(win, str(out / f"{file}-Wheel.png"))
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}"[:600])
        ok = False
    finally:
        if first:
            try:
                h.call("locale", code=first)
                time.sleep(1)
            except Exception as e:  # noqa: BLE001
                _log(f"the game's language wasn't set back to {first}: {e!r}")
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return ok
