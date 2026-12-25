# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""The part of this rig that needs a screen, in one command.

    python -I visible.py --exe <published BrowserAI.exe> --repo <its tree> --data-root <scratch root>
                         --scratch <folder> --out <new folder>

Browser windows open and close by themselves, one browser at a time, on the visible desktop. Nothing
here types, clicks or moves the mouse, and every window is closed by the run that opened it. The caller
holds the suite lock. With --hidden the same run goes to a desktop nobody sees, which is how it is timed
and tried beforehand."""

import argparse
import pathlib
import sys
import time

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import row152  # noqa: E402  (the folder is only on the path from here on)
import run  # noqa: E402

PARITY = "chromium-plain:1,chromium-window:1,chromium-window-no-automation:1,firefox-plain:1,firefox-window:1"
ROW152 = "funnel-headed-plain,funnel-headed-auto,direct-plain,direct-auto"


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    for name in ("exe", "repo", "data-root", "scratch", "out"):
        parser.add_argument(f"--{name}", required=True)
    parser.add_argument("--hidden", action="store_true")
    values = parser.parse_args()
    out = pathlib.Path(values.out)
    out.mkdir(parents=True)
    seen = [] if values.hidden else ["--visible"]
    browsers = pathlib.Path(values.data_root) / "browsers"
    began = time.monotonic()
    print("started; windows open and close by themselves from now on", flush=True)
    # The two time limits together stay under ten minutes, whatever goes wrong in either.
    first = run.measure(run.arguments(["--exe", values.exe, "--data-root", values.data_root, "--scratch", values.scratch, "--out", str(out / "parity"), "--arms", PARITY, "--timeout", "420", *seen]))
    second = row152.measure(row152.arguments(["--repo", values.repo, "--browsers", str(browsers), "--out", str(out / "row152"), "--arms", ROW152, "--timeout", "35", *seen]))
    print(f"finished after {round(time.monotonic() - began)} s; no window of this run is left (exit {first} and {second})", flush=True)
    return first or second


if __name__ == "__main__":
    sys.exit(main())
