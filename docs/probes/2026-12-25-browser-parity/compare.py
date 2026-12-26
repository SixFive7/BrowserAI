# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""Reads the runs of parity.mjs side by side: per channel, which readings two arms share and which
they do not.

    compare.py <run folder> [<run folder> ...] --pairs chromium-plain:chromium-window,...

A reading that differs between two rounds of one arm cannot separate two arms, so it is counted as
"varies by itself" and never as a difference, unless the two arms' sets of values have nothing in
common. An arm of a single round says nothing about its own variation, and the output names it."""

import argparse
import collections
import json
import pathlib
import re

# Readings that hold the rig's own addresses, ports or the clock.
PORT = re.compile(r"(127\.0\.0\.1|localhost):\d+")
UNREAD, NO_FRAMES = {"group": "missing"}, {"frames": "not read"}
LISTS = {"windowNames", "navigatorNames", "documentNames", "elementNames", "styleNames"}


def plain(value):
    if isinstance(value, str):
        return PORT.sub(r"\1:port", re.sub(r"(own=1&)?run=[\w-]+", "run=*", value))
    return value


def flatten(run):
    """One run as {channel: {reading: value}}."""
    groups = run["groups"]
    out = collections.defaultdict(dict)
    for name in ("identity", "surface", "media", "permissions", "metrics", "canvas", "webgl", "fonts", "audio", "storage", "behaviour", "backforward", "background", "later", "tls"):
        for key, value in (groups.get(name) or UNREAD).items():
            out["tls" if name == "tls" else name][key] = tuple(value) if isinstance(value, list) else plain(value)
    fresh = [hello for hello in run["hellos"] if not hello["resumes"]]
    if fresh:
        first = fresh[0]
        for key in ("ja4", "legacyVersion", "ciphers", "extensionsSorted", "extensionSizes", "groups", "signatureAlgorithms", "versions", "alpn", "applicationSettings", "keyShares", "certificateCompression", "pointFormats", "encryptedHello", "greaseIn", "sessionIdBytes", "compressions"):
            seen = sorted({json.dumps(hello[key]) for hello in fresh})
            out["tls"][key] = " or ".join(seen)
        orders = {json.dumps(hello["extensionsInOrder"]) for hello in fresh}
        out["tls"]["orderOfExtensions"] = "one of six hellos has no other to compare" if len(fresh) < 2 else "a new order for each hello" if len(orders) == len(fresh) else "one fixed order: " + json.dumps(first["extensionsInOrder"]) if len(orders) == 1 else f"{len(orders)} orders in {len(fresh)} hellos"
        out["tls"]["ja3"] = f"{len({hello['ja3'] for hello in fresh})} values in {len(fresh)} hellos" if len(orders) > 1 else first["ja3"]
    else:
        out["tls"]["ja4"] = "no hello read"
    for key, value in (run.get("http2") or NO_FRAMES).items():
        out["http2"][key] = tuple(value) if isinstance(value, list) else value
    for request in run["requests"]:
        if request["path"] not in ("/first", "/", "/collect.js"):
            continue
        prefix = f"{request['path']} on {request['host']}"
        if f"{prefix}: order" in out["headers"]:
            continue
        out["headers"][f"{prefix}: order"] = request["order"]
        for name, value in request["values"].items():
            if name != "host":
                out["headers"][f"{prefix}: {name}"] = plain(value)
    for name in ("identity", "storage"):
        for key, value in ((run.get("again") or {}).get("groups", {}).get(name) or {}).items():
            if name == "storage" or key in ("webdriver", "userAgent"):
                out["second start"][key] = plain(value)
    return out


def values_of(runs, channel, key):
    return {json.dumps(run[channel].get(key, "absent"), sort_keys=True) for run in runs}


def shorten(text, size=150):
    return text if len(text) <= size else f"{text[:size]}... ({len(text)} characters)"


def difference(channel, key, left, right):
    if key in LISTS and len(left) == len(right) == 1:
        a, b = set(json.loads(next(iter(left)))), set(json.loads(next(iter(right))))
        return f"{len(a)} against {len(b)} names; only left: {sorted(a - b)}; only right: {sorted(b - a)}"
    if key in ("webgl extensions", "webgl2 extensions", "webgl limits", "webgl2 limits", "present") and len(left) == len(right) == 1:
        a, b = set(json.loads(next(iter(left))).split(",")), set(json.loads(next(iter(right))).split(","))
        return f"only left: {sorted(a - b)}; only right: {sorted(b - a)}"
    return f"{shorten(' or '.join(sorted(left)))}  |  {shorten(' or '.join(sorted(right)))}"


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("folders", nargs="+")
    parser.add_argument("--pairs", required=True)
    parser.add_argument("--json", help="also write the differences to this file")
    parser.add_argument("--counts-only", action="store_true", help="same or different per channel and no value: for a browser that holds somebody's own settings")
    values = parser.parse_args()
    arms = collections.defaultdict(list)
    for folder in values.folders:
        for path in sorted(pathlib.Path(folder).glob("*.json")):
            data = json.loads(path.read_text(encoding="utf-8"))
            if isinstance(data, dict) and "groups" in data and "arm" in data and data.get("how") not in ("tabs", "resumes", "restarts"):
                if "done" not in data["groups"]:
                    print(f"left out, it never finished: {path.name}")
                    continue
                arms[data["arm"]].append(flatten(data))
    record = {}
    for pair in values.pairs.split(","):
        left, right = pair.split(":")
        if not arms[left] or not arms[right]:
            print(f"\n## {left} against {right}: an arm is missing")
            continue
        alone = [name for name in (left, right) if len(arms[name]) < 2]
        print(f"\n## {left} ({len(arms[left])} rounds) against {right} ({len(arms[right])} rounds){'; one round only: ' + ', '.join(alone) if alone else ''}")
        for channel in sorted({channel for run in arms[left] + arms[right] for channel in run}):
            # A channel one arm never answered says nothing about a difference.
            unread = [name for name in (left, right) if not any(run.get(channel, UNREAD) not in (UNREAD, NO_FRAMES) for run in arms[name])]
            if unread:
                print(f"\n{channel}: not read of {' or '.join(unread)}")
                continue
            keys = sorted({key for run in arms[left] + arms[right] for key in run[channel]})
            same, varies, different, skipped = 0, [], {}, []
            for key in keys:
                a, b = values_of(arms[left], channel, key), values_of(arms[right], channel, key)
                if '"not asked"' in a | b:
                    skipped.append(key)
                elif a == b and len(a) == 1:
                    same += 1
                elif a & b or (channel == "tls" and key == "ja3"):
                    varies.append(key)
                else:
                    different[key] = difference(channel, key, a, b)
            print(f"\n{channel}: {same} of {len(keys) - len(skipped)} the same" + (f"; varies by itself: {', '.join(varies)}" if varies else "") + (f"; not asked of one of the two: {', '.join(skipped)}" if skipped else ""))
            for key, text in different.items():
                print(f"  DIFFERENT {key}" + ("" if values.counts_only else f": {text}"))
            record.setdefault(pair, {})[channel] = {"readings": len(keys) - len(skipped), "same": same, "varies": varies, "different": sorted(different) if values.counts_only else different}
    if values.json:
        pathlib.Path(values.json).write_text(json.dumps(record, indent=1), encoding="utf-8")


if __name__ == "__main__":
    main()
