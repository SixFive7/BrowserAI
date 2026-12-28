# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""One run of settings.mjs in a kill-on-close job, on a desktop nobody sees. The caller holds the suite lock."""

import argparse
import json
import pathlib
import sys

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "2026-12-25-browser-parity"))
import desk  # noqa: E402  (the folder is only on the path from here on)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--payload", required=True, help="a payload folder, with node and mcp in it")
    parser.add_argument("--browsers", required=True, help="a folder with copies of the pinned browsers")
    parser.add_argument("--configs", required=True, help="a folder with chromium.json and firefox.json, each a configuration BrowserAI wrote")
    parser.add_argument("--scratch", required=True)
    parser.add_argument("--out", required=True, help="a new folder for everything the run writes")
    parser.add_argument("--screen", required=True, help="WIDTHxHEIGHT the arms name as the screen")
    parser.add_argument("--user-agent", required=True, help="the user agent BrowserAI gives a hidden Chromium")
    parser.add_argument("--arms", required=True)
    parser.add_argument("--debug", help="Playwright's own DEBUG for the children, such as pw:protocol")
    parser.add_argument("--timeout", type=int, default=1500)
    values = parser.parse_args()
    out, configs, payload = (pathlib.Path(path).resolve() for path in (values.out, values.configs, values.payload))
    out.mkdir(parents=True)
    pathlib.Path(values.scratch).mkdir(parents=True, exist_ok=True)
    command = [payload / "node" / "node.exe", HERE / "settings.mjs", "--payload", payload, "--browsers", values.browsers, "--scratch", values.scratch,
               "--out", out, "--screen", values.screen, "--arms", values.arms, "--user-agent", values.user_agent, "--config-chromium", configs / "chromium.json", "--config-firefox", configs / "firefox.json"]
    command += ["--debug", values.debug] if values.debug else []
    result = desk.run(command, values.scratch, out, purpose="settings", timeout=values.timeout)
    print(json.dumps(result))
    return 3 if result["leaked"] else result["exit"] if result["exit"] is not None else 2


if __name__ == "__main__":
    sys.exit(main())
