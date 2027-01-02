"""The pages that the mod draws itself (Ui.cs, MenuDrawn.cs), on three shapes of screens and in the languages with the longest words: pictures in
runs/drawn. The list of copies also by controller."""
from __future__ import annotations

import shutil
import time

import qc
import winshot
from pad import Pad
from tests import HOST_CTRL, _at_menu, _check, _log, _mp, _new_game, _save, _stand_up, _to_menu, _tune, _wait

SIZES = [(1280, 800), (1720, 720), (960, 540)]


def _selected(ctl) -> str:
    return ctl.call("ui_input", do="")["selected"]


def test_drawn(keep: bool = False) -> bool:
    ok = True
    out = qc.RUNS / "drawn"
    world, copies = out / "saves" / "Game" / "World.bin", out / "saves" / "world-copies"
    buttons = lambda: _mp(c)["panel_buttons"]

    def picture(name: str, *langs: str) -> None:
        for lang in langs:
            _tune(c, lang=lang)
            _wait(lambda: _mp(c)["language"] == lang, 5)
            time.sleep(0.7)
            winshot.capture_png(win, str(out / f"{shape}-{name}-{lang}.png"))
        _tune(c, lang="en")
        _wait(lambda: _mp(c)["language"] == "en", 5)

    def page(label: str) -> None:
        c.call("mp_button", label="")
        _wait(lambda: _mp(c)["panel_open"], 5)
        c.call("mp_press", label="Play")
        if not _wait(lambda: label in buttons(), 10) or not c.call("mp_press", label=label).get("ok"):
            raise RuntimeError(f"no {label!r}: {buttons()}")
        time.sleep(0.5)

    def back() -> None:
        c.call("mp_press", label="Back")
        time.sleep(0.5)

    try:
        qc.kill_all()
        time.sleep(1)
        shutil.rmtree(out, ignore_errors=True)
        for wide, high in SIZES:
            shape = f"{wide}x{high}"
            p = qc.launch("steam", HOST_CTRL, "drawn", width=wide, height=high)
            c = _at_menu(p, "drawn")
            win = winshot.main_window(p.pid)
            time.sleep(2)
            if not world.exists():
                _new_game(c, "drawn")
                _stand_up("drawn", p, c)
                _save(c, world)
                for n in range(12):  # more than fit: of today, of yesterday, and older ones
                    copy = copies / ("replaced" if n % 5 == 2 else ".") / time.strftime("%Y-%m-%d_%H-%M-%S", time.localtime(time.time() - n * 9 * 3600 - 60))
                    copy.mkdir(parents=True)
                    shutil.copy2(world, copy / world.name)
                _to_menu(c, "drawn")  # there the mod looks whether there are any
                time.sleep(2)
            for players, langs in ((3, ("de", "ru")), (9, ("en",)), (17, ("de", "uk", "ja"))):
                c.call("tally", fill=players)
                page("This evening")
                picture(f"evening-{players}", *langs)
                back()

            page("Copies of your world")
            lines = _wait(lambda: _mp(c)["copies"], 15) or []
            ok &= _check(len(lines) == 12 and len(buttons()) == 13, f"{shape}: the page has all 12 copies ({len(lines)})")
            picture("copies", "de", "uk")
            pad = Pad(c)
            pad.let_go()
            time.sleep(0.2)
            first = _selected(c)
            for _ in range(11):
                pad.press("down")
            last = _selected(c)
            ok &= _check("QCMP_Button0" in first and "QCMP_Button11" in last, f"a controller goes from the first copy to the last ({first} -> {last})")
            time.sleep(0.5)
            picture("copies-last", "en")  # the last one can be seen, with the orange ring only after A
            pad.press("a")
            ok &= _check(bool(_wait(lambda: "Take this copy back" in buttons(), 3)) and "QCMP_Button13" not in _selected(c), "A chooses it")
            cancel = buttons().index("Cancel")
            ok &= _check(_selected(c).endswith(f"QCMP_Button{cancel}"), f"and 'Cancel' is selected, not the one that takes it back ({_selected(c)})")
            picture("copies-chosen", "de", "ru", "ja")
            pad.press("a")
            ok &= _check(bool(_wait(lambda: "Take this copy back" not in buttons(), 3)) and "QCMP_Button11" in _selected(c), f"and then that line again ({_selected(c)})")
            pad.off()
            back()
            ok &= _check(not _mp(c)["panel_broken"] and not _mp(c)["panel_plain"], f"{shape}: nothing broke")
            qc.kill(p.pid)
            p.wait(20)
        _log(f"pictures: {out}")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)
