# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
"""Measures Codex's start and tool timeouts through `codex app-server` and mcpServer/tool/call.
One app-server, one thread, six stand-in servers, all calls at once. Scratch homes only, no window.
usage: python -I probe.py <codex.exe> <out folder> <tool delay of the long cases, s>"""
import json, os, subprocess, sys, threading, time
FLAGS = 0x08000000 | 0x00004000  # no window, below normal priority
codex, out, long_delay = sys.argv[1], os.path.abspath(sys.argv[2]), float(sys.argv[3])
here = os.path.dirname(os.path.abspath(__file__))
home = os.path.join(out, "home"); codex_home = os.path.join(home, ".codex")
for d in (codex_home, os.path.join(home, ".claude")): os.makedirs(d)
env = dict(os.environ, CODEX_HOME=codex_home, CLAUDE_CONFIG_DIR=os.path.join(home, ".claude"), HOME=home, USERPROFILE=home)
CASES = [  # name, start timeout, tool timeout, initialize delay, tool delay
    ("quick", None, None, 0, 2), ("tool5", None, 5, 0, 12),
    ("tool_default", None, None, 0, long_delay), ("tool700", None, 700, 0, long_delay),
    ("start_default", None, None, 45, 0), ("start60", 60, None, 45, 0)]
q = lambda s: "'" + s + "'"
with open(os.path.join(codex_home, "config.toml"), "w", encoding="utf-8") as f:
    for name, st, tt, i, t in CASES:
        f.write(f"[mcp_servers.{name}]\ncommand = {q(sys.executable)}\nargs = [{', '.join(q(a) for a in ('-I', os.path.join(here, 'stand_in.py'), os.path.join(out, name + '.log'), str(i), str(t)))}]\n")
        if st: f.write(f"startup_timeout_sec = {st}\n")
        if tt: f.write(f"tool_timeout_sec = {tt}\n")
        f.write("\n")
start = time.monotonic(); lock = threading.Lock(); report = open(os.path.join(out, "out.txt"), "w", encoding="utf-8")
def say(text):
    with lock: report.write(f"{time.monotonic() - start:9.3f} {text}\n"); report.flush()
say(subprocess.run([codex, "--version"], env=env, cwd=home, capture_output=True, text=True, creationflags=FLAGS, stdin=subprocess.DEVNULL).stdout.strip())
p = subprocess.Popen([codex, "-c", "features.plugins=false", "app-server"], env=env, cwd=home, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=open(os.path.join(out, "stderr.txt"), "w"), text=True, encoding="utf-8", errors="replace", creationflags=FLAGS)
answers, cond, sent, ready = {}, threading.Condition(), {}, {}
def reader():
    for line in p.stdout:
        try: m = json.loads(line)
        except ValueError: continue
        now = time.monotonic()
        if "id" in m and "method" not in m:
            with cond: answers[m["id"]] = (now, m); cond.notify_all()
        elif "startupStatus" in m.get("method", ""):
            pr = m["params"]; say("startup " + json.dumps(pr)[:300])
            with cond: ready[pr.get("name")] = pr.get("status"); cond.notify_all()
threading.Thread(target=reader, daemon=True).start()
ids = iter(range(1, 1000))
def request(method, params):
    i = next(ids); sent[i] = time.monotonic()
    p.stdin.write(json.dumps({"id": i, "method": method, "params": params}) + "\n"); p.stdin.flush(); return i
def wait(i, limit):
    with cond: cond.wait_for(lambda: i in answers, limit)
    return answers.get(i)
wait(request("initialize", {"clientInfo": {"name": "timeout-probe", "version": "1"}, "capabilities": {"experimentalApi": True}}), 30)
p.stdin.write('{"method":"initialized"}\n'); p.stdin.flush()
got = wait(request("thread/start", {"cwd": home}), 90)
if not got or "result" not in got[1]:
    say("thread/start gave " + json.dumps(got[1] if got else None)[:600]); p.stdin.close(); p.wait(20); sys.exit(1)
thread = got[1]["result"]["thread"]["id"]; say("thread started")
def one(name):
    with cond: cond.wait_for(lambda: ready.get(name) in ("ready", "failed", "cancelled"), 90)
    i = request("mcpServer/tool/call", {"threadId": thread, "server": name, "tool": "wait", "arguments": {}})
    a = wait(i, long_delay + 60)
    if a is None: say(f"RESULT {name}: no answer"); return
    say(f"RESULT {name}: {a[0] - sent[i]:.3f} s " + json.dumps(a[1].get("result") or a[1].get("error"))[:300])
threads = [threading.Thread(target=one, args=(c[0],)) for c in CASES]
for t in threads: t.start()
for t in threads: t.join()
p.stdin.close()
try: p.wait(20)
except subprocess.TimeoutExpired: p.kill(); p.wait(); say("app-server ended by its handle")
say(f"app-server exit {p.returncode}")
