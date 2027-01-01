"""Adapts the mod to another build of the game: makes src/qcmp/names.txt for it, says what isn't clear, and runs the two checks
that need the game's files but not the game: savecheck and initcheck. docs/DEVELOPING.md, "When the game is updated".

  python harness/names/adapt.py [--old WHERE] [--same OLD=NEW ...]

QC_GAME_DIR says where the game is. --old is what is there of the build that names.txt is for: a folder with its GameAssembly.dll,
baselib.dll and global-metadata.dat, or one that has such a folder for every build (it takes the right one), or a list that this
made. Not needed if this already ran here with that build: its list is in dump then. --same is for a class that it didn't find
and you did (both names as in the lists, with the namespace). If names.txt is for the game's build already (say, after settling
by hand what wasn't clear), only the checks run.
"""
from __future__ import annotations

import argparse
import re
import shutil
import struct
import subprocess
import sys
import tempfile
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent)]
import qc  # noqa: E402
from match import TYPE, Class, Match, Method, dotted, load, scrambled  # noqa: E402

NAMES = qc.ROOT / "src" / "qcmp" / "names.txt"
LISTS = qc.MAIN_ROOT / "dump"
DATA = "Quadrillion_Carrots_Data"
OPEN = "#? "  # before what isn't clear in names.txt: the mod doesn't read it


# ---------------------------------------------------------------- names.txt

def used_names() -> set[str]:
    """Everything in quotes in the mod's code: the names it asks for are among that."""
    return {s for f in (qc.ROOT / "src" / "qcmp").glob("*.cs") for s in re.findall(r'"([^"\\\n]+)"', f.read_text(encoding="utf-8"))}


def strangers(names: str, classes: dict[str, Class]) -> list[str]:
    """Rows that aren't of the build that these classes are. (Of Unity's own classes there is no list: initcheck looks at them.)"""
    wrong = []
    for line in names.splitlines():
        kind, *p = line.split(" ")
        if kind == "c" and p[1] not in classes or kind == "m" and p[0] in classes and not classes[p[0]].find(p[2], p[3]): wrong.append(line)
    return wrong


def rewrite(names: str, match: Match, build: str, stamp: int) -> tuple[str, list[tuple[str, Method, Method]]]:
    """names.txt for the new build, and the methods in it that somebody should look at, with the mod's name for them first.
    What isn't clear is in it as comments."""
    out, look = [], []
    for line in names.splitlines():
        kind, *p = line.split(" ")
        if line.startswith(OPEN): continue  # of the last time, and never settled
        elif kind == "b": line = f"b {stamp:08x}"
        elif kind == "c":
            if p[1] in match.classes: line = f"c {p[0]} {match.classes[p[1]]}"
            else: line = f"{OPEN}{p[0]}: was {p[1]}; not found, likeliest: {', '.join(match.class_candidates(p[1])) or 'none'}"
        elif kind == "m" and p[0] in match.old:
            a = match.old[p[0]].find(p[2], p[3])
            row = f"m {match.classes.get(p[0], p[0])} {p[1]} "
            if b := match.found(a):
                line = f"{row}{b.name} {b.signature}"
                if match.how[a] in ("changed", "place"): look.append((p[1], a, b))
            else:
                likely = match.candidates(a)
                why = ("its class isn't found" if a.owner.name not in match.classes else "it takes or returns something else now" if a in match.methods
                       else "the likeliest ones follow" if likely else "nothing in its class is like it")
                line = "\n".join([f"{OPEN}{p[0]} {p[1]}: was {p[2]} {p[3]}; {why}", *(f"{OPEN}{row}{b.name} {b.signature}" for b in likely)])
        elif line.startswith("# Game build "):
            line = re.sub(r"(?<=build )\S+ \([\d-]+\)", f"{build} ({datetime.fromtimestamp(stamp, timezone.utc):%Y-%m-%d})", line)
        out.append(line)
    # Classes that had a readable name until now.
    have = {line.split(" ")[2] for line in names.splitlines() if line.startswith("c ")}
    last = max((i for i, line in enumerate(out) if line.startswith("c ")), default=-1)
    out[last + 1:last + 1] = [f"c {o} {n}" for o, n in match.classes.items() if scrambled(n) and not scrambled(o) and o not in have]
    return "\n".join(out) + "\n", look


def unclear(names: str, used: set[str]) -> tuple[list[str], list[str]]:
    """What is left to settle in names.txt: of what the mod uses, and the rest."""
    mine, rest, into = [], [], []
    for line in names.splitlines():
        if not line.startswith(OPEN): into = []
        elif line.startswith(OPEN + "m "):
            if into: into[-1] += "\n      " + " ".join(line.split(" ")[4:])
        else:
            name = line[len(OPEN):].partition(": was ")[0]
            into = mine if name.split(" ")[-1].rpartition(".")[2].rpartition("/")[2] in used else rest
            into.append(line[len(OPEN):])
    return mine, rest


# ---------------------------------------------------------------- what else may matter to the mod

def saved(classes: dict[str, Class]) -> set[str]:
    """Every kind of thing in a saved world."""
    by_kind = {dotted(c.name): c for c in classes.values()}
    todo, found = ["QuadrillionCarrots.WorldSave"], set()
    while todo:
        kind = todo.pop()
        if kind in found: continue
        found.add(kind)
        if kind in by_kind: todo += [t for f in by_kind[kind].fields.values() for t in TYPE.findall(f)]
    return found


def other_changes(match: Match, used: set[str]) -> list[str]:
    out = [f"field {c}.{f}: was {was}, {f'is {now}' if now else 'is gone'}" for c, f, was, now in match.changed_fields() if f in used and match.old[c].parent != "Enum"]
    for o, n in match.classes.items():
        was, now = list(match.old[o].fields), list(match.new[n].fields)
        if match.old[o].parent != "Enum" or was == now: continue
        moved = [v for v in was if v in now and was.index(v) != now.index(v)]
        out.append(f"enum {o}: was {', '.join(was[1:])}; is {', '.join(now[1:])}" + (f". Other numbers now: {', '.join(moved)}" if moved else ""))
    if more := saved(match.new) - {TYPE.sub(lambda m: match.now(m[0]), kind) for kind in saved(match.old)}:
        out.append("new in saved worlds (does WorldCheck.cs let it in?): " + ", ".join(sorted(more)))
    return out


def report(names: str, match: Match, look: list[tuple[str, Method, Method]], used: set[str]) -> list[str]:
    mine, rest = unclear(names, used)
    def found(mod_name, a, b):
        how = f"{match.like(a, b):.0%} of its code is the same" if match.how[a] == "changed" else "by its place: others have the same code"
        return ("" if mod_name in used else "(not used) ") + f"{b.owner.name} {mod_name}: {a.name} -> {b.name}, {how}"
    parts = [("NOT CLEAR, and the mod uses it", mine), ("Not clear, but only in names.txt for other mods", rest),
             ("Found, but worth a look", sorted((found(*x) for x in look), key=lambda s: s.startswith("("))), ("Other changes", other_changes(match, used))]
    return [line for title, lines in parts if lines for line in (f"{title} ({len(lines)}):", *("  " + x for x in lines))]


# ---------------------------------------------------------------- the game's files

def stamp_of_dll(dll: Path) -> int:
    """What the mod goes by, too: Il2Cpp.BuildStamp."""
    with open(dll, "rb") as f:
        head = f.read(4096)
    return struct.unpack_from("<I", head, struct.unpack_from("<I", head, 0x3C)[0] + 8)[0]


def steam_build() -> str:
    try: return re.search(r'"buildid"\s+"(\d+)"', (qc.GAME_DIR.parent.parent / f"appmanifest_{qc.APP_ID}.acf").read_text(encoding="utf-8"))[1]
    except (OSError, TypeError): return "?"


def tool(name: str, *args) -> subprocess.CompletedProcess:
    return subprocess.run([str(qc.DOTNET), "run", "-c", "Release", "--project", str(HERE / name), "--", *map(str, args)],
                          stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace", timeout=600)


def make_list(folder: Path, out: Path) -> Path:
    """The classes of a build: of an installed game, or of the files that were kept of one."""
    out.parent.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="qcmp-names-") as scratch:
        if not (folder / DATA).is_dir():
            metadata = Path(scratch, DATA, "il2cpp_data", "Metadata")
            metadata.mkdir(parents=True)
            shutil.copy2(folder / "global-metadata.dat", metadata)
            shutil.copy2(folder / "GameAssembly.dll", scratch)
            # Unity's own, which the other can't be loaded without. Wasn't it kept, today's will do: it has nothing of the game's.
            shutil.copy2(next(d for d in (folder, qc.GAME_DIR) if (d / "baselib.dll").exists()) / "baselib.dll", scratch)
            folder = Path(scratch)
        done = tool("classlist", folder, out, "--code")
    if done.returncode: sys.exit(f"classlist failed:\n{done.stdout}")
    return out


def old_list(where: Path | None, stamp: int) -> Path:
    kept = LISTS / f"classes-{stamp:08x}.txt"
    if where is None:
        if kept.exists(): return kept
        sys.exit(f"names.txt is for the build {stamp:08x} of the game, and {kept} isn't there. Say where your copies of the game's files are: --old FOLDER")
    if where.is_file(): return where
    for dll in [where / "GameAssembly.dll", *where.glob("*/GameAssembly.dll")]:
        if dll.exists() and stamp_of_dll(dll) == stamp: return make_list(dll.parent, kept)
    sys.exit(f"The build {stamp:08x} that names.txt is for isn't in {where}")


def checks() -> tuple[bool, str]:
    """savecheck comes first: if it fails, the game mustn't be started with the mod, the player's own saves are at stake."""
    try:
        qc.build(("proxy",))
        subprocess.run([str(qc.DOTNET), "build", str(qc.ROOT / "src" / "qcmp" / "qcmp.csproj"), "-c", "Release", "--nologo", "-v", "q"], check=True)
    except subprocess.CalledProcessError as e:
        print("The mod can't be built.")
        return False, f"{e}\n"
    mod = qc.ROOT / "src" / "qcmp" / "bin" / "Release" / "net10.0" / "win-x64" / "qcmp.dll"
    good, log = True, ""
    for name in ("savecheck", "initcheck"):
        with tempfile.TemporaryDirectory(prefix="qcmp-names-", ignore_cleanup_errors=True) as scratch:
            done = tool(name, qc.GAME_DIR, mod, *([qc.BUILD / "version.dll", scratch] if name == "savecheck" else []))
        said = done.stdout.partition("\ncallers:")[0]
        ok = done.returncode == 0 and "FAIL" not in said
        good &= ok
        print(f"{name}: {'ok' if ok else f'FAILED (exit code {done.returncode})'}")
        for line in said.splitlines():
            if not ok and not line.startswith("ok") or line.startswith(("option ", "off ")): print("  " + line)
        log += f"\n{name}, exit code {done.returncode}\n{done.stdout}"
    return good, log


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--old", type=Path, metavar="WHERE", help="the files or the list of the build that names.txt is for, or the folder with all your copies")
    parser.add_argument("--same", nargs="+", default=[], metavar="OLD=NEW", help="classes that you recognized")
    args = parser.parse_args()
    raw = NAMES.read_bytes().decode("utf-8")
    names, used = raw.replace("\r\n", "\n"), used_names()
    was, now = int(qc.game_stamp(), 16), stamp_of_dll(qc.GAME_DIR / "GameAssembly.dll")
    build = steam_build()
    print(f"The game is build {build} ({now:08x}), names.txt is for {was:08x}.", flush=True)
    if was != now and build == "?": sys.exit(f"There is no appmanifest_{qc.APP_ID}.acf beside Steam's folder \"common\" with the game, so the build's number isn't known.")
    old = old_list(args.old, was) if was != now else None
    new = load(make_list(qc.GAME_DIR, LISTS / f"classes-{now:08x}.txt"))
    said = []
    if old:
        classes = load(old)
        if wrong := strangers(names, classes): sys.exit(f"{old} isn't of the build that names.txt is for: {len(wrong)} rows aren't in it, like\n  {wrong[0]}")
        if not any(m.shape for c in classes.values() for m in c.methods): sys.exit(f"{old} says nothing of the methods' code: make it with classlist --code")
        same = dict(pair.split("=") for pair in args.same)
        if wrong := [n for n in same if n not in classes] + [n for n in same.values() if n not in new]: sys.exit(f"--same: no such class: {', '.join(wrong)}")
        match = Match(classes, new, same)
        lost = [line[len(OPEN):].partition(": was ")[0] for line in names.splitlines() if line.startswith(OPEN) and ": was " in line]
        names, look = rewrite(names, match, build, now)
        NAMES.write_bytes((names if "\r\n" not in raw else names.replace("\n", "\r\n")).encode("utf-8"))
        said = report(names, match, look, used)
        rows = sum(line.startswith("m ") for line in names.splitlines())
        said.insert(0, f"names.txt is for this build now: {rows} methods found.")
        if lost: said.append(f"Never settled after the last update, and not in names.txt any more ({len(lost)}): {', '.join(lost)}")
    else:
        said = ["  " + line for line in strangers(names, new)]
        if said: said.insert(0, "Rows of names.txt that aren't in the game:")
        if left := unclear(names, used)[0]: said += ["Still not clear, and the mod uses it:", *("  " + x for x in left)]
    print("\n".join([*said, ""]), flush=True)
    settled = not unclear(names, used)[0] and not strangers(names, new)
    good, log = checks()
    file = qc.ROOT / "runs" / f"adapt-{now:08x}.txt"
    file.parent.mkdir(exist_ok=True)
    with open(file, "a", encoding="utf-8") as f: f.write("\n".join(["=" * 40, *said, log]))  # what the first run found is still of use
    print(f"\nAll of it: {file}")
    if not settled: print(f"Settle what isn't clear in names.txt (take \"{OPEN}\" away in front of the right row, delete the others about it), then run this again.\n"
                           "If a class isn't found, its methods can't be: take back names.txt (git checkout) and run this with --same.")
    if good and re.search("^off ", log, re.M):
        print("The mod starts without what is \"off\" above (src/qcmp/Groups.cs) and tells the players. Friends need a mod that lacks the same.")
    if not good: print("Don't start the game with the mod yet: a check failed.")
    if settled and good: print("Ready for the first start with the mod.")
    return 0 if settled and good else 1


if __name__ == "__main__":
    sys.exit(main())
