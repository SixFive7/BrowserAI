# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
"""How long a client's server takes to answer initialize and tools/list when its program is not in memory.

Three kinds of start, in turns, one at a time:

  normal     a build that leaves its disk priority alone, started at Normal
  low-first  the same build, set to Low before its first instruction: nothing of its start is at Normal
  low-self   a build that lowers itself, started at Normal: what is installed. It did so with its
             first instructions in the first two runs of 2026-12-28, and behind its first tool list since
  both-later a build that lowers nothing of a client's server, its processor class included, until its
             first tool list, started at Normal. It takes the turn of `normal` when --variant names one

Each start is of a copy of its own, written past the cache to a path that is new, so that Windows has
nothing of the program in memory and nothing remembered about it. The same copy is then started a second
time, from memory. The rig raises itself to Normal in both first, as a client is. At its end it removes
the copies it made and leaves the servers' data folders, with their logs.

    uv run --no-project python -I start_rig.py --before <BrowserAI.exe> --after <BrowserAI.exe>
        --work <an empty folder under the user's profile> --out <file.jsonl> [--rounds 6] [--variant <BrowserAI.exe>]
"""
import argparse
import ctypes as c
import ctypes.wintypes as w
import json
import pathlib
import statistics
import subprocess
import threading
import time
import uuid

NORMAL_CLASS, IO_PRIORITY, IO_LOW, IO_NORMAL = 0x20, 33, 1, 2
IO_NAMES = {0: "VeryLow", 1: "Low", 2: "Normal"}
CLASS_NAMES = {0x20: "Normal", 0x4000: "BelowNormal", 0x40: "Idle"}
KINDS = ("normal", "low-first", "low-self")
WITH_THE_VARIANT = ("low-self", "both-later", "low-first")
LOWERS_ITSELF = ("low-self", "both-later")
BOUND = 60

k = c.WinDLL("kernel32", use_last_error=True)
n = c.WinDLL("ntdll")
k.GetCurrentProcess.restype = w.HANDLE
k.CreateFileW.restype = w.HANDLE
k.CreateFileW.argtypes = [w.LPCWSTR, w.DWORD, w.DWORD, c.c_void_p, w.DWORD, w.DWORD, w.HANDLE]
k.DeviceIoControl.argtypes = [w.HANDLE, w.DWORD, c.c_void_p, w.DWORD, c.c_void_p, w.DWORD, c.c_void_p, c.c_void_p]
k.CopyFileExW.argtypes = [w.LPCWSTR, w.LPCWSTR, c.c_void_p, c.c_void_p, c.c_void_p, w.DWORD]
k.SetPriorityClass.argtypes = [w.HANDLE, w.DWORD]
k.GetPriorityClass.argtypes = [w.HANDLE]
k.CloseHandle.argtypes = [w.HANDLE]
n.NtSetInformationProcess.argtypes = [w.HANDLE, c.c_int, c.c_void_p, w.ULONG]
n.NtQueryInformationProcess.argtypes = [w.HANDLE, c.c_int, c.c_void_p, w.ULONG, c.c_void_p]
n.NtQuerySystemInformation.argtypes = [c.c_int, c.c_void_p, w.ULONG, c.c_void_p]
n.NtResumeProcess.argtypes = [w.HANDLE]


def set_disk(process, level):
    value = w.ULONG(level)
    status = n.NtSetInformationProcess(process, IO_PRIORITY, c.byref(value), 4)
    assert status == 0, hex(status & 0xFFFFFFFF)


def levels(process):
    value = w.ULONG(99)
    status = n.NtQueryInformationProcess(process, IO_PRIORITY, c.byref(value), 4, None)
    group = k.GetPriorityClass(process)
    return f"{CLASS_NAMES.get(group, group)}/{IO_NAMES.get(value.value, value.value) if status == 0 else 'unread'}"


def hard_faults(pid):
    """How many pages Windows had to read from a disk for this process: the count in its own list of processes."""
    size = 4 << 20
    while True:
        buffer = c.create_string_buffer(size)
        status = n.NtQuerySystemInformation(5, buffer, size, None) & 0xFFFFFFFF
        if status != 0xC0000004:
            break
        size *= 2
    assert status == 0, hex(status)
    at = 0
    while True:
        # NextEntryOffset, NumberOfThreads, WorkingSetPrivateSize, HardFaultCount; the pid stands behind the name.
        following = int.from_bytes(buffer[at:at + 4], "little")
        if int.from_bytes(buffer[at + 80:at + 88], "little") == pid:
            return int.from_bytes(buffer[at + 16:at + 20], "little")
        if following == 0:
            return None
        at += following


def processor():
    idle, kernel, user = w.FILETIME(), w.FILETIME(), w.FILETIME()
    k.GetSystemTimes(c.byref(idle), c.byref(kernel), c.byref(user))
    number = lambda t: (t.dwHighDateTime << 32) | t.dwLowDateTime
    return number(idle), number(kernel) + number(user)


def busy(before, after):
    total = after[1] - before[1]
    return round(100 * (1 - (after[0] - before[0]) / total)) if total else None


def disk(drive):
    """Reads and writes of the drive so far, by anybody, or None where Windows does not count them."""
    handle = k.CreateFileW(f"\\\\.\\{drive}", 0, 3, None, 3, 0, None)
    if handle in (None, w.HANDLE(-1).value):
        return None
    found, got = c.create_string_buffer(256), w.DWORD()
    answered = k.DeviceIoControl(handle, 0x70020, None, 0, found, 256, c.byref(got), None)
    k.CloseHandle(handle)
    if not answered:
        return None
    return int.from_bytes(found[40:44], "little"), int.from_bytes(found[44:48], "little")


def ask(process, message):
    process.stdin.write(json.dumps(message).encode() + b"\n")
    process.stdin.flush()


def answer(process, number):
    while True:
        line = process.stdout.readline()
        assert line, "the server ended before it answered"
        if json.loads(line).get("id") == number:
            return line


def start(program, kind, data):
    """One start, from the call that creates the process to the answer to tools/list."""
    command = [str(program), "--mcp", "--data-root", str(data), "--pipe", rf"\\.\pipe\BrowserAI-Background-rig-{uuid.uuid4().hex}"]
    before, traffic, began = processor(), disk(program.drive), time.perf_counter()
    process = subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                               cwd=program.parent, creationflags=0x08000004)
    handle = int(process._handle)
    created = time.perf_counter()
    watchdog = threading.Timer(BOUND, process.kill)
    watchdog.start()
    try:
        if kind == "low-first":
            set_disk(handle, IO_LOW)
        at_first = levels(handle)
        resumed = time.perf_counter()
        assert n.NtResumeProcess(handle) == 0
        ask(process, {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {
            "protocolVersion": "2025-11-25", "capabilities": {}, "clientInfo": {"name": "start-rig", "version": "1"}}})
        answer(process, 1)
        initialized = time.perf_counter()
        at_handshake = levels(handle)
        ask(process, {"jsonrpc": "2.0", "method": "notifications/initialized"})
        ask(process, {"jsonrpc": "2.0", "id": 2, "method": "tools/list", "params": {}})
        tools = json.loads(answer(process, 2))["result"]["tools"]
        listed = time.perf_counter()
        after, traffic_after = processor(), disk(program.drive)
        faults, at_last = hard_faults(process.pid), levels(handle)
        # A server lowers itself just behind the answer, so the first reading can be before that.
        while kind in LOWERS_ITSELF and at_last != "BelowNormal/Low" and time.perf_counter() - listed < 2:
            time.sleep(0.01)
            at_last = levels(handle)
        process.stdin.close()
        process.wait(BOUND)
    finally:
        watchdog.cancel()
        if process.poll() is None:
            process.kill()
    milliseconds = lambda until: round((until - resumed) * 1000, 1)
    return {"createMs": round((created - began) * 1000, 1), "initializeMs": milliseconds(initialized), "toolsListMs": milliseconds(listed),
            "tools": len(tools), "hardFaults": faults, "levelAtFirst": at_first, "levelAtHandshake": at_handshake, "levelAtLast": at_last, "processorBusy": busy(before, after),
            "driveReads": None if None in (traffic, traffic_after) else traffic_after[0] - traffic[0],
            "driveWrites": None if None in (traffic, traffic_after) else traffic_after[1] - traffic[1]}


def fresh_copy(source, folder):
    """COPY_FILE_NO_BUFFERING: neither the read nor the write goes through the cache."""
    folder.mkdir(parents=True)
    target = folder / "BrowserAI.exe"
    assert k.CopyFileExW(str(source), str(target), None, None, None, 0x1000), c.get_last_error()
    return target


def remove(program):
    """One copy of this rig's own, once whatever still reads it has let go."""
    for _ in range(50):
        try:
            program.unlink()
            program.parent.rmdir()
            return
        except OSError as refused:
            why = refused
            time.sleep(0.1)
    print(f"left behind: {program}: {why}")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--before", required=True, type=pathlib.Path)
    parser.add_argument("--after", required=True, type=pathlib.Path)
    parser.add_argument("--variant", type=pathlib.Path)
    parser.add_argument("--work", required=True, type=pathlib.Path)
    parser.add_argument("--out", required=True, type=pathlib.Path)
    parser.add_argument("--rounds", type=int, default=6)
    parser.add_argument("--settle", type=float, default=3, help="seconds between the copy and its start")
    given = parser.parse_args()

    k.SetPriorityClass(k.GetCurrentProcess(), NORMAL_CLASS)
    set_disk(k.GetCurrentProcess(), IO_NORMAL)
    assert levels(k.GetCurrentProcess()) == "Normal/Normal", levels(k.GetCurrentProcess())

    kinds = WITH_THE_VARIANT if given.variant else KINDS
    programs = {"normal": given.before, "low-first": given.before, "low-self": given.after, "both-later": given.variant}
    run, lines, copies = uuid.uuid4().hex[:8], [], []
    with given.out.open("a", encoding="utf-8") as out:
        for turn in range(given.rounds):
            for step in range(len(kinds)):
                kind = kinds[(turn + step) % len(kinds)]
                folder = given.work / f"{run}-{turn}-{kind}"
                program = fresh_copy(programs[kind], folder / "program")
                copies.append(program)
                waiting = processor()
                time.sleep(given.settle)
                load = busy(waiting, processor())
                for state in ("not in memory", "in memory"):
                    line = {"round": turn + 1, "kind": kind, "program": state, "processorBusyBefore": load,
                            **start(program, kind, folder / "data")}
                    lines.append(line)
                    print(json.dumps(line), file=out, flush=True)
                    print(json.dumps(line), flush=True)
    for program in copies:
        remove(program)
    for state in ("not in memory", "in memory"):
        for kind in kinds:
            for what in ("initializeMs", "toolsListMs"):
                times = sorted(line[what] for line in lines if line["kind"] == kind and line["program"] == state)
                print(f"{state:14} {kind:10} {what:13} n={len(times)} median={statistics.median(times):.0f} "
                      f"min={times[0]:.0f} max={times[-1]:.0f} ms")


if __name__ == "__main__":
    main()
