"""Plays with the controller that the mod puts into a test game ({"cmd":"pad"}, src/qcmp/Pad.cs). Each game has its own, and none
of their windows has to be in front. Every call holds the sticks and buttons only for a moment: if nobody calls again, they are let go."""
from __future__ import annotations

import math
import time

EYES = 1.6          # m above the player's position
DEAD, FULL = 0.125, 0.925  # the Input System's default dead zone: below that a stick does nothing, above it all it can
AIRBORNE, USING, CROUCHED = 16, 8, 2  # the player's flags


def _stick(x: float, y: float) -> list:
    """Where to put the stick so that the game gets (x, y) after its dead zone."""
    size = math.hypot(x, y)
    if size < 0.01:
        return [0, 0]
    out = (DEAD + (FULL - DEAD) * min(size, 1)) / size
    return [round(x * out, 4), round(y * out, 4)]


def _turn(angle: float) -> float:
    """The short way round: -180..180."""
    return (angle + 180) % 360 - 180


class Pad:
    def __init__(self, ctl):
        self.c = ctl
        self.speed = [120.0, -120.0]  # degrees per second of a full right stick: yaw, pitch (up is less). A guess until it is
        self.measured = [False, False]

    def hold(self, ms: int = 150, buttons=(), left=(0, 0), right=(0, 0), lt: float = 0, rt: float = 0) -> dict:
        """Holds this for so long, instead of what was held before. What the player was like just before: "player", "target"."""
        r = self.c.call("pad", ms=ms, buttons=list(buttons), left=_stick(*left), right=_stick(*right), lt=lt, rt=rt)
        if not r.get("ok") or not r.get("player"):
            raise RuntimeError(f"pad: {r}")
        return r

    def let_go(self) -> dict:
        return self.hold(1)

    def off(self) -> None:
        """Lets go, and real controllers work again."""
        self.c.call("pad", on=False)

    def press(self, button: str, ms: int = 80) -> None:
        self.hold(ms, [button]) if button != "rt" else self.hold(ms, rt=1)
        time.sleep(ms / 1000 + 0.08)  # the game has to see that it is let go, too

    def use_tool(self, done, timeout: float = 25) -> bool:
        """Uses the tool on what the player looks at until done(). Bare hands do one hit a press until an upgrade is bought
        (ToolStats.HoldToHarvest), other tools work while the trigger is held: both in turns."""
        end = time.time() + timeout
        while time.time() < end:
            for _ in range(15):
                self.press("rt")
            if done():
                return True
            self.hold(1500, rt=1)
            time.sleep(1.6)
            if done():
                return True
        return False

    def pause_menu(self, want: bool) -> bool:
        """Opens the pause menu or closes it."""
        shown = lambda: self.c.call("state")["mp"]["panel_visible"]
        if shown() == want:
            return True
        self.let_go()
        time.sleep(0.1)  # the game may have to get to know the controller first
        for button in ("start", "start") if want else ("b", "start"):
            self.press(button)
            end = time.time() + 4
            while time.time() < end:
                if shown() == want:
                    return True
                time.sleep(0.1)
        return False

    def _aim(self, p: dict, to: list) -> tuple:
        x, y, z = (b - a for a, b in zip(p["pos"], to))
        flat = math.hypot(x, z)
        return _turn(math.degrees(math.atan2(x, z)) - p["yaw"]), math.degrees(math.atan2(EYES - y, flat)) - p["pitch"]

    def look_at(self, to: list, within: float = 3, timeout: float = 6) -> bool:
        """Turns until that point is in the middle of the picture, give or take some degrees."""
        end = time.time() + timeout
        p = self.let_go()["player"]
        while time.time() < end:
            off = self._aim(p, to)
            if math.hypot(*off) < within:
                return True
            need = [a / v for a, v in zip(off, self.speed)]  # seconds of a full stick
            takes = min(max(abs(need[0]), abs(need[1]), 0.08), 0.5 if all(self.measured) else 0.12)  # not once round, whatever the speed
            push = [n / takes for n in need]
            size = max(math.hypot(*push), 1)
            push = [v / size for v in push]
            self.hold(round(takes * 1000), right=push)
            time.sleep(takes + 0.1)
            now = self.let_go()["player"]
            for i, moved in enumerate((_turn(now["yaw"] - p["yaw"]), now["pitch"] - p["pitch"])):
                # A short or weak push says little, and at the top and bottom the head stops.
                if abs(push[i]) > 0.1 and abs(moved) > 2:
                    speed = moved / (push[i] * takes)
                    self.speed[i] = (self.speed[i] + speed) / 2 if self.measured[i] else speed
                    self.measured[i] = True
            p = now
        return False

    def walk_to(self, to: list, near: float = 1.5, timeout: float = 15, sprint: bool = False) -> bool:
        """Walks there and looks where it goes. Jumps and steps aside when something is in the way; False if it doesn't get there."""
        end, stuck, side = time.time() + timeout, 0, 1
        best, since = math.inf, time.time()
        pressed = False
        while time.time() < end:
            p = self.hold_course(to, ["l3"] if sprint and not pressed else [])
            pressed = True
            far = math.hypot(to[0] - p["pos"][0], to[2] - p["pos"][2])
            if far < near:
                self.let_go()
                return True
            if far < best - 0.3:
                best, since = far, time.time()
            elif time.time() - since > 1:
                if (stuck := stuck + 1) > 4:
                    break
                self.hold(500, ["a"], left=(side, 0.6))
                time.sleep(0.5)
                side, best, since = -side, math.inf, time.time()
            time.sleep(0.08)
        self.let_go()
        return False

    def hold_course(self, to: list, buttons=()) -> dict:
        """One moment of walking there."""
        p = self.c.call("state")["player"]
        yaw = self._aim(p, to)[0]
        ahead = math.radians(yaw)
        return self.hold(300, buttons, left=(math.sin(ahead), math.cos(ahead)),
                         right=(max(-1.0, min(1.0, yaw / self.speed[0] * 4)), 0))["player"]


def all_off(*ctls) -> None:
    """At the end of a test: the next ones have the keyboard and real controllers. It doesn't matter if a game is gone by then."""
    for ctl in ctls:
        try:
            Pad(ctl).off()
        except OSError:
            pass
