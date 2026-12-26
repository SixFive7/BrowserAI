# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""One run of parity.mjs, on a hidden desktop unless --visible is given. The caller holds the suite lock.

Firefox keeps values under HKCU\\Software\\Mozilla\\Firefox for every program path it ran from. They
are read before and after, and the ones that name this rig's own copies and were not there before are
taken out again; the person's profiles.ini and installs.ini are read by size and digest only, to show
that nothing here changed them."""

import argparse
import hashlib
import json
import os
import pathlib
import sys
import winreg

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import desk  # noqa: E402  (the folder is only on the path from here on)

MOZILLA = r"Software\Mozilla\Firefox"


def firefox_values():
    """Every value under Firefox's own key and one level below it, as {(key, name): text}."""
    found = {}

    def read(path):
        try:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, path) as key:
                children, values, _ = winreg.QueryInfoKey(key)
                for index in range(values):
                    name, value, _ = winreg.EnumValue(key, index)
                    found[(path, name)] = str(value)
                return [f"{path}\\{winreg.EnumKey(key, index)}" for index in range(children)]
        except OSError:
            return []

    for child in read(MOZILLA):
        read(child)
    return found


def restore_firefox(before, ours):
    """Takes out what this run added for its own copies; names everything else that moved."""
    after, report = firefox_values(), {"removed": [], "addedByOthers": [], "changedOurs": 0, "changedOthers": []}
    for (path, name), _ in after.items():
        mine = any(name.lower().startswith(str(root).lower()) for root in ours)
        if (path, name) not in before:
            if mine:
                with winreg.OpenKey(winreg.HKEY_CURRENT_USER, path, 0, winreg.KEY_SET_VALUE) as key:
                    winreg.DeleteValue(key, name)
                report["removed"].append(f"{path}: {pathlib.PureWindowsPath(name).name}")
            else:
                report["addedByOthers"].append(f"{path}: {pathlib.PureWindowsPath(name).name}")
        elif before[(path, name)] != after[(path, name)]:
            if mine:
                report["changedOurs"] += 1
            else:
                report["changedOthers"].append(f"{path}: {pathlib.PureWindowsPath(name).name}")
    return report


def person_files():
    folder = pathlib.Path(os.environ["APPDATA"]) / "Mozilla" / "Firefox"
    return {name: [(folder / name).stat().st_size, hashlib.sha256((folder / name).read_bytes()).hexdigest()] for name in ("profiles.ini", "installs.ini") if (folder / name).exists()}


def arguments(given=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--exe", required=True, help="a published BrowserAI.exe with its payload beside it")
    parser.add_argument("--data-root", required=True, help="a scratch data root under the user's profile whose browsers folder holds copies of the pinned browsers")
    parser.add_argument("--firefox-copy", help="a copy of an installed Firefox's program folder, for the arm firefox-installed")
    parser.add_argument("--scratch", required=True, help="where the profiles and sessions of the run live")
    parser.add_argument("--out", required=True, help="a new folder for everything the run writes")
    parser.add_argument("--arms", required=True, help="names from ARMS in parity.mjs, each with :N for N rounds, joined by commas")
    parser.add_argument("--configs", help="a folder of an earlier run that holds the config-<arm>.json a child arm starts from")
    parser.add_argument("--visible", action="store_true", help="run on the visible desktop; windows then open on the screen")
    parser.add_argument("--timeout", type=int, default=1500)
    return parser.parse_args(given)


def measure(values):
    out = pathlib.Path(values.out)
    out.mkdir(parents=True)
    node = pathlib.Path(values.exe).parent / "payload" / "node" / "node.exe"
    if values.firefox_copy:
        policies = pathlib.Path(values.firefox_copy) / "distribution" / "policies.json"
        policies.parent.mkdir(exist_ok=True)
        policies.write_text(json.dumps({"policies": {"DisableAppUpdate": True}}), encoding="utf-8")
    command = [node, HERE / "parity.mjs", "--exe", values.exe, "--data-root", values.data_root, "--scratch", values.scratch, "--out", out, "--arms", values.arms, "--census", out / "processes.jsonl"]
    for name in ("firefox_copy", "configs"):
        if getattr(values, name):
            command += [f"--{name.replace('_', '-')}", getattr(values, name)]
    pathlib.Path(values.scratch).mkdir(parents=True, exist_ok=True)
    before, files = firefox_values(), person_files()
    result = desk.run(command, values.scratch, out, hidden=not values.visible, purpose="arms", timeout=values.timeout)
    registry = restore_firefox(before, [pathlib.Path(root).resolve() for root in (values.data_root, values.firefox_copy) if root])
    record = {"result": result, "registry": registry, "personFilesUnchanged": files == person_files(), "personFilesRead": sorted(files)}
    (out / "run.json").write_text(json.dumps(record, indent=1), encoding="utf-8")
    print(json.dumps(record))
    return 3 if result["leaked"] else result["exit"] if result["exit"] is not None else 2


if __name__ == "__main__":
    sys.exit(measure(arguments()))
