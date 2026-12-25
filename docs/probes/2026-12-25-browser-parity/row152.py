# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""Takes re-verification row 152 again: what --enable-automation changes that a page or a server can see.

The page and the ways to start it are the ones the row was first measured with, fp.mjs in the evidence of
2026-10-03, copied into the output folder with three constants pointed at the tree and browser given here.
Each arm runs on a hidden desktop unless --visible is given. The caller holds the suite lock. The report and the page request's headers of
each pair are compared property by property, and against the same arms of 2026-10-04 when they are there."""

import argparse
import json
import pathlib
import re
import sys

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import desk  # noqa: E402  (the folder is only on the path from here on)

RECORDS = HERE.parents[1]
RIG = RECORDS / "evidence" / "2026-10-03-reverify-0.0.83" / "rig" / "row152" / "fp.mjs"
EARLIER = RECORDS / "evidence" / "2026-10-04-lifetime" / "row152"
AUTO, NAB = "--enable-automation", "--nab"
ARMS = {
    "funnel-headed-plain": ("funnel", "headed-plain"),
    "funnel-headed-auto": ("funnel", "headed-auto", AUTO),
    "funnel-headless-plain": ("funnel", "headless-plain", "--headless"),
    "funnel-headless-auto": ("funnel", "headless-auto", "--headless", AUTO),
    "pw-headed-plain": ("pw", "headed-plain"),
    "pw-headed-auto": ("pw", "headed-auto", AUTO),
    "pw-headed-nab": ("pw", "headed-nab", NAB),
    "pw-headed-auto-nab": ("pw", "headed-auto-nab", AUTO, NAB),
    "direct-plain": ("direct", "plain"),
    "direct-auto": ("direct", "auto", AUTO),
}
PAIRS = [
    ("funnel-headed-plain", "funnel-headed-auto"), ("funnel-headless-plain", "funnel-headless-auto"),
    ("pw-headed-plain", "pw-headed-auto"), ("pw-headed-nab", "pw-headed-auto-nab"), ("pw-headed-plain", "pw-headed-nab"),
    ("direct-plain", "direct-auto"), ("direct-plain", "funnel-headed-auto"),
]


def patched(repo, browsers, revision):
    """fp.mjs with its tree, browsers root and Chromium revision replaced, each exactly once."""
    text = RIG.read_text(encoding="utf-8")
    for pattern, value in ((r"^const REPO = .*;$", f"const REPO = {json.dumps(str(repo))};"), (r"^const BROWSERS = .*;$", f"const BROWSERS = {json.dumps(str(browsers))};"), (r"'chromium-\d+'", f"'chromium-{revision}'")):
        text, count = re.subn(pattern, lambda _: value, text, flags=re.MULTILINE)
        if count != 1:
            raise SystemExit(f"{pattern} was found {count} times in fp.mjs")
    return text


def compare(left, right):
    a, b = left["report"], right["report"]
    ha, hb = left["headers"].get("GET /", {}), right["headers"].get("GET /", {})
    names, heads = sorted(set(a) | set(b)), sorted(set(ha) | set(hb))
    return {
        "properties": len(names), "propertiesSame": sum(a.get(name) == b.get(name) for name in names), "propertiesDifferent": {name: [a.get(name), b.get(name)] for name in names if a.get(name) != b.get(name)},
        "headers": len(heads), "headersSame": sum(ha.get(name) == hb.get(name) for name in heads), "headersDifferent": {name: [ha.get(name), hb.get(name)] for name in heads if ha.get(name) != hb.get(name)},
    }


def arguments(given=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--repo", required=True, help="a tree whose payload folder holds the @playwright/mcp to measure")
    parser.add_argument("--browsers", required=True, help="a browsers root that holds the pinned Chromium")
    parser.add_argument("--out", required=True)
    parser.add_argument("--arms", default=",".join(ARMS))
    parser.add_argument("--visible", action="store_true")
    parser.add_argument("--timeout", type=int, default=240, help="seconds an arm may take")
    return parser.parse_args(given)


def measure(values):
    repo, out = pathlib.Path(values.repo), pathlib.Path(values.out)
    package = repo / "payload" / "mcp" / "node_modules"
    pin = next(entry for entry in json.loads((package / "playwright-core" / "browsers.json").read_text(encoding="utf-8"))["browsers"] if entry["name"] == "chromium")
    out.mkdir(parents=True)
    (out / "fp.mjs").write_text(patched(repo, values.browsers, pin["revision"]), encoding="utf-8")
    versions = {"chromium": f"{pin['revision']} ({pin['browserVersion']})", "mcp": json.loads((package / "@playwright" / "mcp" / "package.json").read_text(encoding="utf-8"))["version"]}
    reports, leaked = {}, False
    for name in values.arms.split(","):
        result = desk.run([repo / "payload" / "node" / "node.exe", out / "fp.mjs", *ARMS[name]], out, out / "arms" / name, hidden=not values.visible, purpose=name, timeout=values.timeout)
        found = out / "fp" / name / "fingerprint.json"
        reports[name] = json.loads(found.read_text(encoding="utf-8")) if found.exists() else None
        print(name, json.dumps(result), "read" if reports[name] and reports[name]["report"] else "NOT READ", flush=True)
        if result["leaked"]:
            leaked = True
            break
    good = {name: report for name, report in reports.items() if report and report["report"]}
    record = {"versions": versions, "webdriver": {name: report["report"]["webdriver"] for name, report in good.items()}, "pairs": {}, "against 2026-10-04": {}}
    for left, right in PAIRS:
        if left in good and right in good:
            record["pairs"][f"{left} / {right}"] = compare(good[left], good[right])
    for name, report in good.items():
        earlier = EARLIER / name / "fingerprint.json"
        if earlier.exists():
            record["against 2026-10-04"][name] = compare(json.loads(earlier.read_text(encoding="utf-8")), report)
    (out / "compared.json").write_text(json.dumps(record, indent=1), encoding="utf-8")
    print(json.dumps(record, indent=1))
    return 3 if leaked else 0 if len(good) == len(values.arms.split(",")) else 1


if __name__ == "__main__":
    sys.exit(measure(arguments()))
