"""The player's own animal in first person: standing and holding each tool, but not in the cutscenes.
One copy, control port only: no real keys. Pictures go to runs/ownbody."""

import time

import qc
import winshot
from tests import HOST_CTRL, _check, _new_game, _wait

TOOLS = {1: "fork", 2: "vacuum", 3: "grenade launcher", 4: "air strike", 6: "rake", 7: "boomerang"}


def test_ownbody(keep: bool = False) -> bool:
    ok = True
    ini = qc.GAME_DIR / "QCMP" / "qcmp.ini"
    before = ini.read_bytes()
    qc.kill_all()
    time.sleep(1)
    try:
        p = qc.launch("host", HOST_CTRL, "ownbody", width=1280, height=720, extra_env={"QCMP_SKIP_INTRO": "0"})
        h = qc.Ctl(HOST_CTRL).connect(120)
        h.wait_for(lambda s: s.get("scene") == "Menu", "main menu", timeout=120)
        win = winshot.main_window(p.pid)
        body = lambda: h.call("state").get("own_body")
        shot = lambda name: winshot.capture_png(win, str(qc.RUNS / "ownbody" / f"{name}.png"))
        _new_game(h, "ownbody")
        h.wait_for(lambda s: s["scene"] == "Intro", "the intro", timeout=60)
        seen = looks = 0
        while (s := h.call("state"))["scene"] == "Intro" or not s["player"]["sitting"]:
            seen, looks = seen + bool(s.get("own_body")), looks + 1
            time.sleep(0.2)
        for i in range(35):  # waking up, then looking around from the chair
            if i > 30:
                h.call("look", pitch=60)
            seen, looks = seen + bool(body()), looks + 1
            time.sleep(0.2)
        shot("chair")
        ok &= _check(seen == 0 and looks > 60, f"no body in the intro and on the chair after it ({seen} of {looks} looks)")
        h.call("stand")
        ok &= _check(bool(_wait(body, 5, 0.05)) and body()["sit"] == 0 and body()["eye_gap"] < 0.03, "it is there once the player stands")
        shot("stood")
        time.sleep(1.5)
        b, feet = body(), h.call("state")["player"]["pos"]
        ok &= _check(abs(b["pos"][1] - feet[1]) < 0.02 and b["eye_gap"] < 0.03, f"standing, its feet are on the ground and its eyes at the camera: {b}")
        for pitch in (35, 60, 80):
            h.call("look", pitch=pitch)
            time.sleep(0.4)
            shot(f"down-{pitch}")
        eye = lambda: h.call("scan", types=["UnityEngine.Camera"], near=feet, within=5)["found"]["UnityEngine.Camera"][0]["pos"][1]
        high = eye()
        h.call("call", **{"class": "QuadrillionCarrots.PlayerCharacter", "method": "Crouch"})
        time.sleep(1)
        b = body()
        ok &= _check(eye() < high - 0.3 and b["eye_gap"] < 0.05, f"it crouches with the player ({high - eye():.2f} m lower): {b}")
        h.call("look", pitch=60)
        time.sleep(0.4)
        shot("crouch")
        h.call("call", **{"class": "QuadrillionCarrots.PlayerCharacter", "method": "UnCrouch"})
        for emote, name in ((1, "wave"), (7, "thumbs up"), (3, "clap")):
            h.call("look", pitch=0)
            h.call("emote", id=emote)
            time.sleep(0.8)
            ok &= _check(body()["emote"] == emote, f"it plays the player's own emote ({name})")
            shot(f"emote-{name}")
            h.call("emote", id=0)
            time.sleep(0.4)
        for tool, name in TOOLS.items():
            h.call("look", pitch=0)
            h.call("equip", tool=tool)
            time.sleep(1.2)
            gap = body()["paw_gap"]
            ok &= _check(0 <= gap < 0.03, f"the paw is on the {name} ({gap:.3f} m)")
            shot(f"tool-{tool}")
            h.call("look", pitch=45)
            time.sleep(0.4)
            shot(f"tool-{tool}-down")
        h.call("wear", look="7 0 0 1 0 0 0 0 0 0")
        time.sleep(0.5)
        ok &= _check(body()["look"].startswith("7 0 0 1 "), "it changes with the look chosen")
        shot("lynx")
        h.call("tweaks", set={"own_body": 0})
        ok &= _check(bool(_wait(lambda: body() is None, 2)), "turned off, it goes")
        h.call("tweaks", set={"own_body": 1})
        ok &= _check(bool(_wait(lambda: body(), 2)), "turned on, it is back")
    finally:
        if not keep:
            qc.kill_all()
        ini.write_bytes(before)
    return ok
