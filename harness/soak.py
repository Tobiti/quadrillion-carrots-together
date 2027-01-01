"""Three players do things at random, all at the same time; after every round their three worlds have to be the same.

    python harness/soak.py [minutes] [seed]

For what the other tests don't think of. Plays with the build that is there (qc.py build). What stays different is in
runs/soak-*/, with what each player did before; with QCMP_PROBE=1 every carrot that leaves the ground is in the mod's logs."""
from __future__ import annotations

import ctypes
import json
import random
import re
import sys
import threading
import time
from ctypes import wintypes

import qc
from tests import _dist, _joined, _open_gates, _to_menu, _tune, _world, _world_table
from tests_emotes import GIVE
from tests_expansion import _loot, _pids, _start_three, _things
from tests_interactables import _ic
from tests_movers import _boxes, _creatures, _lifts, _robots
from tests_safety import _mod_log
from tests_worlds import _pull_lever

ROUND = 40    # seconds
SETTLES = 20  # seconds after which the worlds must be the same: the carrot check needs 1 to 3, with much going on up to 12


class Player(threading.Thread):
    """One of the players, for one round."""

    # What they do, and how often of a hundred.
    WEIGHTS = dict(walk=10, pull=11, blast=13, lying=10, new_box=4, carry_box=9, buy_robot=1, carry_robot=5, gate=3, chest=1, upgrade=1, tool=1,
                   earn=3, emote=3, give=3, chat=1, beacon=1, creature=6, elevator=2, equip=3, once=3, expansion=3, use=3, sell=4, boss=3, boss_carrots=3)

    def __init__(self, tag: str, ctl, places: list, seed: float):
        super().__init__(daemon=True)
        self.tag, self.c, self.places, self.r = tag, ctl, places, random.Random(seed)
        self.did, self.errors = [], []

    def run(self) -> None:
        end = time.time() + ROUND
        while time.time() < end:
            what = self.r.choices(list(self.WEIGHTS), self.WEIGHTS.values())[0]
            try:
                res = getattr(self, what)()
            except (ConnectionError, OSError) as e:
                self.errors.append(f"{self.tag} {what}: {e!r}: gone")
                return
            except Exception as e:  # noqa: BLE001
                res = repr(e)[:160]
                self.errors.append(f"{self.tag} {what}: {res}")
            self.did.append(f"{time.strftime('%H:%M:%S')} {self.tag} {what} {res}")
            time.sleep(self.r.uniform(0.05, 0.8))
        self.end()

    def end(self) -> None:
        """After the last thing of a round."""

    def too_little(self) -> str:
        """Why the round says nothing, if this player couldn't really play."""
        return ""

    @staticmethod
    def prepare(ctls: list, places: list) -> None:
        """Before each round."""

    def at(self) -> list:
        return self.c.call("state")["player"]["pos"]

    def near(self, d: float = 6, up: float = 1.5, to: list | None = None) -> list:
        x, y, z = to or self.at()
        return [x + self.r.uniform(-d, d), y + up, z + self.r.uniform(-d, d)]

    def go(self, p) -> None:
        self.c.call("teleport", pos=[p[0], p[1] + 1.5, p[2]])
        time.sleep(0.3)

    def nearest(self, items: list):
        """One of the nearer ones, so that two players often take the same."""
        me = self.at()
        return min(self.r.sample(items, min(5, len(items))), key=lambda i: _dist(i["pos"], me)) if items else None

    def walk(self):
        self.go(self.r.choice(self.places))

    def pull(self):
        return self.c.call("pull_drop", pos=self.near(), radius=8, count=self.r.randint(1, 6), timeout_ms=30000).get("at")

    def blast(self):
        at = self.c.call("pull_drop", pos=self.near(), radius=8, timeout_ms=30000).get("at")
        into_bag = {"tool": 0} if self.r.random() < 0.6 else {}
        return at and self.c.call("dig", pos=at, radius=self.r.choice([1.5, 2.5, 4]), **into_bag).get("ok")

    def lying(self):
        return self.c.call("take_lying", pos=self.at(), radius=8, max=self.r.randint(1, 20)).get("taken")

    def new_box(self):
        return len(_boxes(self.c)) < 25 and self.c.call("spawn_box", pos=self.near(2), amount=self.r.randint(3, 30)).get("ok")

    def carry_box(self):
        boxes = _boxes(self.c)
        if not boxes:
            return None
        i = self.r.choice(list(boxes))
        self.go(boxes[i]["pos"])
        got = self.c.call("box", id=i, action="carry").get("carried")
        time.sleep(self.r.uniform(0.1, 2))
        if got and self.r.random() < 0.3:
            return i, "sold", self.c.call("box", id=i, action="sell").get("sold")
        for _ in range(4):
            if self.c.call("box", id=i, action="drop").get("dropped"):
                break
            self.go(self.near(4, 0))
        return i, got

    def buy_robot(self):
        robots = _robots(self.c)[0].values()
        r = self.nearest([r for r in robots if not r["purchased"]]) if sum(r["purchased"] for r in robots) < 14 else None
        return r and self.c.call("robot_call", id=r["id"], method="Interact").get("ok")

    def carry_robot(self):
        r = self.nearest([r for r in _robots(self.c)[0].values() if r["purchased"]])
        if not r:
            return None
        self.go(r["pos"])
        self.c.call("robot_carry", id=r["id"])
        time.sleep(self.r.uniform(0.2, 3))
        for _ in range(5):
            res = self.c.call("robot_carry", place=self.near(3, 0))
            if not res.get("still_carrying"):
                break
            self.go(self.near(3, 0))
        return r["id"], res.get("placed")

    def gate(self):
        g = self.nearest([g for g in self.c.call("list", kind="gate")["items"] if not g["unlocked"]])
        self.c.call("add_key", amount=1)
        return g and (g["id"], self.c.call("interact", kind="gate", id=g["id"]).get("ok"))

    def chest(self):
        g = self.nearest([g for g in self.c.call("list", kind="chest")["items"] if not g["open"]])
        return g and (g["id"], self.c.call("interact", kind="chest", id=g["id"]).get("ok"))

    def upgrade(self):
        return self.c.call("buy_upgrade").get("id")

    def tool(self):
        free = [s["tool"] for s in self.c.call("slots")["items"] if not s["purchased"]]
        return free and self.c.call("buy_tool", tool=self.r.choice(free)).get("ok")

    def earn(self):
        return self.c.call("earn", amount=self.r.randint(1, 900)).get("ok")

    def emote(self):
        return self.c.call("emote", id=self.r.randint(1, 7)).get("ok")

    def give(self):
        others = [p for p in self.c.call("state")["net"]["peers"] if p["in_game"]]
        if not others:
            return None
        to = self.r.choice(others)
        self.go([to["pos"][0] + 1.5, to["pos"][1] - 1, to["pos"][2]])
        return to["id"], self.c.call("emote", id=GIVE, target=to["id"]).get("ok")

    def chat(self):
        return self.c.call("chat_send", text=f"{self.r.random():.4f}").get("sent")

    def beacon(self):
        return self.c.call("beacon_place", pos=self.at()).get("ok")

    def creature(self):
        ids = list(_creatures(self.c))
        return ids and self.c.call("creature", id=self.r.choice(ids), action=self.r.choice(["hit", "hit", "catch"]), damage=self.r.choice([5, 60, 1000]), lethal=False).get("ok")

    def elevator(self):
        ids = list(_lifts(self.c))
        return ids and self.c.call("elevator_call", id=self.r.choice(ids), floor=self.r.randint(0, 1)).get("ok")

    def equip(self):
        return self.c.call("equip", tool=self.r.randint(0, 6)).get("ok")

    def once(self):
        """Something that is there once for everyone: a collectable, a tool lying around, a zone."""
        kind = self.r.choice(["collectable", "toolpickup", "zone"])
        free = [i for i, taken in self.c.call("objectives", timeout_ms=15000)[kind].items() if not taken]
        i = free and self.r.choice(sorted(free)[:4])
        return i and (kind, i, self.c.call("once_use", kind=kind, id=i).get("ok"))

    def expansion(self):
        kind = self.r.choice(["raft", "bridge", "target", "wild"])
        there = [i for i, v in _things(self.c)[kind].items() if (v.get("live") if kind == "wild" else v["state"] == 0)]
        i = there and self.r.choice(sorted(there)[:4])
        return i and (kind, i, self.c.call("expansion_hit", kind=kind, id=i).get("ok"))

    def sell(self):
        """What is in the pocket, at the sell point nearest by."""
        p = self.nearest([p for p in self.c.call("list2", kind="sellpoint")["items"] if p["unlocked"]])
        if not p:
            return None
        self.go(p["pos"])
        return self.c.call("use", kind="sellpoint", id=p["id"]).get("ok")

    def boss(self):
        """Goes to it and hits it, the host after waking it up."""
        b = self.c.call("boss")
        self.go(self.near(14, 0, b["home"]))
        if self.tag == "host" and not b["fighting"] and not b["rewarded"]:
            self.c.call("boss_wake")
        return b["phase"], sum(self.c.call("boss_hit", damage=80).get("dealt", 0) for _ in range(self.r.randint(1, 4)))

    def boss_carrots(self):
        """Picks up or knocks away some of those for everyone."""
        lie = [s["pid"] for s in _loot(self.c)["shared"] if not s["flies"]]
        return lie and self.c.call("loot_take", pids=self.r.sample(lie, min(3, len(lie))), knock=self.r.random() < 0.3, timeout_ms=15000).get("taken")

    def use(self):
        kind = self.r.choice(["door", "hinge", "coinpile", "sellpoint", "tstone", "cstone"])
        o = self.nearest(self.c.call("list2", kind=kind).get("items") or [])
        return o and (kind, o["id"], self.c.call("use", kind=kind, id=o["id"]).get("ok"))


def _view(ctl) -> dict:
    """What has to be the same for everyone."""
    w = _world(ctl)
    v = {"coins": w["coins"]}
    v.update({f"field {f['id']}": (f["pulled"], f["sold"]) for f in w["fields"] if f["pulled"] or f["sold"]})
    v.update({f"world {k}": x for k, x in _world_table(ctl).items()})
    v.update({f"things {k}": x for k, x in _ic(ctl).items() if k in ("sellpoint", "rabbithole", "tstone", "cstone", "greatgate", "door", "safe", "coinpile")})
    v.update({f"{k} {i}": x["state"] for k, all_ in _things(ctl).items() if k in ("raft", "bridge", "target") for i, x in all_.items()})
    v.update({f"box {i}": b["pos"] for i, b in _boxes(ctl).items()})
    v.update({f"robot {i}": True for i, r in _robots(ctl)[0].items() if r["purchased"]})
    v.update({f"boss carrot {i}": True for i in _pids(ctl)})
    v["the boss is beaten"] = ctl.call("boss")["rewarded"]
    return v


def _same(what: str, a, b) -> bool:
    if a is None or b is None:
        return a is b
    return abs(a - b) < 1 if what == "coins" else _dist(a, b) < 1.5 if what.startswith("box ") else a == b


def _differences(games) -> dict:
    host, *others = [_view(ctl) for _, _, ctl in games]
    res = {f"{what} [{tag}]": (host.get(what), view.get(what)) for (tag, _, _), view in zip(games[1:], others)
           for what in sorted({*host, *view}) if not _same(what, host.get(what), view.get(what))}
    # Robots go on digging: a carrot that moves in one of the games is still on its way in the others.
    all_ = [_bits(ctl) for _, _, ctl in games]
    for k in sorted({k for b in all_ for k in b}):
        states = [b.get(k, "planted") for b in all_]
        if len(set(states)) > 1 and not any("busy" in s for s in states):
            res[f"carrot {k}"] = states
    return res


def _bits(ctl) -> dict:
    """What a game says about each carrot that isn't simply planted: {(manager, id): "dug up, lies there"}."""
    res = {}
    for name, blocks in ctl.call("carrot_bits", timeout_ms=20000).items():
        if not isinstance(blocks, dict):
            continue
        for key, words in blocks.items():
            dug, there, busy = (int.from_bytes(bytes.fromhex(x), "little") for x in words)
            size = len(words[0]) * 4  # carrots in a block: a hex digit for each four
            for i in range(size):
                if (dug | busy) >> i & 1:
                    pid = int(key) * size + i
                    res[name, pid] = ("dug up" if dug >> i & 1 else "planted") + (", lying" if there >> i & 1 else "") + (", busy" if busy >> i & 1 else "")
    return res


def _private_mb(pid: int) -> int:
    class Counters(ctypes.Structure):
        _fields_ = [("cb", wintypes.DWORD), ("faults", wintypes.DWORD)] + [(f"n{i}", ctypes.c_size_t) for i in range(8)] + [("private", ctypes.c_size_t)]
    k = ctypes.windll.kernel32
    k.OpenProcess.restype = wintypes.HANDLE
    process, m = wintypes.HANDLE(k.OpenProcess(0x1010, False, pid)), Counters(cb=ctypes.sizeof(Counters))
    ctypes.windll.psapi.GetProcessMemoryInfo(process, ctypes.byref(m), m.cb)
    k.CloseHandle(process)
    return m.private // 1048576


class _Logs:
    """New warnings and errors in the logs of the mod."""

    def __init__(self, name: str, tags: list):
        self.name, self.tags, self.read = name, tags, {}

    def new(self) -> list:
        res = []
        for tag in self.tags:
            lines = _mod_log(f"{self.name}-{tag}").splitlines()
            res += [f"{tag}: {x[:230]}" for x in lines[self.read.get(tag, 0):] if re.search(r"\[(ERR |WARN)\]", x)]
            self.read[tag] = len(lines)
        return res


def main(minutes: float, seed: int, player=Player, name: str = "soak") -> bool:
    out = qc.RUNS / time.strftime(f"{name}-%Y%m%d-%H%M%S")
    out.mkdir(parents=True)

    def log(text: str) -> None:
        text = time.strftime("[%H:%M:%S] ") + text
        print(text, flush=True)
        with open(out / f"{name}.log", "a", encoding="utf-8") as f:
            f.write(text + "\n")

    qc.refuse_if_playing()
    ini, bad, n, rnd = qc.GAME_DIR / "QCMP" / "qcmp.ini", 0, 0, random.Random(seed)
    with qc.test_lock(name):
        qc.deploy()
        before = ini.read_bytes()
        try:
            games = _start_three(name)
            tags, ctls = [t for t, _, _ in games], [c for _, _, c in games]
            h, logs = ctls[0], _Logs(name, tags)
            me = h.call("state")["player"]["pos"]
            for ctl in ctls:
                ctl.call("tweaks", set={"emotes": 1})
            h.call("earn", amount=150_000)
            _open_gates(h)
            gates = sorted(h.call("list", kind="gate")["items"], key=lambda g: _dist(g["pos"], me))
            places = [me, *(g["pos"] for g in gates[:12]), *([me[0] + rnd.uniform(-40, 40), me[1], me[2] + rnd.uniform(-40, 40)] for _ in range(10))]
            log(f"seed {seed}, {minutes} minutes")
            end = time.time() + minutes * 60
            while time.time() < end:
                n += 1
                slow = n % 5 == 0
                if slow:
                    for ctl in ctls:
                        _tune(ctl, sim_kbps=400, sim_delay_ms=80, sim_loss=0.03)
                player.prepare(ctls, places)
                s0, t0 = [ctl.call("state") for ctl in ctls], time.time()
                for ctl in ctls:
                    ctl.call("cost")  # from here on
                players = [player(t, c, places, rnd.random()) for t, c in zip(tags, ctls)]
                for p in players:
                    p.start()
                for p in players:
                    p.join(ROUND + 60)
                s1, t1, cost = [ctl.call("state") for ctl in ctls], time.time(), [ctl.call("cost") for ctl in ctls]
                for ctl in ctls:
                    _tune(ctl, sim_kbps=0, sim_delay_ms=0, sim_loss=0)
                done = sorted(sum((p.did for p in players), []))
                (out / f"round{n:03}.txt").write_text("\n".join(done), encoding="utf-8")
                t = time.time()
                while (diff := _differences(games)) and time.time() - t < SETTLES:
                    time.sleep(1.5)
                per_s = lambda get: "/".join(f"{(get(b) - get(a)) / (t1 - t0):.0f}" for a, b in zip(s0, s1))
                log(f"round {n}{' on a bad line' if slow else ''}: {len(done)} things done, {'DIFFERENT' if diff else 'the same'} after {time.time() - t:.0f} s; "
                    f"frames/s {per_s(lambda s: s['frame'])}, packets/s {per_s(lambda s: s['net']['packets_out'])}, MB {'/'.join(str(_private_mb(p.pid)) for _, p, _ in games)}")
                log("  ms per frame of the mod's Tick (the worst): " + "; ".join(
                    f"{tag} " + ", ".join(f"{part} {x[part]['ms']:.2f} ({x[part]['worst_ms']:.0f})" for part in ("net", "players", "world", "all")) for tag, x in zip(tags, cost)))
                for x in logs.new()[:10] + sum((p.errors for p in players), [])[:10]:
                    log("  " + x)
                lazy = [f"{p.tag}: {x}" for p in players if (x := p.too_little())]
                for x in lazy:
                    log(f"  FAIL: {x}")
                if diff or lazy:
                    bad += 1
                if diff:
                    for k, all_ in list(diff.items())[:20]:
                        log(f"  {k}: " + " | ".join(str(x)[:200] for x in all_) + " (the host's first)")
                    (out / f"different{n:03}.json").write_text(json.dumps(diff, indent=1), encoding="utf-8")
                if n % 3 == 0:
                    h.call("save")
                if n % 4 == 0:
                    tag, _, ctl = rnd.choice(games[1:])
                    _to_menu(ctl, tag)
                    time.sleep(2)
                    ctl.call("mp_join_ip", address="127.0.0.1")
                    ctl.wait_for(_joined, f"{tag} came back", timeout=120)
                    log(f"  {tag} left and came back")
                    time.sleep(3)
                if n % 7 == 0:
                    been = [c.call("state")["net"]["reconnects"] for c in ctls]
                    log(f"  the lever: {_pull_lever(h)}")
                    for tag, ctl, k in list(zip(tags, ctls, been))[1:]:
                        ctl.wait_for(lambda s: s["net"]["reconnects"] > k and _joined(s), f"{tag} is in the changed world", timeout=120)
                    time.sleep(3)
        except Exception as e:  # noqa: BLE001
            log(f"FAIL: {e!r}")
            bad += 1
        finally:
            qc.kill_all()
            ini.write_bytes(before)
    log(f"{'FAIL' if bad else 'PASS'}: {n} rounds, {bad} of them bad ({out})")
    return not bad


if __name__ == "__main__":
    sys.exit(not main(float(sys.argv[1]) if len(sys.argv) > 1 else 10, int(sys.argv[2]) if len(sys.argv) > 2 else int(time.time())))
