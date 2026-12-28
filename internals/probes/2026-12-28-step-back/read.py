# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

# One line per browser start of every run: read.py <out>\raw
import glob, json, os, re, sys
def nums(xs, p):
    if isinstance(xs, str): return "ERROR"
    return ",".join(x[len(p):] for x in xs if x.startswith(p)) or "-"
for f in sorted(glob.glob(os.path.join(sys.argv[1], "*.jsonl")), key=os.path.getmtime):
    name = os.path.basename(f)[:-6]; steps = {}; removed = {}
    for line in open(f, encoding="utf8"):
        j = json.loads(line); s = steps.setdefault(j["at step"], {"sites": {}, "end": {}, "box": False, "rm": []})
        if j["kind"] == "report" and j["report"].get("active") and j["report"]["step"] == j["at step"]: s["sites"][j["report"]["site"]] = j["report"]
        if j["kind"] == "end": s["end"] = j
        if j["kind"] == "box": s["box"] = True
        if j["kind"] == "removed": s["rm"].append(re.sub(r"storage.default.http\+\+\+(.).*", r"cache store of \1", j["name"]))
    for n, s in sorted(steps.items()):
        if not s["end"]: continue
        e = s["end"]; o = []
        for k, r in sorted(s["sites"].items()):
            b = r["before"]; idb = b["idb"]
            if isinstance(idb, str) or any(str(v).startswith("error") for v in idb.values()): i = "ERROR"
            else: i = ",".join(x[1:] for x in idb.get("d1", "").split(",") if x) or "-"
            c = r["cookies_late"] or []
            o.append(f"{k} last {nums(c,'last')} sess {nums(c,'sess')} ls {nums(b['ls'],'ls')} idb {i}" + ("" if b["cache"] is None else f" cache {nums(b['cache'],'c')}"))
        x = f"exit {e['exit_code']}" + (" KILLED" if e.get("close") == "killed" else "") + (" RELAUNCHED ITSELF" if (e.get("first_process_exit") or [0])[0] == 33 else "") + (" BOX" if s["box"] else "") + (" DIALOG" if any("older version" in (w.get("title") or "") for w in e["dialogs"]) else "")
        print(f"{name} {n} {e['version']} {x} | " + (" | ".join(o) or "no page answered") + (f" || then removed: {', '.join(s['rm'])}" if s["rm"] else ""))
