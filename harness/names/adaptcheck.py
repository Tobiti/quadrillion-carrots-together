"""Proves what can be proven of adapt.py with one build of the game: from that build twice, exactly today's names.txt comes out, and
from lists as another build could have them (others' scrambled names everywhere, classes and methods added, taken out, moved, rewritten,
copied, taking something else) the right names, or "not clear". A wrong one that isn't even listed as worth a look fails.

  python harness/names/adaptcheck.py [how many lists of each kind] [folder with your copies of the game's files]

Needs the game (QC_GAME_DIR) that names.txt is for, but doesn't start it.
"""
from __future__ import annotations

import random
import re
import sys
from collections import Counter
from pathlib import Path

import adapt
from match import TYPE, Class, Match, Method, dotted, load, scrambled, stem

KINDS = ["add", "like it", "copy", "remove", "replace", "move", "swap", "takes", "returns", "edit", "rewrite", "scramble"]


def letters(i: int) -> str:
    s = ""
    while True:
        s, i = chr(97 + i % 26) + s, i // 26
        if i == 0: return s


def another_look(rng: random.Random, m: Method, share: float) -> str:
    """Code with this share of it changed."""
    if m.look == "-": return m.look
    samples = bytes(rng.randrange(256) if rng.random() < share else b for b in m.samples)
    return f"{max(1, m.size + rng.randint(-2, 6))}{'~' if m.plain else ''}.{rng.getrandbits(32):08x}.{rng.getrandbits(32):08x}.{samples.hex()}"


def another_build(old: dict[str, Class], rng: random.Random, rate: float) -> tuple[dict[str, Class], dict[Method, Method | None]]:
    """A list as another build could have it, and what became of each method."""
    everyone = [m for c in old.values() for m in c.methods if m.size >= 5]
    classes, truth, origin, copies = [], {}, {}, {}
    for c in old.values():
        n = Class(c.name, c.parent, list(c.implements), dict(c.fields))
        for m in c.methods:
            x = Method(n, 0, m.name, m.returns, list(m.params), m.look)
            n.methods.append(x)
            truth[m], origin[x] = x, m
        classes.append(n)
    serial = iter(range(10 ** 6))
    fresh = lambda: f"zzz{letters(next(serial))}"  # a scrambled name of its own: which one is settled at the end

    def gone(x):
        if x not in origin: return
        copy = truth[origin[x]] = copies.get(x)  # that one is the same in every way
        if copy: origin[copy] = origin[x]

    def change(n: Class, x: Method, what: str):
        i, other = n.methods.index(x), rng.choice(everyone)
        while other.owner.name == n.name: other = rng.choice(everyone)
        new = lambda like, look: Method(n, 0, fresh(), like.returns, list(like.params), look)
        anywhere = rng.randint(0, len(n.methods))
        if what == "add": n.methods.insert(anywhere, new(rng.choice([m for m in n.methods if scrambled(m.name)] or [other]), other.look))
        elif what == "like it": n.methods.insert(i + rng.randint(0, 1), new(x, another_look(rng, x, rng.choice([.05, .2, .4]))))
        elif what == "copy":
            copies[x] = new(x, x.look)
            n.methods.insert(i + rng.randint(0, 1), copies[x])
        elif what == "takes":
            if x.params and rng.random() < .5: x.params[rng.randrange(len(x.params))] = "System.Int64"
            else: x.params.append("System.Boolean")
            x.look = another_look(rng, x, .15)
        elif what == "returns": x.returns, x.look = "System.Int64", another_look(rng, x, rng.choice([0, .1]))
        elif what == "edit": x.look = another_look(rng, x, rng.choice([.05, .15, .3, .5]))
        elif what == "rewrite": x.look = another_look(rng, x, 1)
        elif what == "scramble" and stem(x.name) == x.name and x.name != ".ctor": x.name = fresh()
        elif scrambled(x.name):
            if what == "remove": n.methods.remove(x); gone(x)
            elif what == "replace": n.methods[i] = new(x, other.look); gone(x)
            elif what == "move": n.methods.remove(x); n.methods.insert(min(anywhere, len(n.methods)), x)
            elif what == "swap" and i + 1 < len(n.methods): n.methods[i], n.methods[i + 1] = n.methods[i + 1], n.methods[i]

    for n in classes:
        if n.name.startswith("<"): continue
        if rng.random() < .3:  # a new field: those after it are elsewhere, which the code that uses them shows
            n.fields[f"_new{rng.randrange(999)}"] = "System.Int32"
            for x in n.methods:
                if "." in x.look and rng.random() < .5:
                    p = x.look.split(".")
                    x.look = ".".join([*p[:2], f"{rng.getrandbits(32):08x}", p[3]])
        if rng.random() < rate and len(n.fields) > 2: n.fields.pop(rng.choice(list(n.fields)))
        for x in list(n.methods):
            if rng.random() < rate * 2: change(n, x, rng.choice(KINDS))
    hidden = set()  # readable until now
    for n in list(classes):
        if "/" in n.name or n.name.startswith("<") or rng.random() >= rate: continue
        inner = [c for c in classes if c.name == n.name or c.name.startswith(n.name + "/")]
        what = rng.choice(["remove", "move", "double"]) if scrambled(n.name) else rng.choice(["move", "scramble"])
        if what == "scramble": hidden.add(n.name)
        elif what == "double":
            twin = Class(n.name.rpartition(".")[0] + ".zz" + letters(next(serial)), n.parent, list(n.implements), dict(list(n.fields.items())[:len(n.fields) * 2 // 3]))
            twin.methods = [Method(twin, 0, fresh() if scrambled(x.name) else x.name, x.returns, list(x.params), another_look(rng, x, .3)) for x in n.methods]
            classes.insert(classes.index(n) + rng.randint(0, 1), twin)
        else:
            for c in inner: classes.remove(c)
            at = rng.randint(0, len(classes))
            while at < len(classes) and "/" in classes[at].name: at += 1
            if what == "move": classes[at:at] = inner
            else:
                for c in inner:
                    for x in c.methods: gone(x)

    # The scrambler: a, b, c... in the order of the list, one name for a method and all that override it.
    new_class, new_method, at = {}, {}, rng.randint(1, 9)
    for n in classes:
        if "/" not in n.name and not n.name.startswith("<") and (scrambled(n.name) or n.name in hidden):
            head, dot, _ = n.name.rpartition(".")
            new_class[n.name], at = head + dot + letters(at), at + 1
    for n in classes:
        if n.name.startswith("<"): continue
        for x in n.methods:
            if not scrambled(x.name) and not x.name.startswith("zzz"): continue
            if x.name not in new_method: new_method[x.name], at = letters(at), at + 1
            x.name = new_method[x.name]
    shift = {n.name: rng.randint(0, 4) for n in classes}  # <Fight>d__227: the number is the method's place

    def full(name: str) -> str:
        outer, *inner = name.split("/")
        now = new_class.get(outer, outer)
        for part in inner:
            now += "/" + re.sub(r"(?<=__)\d+|(?<=DisplayClass)\d+", lambda m: str(int(m[0]) + shift.get(outer, 0)), part)
            outer += "/" + part
        return now

    kinds = {dotted(name): dotted(full(name)) for name in old}
    translate = lambda types: TYPE.sub(lambda m: kinds.get(m[0], m[0]), types)
    for n in classes:
        n.name, n.parent, n.implements = full(n.name), full(n.parent), [translate(i) for i in n.implements]
        n.fields = {f: translate(kind) for f, kind in n.fields.items()}
        for i, x in enumerate(n.methods):
            x.at, x.returns, x.params = i, translate(x.returns), [translate(p) for p in x.params]
            x.__post_init__()
    assert len({n.name for n in classes}) == len(classes)
    return {n.name: n for n in classes}, truth


def compare(names: str, match: Match, truth: dict[Method, Method | None]) -> tuple[Counter, list[str]]:
    """What adapt.py makes of each row that is about a method, against what really became of it."""
    text, look = adapt.rewrite(names, match, "1", 1)
    look = {a for _, a, _ in look}
    out = [line for line in text.splitlines() if re.match(r"m |#\? ", line) and not re.match(r"#\? \S+: was", line)]
    count, wrong = Counter(), []
    for line in names.splitlines():
        kind, *p = line.split(" ")
        if kind != "m": continue
        said, likely = out.pop(0), []
        while said.startswith(adapt.OPEN) and out and out[0].startswith(adapt.OPEN + "m "): likely.append(out.pop(0))
        if p[0] not in match.old: continue
        a = match.old[p[0]].find(p[2], p[3])
        b = truth[a]
        right = b and f"m {b.owner.name} {p[1]} {b.name} {b.signature}"
        if said.startswith("m "):
            count["found" if said == right else "WRONG, listed" if a in look else "WRONG"] += 1
            count["worth a look"] += a in look
            if said != right: wrong.append(f"{p[0]} {p[1]} ({match.how[a]}): {line}\n      became {said}\n      and not {right}")
        elif not b: count["gone, not clear"] += 1
        else: count["not clear, " + ("it takes or returns something else" if not match.fits(a, b) else "named" if adapt.OPEN + right in likely else "not named")] += 1
    if match._taken != set(match.methods.values()): wrong.append("a method counts as taken, but by none: it would never be named as a candidate")
    return count, wrong


def main() -> int:
    seeds = int(sys.argv[1]) if len(sys.argv) > 1 else 5
    names = adapt.NAMES.read_text(encoding="utf-8")
    stamp = int(adapt.qc.game_stamp(), 16)
    if adapt.stamp_of_dll(adapt.qc.GAME_DIR / "GameAssembly.dll") != stamp: sys.exit("The installed game isn't the one that names.txt is for.")
    here = adapt.make_list(adapt.qc.GAME_DIR, adapt.LISTS / f"classes-{stamp:08x}.txt")
    bad = 0

    def check(ok: bool, what: str):
        nonlocal bad
        bad += not ok
        print("ok  " if ok else "FAIL", what, flush=True)

    if len(sys.argv) > 2:
        installed = here.read_bytes()
        check(adapt.old_list(Path(sys.argv[2]), stamp).read_bytes() == installed, "the files that were kept of this build give the same list")
    old = load(here)
    check(not adapt.strangers(names, old), "every row of names.txt is in the list")
    match, build = Match(old, load(here)), re.search(r"build (\S+)", names)[1]
    check(adapt.rewrite(names, match, build, stamp)[0] == names, "from the same build twice: exactly today's names.txt")
    check(not [*match.changed_fields()] and not adapt.other_changes(match, adapt.used_names()), "and nothing else has changed")
    half = [f"{adapt.OPEN}{line}" for line in ("m A Used b T()", "A Other: was c T(); why", "m A Other d T()")]  # the first one's own line is deleted already
    check(adapt.unclear("\n".join(half), set()) == ([], ["A Other: was c T(); why\n      d T()"]), "names.txt that is settled by half can be read")
    for rate in (.01, .05, .15):
        total, wrongs = Counter(), []
        for seed in range(seeds):
            new, truth = another_build(old, random.Random(f"{seed} {rate}"), rate)
            count, wrong = compare(names, Match(old, new), truth)
            total += count
            wrongs += wrong
        check(not total["WRONG"] and not any("by none" in w for w in wrongs), f"{seeds} other builds with about {rate * 2:.0%} of the methods changed: " + ", ".join(f"{v} {k}" for k, v in total.most_common()))
        for w in wrongs: print("    ", w)
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
