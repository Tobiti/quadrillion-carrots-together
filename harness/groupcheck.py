"""Two groups of tests side by side (groups.py), without the game: a small program stands in for it, and tests that only get into a world
as the real ones do (tests.py) and look whether their own games are theirs. On a desktop of its own, with other ports, its own game
folder, saves and screen settings: it can run while someone plays or tests. About three minutes.

    python harness/groupcheck.py
"""
import os
import shutil
import subprocess
import sys
import tempfile
import time
import winreg
from pathlib import Path

import qc
import setupshot

CSC = Path(os.environ["WINDIR"]) / "Microsoft.NET" / "Framework64" / "v4.0.30319" / "csc.exe"
KEY = r"Software\qcmp-groupcheck"
GAME = r"""
using System; using System.Diagnostics; using System.IO; using System.Net; using System.Net.Sockets; using System.Text.RegularExpressions;
using System.Threading; using System.Windows.Forms;
class Game : Form {
    static string Env(string n) { return Environment.GetEnvironmentVariable("QCMP_" + n) ?? ""; }
    static int Pid = Process.GetCurrentProcess().Id;
    static void Say(string what) {
        long ms = (DateTime.UtcNow.Ticks - 621355968000000000) / 10000;
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("GROUPCHECK"), ms + " " + Pid + " " + what), "");
    }
    protected override void OnShown(EventArgs e) { base.OnShown(e); Say("front " + (Env("LOG_DIR").Contains("group2") ? 2 : 1)); }
    static void Main() {
        Microsoft.Win32.Registry.SetValue(@"HKEY_CURRENT_USER\@@", "UnitySelectMonitor", 77);
        if (Env("CONTROL_PORT") != "") try {
            if (Env("ROLE") == "host") new UdpClient(new IPEndPoint(IPAddress.Loopback, int.Parse(Env("PORT") == "" ? "31234" : Env("PORT"))));
            var tcp = new TcpListener(IPAddress.Loopback, int.Parse(Env("CONTROL_PORT")));
            tcp.ExclusiveAddressUse = true;
            tcp.Start();
            new Thread(() => { while (true) { var c = tcp.AcceptTcpClient(); new Thread(() => Talk(c)) { IsBackground = true }.Start(); } }) { IsBackground = true }.Start();
        } catch (SocketException) { Say("port-taken"); return; }
        new Thread(() => { while (true) { lock (Now) Join(); Thread.Sleep(20); } }) { IsBackground = true }.Start();
        Application.Run(new Game { Text = "the game" });
    }

    // As much of the game and the mod as the tests need to get into a world: on its way from one to another it ignores what it is told.
    static readonly object Now = new object();
    static string scene = "Menu", role = Env("ROLE"), position = "[0,0,0]";
    static bool byIp, autoJoin = Env("JOIN") != "0", sitting, joined;
    static int world;
    static DateTime until = DateTime.UtcNow.AddSeconds(0.3);
    static bool Busy { get { return DateTime.UtcNow < until; } }
    static void Go(string to, bool sits, bool joins) {
        scene = to; sitting = sits; joined = joins; until = DateTime.UtcNow.AddSeconds(0.3); position = "[0,0,0]";
        if (to != "Menu") world++;
    }
    static void Join() { if (role == "client" && (autoJoin || byIp) && scene == "Menu" && !Busy) Go("World", false, true); }
    static string Is(bool b) { return b ? "true" : "false"; }
    static string Word(string line, string key) { return Regex.Match(line, "\"" + key + "\": *\"?([^\",}]*)").Groups[1].Value; }
    static string Answer(string line) {
        string cmd = Word(line, "cmd");
        if (cmd == "new_game" || cmd == "to_menu" || cmd == "stand" || cmd == "call") {
            bool fits = !Busy && (cmd == "to_menu" || cmd == "stand") == (scene != "Menu");
            if (!fits) Say("ignored " + cmd + " " + scene);
            else if (cmd == "to_menu") { Go("Menu", false, false); if (byIp) { byIp = false; role = "steam"; } }
            else if (cmd == "stand") sitting = false;
            else Go("World", cmd == "new_game", false);
        }
        if (cmd == "tune" && line.Contains("auto_join")) autoJoin = Word(line, "auto_join") == "true";
        if (cmd == "mp_start") { role = Word(line, "role"); byIp = false; }
        if (cmd == "mp_host_ip" || cmd == "mp_join_ip") { role = cmd == "mp_host_ip" ? "host" : "client"; byIp = true; }
        if (cmd == "teleport") position = Regex.Match(line, @"\[.*?\]").Value;
        string peer = "{\"id\":1,\"in_game\":true}";
        return "{\"ok\":true,\"scene\":\"" + scene + "\",\"busy\":" + Is(Busy) + ",\"pid\":" + Pid + ",\"world\":" + world + ",\"events\":{\"1\":2},\"streams\":{\"7\":1}"
            + (scene == "Menu" ? "" : ",\"player\":{\"pos\":" + position + ",\"sitting\":" + Is(sitting) + "}")
            + ",\"mp\":{\"steam_mode\":" + Is(role == "steam" || byIp) + ",\"ip_session\":" + Is(byIp) + ",\"error\":\"\",\"panel_open\":false}"
            + (role == "steam" ? "" : ",\"net\":{\"role\":\"" + role + "\",\"connected\":true,\"peers\":[" + peer + "," + peer + "],\"join\":{\"status\":\"" + (joined ? "joined" : "") + "\"}}") + "}";
    }
    static void Talk(TcpClient c) {
        try {
            var r = new StreamReader(c.GetStream()); var w = new StreamWriter(c.GetStream()) { AutoFlush = true, NewLine = "\n" };
            string line;
            while ((line = r.ReadLine()) != null) { string answer; lock (Now) answer = Answer(line); w.WriteLine(answer); }
        } catch (IOException) { }
    }
}
""".replace("@@", KEY)
# Goes to the end of the scratch copy's tests.py.
TESTS = '''

from pathlib import Path

import tests_expansion


def _say(what):
    (Path(os.environ["GROUPCHECK"]) / f"{time.time_ns() // 1000000} {os.getpid()} {what}").touch()


def _games_for(name):
    """(process, control) of each game, in a world or not, as tests of this kind get them."""
    if name in qc.SHARED["three"]:
        return [(p, ctl) for _, p, ctl in (three_games() if name == "looks" else tests_expansion._start_three())]
    if name in qc.SHARED["one"]:
        p, h = one_game("host")
        _new_game(h, "one")
        return [(p, h)]
    if name in qc.OWN_LAUNCH_TESTS:
        qc.kill_all()
        return [(p, qc.Ctl(HOST_CTRL + n).connect(20)) for n in (0, 1) for p in [qc.launch("client" if n else "host", HOST_CTRL + n, ("host", "client")[n])]]
    if name == "robots":  # a crash
        cp = shared_games()[1]
        cp.kill(), cp.wait()
    if name == "door":
        hp, cp, h, c = two_players()
        h.call("mp_host_ip"), c.call("mp_join_ip", address="127.0.0.1")
        hp, h = restart_host("steam")
        _continue_game(h)
    elif name in ("race", "chat", "reconnect"):
        hp, h = _start_host(fresh=name == "race")
        cp, c = _start_client()
        assert _joined(c.call("state"))
        if name == "reconnect":
            h.call("mp_start", role="steam", port=1, host=""), c.call("mp_start", role="steam", port=1, host="")
    else:
        hp, cp, h, c = start_pair()
        states = [x.call("state") for x in (h, c)]
        assert [s["net"]["role"] for s in states] == ["host", "client"] and not any(s["player"]["sitting"] for s in states)
    return [(hp, h), (cp, c)]


def _stand_in(name):
    def test(keep=False):
        _say(f"begin {name} {groups.GROUP}")
        ok = True
        try:
            games = _games_for(name) if name not in qc.OFFLINE_TESTS else []
            if games:
                _say(f"world {name} {games[0][0].pid}-{games[0][1].call('state')['world']}")
            if name == os.environ.get("GROUPCHECK_DAMAGE"):
                (qc.realsaves.BASE / "Quadrillion Carrots" / "Game" / "World.bin").write_text("damaged")
            for _ in range(8):
                time.sleep(0.1)
                ok &= all(ctl.call("state")["pid"] == p.pid and p.poll() is None for p, ctl in games)
        finally:
            qc.kill_all()
            _say(f"end {name} {groups.GROUP}")
        if name == "robots":
            _skip("half of it")
        if name == "economy":  # bad luck at the first attempt
            ok &= len(list(Path(os.environ["GROUPCHECK"]).glob("* begin economy *"))) > 1
        return None if name == "race" else ok and name != "door"
    return test


globals().update({"test_" + n: _stand_in(n) for n in qc.GAME_TESTS + qc.OFFLINE_TESTS})
'''
failed = 0


def check(good, what: str) -> None:
    global failed
    failed += not good
    print(("ok   " if good else "FAIL ") + what, flush=True)


def scratch_copy(root: Path) -> None:
    """The harness as it is, but nothing of it leaves this folder."""
    shutil.copytree(qc.ROOT / "harness", root / "harness", ignore=lambda _, names: [n for n in names if not n.endswith(".py")])
    shutil.copytree(qc.ROOT / "dist", root / "dist")
    (root / "src" / "qcmp").mkdir(parents=True)
    shutil.copy2(qc.ROOT / "src" / "qcmp" / "Net.cs", root / "src" / "qcmp")  # the tests read the protocol's number there
    for name in ("VERSION", "REPOSITORY"):
        shutil.copy2(qc.ROOT / name, root)
    (root / "build" / "qcmp").mkdir(parents=True)
    for name in ("version.dll", "qcmp/qcmp.dll"):
        (root / "build" / name).write_bytes(b"no mod")
    (root / "build" / "examples").mkdir()
    (root / "build" / "examples" / "HelloCarrots.zip").write_bytes(b"no mod either")
    for file, pairs in {
        "qc.py": (("Quadrillion_Carrots.exe", "qcmp-groupcheck.exe"), ("CTRL = 28001", "CTRL = 38001"), ("PORT = 1234", "PORT = 31234"),
                  ("IP_PORT = 23456", "IP_PORT = 33456"), ("def _keep_awake(on: bool) -> None:\n", "def _keep_awake(on: bool) -> None:\n    return\n")),
        "groups.py": (("GAME_GB = 5.2", 'GAME_GB = float(os.environ.get("GROUPCHECK_GB", "0.01"))'), ("USED_GB = 3.2", "USED_GB = 0.01"), ("SPARE_GB = 3.0", "SPARE_GB = 0.01")),
        "realsaves.py": (('BASE = Path(os.environ["USERPROFILE"]) / "AppData" / "LocalLow" / "OWN IT SOLUTIONS"', f"BASE = Path({str(root / 'real')!r})"),),
        "screenprefs.py": ((r'KEY = r"Software\OWN IT SOLUTIONS\Quadrillion Carrots"', f'KEY = r"{KEY}"'),),
    }.items():
        text = (root / "harness" / file).read_text(encoding="utf-8")
        for old, new in pairs:
            if text.count(old) != 1:
                raise SystemExit(f"{file}: {old!r} is there {text.count(old)} times: this check has to follow the change")
            text = text.replace(old, new)
        (root / "harness" / file).write_text(text, encoding="utf-8")
    with open(root / "harness" / "tests.py", "a", encoding="utf-8") as f:
        f.write(TESTS)
    (root / "game").mkdir()
    (root / "game.cs").write_text(GAME, encoding="utf-8")
    subprocess.run([str(CSC), "/nologo", "/target:winexe", "/r:System.Windows.Forms.dll", f"/out:{root / 'game' / 'qcmp-groupcheck.exe'}", str(root / "game.cs")], check=True)


SAVES = {"Quadrillion Carrots/Game/World.bin": b"the player's world", "Quadrillion Carrots.recovery/World.bin": b"an older one"}


def saves(root: Path) -> dict[str, bytes]:
    return {n: (root / "real" / n).read_bytes() for n in SAVES}


class Run:
    """qc.py with these arguments in the scratch copy, and what the games and tests wrote down meanwhile."""
    count = 0

    def __init__(self, root: Path, *args: str, **env):
        Run.count += 1
        journal = root / f"journal{Run.count}"
        journal.mkdir()
        for name, data in SAVES.items():
            (root / "real" / name).parent.mkdir(parents=True, exist_ok=True)
            (root / "real" / name).write_bytes(data)
        with winreg.CreateKey(winreg.HKEY_CURRENT_USER, KEY) as k:
            winreg.SetValueEx(k, "UnitySelectMonitor", 0, winreg.REG_DWORD, 5)
        for name in [n for n in os.environ if n.startswith(("QC_", "QCMP_", "GROUPCHECK"))]:
            del os.environ[name]
        os.environ.update(QC_GAME_DIR=str(root / "game"), GROUPCHECK=str(journal), **env)
        out, began = root / f"out{Run.count}.txt", time.time()
        setupshot.start([sys.executable, __file__, "--inside", str(root), str(out), *args], "qcgroups", 0x08000000)
        done = out.with_suffix(".code")
        while not done.exists():
            if time.time() - began > 300:
                check(False, f"{args} ends")
                print(out.read_text(encoding="utf-8", errors="replace") if out.exists() else "(nothing was printed)")
                raise SystemExit(1)
            time.sleep(0.2)
        time.sleep(0.2)
        self.code, self.text, self.seconds = int(done.read_text()), out.read_text(encoding="utf-8", errors="replace"), time.time() - began
        self.events = sorted((int(ms), int(pid), what.split()) for ms, pid, what in (p.name.split(" ", 2) for p in journal.iterdir()))
        self.tests, self.again = {}, {}  # name: (group, from, to), and that of a second attempt
        self.worlds = dict(reversed([what[1:] for _, _, what in self.events if what[0] == "world"]))  # name: game and world, of the first attempt
        for ms, _, (kind, *more) in self.events:
            if kind in ("begin", "end"):
                to = self.again if more[0] in self.again or kind == "begin" and more[0] in self.tests else self.tests
                to[more[0]] = (int(more[1]), ms, None) if kind == "begin" else (*to[more[0]][:2], ms)
        self.saves = saves(root)
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, KEY) as k:
            self.monitor = winreg.QueryValueEx(k, "UnitySelectMonitor")[0]


def inside(root: str, out: str, *args: str) -> None:
    with open(out, "w", encoding="utf-8") as f:
        code = subprocess.run([sys.executable, str(Path(root) / "harness" / "qc.py"), *args], stdout=f, stderr=subprocess.STDOUT, cwd=root,
                              env={**os.environ, "PYTHONUTF8": "1", "PYTHONUNBUFFERED": "1"}).returncode
    part = Path(out).with_suffix(".part")
    part.write_text(str(code))
    part.rename(Path(out).with_suffix(".code"))


def overlap(a, b) -> bool:
    return a[1] < b[2] and b[1] < a[2]


def main() -> int:
    # The lists first: every test in one place, and what there is only once never in the second group.
    all_ = qc.GAME_TESTS + qc.OFFLINE_TESTS
    (hands, none, rest), (late, three, no_rest) = qc.in_groups(all_)
    check(sorted(hands + " ".join(rest).split() + late + three) == sorted(all_) and not none + no_rest and len(set(all_)) == len(all_),
          f"every test is in one of them: {len(hands)} and {len(' '.join(rest).split())}, then {len(late)} beside {len(three)}")
    check(not qc.ONLY_ONE & set(" ".join(rest).split()) and qc.ONLY_ONE & set(three) == {"looks"} and late[0] in qc.OFFLINE_TESTS,
          "what needs the keys, the mouse or the settings is in the first group; only looks is beside it, while that one has tests without a game")
    check(" ".join(qc.SAME_WORLD) in rest, "those that share a world are one piece")

    setupshot.enter_desktop("qcgroups")
    root = Path(tempfile.mkdtemp(prefix="qcmp-groups-"))
    try:
        scratch_copy(root)
        names = ["presence", "economy", "hatch", "robots", "beacon", "reconnect", "tool", "chat", "door", "mods", "worlds", "robotrest", "race", "trio", "looks", "menu", "lang", "install"]
        r = Run(root, "suite", "--no-build", "--groups", "2", *names)
        by = {g: [n for n in r.tests if r.tests[n][0] == g] for g in (0, 1, 2)}
        common = ["presence", "economy", "hatch", "worlds", "race", "robotrest", "robots", "reconnect", "beacon"]  # in the order of qc.SHARED
        check(not by[0] and by[1][:4] == ["mods", "door", "tool", "chat"] and by[1][-3:] == ["install", "menu", "lang"] and by[2][-2:] == ["looks", "trio"], f"who did what: {by}")
        check([n for n in r.tests if n in common] == common and by[2][:3] == common[:3], "the rest in its order")
        check(len(by[1]) > 7, "and the first group helps with it")
        check(any(overlap(r.tests[a], r.tests[b]) for a in by[1] for b in by[2]), f"side by side ({r.seconds:.0f} s)")
        second = ("install", "menu", "lang", "looks", "trio")
        check(min(r.tests[n][1] for n in second) > max(t[2] for n, t in r.tests.items() if n not in second), "three games only when all of the first round is done")
        check(r.worlds["presence"] == r.worlds["economy"] != r.worlds["hatch"] and len({w for n, w in r.worlds.items() if n != "economy"}) == len(r.worlds) - 1,
              f"a test that may goes on in the same world, but not after one that failed, and no other: {r.worlds}")
        check(len({w.split("-")[0] for n, w in r.worlds.items() if n in ("menu", "lang")}) == len({w.split("-")[0] for n, w in r.worlds.items() if n in ("looks", "trio")}) == 1, "one big game for two tests, three small ones for two")
        check(not [e for e in r.events if e[2][0] == "ignored"], f"nothing was asked of a game that couldn't: {[e[2] for e in r.events if e[2][0] == 'ignored']}")
        fronts = [(ms, int(more[0])) for ms, _, (kind, *more) in r.events if kind == "front" and ms < max(t[2] for t in r.tests.values())]
        check(not [1 for ms, group in fronts for n in by[1] if n in qc.ONLY_ONE and group == 2 and r.tests[n][1] < ms < r.tests[n][2]],
              f"no window of the second group came up during a test with the keys ({len(fronts)} windows)")
        # mods 2, each pair 2, the one that crashed 2 and door's 1, and the one and three of the second round.
        check(len(fronts) == 2 + 4 + 2 + 1 + 1 + 3, "no game was started more often than that")
        check(not [e for e in r.events if e[2][0] == "port-taken"], "no port was taken twice")
        check("RESULT economy FAIL" in r.text and "RESULT door FAIL" in r.text and f"{len(names) - 3}/{len(names)} passed" in r.text and r.code == 1, "one summary for all, with the two that fail")
        check(sorted(r.again) == ["door", "economy"] and min(a for _, a, _ in r.again.values()) > max(b for _, _, b in r.tests.values())
              and "AGAIN economy: passed, but only" in r.text and "AGAIN door: failed" in r.text and "; 1 only at the second attempt (economy)" in r.text,
              "they run once more after all others, and what passes only then isn't counted as passed")
        check("RESULT race SKIP" in r.text and "1 found nothing to test; 1 of them left something out" in r.text and "(skipped: half of it)" in r.text, "and with what was left out")
        check(all(f"RESULT {n} PASS" in r.text for n in names if n not in ("economy", "door", "race")), "the others pass: nobody closed their games or answered for them")
        logs = next((root / "runs").glob("suite-*"))
        check(all((logs / "console.log").read_text(encoding="utf-8").count(f"RESULT {n} ") == 1 for n in names), "and one console.log")
        said = (logs / "console.log").read_text(encoding="utf-8")
        quiet = qc.never_came(said)
        # All of them less the one that crashed.
        check(said.count("\nHEARD ") == len(fronts) - 1 and "event 2 (FieldCollect)" in quiet and "stream 1 (Boxes)" in quiet and not [q for q in quiet if q.startswith(("event 1 ", "stream 7 "))],
              f"every game says what it heard before it is closed: {said.count('HEARD ')} did, {len(quiet)} kinds never came")
        check(r.monitor == 5 and r.saves == SAVES, "the player's screen settings are back, the saves untouched")
        if failed:
            print(r.text)

        r = Run(root, "suite", "--no-build", "--groups", "2", "presence", "robots", "carrots", "tool", "worlds", "alone", "trio", GROUPCHECK_DAMAGE="robots")
        running = subprocess.run(["tasklist", "/FI", "IMAGENAME eq qcmp-groupcheck.exe"], capture_output=True, text=True).stdout
        said = max((root / "runs").glob("suite-*")).joinpath("console.log").read_text(encoding="utf-8")
        # By one group or by both: the other one may have ended before it looked again.
        check(r.saves == SAVES and "RESTORE FAILED" not in said, "a test that damages the real save: it is put back")
        check(said.count("the real saves are back") in (1, 2), "and the log says so")
        check(r.code != 0 and "trio" not in r.tests and not r.again and "NOT RUN: " in r.text and "qcmp-groupcheck" not in running, "both groups stop, and nothing runs any more")
        if failed:
            print(said)

        late = subprocess.run([sys.executable, "-c", """if True:
            import realsaves
            realsaves.protect(realsaves.Path("late"), lambda: None)
            (realsaves.BASE / "Quadrillion Carrots" / "Game" / "World.bin").write_text("damaged")"""], cwd=root / "harness", capture_output=True, text=True)
        check(saves(root) == SAVES and late.returncode == 3, f"damaged just before a run ends: put back as well ({late.stdout.strip().splitlines()[-1:]})")

        r = Run(root, "suite", "--no-build", "--groups", "2", "presence", "tool", "worlds", GROUPCHECK_GB="1000")
        check("one test after the other" in r.text and {g for g, _, _ in r.tests.values()} == {0} and "3/3 passed" in r.text and r.code == 0, "with too little memory, all in one group")

        (root / "build" / "examples" / "HelloCarrots.zip").unlink()
        r = Run(root, "suite", "--no-build", "presence", "mods")
        s = Run(root, "suite", "--no-build", "setup", "presence")
        check("HelloCarrots.zip, which the test mods needs, can't be built" in r.text and "Not built yet: build\\QCMP-Setup.exe" in s.text
              and r.code == s.code == 1 and not r.events + s.events, "without what a test needs the run stops before the first one")

        info = setupshot.start([str(root / "game" / "qcmp-groupcheck.exe")], "qcgroups")
        try:
            time.sleep(1)
            r = Run(root, "suite", "--no-build", "--groups", "2", "presence", "tool")
            k = Run(root, "kill")
            code = setupshot.k.WaitForSingleObject(info.process, 0)
            check("someone is playing" in r.text and not r.tests and k.code == 0 and code == 0x102, "while someone plays nothing starts, and their game stays open")
        finally:
            setupshot.k.TerminateProcess(info.process, 0)
            time.sleep(0.5)
    finally:
        subprocess.run(["taskkill", "/F", "/IM", "qcmp-groupcheck.exe"], capture_output=True)
        winreg.DeleteKey(winreg.HKEY_CURRENT_USER, KEY)
        if not failed:
            shutil.rmtree(root, ignore_errors=True)
        else:
            print(f"everything is still in {root}")
    print("FAIL" if failed else "PASS")
    return bool(failed)


if __name__ == "__main__":
    if sys.argv[1:2] == ["--inside"]:
        inside(*sys.argv[2:])
    else:
        sys.exit(main())
