# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

# The proof before any browser: a harmless program started on the rig's desktop puts a message box up. It has to be
# found on that desktop, with its text, and not on the desktop that has the screen. Takes the folder to write in.
import json
import os
import subprocess
import sys
import time

import desk as D
import hush

here = os.path.dirname(os.path.abspath(__file__))
out = os.path.abspath(sys.argv[1])
os.makedirs(out, exist_ok=True)
d = D.Desk("BrowserAIRollback")
res = {"our desktop": d.path, "station": D.object_name(D.GetProcessWindowStation())}
box = os.path.join(here, "box.py")
env = {k: v for k, v in os.environ.items()}
meter = subprocess.Popen(["pwsh", "-NoProfile", "-NonInteractive", "-File", os.path.join(here, "meter.ps1"), "25"],
                         stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, creationflags=0x08000000)
time.sleep(8)
go = os.path.join(out, "go-%d" % os.getpid())
p = D.Proc(d, sys.executable, [box, go], env, here, os.path.join(out, "box.log"), None)
found, looks = None, []
said, stop = {}, time.monotonic() + 30
while time.monotonic() < stop and "done" not in said.values():
    for q in p.pids():
        said[q] = hush.hush(q)
    time.sleep(0.05)
time.sleep(0.5)
for q in p.pids():
    said[q] = hush.hush(q)
res["silenced"] = said
if not said or any(v != "done" for v in said.values()):
    print("not silenced, no box:", said)
    p.end()
    sys.exit(1)
open(go, "w").close()
end = time.monotonic() + 60
while time.monotonic() < end and not found:
    his = D.his_windows(set(p.pids()))
    looks.append(his)
    mine = [w for w in d.windows() if w["class"] == "#32770" and w["pid"] in p.pids()]
    if mine:
        found = mine[0]; res["box found at epoch ms"] = int(time.time() * 1000)
        his = D.his_windows(set(p.pids()))
        looks.append(his)
    time.sleep(0.2)
time.sleep(3)
looks.append(D.his_windows(set(p.pids())))
res["thread on our desktop"] = d.thread_ok
res["box found on our desktop"] = found
res["looks at the screen's desktop"] = len(looks)
res["windows of ours on the screen's desktop in any look"] = [w for x in looks for w in x["ours"]]
res["last look"] = looks[-1]
if found:
    res["closed by message"] = d.close_window(found["hwnd"])
    res["process gone after it"] = p.wait_tree_gone(20)
    res["exit code"] = p.exit_code()
res["ended by the job"] = p.end()
res["sound"] = meter.communicate(timeout=60)[0].strip().splitlines()
open(os.path.join(out, "proof.json"), "w", encoding="utf8").write(json.dumps(res, indent=1))
print(json.dumps(res, indent=1))
