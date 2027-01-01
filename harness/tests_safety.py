"""Robustness tests: losing and finding the host again, bad settings, the mod switched off, install/uninstall."""
from __future__ import annotations

import ctypes
import json
import shutil
import socket
import tempfile
import time
import zipfile
from pathlib import Path

import qc
import winshot
from tests import CLIENT_CTRL, HOST_CTRL, _check, _continue_game, _converge, _in_gameplay, _log, _new_game, _skip, _stand_up, _world


def _net(ctl) -> dict:
    return ctl.call("state").get("net") or {}


def _suspend(pid: int, on: bool) -> None:
    """Freeze/unfreeze a game process (as if its PC hung): NtSuspendProcess / NtResumeProcess."""
    k32, nt = ctypes.windll.kernel32, ctypes.windll.ntdll
    h = k32.OpenProcess(0x0800, False, pid)  # PROCESS_SUSPEND_RESUME
    try:
        (nt.NtSuspendProcess if on else nt.NtResumeProcess)(h)
    finally:
        k32.CloseHandle(h)


def _launch_host(env: dict, fresh: bool):
    hp = qc.launch("host", HOST_CTRL, "host", extra_env=env)
    h = qc.Ctl(HOST_CTRL).connect(120)
    winshot.move_window(winshot.main_window(hp.pid), 0, 40)
    h.wait_for(lambda s: s.get("scene") == "Menu", "host main menu", timeout=120)
    if fresh:
        _new_game(h, "host")
        _stand_up("host", hp, h)
    else:
        _continue_game(h)
    return hp, h


def _joined(s) -> bool:
    return _in_gameplay(s) and (s.get("net") or {}).get("join", {}).get("status") == "joined" \
        and (s.get("net") or {}).get("connected")


def test_reconnect(keep: bool = False) -> bool:
    """The host crashes and comes back, the client's PC freezes, the host stops hosting: the client keeps playing,
    finds the host again by itself and reloads the host's world, so both end up in the same state."""
    import tests
    if tests.SHARED:
        return _reconnect_shared()
    env = {"QCMP_TIMEOUT": "4"}
    ok = True
    qc.kill_all()
    time.sleep(1)
    for tag in ("host", "client"):
        shutil.rmtree(qc.RUNS / tag, ignore_errors=True)
    hp = cp = None
    try:
        hp, h = _launch_host(env, fresh=True)
        h.call("earn", amount=40)
        # (That a client's own settings stay where they are is checked by harness/names/savecheck: tests never run with
        # the real save folder open to writes.)
        cp = qc.launch("client", CLIENT_CTRL, "client", extra_env=env)
        c = qc.Ctl(CLIENT_CTRL).connect(120)
        winshot.move_window(winshot.main_window(cp.pid), 980, 40)
        c.wait_for(_joined, "client joined", timeout=240)
        log = _mod_log("client")
        ok &= _check((qc.RUNS / "client" / "saves" / "Game" / "World.bin").exists() and "World.bin ->" in log,
                     "client: the host's world goes to its own folder")
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after the first join", timeout=10)
        session1 = _net(c)["session"]

        # 1. The host crashes. The client notices, keeps playing on its own, and its offline coins don't count.
        _log("killing the host")
        qc_kill(hp)
        s = c.wait_for(lambda s: (s.get("net") or {}).get("lost"), "client notices the host is gone", timeout=20)
        ok &= _check(_in_gameplay(s), "client still in its game after losing the host")
        c.call("earn", amount=7)
        _log(f"client earned 7 while alone: coins {_world(c)['coins']}")

        # 2. The host comes back (its last save): the client reconnects and loads the host's world again.
        hp, h = _launch_host(env, fresh=False)
        s = c.wait_for(lambda s: (s.get("net") or {}).get("reconnects", 0) >= 1 and _joined(s),
                       "client reconnected and reloaded the host's world", timeout=240)
        ok &= _check(s["net"]["session"] != session1, "client saw that the host restarted (new session)")
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after reconnecting (offline coins rolled back)", timeout=10)
        h.call("earn", amount=5)
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after host earns 5", timeout=10)
        c.call("earn", amount=3)
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after client earns 3", timeout=10)

        # 3. The client's PC freezes long enough for the host to drop it; the host plays on meanwhile.
        _log("freezing the client for 9 s")
        _suspend(cp.pid, True)
        try:
            h.wait_for(lambda s: not (s.get("net") or {}).get("peers"), "host drops the frozen client", timeout=20)
            h.call("earn", amount=11)
            _log("host earned 11 while the client was frozen")
            time.sleep(2)
        finally:
            _suspend(cp.pid, False)
        s = c.wait_for(lambda s: (s.get("net") or {}).get("reconnects", 0) >= 2 and _joined(s),
                       "client back after the freeze", timeout=240)
        ok &= _check(s["net"]["session"] == _net(h)["session"], "same host session after the freeze")
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after the freeze (host's 11 arrived)", timeout=10)
        h.wait_for(lambda s: any(p["in_game"] for p in (s.get("net") or {}).get("peers", [])), "host sees the client again", 30)

        # 4. The host stops hosting: the client hears the goodbye right away, without waiting for a timeout.
        t0 = time.time()
        h.call("mp_leave")
        c.wait_for(lambda s: (s.get("net") or {}).get("host_left"), "client hears the host leave", timeout=3, interval=0.2)
        _log(f"client knew the host left after {time.time() - t0:.1f} s")
        ok &= _check(_in_gameplay(c.call("state")), "client keeps playing after the host left")
        for tag, proc in (("host", hp), ("client", cp)):
            winshot.capture_png(winshot.main_window(proc.pid), str(qc.RUNS / tag / "reconnect.png"))
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        if cp is not None:
            try:
                _suspend(cp.pid, False)
            except OSError:
                pass
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _reconnect_shared() -> bool:
    """test_reconnect with the shared copies: the host hangs (instead of crashing), the client's PC hangs, the host
    stops hosting. Ends the shared session's hosting, so it runs last."""
    import tests
    ok = True
    hp = cp = None
    try:
        hp, h = tests._start_host(fresh=True)
        h.call("earn", amount=40)
        cp, c = tests._start_client()
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after the first join", timeout=10)
        r0 = _net(c).get("reconnects", 0)

        # 1. The host hangs past the timeout. The client notices, keeps playing, and its offline coins don't count.
        _log("freezing the host for a while")
        _suspend(hp.pid, True)
        try:
            s = c.wait_for(lambda s: (s.get("net") or {}).get("lost"), "client notices the host is gone", timeout=20)
            ok &= _check(_in_gameplay(s), "client still in its game after losing the host")
            c.call("earn", amount=7)
            _log(f"client earned 7 while alone: coins {_world(c)['coins']}")
        finally:
            _suspend(hp.pid, False)
        # 2. The host is back: the client reconnects and loads the host's world again.
        s = c.wait_for(lambda s: (s.get("net") or {}).get("reconnects", 0) >= r0 + 1 and _joined(s),
                       "client reconnected and reloaded the host's world", timeout=240)
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after reconnecting (offline coins rolled back)", timeout=10)
        h.call("earn", amount=5)
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after host earns 5", timeout=10)
        c.call("earn", amount=3)
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after client earns 3", timeout=10)

        # 3. The client's PC freezes long enough for the host to drop it; the host plays on meanwhile.
        _log("freezing the client")
        _suspend(cp.pid, True)
        try:
            h.wait_for(lambda s: not (s.get("net") or {}).get("peers"), "host drops the frozen client", timeout=20)
            h.call("earn", amount=11)
            _log("host earned 11 while the client was frozen")
            time.sleep(2)
        finally:
            _suspend(cp.pid, False)
        s = c.wait_for(lambda s: (s.get("net") or {}).get("reconnects", 0) >= r0 + 2 and _joined(s),
                       "client back after the freeze", timeout=240)
        ok &= _check(s["net"]["session"] == _net(h)["session"], "same host session after the freeze")
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after the freeze (host's 11 arrived)", timeout=10)
        h.wait_for(lambda s: any(p["in_game"] for p in (s.get("net") or {}).get("peers", [])), "host sees the client again", 30)

        # 4. The host stops hosting: the client hears the goodbye right away, without waiting for a timeout.
        t0 = time.time()
        h.call("mp_leave")
        c.wait_for(lambda s: (s.get("net") or {}).get("host_left"), "client hears the host leave", timeout=3, interval=0.2)
        _log(f"client knew the host left after {time.time() - t0:.1f} s")
        ok &= _check(_in_gameplay(c.call("state")), "client keeps playing after the host left")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        for p in (hp, cp):
            if p is not None:
                try:
                    _suspend(p.pid, False)
                except OSError:
                    pass
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def qc_kill(proc) -> None:
    import subprocess
    qc.say_heard(proc.pid)
    subprocess.run(["taskkill", "/F", "/PID", str(proc.pid)], capture_output=True)
    time.sleep(2)


def _mod_log(tag: str) -> str:
    return "\n".join(p.read_text(encoding="utf-8", errors="replace") for p in (qc.RUNS / tag).glob("qcmp-*.log"))


def test_safety(keep: bool = False) -> bool:
    """Bad settings and broken networks never take the game down: it starts, says what's wrong and plays alone."""
    ok = True
    qc.kill_all()
    time.sleep(1)
    tags = ("safe_port", "safe_badhost", "safe_badrole", "safe_off", "safe_disabled")
    for tag in tags:
        shutil.rmtree(qc.RUNS / tag, ignore_errors=True)
    busy = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    busy.bind(("0.0.0.0", 0))
    port = busy.getsockname()[1]
    try:
        # 1. Hosting on a UDP port something else holds, and a client whose host name doesn't resolve.
        a = qc.launch("host", HOST_CTRL, "safe_port", extra_env={"QCMP_PORT": str(port)})
        b = qc.launch("client", CLIENT_CTRL, "safe_badhost", extra_env={"QCMP_HOST": "no-such-host.invalid"})
        ha, hb = qc.Ctl(HOST_CTRL).connect(120), qc.Ctl(CLIENT_CTRL).connect(120)
        sa = ha.wait_for(lambda s: s.get("scene") == "Menu" and (s.get("mp") or {}).get("panel_visible"), "port: menu", 120)
        sb = hb.wait_for(lambda s: s.get("scene") == "Menu" and (s.get("mp") or {}).get("panel_visible"), "badhost: menu", 120)
        ok &= _check("Can't host on UDP port" in sa["mp"]["error"] and "net" not in sa,
                     f"busy port: no session, panel says {sa['mp']['panel_status']!r}")
        ok &= _check("Can't find the host" in sb["mp"]["error"] and "net" not in sb,
                     f"bad host: no session, panel says {sb['mp']['panel_status']!r}")
        _new_game(ha, "safe_port")
        ok &= _check(_in_gameplay(ha.call("state")), "busy port: single player still works")
        qc.kill_all()
        time.sleep(2)

        # 2. A typo in the role, and multiplayer switched off.
        a = qc.launch("off", HOST_CTRL, "safe_badrole", extra_env={"QCMP_ROLE": "hots"})
        b = qc.launch("off", CLIENT_CTRL, "safe_off")
        ha, hb = qc.Ctl(HOST_CTRL).connect(120), qc.Ctl(CLIENT_CTRL).connect(120)
        sa = ha.wait_for(lambda s: s.get("scene") == "Menu" and (s.get("mp") or {}).get("panel_visible"), "badrole: menu", 120)
        ok &= _check(sa["mp"]["steam_mode"], "unknown role falls back to Steam mode (panel shown)")
        ok &= _check("unknown role 'hots'" in _mod_log("safe_badrole"), "the log says why")
        sb = hb.wait_for(lambda s: s.get("scene") == "Menu", "off: menu", 120)
        time.sleep(3)
        sb = hb.call("state")
        ok &= _check("mp" not in sb and "net" not in sb, "role = off: no session and no panel")
        _new_game(hb, "safe_off")
        sb = hb.call("state")
        ok &= _check(_in_gameplay(sb) and "net" not in sb, "role = off: single player works")
        hb.call("earn", amount=5)
        ok &= _check(_world(hb)["events_sent"] == 0, "role = off: nothing is sent anywhere")
        ok &= _check(any((qc.RUNS / "safe_off" / "saves").rglob("World.bin")), "role = off: save_dir still keeps the test's save apart")
        qc.kill_all()
        time.sleep(2)

        # 3. QCMP_DISABLE: the loader doesn't load the mod at all, the game runs untouched.
        boot = qc.GAME_DIR / "QCMP" / "boot.log"
        p = qc.launch("off", HOST_CTRL, "safe_disabled", extra_env={"QCMP_DISABLE": "1"})
        winshot.main_window(p.pid, timeout=90)
        time.sleep(20)
        alive = p.poll() is None
        lines = boot.read_text(errors="replace").splitlines() if boot.exists() else []
        mine = [ln for ln in lines if f"pid {p.pid}]" in ln]
        ok &= _check(alive, "QCMP_DISABLE: the game keeps running")
        ok &= _check(any("QCMP_DISABLE set" in ln for ln in mine) and not any("qcmp_init" in ln for ln in mine),
                     f"QCMP_DISABLE: the loader skipped the mod ({mine})")
        try:
            qc.Ctl(HOST_CTRL).connect(3)
            ok &= _check(False, "QCMP_DISABLE: no control port")
        except TimeoutError:
            _log("ok: QCMP_DISABLE: no control port")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        busy.close()
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _tweaks(ctl) -> dict:
    return ctl.call("state")["tweaks"]


def test_tweaks(keep: bool = False) -> bool:
    """The gameplay options: the host's values reach the client (never the other way), earned coins are multiplied
    once, and with tweaks = 0 everything is as without the mod's options."""
    import tests
    ok = True
    gameplay = ["coin_multiplier", "price_multiplier", "tool_damage", "creature_toughness", "player_speed", "robot_speed"]  # the host's count for everyone
    defaults = {**dict.fromkeys(gameplay, 1), "tweaks": 0, "max_players": 17, "boss_players": 17, "name_tags": 1, "chat": 1, "emotes": 1, "own_body": 1, "update_check": 1}
    h = c = None

    def active(ctl) -> dict:
        t = _tweaks(ctl)
        return {k: round(t[k]["active"], 3) for k in gameplay}

    def reaches(want: dict, what: str) -> bool:
        deadline = time.time() + 5
        while time.time() < deadline and not (active(h) == want and active(c) == want):
            time.sleep(0.2)
        return _check(active(h) == want and active(c) == want, f"{what}: host {active(h)}, client {active(c)}")

    def earns(ctl, who: str, amount: float, want: float) -> bool:
        good = _converge(h, c, lambda w: w.get("coins"), f"wallet before {who} earns", timeout=10)
        before, fixes = _world(h)["coins"], _world(c)["wallet_fixes"]
        ctl.call("earn", amount=amount)
        good &= _converge(h, c, lambda w: w.get("coins"), f"wallet after {who} earns {amount}", timeout=10)
        got = _world(h)["coins"] - before
        good &= _check(abs(got - want) < 0.01, f"{who} earns {amount}: the wallet gains {got}, expected {want}")
        # Without this, the host's total would hide a client that multiplied twice.
        return good & _check(_world(c)["wallet_fixes"] == fixes, "the client got there without the host's correction")

    try:
        hp, cp, h, c = tests.start_pair()
        c.wait_for(lambda s: (s.get("net") or {}).get("connected"), "client connected", 30)
        for ctl in (h, c):
            ctl.call("tweaks", set=defaults)
        for name, ctl in (("host", h), ("client", c)):
            for key, t in _tweaks(ctl).items():
                if isinstance(t, dict) and (not t["available"] or "bypassed_by" in t):
                    _log(f"{name}: {key}: {t}")
        ok &= _check(all(t["available"] for t in _tweaks(h).values() if isinstance(t, dict)), "every option works in this build")
        for name, ctl in (("host", h), ("client", c)):
            r = ctl.call("game_error")
            ok &= _check("NullReference" in r.get("threw", "") and r["price_depth"] == 0,
                         f"{name}: an error in the game's code lets the hook finish and reaches the game ({r})")
        vanilla = {k: 1 for k in gameplay}
        ok &= reaches(vanilla, "off")
        ok &= earns(h, "host (off)", 10, 10)

        # A client's own values don't count in the host's game.
        c.call("tweaks", set={"tweaks": 1, "coin_multiplier": 5})
        time.sleep(1)
        ok &= reaches(vanilla, "the client's own values are ignored")

        works = {k: _tweaks(h)[k]["available"] for k in gameplay}
        values = {"coin_multiplier": 2, "price_multiplier": 1.5, "tool_damage": 3, "creature_toughness": 0.5,
                  "player_speed": 1.25, "robot_speed": 2}
        h.call("tweaks", set={"tweaks": 1, **values})
        ok &= reaches({k: v if works[k] else 1 for k, v in values.items()}, "the host's values")
        ok &= _check(_tweaks(c)["from_host"], "the client knows they're the host's")
        ok &= earns(h, "host (x2)", 10, 20)
        ok &= earns(c, "client (x2)", 10, 20)
        _check(h.call("spend", amount=5).get("spent"), "spending isn't multiplied")
        ok &= _converge(h, c, lambda w: w.get("coins"), "wallet after spending", timeout=10)

        h.call("tweaks", set={"tweaks": 0})
        ok &= reaches(vanilla, "switched off, values kept")
        ok &= earns(h, "host (off again)", 10, 10)
        ok &= earns(c, "client (off again)", 10, 10)

        if not tests.SHARED:  # the shared client couldn't come back
            c.call("mp_leave")
            ok &= _check(active(c)["coin_multiplier"] == 5, "after leaving, the client's own values are back")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        for ctl in (h, c):
            try:
                if ctl is not None:
                    ctl.call("tweaks", set=defaults)
            except (OSError, ConnectionError):
                pass
        if not keep:
            qc.kill_all()
    _log("PASS" if ok else "FAIL")
    return bool(ok)


OLD_INI = """# Quadrillion Carrots multiplayer mod settings.
# role: off | host | client
role = off
# Address of the host (clients only). The host must forward UDP <port> if playing over the internet.
host = 10.1.2.3
port = 1234
# Name shown to other players
name = Player
# Local JSON control port for automation/testing (0 = off)
control_port = 0
"""


def test_install(keep: bool = False) -> bool:
    """deploy / undeploy into a scratch game folder (no game needed): backups, settings upgrade, clean removal,
    and the player zip."""
    ok = True
    saved = qc.GAME_DIR, qc.EXE, qc.MANIFEST
    tmp = Path(tempfile.mkdtemp(prefix="qcmp-install-"))
    try:
        qc.GAME_DIR, qc.EXE, qc.MANIFEST = tmp, tmp / "Quadrillion_Carrots.exe", tmp / "QCMP" / "deploy-manifest.json"
        qc.EXE.write_bytes(b"")
        (tmp / "version.dll").write_bytes(b"someone else's version.dll")
        before = {p.relative_to(tmp): p.read_bytes() for p in tmp.rglob("*") if p.is_file()}

        qc.deploy()
        ok &= _check((tmp / "version.dll").read_bytes() == (qc.BUILD / "version.dll").read_bytes(), "version.dll deployed")
        ok &= _check((tmp / "version.dll.qcmp-backup").read_bytes() == b"someone else's version.dll", "the old version.dll is backed up")
        ok &= _check((tmp / "QCMP" / "qcmp.dll").exists() and (tmp / "steam_appid.txt").exists(), "qcmp.dll and steam_appid.txt in place")
        ini = tmp / "QCMP" / "qcmp.ini"
        ok &= _check(qc.parse_ini(ini.read_text()).get("role") == "steam", "a new install defaults to role = steam")

        # A settings file from before Steam multiplayer gets upgraded, keeping the player's own choices.
        ini.write_text(OLD_INI)
        qc.deploy()
        v = qc.parse_ini(ini.read_text())
        ok &= _check(v.get("role") == "steam" and v.get("host") == "10.1.2.3" and v.get("port") == "1234" and v.get("name") == "",
                     f"old settings upgraded (role={v.get('role')} host={v.get('host')} name={v.get('name')!r})")
        ok &= _check((tmp / "QCMP" / "qcmp.ini.old").read_text() == OLD_INI, "old settings kept in qcmp.ini.old")
        custom = ini.read_text().replace("role = steam", "role = off")
        ini.write_text(custom)
        qc.deploy()
        ok &= _check(ini.read_text() == custom, "a current settings file is never changed (role = off stays)")
        ok &= _check(qc.upgrade_ini(OLD_INI.replace("role = off", "role = host"), (qc.ROOT / "dist" / "qcmp.ini").read_text())
                     .count("role = host") == 1, "an old UDP host setup stays a UDP host")
        ok &= _check(not (tmp / "version.dll.qcmp-backup.qcmp-backup").exists(), "redeploying doesn't back up our own files")

        qc.undeploy()
        after = {p.relative_to(tmp): p.read_bytes() for p in tmp.rglob("*") if p.is_file()}
        ok &= _check(after == before, f"undeploy restores the folder exactly (left: {sorted(map(str, set(after) ^ set(before)))})")

        z = zipfile.ZipFile(qc.package())
        names = sorted(z.namelist())
        ok &= _check(names == ["QCMP-INSTALL.txt", "QCMP/qcmp.dll", "QCMP/qcmp.ini", "version.dll"], f"player zip contents {names}")
        ok &= _check(z.read("version.dll") == (qc.BUILD / "version.dll").read_bytes(), "zip has the current build")
        ok &= _check(qc.parse_ini(z.read("QCMP/qcmp.ini").decode()).get("role") == "steam", "zip settings default to Steam")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        qc.GAME_DIR, qc.EXE, qc.MANIFEST = saved
        shutil.rmtree(tmp, ignore_errors=True)
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def _setup(*args, log: Path) -> int:
    import subprocess
    return subprocess.run([str(qc.SETUP), *args, f"/log={log}"], timeout=120).returncode


def test_setup(keep: bool = False) -> bool:
    """QCMP-Setup.exe in a scratch game folder (no game needed): install over another mod's version.dll and an old
    settings file, update, uninstall with the copy it leaves in QCMP (keeping player data), and the Steam lookup."""
    ok = True
    tmp = Path(tempfile.mkdtemp(prefix="qcmp-setup-"))
    outside = Path(tempfile.mkdtemp(prefix="qcmp-outside-"))
    log = qc.RUNS / "setup.log"
    log.parent.mkdir(exist_ok=True)
    log.unlink(missing_ok=True)
    try:
        (tmp / "Quadrillion_Carrots.exe").write_bytes(b"")
        (tmp / "version.dll").write_bytes(b"someone else's version.dll")
        before = {p.relative_to(tmp): p.read_bytes() for p in tmp.rglob("*") if p.is_file()}
        (tmp / "QCMP").mkdir()
        (tmp / "QCMP" / "qcmp.ini").write_text(OLD_INI)
        base = ["/S", f"/D={tmp}", "/noregistry"]

        ok &= _check(_setup(*base, log=log) == 0, "silent install exits 0")
        ok &= _check((tmp / "version.dll").read_bytes() == (qc.BUILD / "version.dll").read_bytes(), "version.dll installed")
        ok &= _check((tmp / "version.dll.qcmp-backup").read_bytes() == b"someone else's version.dll", "the other version.dll is kept aside")
        ok &= _check((tmp / "QCMP" / "qcmp.dll").read_bytes() == (qc.BUILD / "qcmp" / "qcmp.dll").read_bytes(), "qcmp.dll installed")
        ok &= _check((tmp / "QCMP" / "QCMP-Setup.exe").exists() and (tmp / "QCMP" / "README.txt").exists(), "setup copy and README in QCMP")
        ok &= _check(not (tmp / "steam_appid.txt").exists(), "no steam_appid.txt for players")
        v = qc.parse_ini((tmp / "QCMP" / "qcmp.ini").read_text())
        ok &= _check(v.get("role") == "steam" and v.get("host") == "10.1.2.3" and v.get("name") == "",
                     f"old settings upgraded, choices kept (role={v.get('role')} host={v.get('host')} name={v.get('name')!r})")
        ok &= _check((tmp / "QCMP" / "qcmp.ini.old").read_text() == OLD_INI, "old settings kept in qcmp.ini.old")

        custom = (tmp / "QCMP" / "qcmp.ini").read_text().replace("role = steam", "role = off")
        (tmp / "QCMP" / "qcmp.ini").write_text(custom)
        ok &= _check(_setup(*base, log=log) == 0, "installing again (update) exits 0")
        ok &= _check((tmp / "QCMP" / "qcmp.ini").read_text() == custom, "an update keeps the player's settings")
        ok &= _check((tmp / "version.dll.qcmp-backup").read_bytes() == b"someone else's version.dll"
                     and not (tmp / "version.dll.qcmp-backup.qcmp-backup").exists(), "an update doesn't back up our own files")

        # A leftover game process (its crash handler, say) still has version.dll loaded.
        import ctypes
        k32 = ctypes.WinDLL("kernel32", use_last_error=True)
        k32.LoadLibraryExW.restype = ctypes.c_void_p
        held = k32.LoadLibraryExW(str(tmp / "version.dll"), None, 1)  # DONT_RESOLVE_DLL_REFERENCES: loaded, not started
        ok &= _check(bool(held) and _setup(*base, log=log) == 0, "an update works while version.dll is in use")
        ok &= _check(len(list(tmp.glob("version.dll.*.qcmp-old"))) == 1, "the file in use is moved aside")
        k32.FreeLibrary(ctypes.c_void_p(held))
        ok &= _check(_setup(*base, log=log) == 0 and not list(tmp.glob("*.qcmp-old")), "the next run removes it")

        # Updates from GitHub: a newer version is fetched, a damaged download changes nothing, without internet the setup's own is installed.
        import setupshot
        zip_, version = qc.PACKAGE.read_bytes(), lambda: json.loads((tmp / "QCMP" / qc.INSTALL_MANIFEST).read_text())["version"]
        at = lambda hub: f"/releases={hub.url}/latest"
        ok &= _check(_setup(*base, "/update", at(setupshot.GitHub("9.8.7", zip_)), log=log) == 0 and version() == "9.8.7", "/update installs the newest release")
        ok &= _check(_setup(*base, "/update", at(setupshot.GitHub("9.9.9", zip_, wrong=True)), log=log) != 0 and version() == "9.8.7", "a download with another checksum is refused")
        ok &= _check(_setup(*base, "/update", f"/releases={setupshot.NOWHERE}", log=log) == 0 and version() == qc.mod_version(), "without internet, the version in the setup")

        # Player data the mod made while playing stays; everything else goes.
        (tmp / "QCMP" / "client-save" / "Game").mkdir(parents=True)
        (tmp / "QCMP" / "client-save" / "Game" / "World.bin").write_bytes(b"friend's world")
        (tmp / "QCMP" / "world-copies" / "2027-01-31_20-15-00").mkdir(parents=True)
        (tmp / "QCMP" / "world-copies" / "2027-01-31_20-15-00" / "World.bin").write_bytes(b"a copy of the player's own")
        (tmp / "QCMP" / "logs").mkdir()
        (tmp / "QCMP" / "logs" / "qcmp-game-1.log").write_text("log")
        (tmp / "QCMP" / "boot.log").write_text("boot")
        # A changed list of installed files can't make the setup delete or move anything that isn't the mod's.
        (outside / "keep.txt").write_bytes(b"not ours")
        manifest = tmp / "QCMP" / qc.INSTALL_MANIFEST
        listed = json.loads(manifest.read_text())
        listed["created"] += [rf"..\{outside.name}\keep.txt", rf"QCMP\..\..\{outside.name}\keep.txt", str(outside / "keep.txt"),
                              f"../{outside.name}/keep.txt", "Quadrillion_Carrots.exe"]
        listed["backups"]["Quadrillion_Carrots.exe"] = rf"..\{outside.name}\keep.txt"
        manifest.write_text(json.dumps(listed))
        import subprocess
        rc = subprocess.run([str(tmp / "QCMP" / "QCMP-Setup.exe"), "/uninstall", *base, f"/log={log}"], timeout=120).returncode
        ok &= _check(rc == 0, "uninstall with the copy in QCMP exits 0")
        time.sleep(4)  # the setup copy goes once the process that started the uninstall has exited
        after = {p.relative_to(tmp): p.read_bytes() for p in tmp.rglob("*") if p.is_file()}
        player = {p for p in after if p.parts[0] == "QCMP"}
        ok &= _check({k: v for k, v in after.items() if k not in player} == before,
                     f"uninstall puts the folder back (diff: {sorted(map(str, (set(after) - player) ^ set(before)))})")
        ok &= _check(player == {Path("QCMP/client-save/Game/World.bin"), Path("QCMP/world-copies/2027-01-31_20-15-00/World.bin")},
                     f"only player data is left in QCMP: {sorted(map(str, player))}")
        ok &= _check((outside / "keep.txt").exists() and log.read_text().count(": ignoring '") >= 6, "files outside of the mod stay, whatever the list says")

        # Another mod takes version.dll over after the install: it stays when ours goes, and an update keeps it aside.
        proxy = tmp / "version.dll"
        ok &= _check(_setup(*base, log=log) == 0, "installed again")
        proxy.write_bytes(b"a third mod's version.dll")
        ok &= _check(_setup(*base, log=log) == 0 and proxy.read_bytes() == (qc.BUILD / "version.dll").read_bytes(), "an update takes version.dll back")
        kept = {p.read_bytes() for p in tmp.glob("version.dll.qcmp-backup*")}
        ok &= _check(kept == {b"someone else's version.dll", b"a third mod's version.dll"}, f"and overwrites no backup ({len(kept)})")
        proxy.write_bytes(b"a fourth one")
        (tmp / "QCMP" / "mods" / ".cache" / "ab").mkdir(parents=True)
        (tmp / "QCMP" / "mods" / ".cache" / "ab" / "mod.dll").write_bytes(b"dll")
        (tmp / "QCMP" / "mods" / "enabled.txt").write_text("")
        (tmp / "QCMP" / "mods" / "mine.zip").write_bytes(b"zip")
        # Steam removed the game, and left what isn't its own.
        qc_exe = tmp / "Quadrillion_Carrots.exe"
        qc_exe.unlink()
        ok &= _check(_setup("/uninstall", *base, log=log) == 0, "uninstalls when the game is gone")
        ok &= _check(proxy.read_bytes() == b"a fourth one", "another mod's version.dll is left alone")
        left = sorted(str(p.relative_to(tmp / "QCMP")).replace("\\", "/") for p in (tmp / "QCMP").rglob("*") if p.is_file())
        ok &= _check(left == ["client-save/Game/World.bin", "mods/mine.zip", "world-copies/2027-01-31_20-15-00/World.bin"],
                     f"the player's zips stay, the loader's own files go: {left}")

        if qc.EXE.exists():
            r = _setup("/S", "/find", log=log)
            found = [ln for ln in log.read_text().splitlines() if "game: " in ln]
            ok &= _check(r == 0 and found and found[-1].lower().endswith(str(qc.GAME_DIR).lower()), f"finds the game through Steam: {found[-1:] }")
        else:
            _skip(f"that the setup finds the game through Steam: there is no game in {qc.GAME_DIR}")
        ok &= _check(_setup("/S", f"/D={tmp / 'nope'}", "/noregistry", log=log) == 1, "a folder without the game is refused")
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
        shutil.rmtree(outside, ignore_errors=True)
    _log("PASS" if ok else "FAIL")
    return bool(ok)


def test_setupover(keep: bool = False) -> bool:
    """QCMP-Setup.exe in scratch game folders (no game needed), over other versions of the mod, from a setup or unpacked by
    hand: older ones, and the newer one of another project that counts on its own. Then what it makes of the releases page."""
    import os
    import setupshot
    ok, mine, zip_ = True, qc.mod_version(), qc.PACKAGE.read_bytes()
    root = Path(tempfile.mkdtemp(prefix="qcmp-over-"))
    log = qc.RUNS / "setupover.log"
    log.parent.mkdir(exist_ok=True)
    log.unlink(missing_ok=True)
    files = lambda d: {p.relative_to(d).as_posix(): p.read_bytes() for p in d.rglob("*") if p.is_file()}
    yours = {"QCMP/mods/mine.zip": b"zip", "QCMP/client-save/Game/World.bin": b"friend's world", "QCMP/qcmp-inventory/a.json": b"{}",
             "QCMP/qcmp-player-id.txt": b"me", "QCMP/world-copies/2027-01-31_20-15-00/World.bin": b"a copy of the player's own"}

    def unpack(game: Path, version: str) -> None:
        setupshot.unpack(zip_, version, game)
        with open(game / "version.dll", "ab") as f:
            f.write(b"another build")

    def set_up(game: Path, version: str) -> None:
        """As the setup of that version leaves it."""
        unpack(game, version)
        (game / "QCMP-INSTALL.txt").rename(game / "QCMP" / "README.txt")
        (game / "QCMP" / "QCMP-Setup.exe").write_bytes(b"its setup")
        created = [rf"QCMP\{n}" for n in ("QCMP-Setup.exe", "README.txt", "qcmp.dll", "qcmp.ini")] + ["version.dll"]
        (game / "QCMP" / qc.INSTALL_MANIFEST).write_text(json.dumps({"version": version, "created": created, "backups": {}}))

    version = lambda game: json.loads((game / "QCMP" / qc.INSTALL_MANIFEST).read_text())["version"]
    try:
        ways = {"1.0.2 from its setup": lambda g: set_up(g, "1.0.2"), "1.0.2 unpacked by hand": lambda g: unpack(g, "1.0.2"),
                "9.8.7 from its setup": lambda g: set_up(g, "9.8.7"), "9.8.7 by hand over this one": lambda g: (set_up(g, mine), unpack(g, "9.8.7"))}
        for name, there in ways.items():
            game = root / name.replace(" ", "-")
            game.mkdir()
            (game / "Quadrillion_Carrots.exe").write_bytes(b"")
            there(game)
            ini = game / "QCMP" / "qcmp.ini"
            settings = ini.read_bytes().replace(b"role = steam", b"role = off")
            ini.write_bytes(settings)
            for rel, data in yours.items():
                (game / rel).parent.mkdir(parents=True, exist_ok=True)
                (game / rel).write_bytes(data)
            base = ["/S", f"/D={game}", "/noregistry"]
            ok &= _check(_setup(*base, log=log) == 0, f"{name}: installs over it")
            now = files(game)
            ok &= _check(now["version.dll"] == (qc.BUILD / "version.dll").read_bytes() and now["QCMP/qcmp.dll"] == (qc.BUILD / "qcmp" / "qcmp.dll").read_bytes()
                         and version(game) == mine, f"{name}: it is {mine} now")
            ok &= _check(now["QCMP/qcmp.ini"] == settings and yours.items() <= now.items(), f"{name}: settings, mods and saves are kept")
            extra = sorted(now.keys() - yours.keys() - {"Quadrillion_Carrots.exe", "version.dll", "QCMP/qcmp.dll", "QCMP/qcmp.ini", "QCMP/README.txt",
                                                        "QCMP/QCMP-Setup.exe", f"QCMP/{qc.INSTALL_MANIFEST}"})
            ok &= _check(not extra, f"{name}: nothing else is there {extra}")
            ok &= _check(_setup("/uninstall", *base, log=log) == 0 and files(game) == {"Quadrillion_Carrots.exe": b""} | yours,
                         f"{name}: uninstalled, only the player's things are left")
            shutil.rmtree(game)

        # Only a newer version of its own project's is fetched, whether versions have three parts or four.
        game = root / "updates"
        game.mkdir()
        (game / "Quadrillion_Carrots.exe").write_bytes(b"")
        base = ["/S", f"/D={game}", "/noregistry", "/update"]
        p = [int(x) for x in mine.split(".")] + [0] * (3 - mine.count("."))  # four of them
        text = lambda *parts: ".".join(map(str, parts))
        for other, newer in ((mine, False), (text(*p), False), (text(0, 9, 9), False), (text(*p[:3]), False),
                             (text(*p[:3], p[3] + 1), True), (text(*p[:3], p[3] + 10), True), (text(p[0], p[1], p[2] + 1), True), (text(p[0], p[1] + 1, 0), True)):
            rc = _setup(*base, f"/releases={setupshot.GitHub(other, zip_).url}/latest", log=log)
            ok &= _check(rc == 0 and version(game) == (other if newer else mine), f"{mine}, and {other} on GitHub: installs {version(game)}")

        # No release yet, a sign-in page of a network, releases without the zip or its checksum...
        asset = {"name": "QCMP-mod.zip", "digest": "sha256:" + "0" * 64, "browser_download_url": "http://127.0.0.1:9/zip"}
        page = lambda tag, *assets: (200, json.dumps({"tag_name": tag, "assets": assets}))
        for name, answer in {"no release": (404, '{"message": "Not Found"}'), "too many questions": (403, "{}"), "another page": (200, "<html>Sign in</html>"),
                             "a list": (200, "[]"), "nothing": (200, ""), "no name": page(None, asset), "a name that's no version": page("v9.8.7-beta", asset),
                             "no files": page("v9.8.7"), "another file": page("v9.8.7", asset | {"name": "QCMP-Setup.exe"}),
                             "no checksum": page("v9.8.7", asset | {"digest": None}), "no address": page("v9.8.7", asset | {"browser_download_url": None})}.items():
            (game / "QCMP" / "qcmp.dll").unlink()
            rc = _setup(*base, f"/releases={setupshot.GitHub(answer=answer).url}/latest", log=log)
            ok &= _check(rc == 0 and version(game) == mine and (game / "QCMP" / "qcmp.dll").exists(), f"{name} on GitHub: installs its own version")
        ok &= _check("ERROR" not in log.read_text(encoding="utf-8"), "without an error")

        # Left to itself it asks this project's page. (Sent to a proxy that isn't there: nothing leaves this PC.)
        os.environ["HTTPS_PROXY"] = "http://127.0.0.1:9"
        try:
            ok &= _check(_setup(*base, log=log) == 0 and f"no version from https://api.github.com/repos/{qc.repository()}/releases/latest: " in log.read_text(encoding="utf-8"),
                         f"looks for newer versions at {qc.repository()}")
        finally:
            del os.environ["HTTPS_PROXY"]
    except Exception as e:  # noqa: BLE001
        _log(f"FAIL: {e}")
        ok = False
    finally:
        shutil.rmtree(root, ignore_errors=True)
    _log("PASS" if ok else "FAIL")
    return bool(ok)
