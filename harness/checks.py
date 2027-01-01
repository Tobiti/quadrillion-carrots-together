"""Every check that needs no game, side by side. The same here as on GitHub, where .github/workflows/checks.yml runs it for every push,
and release.yml before it publishes what was built here.

    python harness/checks.py             all of them: builds the mod and the setup, then checks them
    python harness/checks.py NAME...     only these, and what they need

What each one said is in runs/checks/NAME.txt. What can't be checked on this PC is in the summary, with the reason. It needs Pillow
(python -m pip install pillow). With QC_WORLDS=FOLDER guardcheck also looks through the real worlds (World.bin) in that folder.
"""
import ctypes
import os
import re
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

import qc

OUT = qc.ROOT / "runs" / "checks"
PY, DOTNET = sys.executable, str(qc.DOTNET)
ENV = dict(os.environ, PYTHONIOENCODING="utf-8", PYTHONUNBUFFERED="1", MSBUILDDISABLENODEREUSE="1")
ENV.pop("QC_FORCE", None)  # nothing here may touch a game that is running
# In full, as on any other PC: GitHub's is C:\Users\RUNNER~1\..., and the checks compare names of folders.
ENV["TEMP"] = ENV["TMP"] = str(Path(tempfile.gettempdir()).resolve())


class Skip(Exception):
    """Why something can't be checked here."""


def screen() -> None:
    """These look at windows, on a desktop of their own that nobody sees. A service can make one too, but no window shows there."""
    u, flags = ctypes.windll.user32, (ctypes.c_uint32 * 3)()
    u.GetProcessWindowStation.restype = ctypes.c_void_p
    u.GetUserObjectInformationW(ctypes.c_void_p(u.GetProcessWindowStation()), 1, flags, ctypes.sizeof(flags), None)  # UOI_FLAGS
    if not flags[2] & 1:  # WSF_VISIBLE
        raise Skip("this runs without a screen, as a service does, and no window shows")


def no_game() -> None:
    """These install into folders of their own, but qc.py does nothing of the kind while somebody plays or tests."""
    if qc.game_pids():
        raise Skip("the game is running")
    if holder := qc.test_lock().holder():
        raise Skip(f"qc.py {holder['what']} is running")


def worlds() -> list[str]:
    folder = os.environ.get("QC_WORLDS")
    return [str(p) for p in sorted(Path(folder).rglob("World.bin*")) if p.suffix in (".bin", ".bak")] if folder else []


def harness(*args: str) -> list[str]:
    return [PY, f"harness/{args[0]}", *args[1:]]


def project(name: str, *args: str) -> list[str]:
    return [DOTNET, "run", "-c", "Release", "--project", f"harness/{name}", "--", *args]


def cmd(name: str) -> list[str]:
    return ["cmd", "/c", rf"harness\{name}\check.cmd", DOTNET]


# Name: what has to be done before, and its steps: a command, or a function that says if it can be done here.
JOBS = {
    "proxy": ([], harness("qc.py", "build", "proxy")),
    "mod": ([], harness("qc.py", "build", "mod")),
    "setup": (["proxy", "mod"], harness("qc.py", "build", "setup"), harness("qc.py", "package")),
    "langcheck": ([], harness("langcheck.py")),
    "forgetcheck": ([], harness("forgetcheck.py")),
    "guardcheck": ([], project("guardcheck", *worlds())),
    "linkcheck": ([], project("linkcheck")),
    "emotecheck": ([], project("emotecheck")),
    "contestcheck": ([], project("contestcheck")),
    "tallycheck": ([], project("tallycheck")),
    "avatarcheck": (["mod"], project("avatarcheck", str(qc.BUILD / "qcmp" / "qcmp.dll"))),
    "lobbycheck": ([], project("lobbycheck")),
    "updatecheck": ([], project("updatecheck")),
    "modcheck": ([], cmd("modcheck")),
    "hookcheck": (["proxy"], cmd("hookcheck")),
    "noticecheck": (["proxy", "mod"], screen, harness("noticecheck.py")),
    "groupcheck": ([], screen, harness("groupcheck.py")),
    "suite": (["setup", "updatecheck"], no_game, harness("qc.py", "suite", "--offline", "--no-build")),  # one of its tests runs updatecheck
}
OK, FAILED, SKIPPED = "ok", "FAILED", "skipped"


class Job(threading.Thread):
    def __init__(self, name: str, jobs: dict):
        super().__init__(name=name)
        (self.needs, *self.steps), self.jobs = JOBS[name], jobs
        self.result, self.seconds, self.notes, self.complete = FAILED, 0.0, [], True

    def run(self) -> None:
        log = OUT / f"{self.name}.txt"
        log.unlink(missing_ok=True)  # of the run before
        for n in self.needs:
            self.jobs[n].join()
        if missing := [n for n in self.needs if self.jobs[n].result != OK]:
            self.notes = [f"not started, as it needs {' and '.join(missing)}"]
            return
        began = time.time()
        try:
            with open(log, "wb") as f:
                for step in self.steps:
                    if callable(step):
                        step()
                    else:
                        subprocess.run(step, cwd=qc.ROOT, env=ENV, stdin=subprocess.DEVNULL, stdout=f, stderr=subprocess.STDOUT, timeout=900, check=True)
            self.result = OK
        except Skip as e:
            self.result, self.notes, self.complete = SKIPPED, [f"because {e}"], False
        except Exception as e:  # noqa: BLE001
            self.notes = [f"exit code {e.returncode}" if isinstance(e, subprocess.CalledProcessError) else repr(e)]
        self.seconds = time.time() - began
        said = log.read_text(encoding="utf-8", errors="replace")
        for what in re.findall(r"\bSKIPPED: (.*)", said):
            self.notes.append("skipped: " + what.strip())
            self.complete = False
        print(self.line(), flush=True)
        if self.result == FAILED:
            lines = said.splitlines()
            lines = [text for text in lines[:-60] if re.search("FAIL|error", text, re.I)] + lines[-60:]
            print("".join(f"    {text}\n" for text in lines), end="", flush=True)  # in one piece: the others print too

    def line(self) -> str:
        return f"{self.result:8} {self.name:12} {self.seconds:5.1f} s  {'; '.join(self.notes)}".rstrip()


def main(names: list[str]) -> int:
    if unknown := set(names) - set(JOBS):
        sys.exit(f"no such check: {' '.join(unknown)}. There are {' '.join(JOBS)}")
    sys.stdout.reconfigure(errors="replace")
    me, k = ctypes.c_void_p(-1), ctypes.windll.kernel32
    if k.GetPriorityClass(me) == subprocess.NORMAL_PRIORITY_CLASS:  # whoever works at this PC meanwhile comes first
        k.SetPriorityClass(me, subprocess.BELOW_NORMAL_PRIORITY_CLASS)
    OUT.mkdir(parents=True, exist_ok=True)
    wanted = list(names or JOBS)
    for name in wanted:  # grows
        wanted += [n for n in JOBS[name][0] if n not in wanted]
    began, jobs = time.time(), {}
    jobs.update({name: Job(name, jobs) for name in JOBS if name in wanted})
    for job in jobs.values():
        job.start()
    for job in jobs.values():
        job.join()
    done, skipped = list(jobs.values()), [j for j in jobs.values() if not j.complete]
    failed = [j.name for j in done if j.result == FAILED]
    end = f"{len(failed)} FAILED: {' '.join(failed)}" if failed else "nothing failed"
    end += f", not everything was checked: {' '.join(j.name for j in skipped)}" if skipped else ", nothing was skipped"
    print(f"\n{'':8} after {time.time() - began:.0f} s\n" + "\n".join(j.line() for j in done) + f"\n{end}")
    if page := os.environ.get("GITHUB_STEP_SUMMARY"):  # the page of the run on GitHub
        with open(page, "a", encoding="utf-8") as f:
            f.write(f"**{end}**\n\n| | | | |\n|---|---|---|---|\n" + "".join(
                f"| {j.result} | {j.name} | {j.seconds:.0f} s | {'; '.join(j.notes).replace('|', '/')} |\n" for j in done))
    return bool(failed)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
