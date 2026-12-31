"""Mods without code: pictures, models and sounds from a zip in the place of the game's. One copy, control port only.
Pictures of the result go to runs/content."""

import hashlib
import importlib.util
import math
import shutil
import struct
import time

import qc
import winshot
from tests import HOST_CTRL, _check, _log, _new_game, _to_menu, _wait

MUSIC = "Theme_Barn"  # what the main menu plays


def _maker():
    spec = importlib.util.spec_from_file_location("make", qc.ROOT / "examples" / "content" / "make.py")
    m = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(m)
    return m


def test_content(keep: bool = False) -> bool:
    folder = qc.GAME_DIR / "QCMP" / "mods"
    if folder.exists() and any(p.name not in (".cache", "data") for p in folder.iterdir()):
        _log(f"FAIL: {folder} isn't empty; this test doesn't touch your own mods")
        return False
    folder.mkdir(parents=True, exist_ok=True)
    make = _maker()
    zip_, state = folder / "ContentExample.zip", folder / "enabled.txt"
    ini = qc.GAME_DIR / "QCMP" / "qcmp.ini"
    before = ini.read_bytes()
    ok = True
    qc.kill_all()
    time.sleep(1)
    try:
        music = make.boing(6)
        make.make(zip_, {f"sounds/{MUSIC}.wav": music, "models/SM_Monster_Carrot.obj": make.boxes(((0, 0, 0), (1, 1, 1), None, 0)).encode(),
                         "textures/T_Rake_BaseMap.png": make.png(64, 64, lambda x, y: (0, 0, 0))[:60],  # cut short
                         "textures/No such picture.png": make.png(2, 2, lambda x, y: (0, 0, 0))})
        state.write_text(f"{hashlib.sha256(zip_.read_bytes()).hexdigest()} {zip_.name}\n")
        p = qc.launch("host", HOST_CTRL, "content", width=1280, height=720)
        h = qc.Ctl(HOST_CTRL, timeout=60).connect(120)
        h.wait_for(lambda s: s.get("scene") == "Menu", "main menu", timeout=120)
        win = winshot.main_window(p.pid)
        shot = lambda name: winshot.capture_png(win, str(qc.RUNS / "content" / f"{name}.png"))
        mod = h.call("state")["mods"][0]
        ok &= _check(mod["loaded"] and not mod["code"] and not (folder / ".cache").exists(), "the mod is on, has no code, and nothing was extracted")
        time.sleep(3)
        s = h.call("content_sound", name=MUSIC)
        want = [v / 32768 for v in struct.unpack("<256h", music[44:44 + 512])]
        ok &= _check(abs(s["seconds"] - 6) < 0.01 and all(math.isclose(a, b, abs_tol=1e-4) for a, b in zip(s["samples"], want)), f"the engine has the mod's music ({s['seconds']:.2f} s)")
        ok &= _check(s["playing"] >= 1, "the menu plays it")
        # Off and on again in the main menu, without a restart.
        fork = "SM_Fork_M_Fork_BaseMap"
        pixels = lambda: h.call("content_pixels", name=fork)["pixels"]
        ours = pixels()
        h.call("mp_button", label="Host a game")
        time.sleep(0.5)
        h.call("mp_press", label="Mods")
        time.sleep(0.5)
        h.call("mp_press", label="ContentExample 1.0.0: on")
        time.sleep(1.5)
        s, theirs = h.call("state"), pixels()
        ok &= _check(not s["mods"][0]["loaded"] and not s["mods_restart"] and not s["content"]["done"] and "2048x2048" in str(theirs), f"turned off: the game's own fork is back ({str(theirs)[:60]})")
        h.call("mp_press", label="ContentExample 1.0.0: off")
        time.sleep(1.5)
        ok &= _check(h.call("state")["mods"][0]["loaded"] and pixels() == ours != theirs, "turned on: the mod's fork again")
        ok &= _check(h.call("content_sound", name=MUSIC)["playing"] >= 1, "and its music plays")
        h.call("content_pixels", name=fork, limit=1)  # the texture quality in the game's settings
        time.sleep(1)
        h.call("content_pixels", name=fork, limit=0)
        time.sleep(1)
        ok &= _check(pixels() == ours, "another texture quality doesn't bring the game's back")
        _new_game(h, "content")
        h.wait_for(lambda s: s["scene"] == "World" and (s.get("player") or {}).get("sitting"), "the world", timeout=90)
        time.sleep(4)
        s = h.call("state")
        c = s["content"]
        ok &= _check(s["mods_locked"], "in the world: the mods are locked")
        for f in ("textures/SM_Fork_M_Fork_BaseMap", "models/SM_Fork", "models/Carrot_LOD0", "models/Carrot_LOD1", "sounds/UI SFX_MENU_Hover"):
            ok &= _check(f in c["done"], f"{f} is replaced")
        ok &= _check(sorted(c["failed"]) == ["models/SM_Monster_Carrot", "textures/T_Rake_BaseMap"], f"a model with bones and a damaged picture are left out: {c['failed']}")
        log = max((qc.RUNS / "content").glob("qcmp-*.log"), key=lambda p: p.stat().st_mtime).read_text(encoding="utf-8", errors="replace")
        ok &= _check("nothing here has the name of textures/No such picture" in log, "a name the game hasn't got is in the log")
        for line in log.splitlines():
            if "content:" in line:
                _log(line[-150:])
        h.call("stand")
        time.sleep(2)
        h.call("equip", tool=1)
        time.sleep(1.2)
        shot("fork")
        h.call("look", yaw=200, pitch=25)
        time.sleep(0.5)
        shot("carrots")
        h.call("to_menu")
        h.wait_for(lambda s: s.get("scene") == "Menu", "the main menu again", timeout=60)
        time.sleep(4)
        ok &= _check(not (folder / ".loading").exists(), "nothing here says that the mod crashed the game")
        ok &= _check(not h.call("state")["mods_locked"], "back in the main menu: the mods can be changed")
        # Another world: the game loads its pictures and carrots again, and the copies of the last world's go.
        first = h.call("state")["content"]
        _new_game(h, "content")
        h.wait_for(lambda s: s["scene"] == "World" and (s.get("player") or {}).get("sitting"), "another world", timeout=90)
        time.sleep(4)
        world = h.call("state")["content"]
        _to_menu(h, "content")
        time.sleep(4)
        second = h.call("state")["content"]
        kept = ", ".join(f"{c['kept']} ({c['kept_bytes'] / 1e6:.1f} MB)" for c in (first, world, second))
        ok &= _check(second["kept"] <= first["kept"] and second["kept_bytes"] <= first["kept_bytes"], f"what is kept of the game's doesn't add up: {kept}")
        h.call("mp_button", label="Host a game")
        time.sleep(0.5)
        h.call("mp_press", label="Mods")
        time.sleep(0.5)
        h.call("mp_press", label="ContentExample 1.0.0: on")
        time.sleep(1.5)
        ok &= _check(pixels() == theirs, "turned off after a game: the game's own fork is back")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e!r}")
        ok = False
    finally:
        if not keep:
            qc.kill_all()
            time.sleep(1)
        ini.write_bytes(before)
        for f in (zip_, state):
            f.unlink(missing_ok=True)
        shutil.rmtree(folder / ".cache", ignore_errors=True)
    _log("PASS" if ok else "FAIL")
    return ok
