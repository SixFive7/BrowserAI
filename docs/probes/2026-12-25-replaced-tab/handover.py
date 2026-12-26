# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""Runs handover.mjs and the browsers it starts in a kill-on-close job on a desktop nobody sees, with
the desktop, the job and the window census of ../2026-12-25-browser-parity/desk.py. A window on the
visible desktop ends the run at once. Whoever runs it holds the suite lock.

Firefox writes values named after its program's path under HKCU\\Software\\Mozilla\\Firefox. They are read
before and after, and the ones that name the program given here and were not there before are taken
out again. The person's own profiles.ini and installs.ini are read by size and digest only, to show
that nothing here changed them."""

import argparse
import json
import pathlib
import sys

HERE = pathlib.Path(__file__).resolve().parent
sys.dont_write_bytecode = True

parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
parser.add_argument("family", choices=("chromium", "firefox"))
parser.add_argument("program", type=pathlib.Path, help="chrome.exe or firefox.exe, never one a person uses")
parser.add_argument("node", type=pathlib.Path, help="node.exe of a payload")
parser.add_argument("out", type=pathlib.Path, help="a new folder for the profile and everything the run writes")
parser.add_argument("--rounds", type=int, default=6, help="of each kind")
parser.add_argument("--parity", type=pathlib.Path, default=HERE.parent / "2026-12-25-browser-parity")
given = parser.parse_args()

sys.path.insert(0, str(given.parity))
import desk  # noqa: E402  (the folder is only on the path from here on)
import run as parity  # noqa: E402

given.out.mkdir(parents=True)
out = given.out.resolve()


def windows():
    """Which processes owned a browser's window, how many such windows there were, and every title they had in turn."""
    owners, handles, titles = set(), set(), []
    for line in (out / "windows.log").read_text(encoding="utf-8").splitlines():
        for window in json.loads(line.split("windows=", 1)[1]) if " HIDDEN " in line else []:
            if window["class"] in ("Chrome_WidgetWin_1", "MozillaWindowClass"):
                owners.add(window["pid"])
                handles.add(window["hwnd"])
                title = window["title"].encode("ascii", "replace").decode()
                if titles[-1:] != [title]:
                    titles.append(title)
    return {"ownedByProcesses": len(owners), "windows": len(handles), "titles": titles}


before, files = parity.firefox_values(), parity.person_files()
result = desk.run([given.node.resolve(), HERE / "handover.mjs", given.family, given.program.resolve(), out / "profile", str(given.rounds)],
                  out, out, hidden=True, purpose="handover", timeout=280)
registry = parity.restore_firefox(before, [given.program.resolve().parent])
print((out / "stdout.txt").read_text(encoding="utf-8"), end="")
print((out / "stderr.txt").read_text(encoding="utf-8"), end="")
print(json.dumps(windows()))
print(json.dumps({"run": result, "registry": registry, "personFilesUnchanged": files == parity.person_files()}))
sys.exit(3 if result["leaked"] else 2 if result["exit"] is None else result["exit"])
