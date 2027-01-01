"""Two groups of tests at the same time, each with its own games (qc.py suite --groups 2).

Every group is a process of its own. What there would be twice, the second group has under other numbers: control and network
ports, and runs/group2 for logs and saves. What there is only once on a PC, they take in turns (Turn): starting and counting
games, the keys, the mouse and the window in front, qcmp.ini and the mods folder, the real saves."""
from __future__ import annotations

import ctypes
import msvcrt
import os
import shutil
import threading
import time
import winreg
from pathlib import Path

GROUP = int(os.environ.get("QC_GROUP") or 0)  # 1 or 2; 0: there is no other one
SHIFT = 10 if GROUP == 2 else 0  # for every port
RUNS = Path(__file__).resolve().parent.parent / "runs"
BOTH = [RUNS, RUNS / "group2"]
MINE = BOTH[1] if GROUP == 2 else RUNS

GAME_GB = 5.2  # what one copy of the game has Windows promise it, measured after half an hour of tests,
USED_GB = 3.2  # and the most it really has in memory
SPARE_GB = 3.0  # for the rest of the PC


class Turn:
    """Only one process at a time. The file stays locked as long as it takes, and Windows unlocks it when a process dies. The
    process that has it may take it again, from any of its threads."""

    def __init__(self, name: str):
        self.path, self.name = RUNS / f"{name}.turn", name
        self.depth, self.mutex, self.file = 0, threading.Lock(), None

    def __enter__(self) -> "Turn":
        with self.mutex:
            if self.depth == 0:
                self._wait()
            self.depth += 1
        return self

    def _wait(self) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        file, began = open(self.path, "a+b"), time.time()
        try:
            while True:
                try:
                    file.seek(0)
                    msvcrt.locking(file.fileno(), msvcrt.LK_NBLCK, 1)
                    break
                except OSError:
                    time.sleep(0.1)
        except BaseException:
            file.close()
            raise
        self.file = file
        if time.time() - began > 3:
            print(f"note: waited {time.time() - began:.0f} s for the other group ({self.name})", flush=True)

    def __exit__(self, *exc) -> bool:
        with self.mutex:
            self.depth -= 1
            if self.depth == 0:
                self.file.seek(0)
                msvcrt.locking(self.file.fileno(), msvcrt.LK_UNLCK, 1)
                self.file.close()
        return False


GAMES = Turn("games")  # for a moment: starting a game, and looking which games are the tests'
HANDS = Turn("hands")  # for a whole test: what the other group's tests, or a game it starts, would take away or change
SAVES = Turn("saves")  # putting the real saves back


def _page_file_growth(ram: float, now: float) -> float:
    """How much bigger than now Windows would make the page file by itself when it's needed (left to Windows: up to three times the
    memory, or an eighth of the drive). That lasts until the next start of the PC."""
    try:
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, r"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management") as k:
            file = winreg.QueryValueEx(k, "PagingFiles")[0][0]
        drive = os.environ["SystemDrive"] if file.startswith("?") else file[:2]
        size = [int(n) for n in file.split()[1:]]
        disk = shutil.disk_usage(drive + "\\")
        most = size[1] / 1024 if len(size) == 2 and size[1] else min(3 * ram, disk.total / 2**30 / 8)
        return max(0.0, min(most - now, disk.free / 2**30 - 20))
    except (OSError, IndexError, ValueError):  # none, or written in a way we don't know
        return 0.0


def too_little_memory(games: int, spare: float = SPARE_GB) -> str:
    """Why so many more copies of the game don't fit ("" = they do). Windows runs out of two things: real memory, and what it can
    promise, which is that and the page file. A game asks for much more than it uses."""
    class Status(ctypes.Structure):
        _fields_ = [("size", ctypes.c_ulong), ("load", ctypes.c_ulong)] + [(n, ctypes.c_ulonglong) for n in (
            "ram", "free", "limit", "promise", "total_virtual", "free_virtual", "extended")]
    s = Status(size=ctypes.sizeof(Status))
    if not ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(s)):
        raise ctypes.WinError()
    ram, free, limit, promise = (n / 2**30 for n in (s.ram, s.free, s.limit, s.promise))
    promise += _page_file_growth(ram, limit - ram)
    for what, have, need in (("free", free, games * USED_GB + spare), ("left to promise", promise, games * GAME_GB + spare)):
        if have < need:
            return f"{have:.0f} GB of memory {what}, {need:.0f} needed for {games} more of the game"
    return ""


def room_for_a_game(timeout: float = 120) -> None:
    """With two groups: a copy that was just closed, of either group, may still have its memory. Without this the PC would swap,
    and tests would fail for no reason of their own."""
    end = time.time() + timeout
    while GROUP and (why := too_little_memory(1, spare=1)):
        if time.time() > end:
            raise RuntimeError(why)
        time.sleep(1)


def split(names: list[str], shared: list[str], only_one: set[str], second_too: set[str], after: set[str]) -> tuple[list, list, list]:
    """The tests of the first group, of the second, and those that come when both are done. The second has what needs nothing there
    is only once; the first begins with what does, so that it's over when the second starts games again."""
    last = [n for n in names if n in after]
    second = [n for n in names if n not in after and n not in only_one and (n in shared or n in second_too)]
    first = [n for n in names if n not in last and n not in second]
    first.sort(key=lambda n: (n not in shared, n not in only_one))  # the shared games are closed after the last of shared
    second.sort(key=lambda n: n not in shared)
    return first, second, last
