"""What the classes and methods of one build of the game are called in the next one, from the lists that `classlist --code` makes.

Readable names stay. A scrambled one says nothing: the scrambler hands out a, b, c... anew for every build. What tells methods apart:
- their code (Code.cs says what of it is compared), which is the same again if nobody changed the method,
- the kinds of what they take and return. With other ones it's never the same method for the mod, however much speaks for it,
- families: a method and all that override it have one name, in every build,
- their place in the class. It only counts where nothing around it changed and the code is the same too: small methods, mostly
  empty ones, can have the same code. Those are marked as found by place.
Whatever isn't settled by these stays open, with the likeliest ones named, for somebody to look at.
"""
from __future__ import annotations

import re
from collections import Counter, defaultdict
from dataclasses import dataclass, field
from pathlib import Path

SCRAMBLED = re.compile(r"[a-z]{1,4}")
TYPE = re.compile(r"[A-Za-z_][\w`]*(?:\.[\w`]+)*")
SURE, LIKELY, LEAD = 0.75, 0.5, 0.2  # how much of the code is the same: enough alone, enough in its place, and more than any other by this
SMALL = 12  # instructions: less is no ground to recognize changed code by


def scrambled(name: str) -> bool:
    """Of a method or, with everything before it, of a class. (".ctor" isn't.)"""
    return bool(re.fullmatch(r"(.+[./])?[a-z]{1,4}", name))


def stem(name: str) -> str:
    """What stays of a name: nothing of a scrambled one, "<Fight>d__" of "<Fight>d__227" (the number is the method's place)."""
    return "" if scrambled(name) else re.sub(r"(__|\||DisplayClass)\d+(_\d+)?$", r"\1", name)


def dotted(name: str) -> str:
    """A class as kinds are written: "Outer/Inner`1" is Outer.Inner<...> there."""
    return re.sub(r"`\d+", "", name).replace("/", ".")


@dataclass(eq=False)
class Method:
    owner: "Class"
    at: int  # its place in the class
    name: str
    returns: str
    params: list[str]
    look: str

    def __post_init__(self):
        count, self.shape, self.exact, samples = self.look.split(".") if "." in self.look else ("0~", "", "", "")
        self.size = int(count.rstrip("~"))
        self.plain = count.endswith("~") and self.size < 20  # could be anybody's
        self.samples = bytes.fromhex(samples)

    @property
    def signature(self) -> str:
        return f"{self.returns}({';'.join(self.params)})"

    def __repr__(self):
        return f"{self.owner.name}.{self.name} {self.signature}"


@dataclass(eq=False)
class Class:
    name: str
    parent: str
    implements: list[str] = field(default_factory=list)
    fields: dict[str, str] = field(default_factory=dict)
    methods: list[Method] = field(default_factory=list)

    @property
    def outer(self) -> str:
        return self.name.rpartition("/")[0]

    @property
    def stem(self) -> str:
        """Of its own name: with the namespace, without the class around it."""
        return stem(self.name.rpartition("/")[2])

    def find(self, name: str, signature: str) -> Method | None:
        return next((m for m in self.methods if m.name == name and m.signature == signature), None)


def split_types(text: str) -> list[str]:
    parts, depth = [""], 0
    for c in text.replace(" ", ""):
        depth += (c in "<[") - (c in ">]")
        if c == "," and depth == 0: parts.append("")
        else: parts[-1] += c
    return [p for p in parts if p]


def load(path: Path) -> dict[str, Class]:
    classes: dict[str, Class] = {}
    c = None
    for line in Path(path).read_text(encoding="utf-8").splitlines():
        if line.startswith("class "):
            name, _, parent = line[6:].partition("|")[2].partition(" : ")
            c = classes[name] = Class(name, parent)
        elif line.startswith("  implements "): c.implements.append(line[13:].replace(" ", ""))
        elif line.startswith("  field "):
            kind, _, name = line[8:].rpartition(" ")
            c.fields[name] = kind.replace(" ", "")
        elif m := re.fullmatch(r"  method (.*) (\S+)\(([^()]*)\)(?: #(\S+))?", line):
            c.methods.append(Method(c, len(c.methods), m[2], m[1].replace(" ", ""), split_types(m[3]), m[4] or "-"))
        else: raise ValueError(f"{path}: {line!r} isn't from classlist")
    called = defaultdict(list)
    for name in classes: called[re.split(r"[./]", name)[-1]].append(name)
    for c in classes.values():  # the list only has the short name
        near = [n for n in called[c.parent] if n.rpartition(".")[0] == c.name.rpartition(".")[0]] or called[c.parent]
        if len(near) == 1: c.parent = near[0]
    return classes


def alike(a: Method, b: Method) -> float:
    """How much of their code is the same: 0 to 1, and 1 only if all is but numbers."""
    if a.look == "-" or b.look == "-": return 0
    if (a.size, a.shape) == (b.size, b.shape): return 1
    return sum(x == y for x, y in zip(a.samples, b.samples)) / (len(a.samples) + 1)


def in_family(m: Method) -> bool:
    """Is its name one that the scrambler gave it, as all that override it? The compiler's own class has a, b, c... of its own."""
    return scrambled(m.name) and not m.owner.name.startswith("<Private")


class Match:
    def __init__(self, old: dict[str, Class], new: dict[str, Class], same: dict[str, str] = {}):
        """same: classes that somebody has recognized, old name: new one."""
        self.old, self.new = old, new
        self.classes: dict[str, str] = {}
        self.methods: dict[Method, Method] = {}
        self.how: dict[Method, str] = {}  # name, code, changed (its code), family, place
        self._taken: set[Method] = set()
        self._likeness: dict[tuple[Method, Method], float] = {}
        self._hints: dict[str, Counter] = defaultdict(Counter)  # old class: new ones where it was, in fields and methods that are the same
        self._dotted: dict[str, str] = {}
        self._dotted_new: set[str] = set()
        self._scores: dict[str, dict[str, float]] = {}  # of the classes that weren't found: how alike which ones are
        for o, n in same.items(): self._same_class(o, n)
        for name in old:
            if name not in self.classes and stem(name) == name and name in new and self._outer(name) == name.rpartition("/")[0]: self._same_class(name, name)
        while self._classes() | self._methods(): pass
        self._by_place()
        self._contradictions()

    # ---------------------------------------------------------------- what came of it

    def found(self, a: Method) -> Method | None:
        """The same method in the new build, if it also takes and returns the same: then the mod can go on using it."""
        b = self.methods.get(a)
        return b if b and self.fits(a, b) and "?" not in self.now(a.signature) else None

    def candidates(self, a: Method) -> list[Method]:
        """For one that isn't found: what it may be, the likeliest first."""
        if a in self.methods: return [self.methods[a]]
        if a.owner.name not in self.classes: return []
        free, near = self._open(a.owner, self.new[self.classes[a.owner.name]])[1], self._gap(a)[1]
        return sorted(self.ranked(a, free), key=lambda b: (-self.like(a, b), not self.fits(a, b), b not in near))[:3]

    def class_candidates(self, name: str) -> list[str]:
        row = self._scores.get(name, {})
        return sorted((n for n in row if row[n] >= LEAD), key=lambda n: -row[n])[:3]

    def changed_fields(self):
        """(class, field, what it was, what it is now or None)"""
        for o, n in self.classes.items():
            fields = self.new[n].fields
            for f, kind in self.old[o].fields.items():
                if f not in fields: yield o, f, kind, None
                elif self.now(kind) != self._known(fields[f]): yield o, f, kind, fields[f]

    # ---------------------------------------------------------------- classes

    def _outer(self, name: str) -> str | None:
        """What the class around it is called now: "" if there is none, None if that isn't known."""
        outer = name.rpartition("/")[0]
        return self.classes.get(outer) if outer else ""

    def _same_class(self, old: str, new: str) -> None:
        self.classes[old] = new
        self._dotted[dotted(old)] = dotted(new)
        self._dotted_new.add(dotted(new))

    def now(self, types: str) -> str:
        """Kinds of the old build as the new one calls them; ? for a scrambled one that isn't found (yet), T for what a generic method is made for."""
        def one(m):
            t = m[0]
            return self._dotted.get(t) or ("T" if SCRAMBLED.fullmatch(t) else "?" if any(SCRAMBLED.fullmatch(p) for p in t.split(".")) else t)
        return TYPE.sub(one, types)

    def _known(self, types: str) -> str:
        """Kinds of the new build, as now() calls them."""
        def one(m):
            t = m[0]
            return t if t in self._dotted_new else "T" if SCRAMBLED.fullmatch(t) else "?" if any(SCRAMBLED.fullmatch(p) for p in t.split(".")) else t
        return TYPE.sub(one, types)

    def fits(self, a: Method, b: Method) -> bool:
        return len(a.params) == len(b.params) and self.now(a.signature) == self._known(b.signature)

    def _hint(self, old: str, new: str) -> None:
        """Two kinds that are the same in both builds: so are the scrambled classes in them."""
        a, b = TYPE.findall(old), TYPE.findall(new)
        if len(a) != len(b): return
        for x, y in zip(a, b):
            if x not in self._dotted and "." in x and scrambled(x) and "." in y: self._hints[x][y] += 1

    def _features(self, classes: dict[str, Class], is_old: bool) -> dict[str, set[str]]:
        """What of a class can be found again in the other build."""
        kinds = self.now if is_old else self._known
        known = self.classes if is_old else {n: n for n in self.classes.values()}
        family = self._families() if is_old else {n: n for n in self._families().values()}
        found = {}
        for c in classes.values():
            f = found[c.name] = {"namespace " + c.name.partition("/")[0].rpartition(".")[0]}
            if c.parent in known or not scrambled(c.parent): f.add("is " + known.get(c.parent, c.parent))
            f |= {"implements " + kinds(i) for i in c.implements if "?" not in kinds(i)}
            f |= {"field " + n for n in c.fields if not scrambled(n)}
            for m in c.methods:
                if stem(m.name): f.add(f"method {stem(m.name)} {len(m.params)}")
                elif m.name in family: f.add("method " + family[m.name])
                if not m.plain and m.shape: f.add("code " + m.shape)
        for c in classes.values():
            if c.outer in found and c.stem: found[c.outer].add("has " + c.stem)
            if c.name in known:
                for base in (c.parent, *c.implements):
                    if base in found: found[base].add("base of " + known[c.name])
        return found

    def _classes(self) -> bool:
        """Scrambled ones, and those with a number in the name: by what is in them and where they are used."""
        open_old = [n for n in self.old if n not in self.classes and self._outer(n) is not None]
        taken = set(self.classes.values())
        by_outer = defaultdict(list)
        for n in self.new:
            if n not in taken: by_outer[n.rpartition("/")[0]].append(n)
        a, b = self._features(self.old, True), self._features(self.new, False)
        scores: dict[str, dict[str, float]] = {}
        for o in open_old:
            s = self.old[o].stem
            hints = self._hints[dotted(o)]
            scores[o] = {}
            for n in by_outer[self._outer(o)]:
                t = self.new[n].stem
                if s != t and s and t: continue  # both readable, and other names
                scores[o][n] = len(a[o] & b[n]) / len(a[o] | b[n]) + (hints[dotted(n)] / hints.total() if hints else 0)
        back = defaultdict(dict)
        for o, row in scores.items():
            for n, v in row.items(): back[n][o] = v
        found = []
        for o, row in scores.items():
            if not row: continue
            s = self.old[o].stem
            n = max(row, key=row.get)
            others = [v for k, v in row.items() if k != n] + [v for k, v in back[n].items() if k != o]
            only = s.endswith(">d__") and not others  # a coroutine has its method's name
            if only or row[n] >= LIKELY and row[n] - max(others, default=0) >= LEAD: found.append((o, n))
        for o, n in found: self._same_class(o, n)
        self._scores = scores
        return bool(found)

    # ---------------------------------------------------------------- methods

    def _same(self, a: Method, b: Method, how: str) -> None:
        self.methods[a] = b
        self.how[a] = how
        self._taken.add(b)
        if self.fits(a, b): self._hint(a.signature, b.signature)

    def like(self, a: Method, b: Method) -> float:
        if (a, b) not in self._likeness: self._likeness[a, b] = alike(a, b)
        return self._likeness[a, b]

    def _families(self) -> dict[str, str]:
        """Old scrambled name: what it became, as far as all that were recognized by their code agree."""
        votes = defaultdict(set)
        for a, b in self.methods.items():
            if self.how[a] in ("code", "changed") and in_family(a): votes[a.name].add(b.name)
        return {o: next(iter(n)) for o, n in votes.items() if len(n) == 1}

    def _open(self, o: Class, n: Class) -> tuple[list[Method], list[Method]]:
        return [m for m in o.methods if m not in self.methods], [m for m in n.methods if m not in self._taken]

    def _methods(self) -> bool:
        before = len(self.methods)
        for o, n in self.classes.items():
            o, n = self.old[o], self.new[n]
            for f, kind in o.fields.items():
                if f in n.fields and not scrambled(f): self._hint(kind, n.fields[f])
            self._by_name(o, n)
            self._by_code(o, n)
            self._by_changed_code(o, n)
        family = self._families()
        for o, n in self.classes.items():
            a_s, b_s = self._open(self.old[o], self.new[n])
            for a in a_s:
                if in_family(a) and a.name in family and (b := [b for b in b_s if b.name == family[a.name] and self.fits(a, b)]): self._same(a, b[0], "family")
        return len(self.methods) > before

    def _by_name(self, o: Class, n: Class) -> None:
        a_s, b_s = self._open(o, n)
        for a in a_s:
            if stem(a.name) != a.name: continue
            same = [b for b in b_s if b.name == a.name and b not in self._taken]
            fitting = [b for b in same if self.fits(a, b)]
            overloads = sum(x.name == a.name for x in a_s)
            if len(fitting) == 1: self._same(a, fitting[0], "name")
            elif len(same) == 1 and overloads == 1: self._same(a, same[0], "name")  # takes or returns something else now

    def _by_code(self, o: Class, n: Class) -> None:
        """All of the code is the same, and nobody else's is."""
        groups = defaultdict(lambda: ([], []))
        for side, c in enumerate((o, n)):
            for m in c.methods:
                if m.shape and not m.plain: groups[m.size, m.shape][side].append(m)
        for a_s, b_s in groups.values():
            for a, b in self._pairs(a_s, b_s):
                if a not in self.methods and b not in self._taken and self._may_be(a, b) and self.fits(a, b): self._same(a, b, "code")

    def _pairs(self, a_s: list[Method], b_s: list[Method]) -> list[tuple[Method, Method]]:
        """Of methods with the same code. Several of them differ in numbers only, or in what they take. Unless all of that is
        found again, it may be another's by now."""
        if len(a_s) == len(b_s) == 1: return [(a_s[0], b_s[0])]
        for was, now in (({a.exact: a for a in a_s}, {b.exact: b for b in b_s}),
                         ({self.now(a.signature): a for a in a_s}, {self._known(b.signature): b for b in b_s})):
            if len(was) == len(a_s) == len(b_s) and was.keys() == now.keys(): return [(a, now[k]) for k, a in was.items()]
        return []

    @staticmethod
    def _may_be(a: Method, b: Method) -> bool:
        return stem(a.name) == stem(b.name) or not stem(a.name) or not stem(b.name)

    def _by_changed_code(self, o: Class, n: Class) -> None:
        a_s, b_s = self._open(o, n)
        for a in a_s:
            if a.plain or a.size < SMALL: continue
            ranked = self.ranked(a, b_s)
            if not ranked: continue
            b = ranked[0]
            best = self.like(a, b)
            others = [self.like(a, x) for x in ranked[1:2]] + [self.like(x, b) for x in a_s if x is not a]
            if best - max(others, default=0) < LEAD or not self.fits(a, b) or b in self._taken: continue
            if best >= SURE or best >= LIKELY and self._gap(a) == ([a], [b]): self._same(a, b, "changed")

    def ranked(self, a: Method, among: list[Method]) -> list[Method]:
        return sorted((b for b in among if self._may_be(a, b)), key=lambda b: -self.like(a, b))

    def _gap(self, a: Method) -> tuple[list[Method], list[Method]]:
        """The methods around it that aren't found yet, up to the next ones on both sides that are, in both builds.
        Empty if those two aren't in the same order any more."""
        o, n = a.owner, self.new[self.classes[a.owner.name]]
        sure = lambda m: m in self.methods and self.how[m] != "place"
        first = next((i for i in range(a.at - 1, -1, -1) if sure(o.methods[i])), -1)
        last = next((i for i in range(a.at + 1, len(o.methods)) if sure(o.methods[i])), len(o.methods))
        begin = self.methods[o.methods[first]].at if first >= 0 else -1
        end = self.methods[o.methods[last]].at if last < len(o.methods) else len(n.methods)
        return o.methods[first + 1:last], [b for b in n.methods[begin + 1:end]]

    def _by_place(self) -> None:
        """What has the same code as others: only if as many have it as before, and everything around it is as it was."""
        for o, n in list(self.classes.items()):
            o, n = self.old[o], self.new[n]
            for a in self._open(o, n)[0]:
                if a in self.methods: continue
                twins = [sum((m.look if m.look == "-" else m.shape) == (a.look if a.look == "-" else a.shape) for m in c.methods) for c in (o, n)]
                a_s, b_s = self._gap(a)
                if twins[0] != twins[1] or len(a_s) != len(b_s): continue
                pairs = list(zip(a_s, b_s))
                if any(y in self._taken or not self._may_be(x, y) or not self.fits(x, y) or (x.size, x.shape) != (y.size, y.shape) for x, y in pairs): continue
                for x, y in pairs: self._same(x, y, "place")
        family = {a.name: b.name for a, b in self.methods.items() if self.how[a] == "place" and in_family(a)}
        for o, n in self.classes.items():
            a_s, b_s = self._open(self.old[o], self.new[n])
            for a in a_s:
                if in_family(a) and a.name in family and (b := [b for b in b_s if b.name == family[a.name] and self.fits(a, b)]): self._same(a, b[0], "place")

    def _contradictions(self) -> None:
        """A family has one name, and no two families have the same one."""
        while True:
            forth, back = defaultdict(lambda: defaultdict(list)), defaultdict(lambda: defaultdict(list))
            for a, b in self.methods.items():
                if in_family(a):
                    forth[a.name][b.name].append(a)
                    back[b.name][a.name].append(a)
            wrong = [a for names in (*forth.values(), *back.values()) if len(names) > 1 for group in names.values() for a in group]
            if not wrong: return
            placed = [a for a in wrong if self.how[a] == "place"]
            for a in set(placed or wrong):
                del self.methods[a], self.how[a]
