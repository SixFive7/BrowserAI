# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

# Runs arms, one browser at a time, and keeps one line of JSON per event of each arm in <out>\raw:
#   run.py --browsers <copies of the four builds> --bundles <the two playwright-core packages> --out <a new folder> F2:1 F2:2 ...
# In the runs of 2026-12-28 the paths were constants, and the arms F3up2 to C9kill stood in a second file; the rest is as it ran.
import argparse
import base64
import ctypes
import json
import os
import re
import shutil
import socket
import sqlite3
import struct
import sys
import threading
import time
import urllib.request
from urllib.parse import quote as quote_url

import desk as D
import hush
import server

BROWSERS = BUNDLES = ROOT = RAW = PROFILES = LOGS = None  # from the command line, below
CDP_PORT = 47621
EXE = {("ff", "old"): r"firefox-1553\firefox\firefox.exe", ("ff", "new"): r"firefox-1588\firefox\firefox.exe",
       ("cr", "old"): r"chromium-1247\chrome-win64\chrome.exe", ("cr", "new"): r"chromium-1259\chrome-win64\chrome.exe"}
# ChildEnvironment.InheritedWhenSet, without the proxy names
INHERIT = """SystemRoot windir SystemDrive COMSPEC PATH PATHEXT NUMBER_OF_PROCESSORS PROCESSOR_ARCHITECTURE PROCESSOR_IDENTIFIER OS
TEMP TMP USERPROFILE LOCALAPPDATA APPDATA HOMEDRIVE HOMEPATH PUBLIC ProgramData ALLUSERSPROFILE ProgramFiles ProgramFiles(x86)
ProgramW6432 CommonProgramFiles CommonProgramFiles(x86) CommonProgramW6432 USERNAME USERDOMAIN COMPUTERNAME SESSIONNAME""".split()
PREFS = {"toolkit.winRegisterApplicationRestart": False, "signon.rememberSignons": False,
         "browser.sessionstore.resume_session_once": True, "browser.sessionstore.restore_on_demand": False,
         "browser.sessionstore.restore_tabs_lazily": False}
WEBMCP = {"dom.modelcontext.enabled": True, "dom.modelcontext.testing.enabled": True}


def environment(fam, ver, extra):
    env = {k: os.environ[k] for k in INHERIT if k in os.environ}
    env.update({"PLAYWRIGHT_SKIP_BROWSER_GC": "1", "PLAYWRIGHT_SKIP_BROWSER_DOWNLOAD": "1"})
    if fam == "ff":
        env["MOZ_DISABLE_SAFE_MODE_KEY"] = "1"
        if ver == "new":
            env.update({"MOZ_REMOTE_SETTINGS_DISABLED": "1", "MOZ_REMOTE_SETTINGS_DEVTOOLS": "1"})
    env.update(extra)
    return env


def chromium_switches(ver):
    """Playwright's own list, read as text out of the bundle that version of BrowserAI carries."""
    v = {"old": "1.64.0-alpha-1790635538000", "new": "1.67.0-alpha-2026-12-17"}[ver]
    s = open(os.path.join(BUNDLES, v, "package", "lib", "coreBundle.js"), encoding="utf8").read()
    a = s.index("disabledFeatures = [\n")
    b = s.index("chromiumSwitches = (options) => [", a)
    c = s.index("].filter(Boolean)", b)
    code = lambda t: re.sub(r"(?m)^\s*//.*$", "", t)
    off = re.findall(r'"(\w+)"', code(s[a:s.index("].filter(Boolean)", a)]))
    on = "CDPScreenshotNewSurface" + (",SkipListAccountsWithoutGaiaCookies" if ver == "new" else "")
    r = []
    for x in re.findall(r'"(--[^"]+)"', code(s[b:c])):
        r.append("--disable-features=" + ",".join(off) if x == "--disable-features=" else "--enable-features=" + on if x.startswith("--enable-features=") else x)
    return r


def chromium_args(ver, profile, transport, headed, extra):
    ua = open(os.path.join(BROWSERS, {"old": "chromium-1247", "new": "chromium-1259"}[ver], "browserai-user-agent.txt"), encoding="utf8").read().splitlines()[1]
    r = chromium_switches(ver)
    if ver == "old":
        r.append("--enable-unsafe-swiftshader")
    if not headed:
        r += ["--headless", "--hide-scrollbars", "--mute-audio",
              "--blink-settings=primaryHoverType=2,availableHoverTypes=2,primaryPointerType=4,availablePointerTypes=4"]
    r += ["--enable-automation", "--disable-blink-features=AutomationControlled", "--restore-last-session",
          "--enable-aggressive-domstorage-flushing", "--hide-crash-restore-bubble"]
    r += ["--disable-stack-profiler"] if ver == "old" else ["--enable-features=WebMCP,CDPScreenshotNewSurface,SkipListAccountsWithoutGaiaCookies"]
    if not headed:
        r.append("--user-agent=" + ua)
    if ver == "new":
        r.append("--accept-lang=en-US")
    r += extra
    r.append("--user-data-dir=" + profile)
    r.append("--remote-debugging-pipe" if transport == "pipe" else f"--remote-debugging-port={CDP_PORT}")
    return r


def cdp_close():
    """Browser.close over the port: one web socket, one message."""
    j = json.load(urllib.request.urlopen(f"http://127.0.0.1:{CDP_PORT}/json/version", timeout=20))
    path = j["webSocketDebuggerUrl"].split(str(CDP_PORT), 1)[1]
    s = socket.create_connection(("127.0.0.1", CDP_PORT), 20)
    key = base64.b64encode(os.urandom(16)).decode()
    s.sendall(f"GET {path} HTTP/1.1\r\nHost: 127.0.0.1:{CDP_PORT}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: {key}\r\nSec-WebSocket-Version: 13\r\n\r\n".encode())
    s.settimeout(20)
    head = s.recv(4096)
    if b" 101 " not in head:
        raise OSError("no web socket: " + head[:80].decode("latin1"))
    m, mask = json.dumps({"id": 1, "method": "Browser.close"}).encode(), os.urandom(4)
    s.sendall(bytes([0x81, 0x80 | len(m)]) + mask + bytes(c ^ mask[i % 4] for i, c in enumerate(m)))
    try:
        s.recv(4096)
    except OSError:
        pass
    s.close()
    return j.get("Browser")


def rows(path, sql):
    """Reads a copy, so that the profile is not touched."""
    if not os.path.exists(path):
        return None
    t = os.path.join(LOGS, "copy.sqlite")
    for x in ("", "-wal", "-shm", "-journal"):
        if os.path.exists(t + x):
            os.remove(t + x)
        if os.path.exists(path + x):
            shutil.copyfile(path + x, t + x)
    try:
        c = sqlite3.connect(t)
        try:
            return c.execute(sql).fetchall()
        finally:
            c.close()
    except sqlite3.Error as e:
        return "error " + str(e)


def origins(p, whole=False):
    """The site folders of a Firefox profile: how many files each holds and, at rest, the bytes of its .metadata-v2."""
    r, base = {}, os.path.join(p, "storage", "default")
    for o in (os.listdir(base) if os.path.isdir(base) else []):
        try:
            n = sum(len(fs) for _, _, fs in os.walk(os.path.join(base, o)))
            r[o] = [n, open(os.path.join(base, o, ".metadata-v2"), "rb").read().hex() if os.path.exists(os.path.join(base, o, ".metadata-v2")) else None] if whole else n
        except OSError as e:
            r[o] = str(e)
    return r


def text(p):
    try:
        return open(p, encoding="utf8", errors="replace").read()
    except OSError:
        return None


def state(fam, p):
    """What stands in the profile while no browser runs on it."""
    if not os.path.isdir(p):
        return {}
    r = {}
    if fam == "ff":
        ini = text(os.path.join(p, "compatibility.ini"))
        r["compatibility.ini"] = ini and [x for x in ini.splitlines() if x.startswith(("LastVersion", "Encrypted", "Invalidate"))]
        r["cookies.sqlite"] = [rows(os.path.join(p, "cookies.sqlite"), "pragma user_version"),
                               rows(os.path.join(p, "cookies.sqlite"), "select host||' '||name from moz_cookies order by 1")]
        idb = {}
        for d, _, fs in os.walk(os.path.join(p, "storage", "default")):
            for f in fs:
                if f.endswith(".sqlite") and os.path.basename(d) == "idb":
                    q = os.path.join(d, f)
                    v = rows(q, "pragma user_version")
                    idb[os.path.basename(os.path.dirname(d)) + " " + str(rows(q, "select name from database"))] = v if isinstance(v, str) else f"{v[0][0] >> 4}.{v[0][0] & 15}"
        for o in (os.listdir(os.path.join(p, "storage", "default")) if os.path.isdir(os.path.join(p, "storage", "default")) else []):
            v = rows(os.path.join(p, "storage", "default", o, "cache", "caches.sqlite"), "pragma user_version")
            if v:
                r.setdefault("cache schema", {})[o] = v if isinstance(v, str) else v[0][0]
        r["idb schema"] = idb
        r["origins"] = origins(p, True)
        for n in ("places.sqlite", "storage.sqlite", "permissions.sqlite", "content-prefs.sqlite", "key4.db", "cert9.db", "favicons.sqlite"):
            r.setdefault("user_version", {})[n] = rows(os.path.join(p, n), "pragma user_version")
        r["set aside"] = [n for n in os.listdir(p) if ".bak" in n or ".corrupt" in n]
    else:
        r["Last Version"] = text(os.path.join(p, "Last Version"))
        s = os.path.join(p, "Snapshots")
        r["Snapshots"] = {n: sorted(os.listdir(os.path.join(s, n))) for n in os.listdir(s)} if os.path.isdir(s) else None
        for n in (os.listdir(s) if os.path.isdir(s) else []):
            q = os.path.join(s, n, "Default")
            if os.path.isdir(q):
                r["Snapshots"][n + "\\Default"] = sorted(os.listdir(q))
        r["set aside"] = [n for n in os.listdir(p) if n.endswith(".CHROME_DELETE")]
        d = os.path.join(p, "Default")
        r["cookies"] = [rows(os.path.join(d, "Network", "Cookies"), "select value from meta where key='version'"),
                        rows(os.path.join(d, "Network", "Cookies"), "select host_key||' '||name||' '||is_persistent from cookies order by 1")]
        r["Web Data"] = [rows(os.path.join(d, "Web Data"), "select value from meta where key='version'"),
                         rows(os.path.join(d, "Web Data"), "select count(*) from autofill")]
        i = os.path.join(d, "IndexedDB")
        r["IndexedDB"] = sorted(os.listdir(i)) if os.path.isdir(i) else None
        r["Default"] = len(os.listdir(d)) if os.path.isdir(d) else None
    return r


def add_typed_form_data(p):
    c = sqlite3.connect(os.path.join(p, "Default", "Web Data"))
    try:
        c.execute("insert into autofill(name,value,value_lower,date_created,date_last_used,count) values('city','Utrecht','utrecht',1798000000,1798000000,3)")
        c.commit()
    finally:
        c.close()


class Arm:
    def __init__(self, name, rep, desk):
        self.id, self.desk = f"{name}-{rep}", desk
        self.fam = "ff" if name.startswith("F") else "cr"
        self.profile = os.path.join(PROFILES, self.id, "profile")
        if os.path.exists(os.path.dirname(self.profile)):
            os.rename(os.path.dirname(self.profile), os.path.dirname(self.profile) + time.strftime("-kept-%H%M%S"))
        os.makedirs(self.profile)
        self.run = self.id.replace("-", "x") + "x" + str(int(time.time()))
        self.log = open(os.path.join(RAW, self.id + ".jsonl"), "w", encoding="utf8")
        self.step = 0
        server.S.log = self.log
        server.S.run = self.run

    def note(self, kind, **kw):
        server.note(kind, **kw)

    def remove(self, *names):
        for n in names:
            f = os.path.join(self.profile, n)
            there = os.path.exists(f)
            if os.path.isdir(f):
                shutil.rmtree(f)
            elif there:
                os.remove(f)
            self.note("removed", name=n, was_there=there, gone=not os.path.exists(f))
            print(f"  {self.id} removed {n}: was there {there}")

    def write(self, name, body):
        open(os.path.join(self.profile, name), "w", encoding="utf8", newline="").write(body)
        self.note("written", name=name, body=body)

    def go(self, ver, env=None, args=None, transport="port", headed=False, box=False, idle_b=None, wait=170, while_up=None, kill=False):
        self.step += 1
        k, S = self.step, server.S
        with S.lock:
            S.step, S.n, S.quiet_b, S.reports = k, k, (self.step == 2 if idle_b is None else idle_b), []
        want = set("AC" if S.quiet_b else "ABCD")
        urls = [f"http://{h}:{server.PORT}/page?run={self.run}&step={k}" for h, x in server.SITES.items() if x in want]
        if self.fam == "ff":
            a = ["-no-remote"] + (["-wait-for-browser", "-foreground"] if headed else ["-headless"]) + ["-profile", self.profile, "-juggler-pipe"] + (args or []) + urls
            pipes = True
        else:
            a = chromium_args(ver, self.profile, transport, headed, args or []) + urls[:1]  # headless Chromium takes one address
            pipes = transport == "pipe"
        t0 = time.monotonic()
        p = D.Proc(self.desk, os.path.join(BROWSERS, EXE[self.fam, ver]), a, environment(self.fam, ver, env or {}), ROOT,
                   os.path.join(LOGS, f"{self.id}-{k}.log"), pipes)
        self.note("start", version=ver, pid=p.pid, line=p.line, extra_env=env or {}, step=k)
        silenced, stop = {}, threading.Event()

        def silence():
            D.k32.SetThreadPriority(D.H(-2), 2)
            while not stop.is_set():
                for q in p.pids():
                    if silenced.get(q) in (None, "later"):
                        silenced[q] = hush.hush(q)
                time.sleep(0.02)

        threading.Thread(target=silence, daemon=True).start()
        if self.fam == "ff":
            prefs = {**PREFS, **(WEBMCP if ver == "new" else {})}
            p.send({"id": 1, "method": "Browser.enable", "params": {"attachToDefaultContext": False, "userPrefs": [{"name": n, "value": v} for n, v in prefs.items()]}})
        dialogs, his, pids, end = {}, [], set(), t0 + wait
        got_box = None
        first_exit = None
        more = urls[1:] if self.fam == "cr" else []
        storage, last = [], None
        while time.monotonic() < end:
            if self.fam == "ff" and (seen := origins(self.profile)) != last:
                storage.append([round(time.monotonic() - t0, 1), seen])
                last = seen
            now = p.pids()
            pids |= set(now)
            for w in self.desk.windows():
                if w["pid"] in pids and (w["class"] == "#32770" or w.get("title")):
                    dialogs[(w["class"], w.get("title"), w["pid"])] = w
                    if w["class"] == "#32770":
                        got_box = w
            h = D.his_windows(pids)
            his += h["ours"]
            if first_exit is None and p.exit_code() is not None:
                first_exit = [p.exit_code(), round(time.monotonic() - t0, 1), len(p.pids())]
            with S.lock:
                have = {r["site"] for r in S.reports if r.get("step") == k and r.get("active")}
            if more and ("A", self.run, k) in S.served:
                try:
                    for i, x in enumerate(more):
                        if pipes:
                            p.send({"id": 100 + i, "method": "Target.createTarget", "params": {"url": x}})
                        else:
                            urllib.request.urlopen(urllib.request.Request(f"http://127.0.0.1:{CDP_PORT}/json/new?" + quote_url(x), method="PUT"), timeout=20).read()
                    more = []
                except OSError as e:
                    self.note("opening the other sites failed", error=str(e))
            if want <= have or got_box or (not p.pids()):
                break
            time.sleep(0.4)
        took = round(time.monotonic() - t0, 1)
        if got_box:
            time.sleep(8)  # does it stay, and does anything reach the server while it is up?
            still = [w for w in self.desk.windows() if w["hwnd"] == got_box["hwnd"]]
            self.note("box", window=got_box, still_up_after_8_s=bool(still), silenced=silenced.get(got_box["pid"]))
            self.desk.close_window(got_box["hwnd"])
        elif want <= have:
            time.sleep(3)
            if while_up:
                while_up()
        with S.lock:
            reports = list(S.reports)
        closed = None
        if kill:
            closed = "killed"
        elif p.pids() and not got_box:
            try:
                closed = cdp_close() if not pipes else p.send({"id": 9, "method": "Browser.close", "params": {}})
            except Exception as e:
                closed = "error " + str(e)
        gone = False if kill else p.wait_tree_gone(60)
        code = p.exit_code()
        stop.set()
        left = p.end()
        time.sleep(1)
        st = state(self.fam, self.profile)
        answers = [m for m in p.messages if "id" in m or "raw" in m][:3]
        self.note("end", version=ver, seconds=took, first_process_exit=first_exit, close=closed, ended_by_itself=gone, exit_code=code, killed=left,
                  silenced=silenced, dialogs=list(dialogs.values()), on_his_desktop=his, storage_seen=storage, pipe=answers)
        self.note("state", state=st)
        if box:
            print(f"  box: {got_box and got_box['texts']}")
        line = {"step": k, "ver": ver, "s": took, "exit": code, "itself": gone}
        if first_exit:
            line["first process"] = first_exit
        for r in reports:
            if not r.get("active"):
                continue
            c = r.get("cookies_late") or r.get("cookies_early")
            b = r.get("before") or {}
            line[r["site"]] = {"cookies": c, "ls": b.get("ls"), "idb": b.get("idb"), "cache": b.get("cache"), "wrote": r.get("wrote"), **({"failed": r["failed"]} if "failed" in r else {})}
        if his:
            line["ON HIS DESKTOP"] = his
        extra = {(w["class"], w.get("title")) for w in dialogs.values()}
        if extra:
            line["windows"] = sorted(map(str, extra))
        line["state"] = {x: st.get(x) for x in ("compatibility.ini", "cache schema", "set aside", "Last Version", "Web Data", "IndexedDB") if st.get(x) is not None}
        if self.fam == "cr":
            line["state"]["Snapshots"] = st.get("Snapshots") and sorted(st["Snapshots"])
        print("  " + self.id + " " + json.dumps(line))
        sys.stdout.flush()
        return got_box


INI, LV = "compatibility.ini", "Last Version"
ALLOW = {"MOZ_ALLOW_DOWNGRADE": "1"}
MIGRATED = ["--user-data-migrated"]


def f1(a, headed=False):
    a.go("old", headed=headed); a.go("new", headed=headed)
    a.go("old", box=True, headed=headed, wait=90); a.go("new", headed=headed)


def f2(a):
    a.go("old"); a.go("new"); a.go("old", env=ALLOW); a.go("new")


def f3(a):
    a.go("old"); a.go("new"); a.remove(INI); a.go("old"); a.go("new")


def f3cache(a):  # the newer one's cache stores, whose format the older one takes for damage, go too
    a.go("old"); a.go("new"); a.remove(INI)
    base = os.path.join(a.profile, "storage", "default")
    a.remove(*[os.path.join("storage", "default", o, "cache") for o in os.listdir(base) if os.path.isdir(os.path.join(base, o, "cache"))])
    a.go("old"); a.go("new")


def f3again(a):
    a.go("old"); a.go("new"); a.remove(INI); a.go("new"); a.remove(INI); a.go("old")


def f3up(a):  # removed while the newer one is up, which then is ended hard, as with BrowserAI itself
    a.go("old"); a.go("new", while_up=lambda: a.remove(INI), kill=True); a.go("old"); a.go("new")


def c5(a, transport="port", headed=False):
    a.go("old", transport=transport, headed=headed); add_typed_form_data(a.profile)
    a.go("new", transport=transport, headed=headed); a.go("old", transport=transport, headed=headed, wait=100)
    a.go("old", transport=transport, headed=headed); a.go("new", transport=transport, headed=headed)


def c7(a, before=(), up=(), after=(), args=None, older=False, kill=False, headed=False):
    a.go("old", headed=headed); add_typed_form_data(a.profile)
    if older:  # the profile of a session that was there before 2.0.0: its Chromium took a copy too
        a.write(LV, "154.0.0.0")
        a.go("old", idle_b=True, headed=headed)
    if before:
        a.remove(*before)
    a.go("new", idle_b=True, args=args, kill=kill, headed=headed, while_up=(lambda: a.remove(*up)) if up else None)
    if after:
        a.remove(*after)
    a.go("old", headed=headed, idle_b=False)
    if before:
        a.remove(*before)
    a.go("new", args=args, headed=headed, idle_b=False)


def f3up2(a):  # as F3up, and the older one is then started a second time after it ended normally
    a.go("old"); a.go("new", while_up=lambda: a.remove(INI), kill=True); a.go("old"); a.go("old"); a.go("new")


def f3late(a):  # as F3up2; the newer one is up 25 s longer before it is killed, so that everything is on disk
    a.go("old"); a.go("new", while_up=lambda: (a.remove(INI), time.sleep(25)), kill=True); a.go("old"); a.go("old"); a.go("new")


def f3quiet(a):  # the older one opens A and C only: does D, with a cache store, lose its folder all the same?
    a.go("old"); a.go("new"); a.remove(INI); a.go("old", idle_b=True); a.go("new")


def c9(a, transport="pipe", headed=False, before=(), older=False):  # the switch at every start of the newer one, the way BrowserAI starts it
    a.go("old", transport=transport, headed=headed); add_typed_form_data(a.profile)
    if older:
        a.write(LV, "154.0.0.0"); a.go("old", transport=transport, headed=headed)
    for _ in range(2):
        if before:
            a.remove(*before)
        a.go("new", transport=transport, headed=headed, args=MIGRATED)
    a.go("old", transport=transport, headed=headed); a.go("old", transport=transport, headed=headed)
    if before:
        a.remove(*before)
    a.go("new", transport=transport, headed=headed, args=MIGRATED)


def c9kill(a):  # the switch, and the newer one ended hard 35 s after its pages had answered
    a.go("old", transport="pipe"); add_typed_form_data(a.profile)
    a.go("new", transport="pipe", args=MIGRATED, while_up=lambda: time.sleep(35), kill=True)
    a.go("old", transport="pipe"); a.go("new", transport="pipe", args=MIGRATED)


ARMS = {
    "F1": f1, "F1h": lambda a: f1(a, headed=True), "F2": f2, "F3": f3, "F3cache": f3cache, "F3again": f3again, "F3up": f3up,
    "C5": c5, "C5pipe": lambda a: c5(a, "pipe"), "C5h": lambda a: c5(a, headed=True),
    "C7before": lambda a: c7(a, before=[LV]), "C7after": lambda a: c7(a, after=[LV]), "C7both": lambda a: c7(a, before=[LV], after=[LV]),
    "C7up": lambda a: c7(a, before=[LV], up=[LV], kill=True), "C7switch": lambda a: c7(a, args=MIGRATED),
    "C7h": lambda a: c7(a, before=[LV], after=[LV], headed=True),
    "C8none": lambda a: c7(a, older=True), "C8before": lambda a: c7(a, before=[LV], older=True), "C8both": lambda a: c7(a, before=[LV], after=[LV], older=True),
    "F3up2": f3up2, "F3late": f3late, "F3quiet": f3quiet,
    "C9pipe": c9, "C9h": lambda a: c9(a, headed=True), "C9snap": lambda a: c9(a, before=["Snapshots"], older=True), "C9kill": c9kill,
    "C8switch": lambda a: c7(a, args=MIGRATED, older=True), "C8snap": lambda a: c7(a, before=[LV, "Snapshots"], older=True),
}

if __name__ == "__main__":
    cli = argparse.ArgumentParser()
    cli.add_argument("--browsers", required=True)
    cli.add_argument("--bundles", required=True)
    cli.add_argument("--out", required=True)
    cli.add_argument("arms", nargs="+", help="<arm>:<repeat>, or 'args' to print the two Chromium command lines and stop")
    given = cli.parse_args()
    BROWSERS, BUNDLES, ROOT = (os.path.abspath(x) for x in (given.browsers, given.bundles, given.out))
    RAW, PROFILES, LOGS = (os.path.join(ROOT, x) for x in ("raw", "profiles", "logs"))
    if given.arms == ["args"]:
        for v in ("old", "new"):
            print(v, *chromium_args(v, "<profile>", "port", False, []), sep="\n  ")
        sys.exit()
    for d in (RAW, PROFILES, LOGS):
        os.makedirs(d, exist_ok=True)
    server.start()
    desk = D.Desk("BrowserAIRollback")
    print("desktop", desk.path, "thread on it", desk.thread_ok)
    for x in given.arms:
        name, rep = x.split(":")
        print(time.strftime("%H:%M:%S"), name, rep, flush=True)
        try:
            ARMS[name](Arm(name, rep, desk))
        except Exception as e:
            import traceback
            print("  FAILED", repr(e))
            traceback.print_exc(file=sys.stdout)
        sys.stdout.flush()
    print(time.strftime("%H:%M:%S"), "finished")
