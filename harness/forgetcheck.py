"""Does everything that Sync keeps from one frame to the next get forgotten at some time? No game needed.

    python harness/forgetcheck.py           the fields that nobody has thought of
    python harness/forgetcheck.py --list    what goes when, and why the others stay

Every static field of Sync (src/qcmp) that holds something has to be emptied by one of the methods in the table Forgetting
(src/qcmp/Forget.cs), or to say why not in a comment at its declaration, after the word "kept:". Lists always have to. Of the others these don't:
- what only an Init sets, or what is looked up in the game once: pointers, offsets
- what is only counted one by one: how deep we are in a call, and numbers that must not come twice. Public ones, the statistics for the
  tests, by any amount
- a time that passes by itself: _next..., ...Until, ...Ms, and ...Frame, the number of a frame

It also looks for what only a part of the mod looks up that may be missing (src/qcmp/Groups.cs), and another file uses: without that part it is 0.
"""
import re
import sys
from pathlib import Path

SRC = Path(__file__).resolve().parents[1] / "src" / "qcmp"
LIST = re.compile(r"\b(Dictionary|HashSet|List|Queue|Stack|LinkedList|PriorityQueue|Sorted\w+|Concurrent\w+)<|\[\]")
PASSES = re.compile(r"_next[A-Z]\w*|\w+(Until|Ms)"), re.compile(r"\w+Frame")
LOOKED_UP = r"(Il2Cpp\.(Method|Class|FieldOffset|Nested|ListField|TableField|StructField)|Hooks\.Install)\b"
NOTE = re.compile(r"\bkept: *(\S.*)", re.I)


def blank(code: str) -> str:
    """Without comments and the insides of strings, and everything else where it was."""
    def out(m: re.Match) -> str:
        return re.sub(r"[^\n\"]", " ", m[0].replace('"', " ") if m[0][0] == "/" else m[0])
    return re.sub(r'//[^\n]*|/\*.*?\*/|""".*?"""|"(?:\\.|[^"\\\n])*"|\'(?:\\.|[^\'\\\n])+\'', out, code, flags=re.S)


def until(code: str, i: int, ends: str) -> int:
    """Where the first of these characters is that isn't within brackets of any kind."""
    depth = 0
    while depth or code[i] not in ends:
        depth += (code[i] in "([{") - (code[i] in ")]}")
        i += 1
    return i


def fields(code: str):
    """(where it begins, where it ends, type, names) of each declaration of static fields."""
    for m in re.finditer(r"^    (?:(?:private|public|internal|static|readonly|volatile) )*static (?:(?:readonly|volatile) )*", code, re.M):
        typ = re.compile(r"(?:\((?:[^()]|\([^()]*\))*\)|\w[\w.]*(?:<(?:[^<>]|<(?:[^<>]|<[^<>]*>)*>)*>)?)(?:\[\]|\?)* ").match(code, m.end())
        if not typ:
            continue
        i, names = typ.end(), []
        while name := re.compile(r"\s*(\w+)\s*(=(?!>)|[,;])").match(code, i):
            names.append(name[1])
            i = name.end() - 1
            if code[i] == "=":
                i = until(code, i, ",;")
            i += 1
            if code[i - 1] == ";":
                yield m.start(), i, typ[0].strip(), names
                break


def methods(code: str) -> dict[str, str]:
    """The methods of a file and what is in them."""
    out = {}
    for m in re.finditer(r"^    (?!.*\bclass\b)[\w<>\[\](),.?* ]*?\b(\w+)\((?:[^()]|\([^()]*\))*\)\s*(\{|=>)", code, re.M):
        end = until(code, m.end(), ";") if m[2] == "=>" else until(code, m.end(), "}")
        out[m[1]] = out.get(m[1], "") + code[m.end():end]
    return out


def sets(name: str, code: str) -> list[str]:
    """What is done to this field: "looked up", "counted" (by one), "added" or "set"."""
    out, me = [], rf"(?<![\w.]){name}\b"
    for m in re.finditer(rf"{me}\s*(\?\?|[-+*/|&^%]|)=(?![=>])\s*(.{{0,40}})", code):
        out.append("looked up" if re.match(LOOKED_UP, m[2]) else "added" if m[1] in tuple("+-") else "set")
    out += ["counted"] * len(re.findall(rf"{me}\s*(?:\+\+|--)|(?:\+\+|--){name}\b", code))
    for m in re.finditer(r"(?:^|[;{})]|=>)\s*(\((?:[^()=;]|\([^()]*\))*\))\s*=(?![=>])\s*(.{0,40})", code, re.M):  # (a, b) = ...
        if re.search(rf"[(,]\s*{name}\s*[,)]", m[1]):
            out.append("looked up" if re.match(LOOKED_UP, m[2]) else "set")
    return out + ["set"] * len(re.findall(rf"\b(?:ref|out) {name}\b|&{name}\b", code))


def note(text: str, begin: int, end: int) -> str | None:
    """Why it is kept: behind the declaration, or in the comment above it and others right below that comment."""
    lines = [text[begin:text.find("\n", end)]]
    above = text[:begin].splitlines()
    while above and re.match(r"    (//|private static |public static |internal static )", above[-1]):
        comment = above[-1].lstrip().startswith("//")
        if not comment and "//" in above[-1]:
            break  # that one speaks for itself
        lines.append(above.pop() if comment else above.pop() and "")
        if comment and not (above and above[-1].lstrip().startswith("//")):
            break
    found = next(filter(None, (NOTE.search(line) for line in lines)), None)
    return found and found[1].strip()


def check(files: dict[str, str]) -> tuple[list[str], list[str]]:
    """What is wrong, and what goes when."""
    codes = {f: blank(t) for f, t in files.items()}
    all_methods: dict[str, str] = {}
    for code in codes.values():
        for name, body in methods(code).items():
            all_methods[name] = all_methods.get(name, "") + body
    used: dict[str, list[str]] = {}  # the lines a word is in, but for the Inits
    for name, body in all_methods.items():
        for line in body.splitlines() if not re.match(r"Init([A-Z]|$)", name) else []:
            for word in set(re.findall(r"\w+", line)):
                used.setdefault(word, []).append(line)

    def with_calls(name: str, seen: set[str]) -> str:
        """What a method does, and the Forget... and Release... that it calls."""
        seen.add(name)
        called = [n for n in re.findall(r"\b((?:Forget|Release)\w+)\(", all_methods[name]) if n in all_methods]
        return all_methods[name] + "".join(with_calls(n, seen) for n in called if n not in seen)

    table = re.search(r"\bForgetting =\s*\[(.*?)\];", "\n".join(codes.values()), re.S)
    entries = re.findall(r"\((When\.[\w.| ]+), ([\w.]+)\)", table[1])
    if len(entries) != len(re.findall(r"\(\s*When\b", table[1])):
        return ["the check itself is broken: it can't read all of the table in Forget.cs"], []
    forgets = [(re.sub(r"\bWhen\.", "", when), with_calls(name, set())) for when, name in entries if "." not in name]  # another class forgets its own
    wrong, said = [], []
    for f, code in codes.items():
        for begin, end, typ, names in fields(code):
            why = note(files[f], begin, end)
            plain = {"looked up", "counted", *["added"] * files[f].startswith("    public ", begin)}
            for name in names:
                if not LIST.search(typ) and (set(sets(name, "\n".join(used.get(name, [])))) <= plain or PASSES[typ == "int"].fullmatch(name) and typ in ("int", "long", "float")):
                    continue
                goes = [when for when, what in forgets if re.search(rf"(?<![\w.]){name}\.(Clear|Remove\w*)\b", what) or sets(name, what)]
                where = f"{f}:{code.count(chr(10), 0, begin) + 1}: {name}"
                if goes:
                    said.append(f"{where}: {'; '.join(goes)}")
                elif why:
                    said.append(f"{where}: kept: {why}")
                else:
                    wrong.append(f"{where} ({typ}) is never forgotten: put it into a method of the table in Forget.cs, or say why not at the declaration (// kept: ...)")
    return wrong, said


def lent(files: dict[str, str]) -> list[str]:
    """What the Init of a part that may be missing looks up, no other Init does, and another file uses."""
    codes = {f: blank(t) for f, t in files.items()}
    inits = {name: (f, body) for f, code in codes.items() for name, body in methods(code).items() if re.match(r"Init([A-Z]|$)", name)}
    optional = set(re.findall(r"Groups\.Start\(Groups\.\w+, (Init\w+)\)", "\n".join(codes.values())))
    always = "\n".join(body for name, (_, body) in inits.items() if name not in optional)
    names = {n for code in codes.values() for *_, found in fields(code) for n in found}
    return [f"{f}: {n} is only there after {init}, and that part of the mod may be missing (Groups.cs)"
            for init in sorted(optional) for n in sorted(names) if sets(n, inits[init][1]) and not sets(n, always)
            for f, code in codes.items() if f != inits[init][0] and re.search(rf"(?<![\w.]){n}\b", code)]


SAMPLE = '''
internal static unsafe partial class Sync
{
    private static readonly Dictionary<(string name, int pid), (int field, float until)> Good = new(), Lost = new();
    private static readonly List<int> Called = [], Fine = []; // kept: "a" reason
    private static int[]? _looseEnd = [1, 2];
    private static nint _hook, _class;
    public static long Count;
    private static int _count, _owed, _state, _seen = -1, _pairOne, _pairTwo;
    private static float _nextLook;
    private static bool _noted; // kept: true within one call
    /// <summary>Not kept, whatever this says.</summary>
    private static bool _unsaid;

    private static void InitA()
    {
        _class = 1;
    }

    private static readonly (When when, Action forget)[] Forgetting = // kept: a table
    [
        (When.WorldLoads | When.SessionEnds, ForgetA), // ForgetUnused
    ];

    private static void ForgetA() { Good.Clear(); _seen = -1; ForgetB(); } // _state = 0
    private static void ForgetB() => _pairOne = 0;
    private static void ForgetUnused() => Lost.Clear();

    private static void Tick(int lost)
    {
        if (_hook == 0) _hook = Il2Cpp.Method(1);
        _count++;
        Count += lost;
        _owed += lost;
        (_seen, _nextLook) = (1, 2);
        (_pairOne, _pairTwo) = (1, 2);
        if (_state == 0) Log.Info("_class = 2"); // _class = 2
        _state = lost;
        _noted = _unsaid = true;
    }
}
'''


def finds() -> list[str]:
    """That it would find something."""
    found = [re.search(r": (\w+) \(", w)[1] for w in check({"Sample.cs": SAMPLE})[0]]
    want = ["Lost", "_looseEnd", "_owed", "_state", "_pairTwo", "_unsaid"]
    part = "    private static nint _a, _b, _c;\n    private static void InitPart()\n    {\n        _a = Il2Cpp.Class(1);\n        _b = _c = Il2Cpp.Class(2);\n    }\n"
    rest = "    private static void Init()\n    {\n        _c = Il2Cpp.Class(2);\n        Groups.Start(Groups.Part, InitPart);\n    }\n    private static nint Use() => _b + _c; // _a\n"
    found += [re.search(r": (\w+) ", w)[1] for w in lent({"Part.cs": part, "Rest.cs": rest})]
    want.append("_b")
    return [] if found == want else [f"the check itself is broken: in its sample it finds {found} instead of {want}"]


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8")
    files = {p.name: p.read_text(encoding="utf-8-sig") for p in sorted(SRC.glob("*.cs"))}
    # Of a file with another class besides, only what is Sync's.
    files = {f: re.sub(r"(?s)^(?:(?!partial class Sync\b).)*", lambda m: re.sub(r"[^\n]", "", m[0]), t) for f, t in files.items() if re.search(r"partial class Sync\b", t)}
    wrong, said = check(files)
    wrong += lent(files) + finds()
    if "--list" in sys.argv:
        print("\n".join(said))
    for w in wrong:
        print("FAIL:", w)
    print(f"{len(files)} files, {len(said) + len(wrong)} fields that hold something: {sum(': kept:' not in s for s in said)} are forgotten, {sum(': kept:' in s for s in said)} say why not")
    return bool(wrong)


if __name__ == "__main__":
    sys.exit(main())
