"""Three players play at the same time, each with a controller of its own, as people do: no teleports and no commands of the mod
in a round. After every round their three worlds have to be the same (soak.py, which does far more but not with the game's input).

    python harness/padplay.py [minutes] [seed]

None of the windows has to be in front. What each player did is in runs/padplay-*/."""
from __future__ import annotations

import collections
import math
import sys
import time

import soak
from pad import AIRBORNE, Pad
from tests import _dist, _world
from tests_movers import _boxes

FAR = 45  # m from the start: a player who got further away begins the next round there


class PadPlayer(soak.Player):
    WEIGHTS = dict(walk=14, jump=6, dig=24, lying=10, carry_box=16, sell=8, change_tool=6, crouch=3, pause=6)

    def __init__(self, tag: str, ctl, places: list, seed: float):
        super().__init__(tag, ctl, places, seed)
        self.pad, self.worked, self.tried, self.way = Pad(ctl), collections.Counter(), collections.Counter(), 0.0

    @staticmethod
    def prepare(ctls: list, places: list) -> None:
        home = places[0]
        for n, ctl in enumerate(ctls):
            if _dist(ctl.call("state")["player"]["pos"], home) > FAR:
                ctl.call("teleport", pos=[home[0] + n, home[1] + 1, home[2]])
            for s in ctl.call("slots")["items"]:
                if s["tool"] in (1, 2) and not s["purchased"]:  # bare hands take seconds for one carrot
                    ctl.call("buy_tool", tool=s["tool"])
        near = [b for b in _boxes(ctls[0]).values() if _dist(b["pos"], home) < 25]
        for i in range(max(0, 6 - len(near))):
            a = i * math.tau / 6
            ctls[0].call("spawn_box", pos=[home[0] + 5 * math.sin(a), home[1] + 1.5, home[2] + 5 * math.cos(a)], amount=5 + i)
        time.sleep(1.5)

    def done(self, what: str, ok: bool, more: str = "") -> str:
        self.tried[what] += 1
        self.worked[what] += bool(ok)
        return f"{'worked' if ok else 'NO'} {more}".strip()

    def go_to(self, to: list, near: float = 1.5) -> bool:
        a = self.at()
        there = self.pad.walk_to(to, near, sprint=self.r.random() < 0.3)
        self.way += _dist(a, self.at())
        return there

    def walk(self):
        home, me = self.places[0], self.at()
        to = self.near(12, 0, home if _dist(me, home) > FAR - 15 else me)
        return self.done("walk", self.go_to(to))

    def jump(self):
        self.pad.hold(120, ["a"], left=(0, 1))
        end, up = time.time() + 1, False
        while time.time() < end and not up:
            up = bool(self.c.call("state")["player"]["flags"] & AIRBORNE)
            time.sleep(0.05)
        return self.done("jump", up)

    def crouch(self):
        self.pad.hold(self.r.randint(300, 1500), ["b"], left=(self.r.uniform(-1, 1), 1))
        time.sleep(0.5)

    def _pick(self, what: str, at: list | None, seconds: float):
        """Goes to a carrot and holds the tool on it until something is in the bag."""
        if not at:
            return None
        if not self.go_to(at, 1.8):
            return self.done(what, False, "the way there")
        if not self.pad.look_at(at, within=5):
            return self.done(what, False, "looking at it")
        had, tool = _world(self.c)["carrots"], self.c.call("state")["player"]["tool"]
        end = time.time() + seconds
        while time.time() < end:
            self.pad.hold(700, rt=1)
            time.sleep(0.5)
            if _world(self.c)["carrots"] > had:
                break
        self.pad.let_go()
        return self.done(what, (got := _world(self.c)["carrots"] - had) > 0, f"tool {tool}: {got} carrots")

    def dig(self):
        return self._pick("dig", self.c.call("pull_drop", pos=self.near(5, 0), radius=12, look=True, timeout_ms=30000).get("at"), self.r.uniform(2, 6))

    def lying(self):
        return self._pick("lying", self.c.call("take_lying", pos=self.at(), radius=15, look=True).get("at"), 3)

    def _use(self, at: list, kind: str) -> bool:
        """Looks at it and presses the button to use things, as soon as the game says that this is what it would use."""
        if not self.pad.look_at(at, within=4):
            return False
        ok = self.pad.let_go()["target"] == kind
        if ok:
            self.pad.press("x", 100)
        return ok

    def carry_box(self):
        b = self.nearest([b for b in _boxes(self.c).values() if not b["carried"] and not b["hidden"] and _dist(b["pos"], self.at()) < 25])
        if not b:
            return None
        mine = lambda: _boxes(self.c).get(b["id"], {}).get("carried", False)
        if not self.go_to(b["pos"], 1.8) or not self._use(_boxes(self.c).get(b["id"], b)["pos"], "CarrotBox"):
            return self.done("take_box", False, str(b["id"]))
        time.sleep(0.8)
        if not mine():
            return self.done("take_box", False, f"{b['id']}: pressed, but not carried")
        self.done("take_box", True)
        self.go_to(self.near(8, 0), 2)
        self.pad.hold(200, left=(0, 1), rt=1)  # throws it
        time.sleep(0.8)
        how = "thrown"
        if mine():
            self.pad.press("x")
            time.sleep(0.8)
            how = "put down"
        return self.done("throw_box", not mine(), f"{b['id']} {how}")

    def sell(self):
        points = [p for p in self.c.call("list2", kind="sellpoint")["items"] if p["unlocked"] and _dist(p["pos"], self.at()) < 40]
        if not points or not _world(self.c)["carrots"]:
            return None
        at = min(points, key=lambda p: _dist(p["pos"], self.at()))["interact_pos"]
        had = _world(self.c)["carrots"]
        if not self.go_to(at, 2) or not self._use(at, "SellPoint"):
            return self.done("sell", False, "getting there")
        time.sleep(1)
        return self.done("sell", _world(self.c)["carrots"] < had, f"{had} carrots")

    def change_tool(self):
        before = self.c.call("state")["player"]["tool"]
        self.pad.press(self.r.choice(["lb", "rb"]))
        time.sleep(0.4)
        after = self.c.call("state")["player"]["tool"]
        return self.done("change_tool", after != before, f"{before} -> {after}")

    def _menu(self, want: bool) -> bool:
        for button in ("start",) if want else ("b", "start"):
            if self.c.call("state")["mp"]["panel_visible"] != want:
                self.pad.press(button)
            end = time.time() + 2
            while time.time() < end:
                if self.c.call("state")["mp"]["panel_visible"] == want:
                    return True
                time.sleep(0.1)
        return False

    def pause(self):
        opened = self._menu(True)
        time.sleep(self.r.uniform(0.3, 2))
        return self.done("pause", self._menu(False) and opened, "" if opened else "didn't open")

    def end(self) -> None:
        self.pad.let_go()
        self._menu(False)
        self.did.append(f"{time.strftime('%H:%M:%S')} {self.tag} in all: {self.way:.0f} m, " + ", ".join(f"{k} {self.worked[k]}/{n}" for k, n in sorted(self.tried.items())))
        print("  " + self.did[-1], flush=True)

    def too_little(self) -> str:
        if self.way < 10 or sum(self.worked.values()) < 3:
            return f"the controller did next to nothing: {self.way:.0f} m, {dict(self.worked)}"
        return ""


if __name__ == "__main__":
    sys.exit(not soak.main(float(sys.argv[1]) if len(sys.argv) > 1 else 10, int(sys.argv[2]) if len(sys.argv) > 2 else int(time.time()), PadPlayer, "padplay"))
