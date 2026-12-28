# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""One run of crash.mjs inside a job, on a hidden desktop, with a trace of the machine's network
events around it; the caller holds the suite lock. With --read, afterwards, the events of the job's
own processes are read out of the trace. `uv run --no-project python -I run.py --help` names the arguments."""

import argparse
import collections
import ctypes
import datetime
import json
import pathlib
import re
import subprocess
import sys
import time
import xml.etree.ElementTree as xml

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "2026-12-25-browser-parity"))
import desk  # noqa: E402  (the folder is only on the path from here on)

NO_WINDOW = 0x08000000


def elevated(action, name, folder):
    """Runs trace.ps1 elevated and hidden, and waits for it."""
    inner = f'-NoProfile -ExecutionPolicy Bypass -File "{HERE / "trace.ps1"}" -Action {action} -Name {name} -Folder "{folder}"'
    script = f"$p = Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -PassThru -Wait -ArgumentList '{inner}'; exit $p.ExitCode"
    subprocess.run(["powershell.exe", "-NoProfile", "-Command", script], creationflags=NO_WINDOW, check=False, capture_output=True)
    return (folder / f"trace-{action}.txt").read_text(encoding="utf-16" if (folder / f"trace-{action}.txt").read_bytes()[:2] == b"\xff\xfe" else "utf-8", errors="replace")


def local(text):
    """tracerpt writes this PC's own time with an offset of its own making, so the offset is not read."""
    return datetime.datetime.fromisoformat(text[:26]).astimezone(datetime.timezone.utc)


def lifetimes(out):
    """Every process of the job as [created, gone], by pid: Windows gives a pid out again."""
    members = {}
    for line in (out / "processes.jsonl").read_text(encoding="utf-8").splitlines():
        entry = json.loads(line)
        if "gone" in entry:
            if entry["gone"] in members:
                members[entry["gone"]][-1]["gone"] = datetime.datetime.fromisoformat(entry["t"])
            continue
        kind = re.search(r"--type=([\w-]+)", entry["cmd"] or "")
        members.setdefault(entry["pid"], []).append({"image": pathlib.PureWindowsPath(entry["exe"] or "").name, "type": kind.group(1) if kind else None, "created": datetime.datetime.fromisoformat(entry["created"]) if entry["created"] else datetime.datetime.fromisoformat(entry["t"]) - datetime.timedelta(seconds=1), "gone": datetime.datetime.max.replace(tzinfo=datetime.timezone.utc)})
    return members


def read_trace(out):
    """Every network event of a process of the job, while that process lived.

    A kernel event names its process in a field of its own. A Winsock event names the process object,
    and the process that is current when it is written may be any other, so the object is tied to a pid
    by the event that created a socket for it; every process of the job was started after the trace, so
    each socket it ever had was created inside it."""
    decoded = out / "network.xml"
    subprocess.run(["tracerpt.exe", str(out / "network.etl"), "-o", str(decoded), "-of", "XML", "-lr", "-y"], creationflags=NO_WINDOW, check=False, capture_output=True)
    members = lifetimes(out)
    tag = "{http://schemas.microsoft.com/win/2004/08/events/event}"
    events, totals, objects = [], collections.Counter(), {}

    def member(pid, when):
        return next((entry for entry in members.get(pid, []) if entry["created"] <= when <= entry["gone"] + datetime.timedelta(seconds=1)), None)

    for _, element in xml.iterparse(decoded):
        if element.tag != f"{tag}Event":
            continue
        system = element.find(f"{tag}System")
        provider = system.find(f"{tag}Provider").get("Name") or system.find(f"{tag}Provider").get("Guid")
        totals[provider] += 1
        data = {item.get("Name"): (item.text or "").strip() for item in element.iter(f"{tag}Data")}
        when = system.find(f"{tag}TimeCreated").get("SystemTime")
        if provider.endswith("Winsock-AFD"):
            if data.get("ProcessId") and data.get("Process"):
                objects[data["Process"]] = int(data["ProcessId"], 0)
            pid = objects.get(data.get("Process"))
        elif provider.endswith("Kernel-Network"):
            pid = int(data["PID"], 0) if data.get("PID") else None
        else:
            pid = int(system.find(f"{tag}Execution").get("ProcessID", "0"))
        found = member(pid, local(when)) if pid in members else None
        if found:
            rendering = element.find(f"{tag}RenderingInfo")
            events.append({"t": local(when).isoformat(), "provider": provider, "id": system.findtext(f"{tag}EventID"), "task": (rendering.findtext(f"{tag}Task") or "").strip() if rendering is not None else "", "what": (rendering.findtext(f"{tag}Opcode") or "").strip() if rendering is not None else "", "pid": pid, "image": found["image"], "type": found["type"], "created": found["created"].isoformat(), "data": data})
        element.clear()
    # The decoded text is twenty times the trace and can be made again from it.
    decoded.unlink()
    (out / "network.json").write_text(json.dumps({"machineWideEventsRead": dict(totals), "events": events}, indent=1), encoding="utf-8")
    (out / "connections.json").write_text(json.dumps(connections(events), indent=1), encoding="utf-8")
    return totals, events


def connections(events):
    """Per process and per address at the other end: what was asked of it, and the bytes each way."""
    table = {}
    for event in events:
        data, what = event["data"], event["what"]
        if event["provider"].endswith("Kernel-Network"):
            sent, udp = "sent" in what, "UDP" in what
            peer = f"{data['saddr']}:{data['sport']}" if udp and not sent else f"{data['daddr']}:{data['dport']}"
            field = "bytesSent" if what.startswith("Data sent") else "bytesReceived" if what.startswith("Data received") else what
            amount = int(data["size"]) if field.startswith("bytes") else 1
            protocol = "udp" if udp else "tcp"
        elif event["id"] in ("1007", "1018", "1021"):
            peer, field, amount = data.get("Address", "?"), f"asked: {event['task']}", 1
            protocol = "udp" if event["id"] == "1007" else "socket"
        elif event["provider"].endswith("DNS-Client"):
            peer, field, amount, protocol = data.get("QueryName", "?"), "looked up", 1, "name"
        else:
            continue
        process = table.setdefault(f"{event['pid']} {event['image']} {event['type'] or 'main'} {event['created']}", {})
        row = process.setdefault(f"{protocol} {peer}", {"first": event["t"], "last": event["t"]})
        row["last"] = event["t"]
        row[field] = row.get(field, 0) + amount
    return table


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--read", action="store_true", help="read the trace of a run that is over, which needs no lock and takes minutes")
    parser.add_argument("--exe", help="a published BrowserAI.exe with its payload beside it")
    parser.add_argument("--data-root", help="a scratch data root under the user's profile whose browsers folder holds copies of the pinned browsers")
    parser.add_argument("--scratch", help="where the sessions of the run live")
    parser.add_argument("--out", required=True, help="a new folder for everything the run writes")
    parser.add_argument("--arms", default="product", help="names from crash.mjs, joined by commas: product, product-window, url, url-consent, named")
    parser.add_argument("--config", help="the config.json of an earlier run's product arm, for the arms that need it")
    values = parser.parse_args()
    out = pathlib.Path(values.out)
    if values.read:
        totals, events = read_trace(out)
        print("events read, machine-wide:", dict(totals), "of the job's processes:", len(events))
        return 0
    out.mkdir(parents=True)
    node = pathlib.Path(values.exe).parent / "payload" / "node" / "node.exe"
    name = f"BrowserAI-crash-dump-{out.name}"
    print(elevated("start", name, out))
    time.sleep(1)
    try:
        result = desk.run([node, HERE / "crash.mjs", "--exe", values.exe, "--data-root", values.data_root, "--scratch", values.scratch, "--out", out, "--census", out / "processes.jsonl", "--arms", values.arms, *(["--config", values.config] if values.config else [])],
                          values.scratch, out, purpose="crash", timeout=600, environment=desk.clean_environment())
    finally:
        print(elevated("stop", name, out)[-300:])
    print(json.dumps(result))
    if "STILL RUNNING" in (out / "trace-stop.txt").read_text(encoding="utf-8", errors="replace").replace("\0", ""):
        print(f"THE TRACE IS STILL RUNNING: stop it elevated with `logman stop {name} -ets`; it writes until then")
        return 5
    return 3 if result["leaked"] else result["exit"] or 0


if __name__ == "__main__":
    ctypes.windll.kernel32.SetPriorityClass(ctypes.windll.kernel32.GetCurrentProcess(), 0x4000)
    sys.exit(main())
