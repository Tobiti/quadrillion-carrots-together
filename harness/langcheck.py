"""Compares the translations (src/qcmp/lang/*.json) with the texts in the code. No game needed.

    python harness/langcheck.py            what is missing, left over or has other values than the English
    python harness/langcheck.py --list     the English texts, as JSON
    python harness/langcheck.py --write    writes src/proxy/notice.h: the one message that version.dll has to have itself
"""
import json
import re
import sys
from pathlib import Path

SRC = Path(__file__).resolve().parents[1] / "src"
LANG = SRC / "qcmp" / "lang"
NOTICE = SRC / "proxy" / "notice.h"
LITERAL = r'"((?:[^"\\]|\\.)*)"'


def unescape(s: str) -> str:
    return re.sub(r"\\(.)", lambda m: {"n": "\n", "t": "\t"}.get(m.group(1), m.group(1)), s)


def interpolated(code: str, i: int) -> str:
    """The format of the $"..." whose text starts at i: each {value} becomes {0}, {1}..."""
    out, n = [], 0
    while code[i] != '"':
        if code[i] == "\\":
            out.append(unescape(code[i:i + 2]))
            i += 2
        elif code[i] == "{":
            depth, i = 1, i + 1
            while depth:
                if code[i] == '"':  # a string in the value, maybe with values of its own
                    inner = code[i - 1] == "$"
                    i += 1
                    nest = 0
                    while code[i] != '"' or nest:
                        nest += inner * ((code[i] == "{") - (code[i] == "}"))
                        i += 2 if code[i] == "\\" else 1
                elif code[i] == "'":
                    i += 3 if code[i + 1] != "\\" else 4
                    continue
                depth += (code[i] == "{") - (code[i] == "}")
                i += 1
            out.append("{%d}" % n)
            n += 1
        else:
            out.append(code[i])
            i += 1
    return "".join(out)


def texts() -> list[str]:
    found: dict[str, None] = {}
    files = {p: p.read_text(encoding="utf-8-sig") for p in [*sorted((SRC / "qcmp").glob("*.cs")), *sorted((SRC / "installer").glob("*.cs"))]}
    for code in files.values():
        spots = [(m.start(), unescape(m.group(1))) for m in re.finditer(r"\bTr\(" + LITERAL, code)]
        spots += [(m.start(), interpolated(code, m.end())) for m in re.finditer(r'\bTrf\(\$"', code)]
        spots += [(m.start(), m.group(1)) for m in re.finditer(r"\bSayTr\(.*, " + LITERAL + r"\);", code)]
        found.update(dict.fromkeys(t for _, t in sorted(spots)))
    # Lists of names, translated where they are shown.
    get = lambda name: files[SRC / "qcmp" / name]
    names = re.search(r"enum Tab \{ (.*?) \}", get("Menu.cs")).group(1).split(", ")
    config = get("Config.cs")
    names += re.findall(r'new\("\w+", ' + LITERAL, config) + re.findall(r'^\s+\("(\w+)", (?:\[|Defaults)', config, re.M)
    names += re.findall(r"new\(" + LITERAL, get("Wardrobe.cs"))
    names += re.findall(r'new\("\w+", ' + LITERAL, get("Groups.cs"))
    names += re.findall(r"\(Emote\.\w+, " + LITERAL, get("Emotes.cs"))
    look = re.sub(r"//.*", "", get("Look.cs"))
    names += [s for s in re.findall(LITERAL, look) if re.match(r"[A-Z]", s) and not re.fullmatch(r"[A-Z]+", s)]
    found.update(dict.fromkeys(names))
    return list(found)


def notice(english: list[str]) -> str:
    """The message that the mod didn't start, for version.dll: it also has to say so when qcmp.dll can't be loaded."""
    text = next(t for t in english if t.startswith("The multiplayer mod didn't start."))
    said = {"en": text} | {p.stem: json.loads(p.read_text(encoding="utf-8")).get(text, text) for p in sorted(LANG.glob("*.json"))}
    quoted = lambda s: json.dumps(s, ensure_ascii=False).replace("{0}", r"%s\\boot.log")
    return "".join(["// Made by harness/langcheck.py --write from the translations in src/qcmp/lang.\n"] + [f"{{L{quoted(c)}, L{quoted(t)}}},\n" for c, t in said.items()])


def main() -> int:
    english = texts()
    if "--write" in sys.argv:
        NOTICE.write_text(notice(english), encoding="utf-8")
    if "--list" in sys.argv:
        print(json.dumps(english, ensure_ascii=False, indent=1))
        return 0
    bad = 0
    values = lambda s: sorted(re.findall(r"\{\d*\}?", s)) + sorted(re.findall(r"</?\w+[^>]*>", s))
    for path in sorted(LANG.glob("*.json")):
        there = json.loads(path.read_text(encoding="utf-8"))
        problems = [f"missing: {t!r}" for t in english if t not in there]
        problems += [f"not in the code: {t!r}" for t in there if t not in english]
        problems += [f"other values: {t!r} -> {v!r}" for t, v in there.items()
                     if values(t) != values(v) or t.count("\n") != v.count("\n") or not v.strip() or v != v.strip()]
        bad += len(problems)
        print(f"{path.name}: {len(there)} of {len(english)} texts, {len(problems)} problems")
        for p in problems[:20]:
            print("  " + p)
    if not NOTICE.exists() or NOTICE.read_text(encoding="utf-8") != notice(english):
        bad += 1
        print("src/proxy/notice.h: out of date, run langcheck.py --write")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.exit(main())
