# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""Runs one command inside a kill-on-close job, on a desktop nobody is looking at or, when
asked, on the visible one, and records what the job's processes are and which windows they own.

The hidden desktop is made with CreateDesktopW in this process's window station and without
DESKTOP_SWITCHDESKTOP, so nothing here can put it on the screen. The command is created
suspended with STARTUPINFO.lpDesktop naming that desktop, put into the job, and resumed, so
every process it starts is born in the job and on that desktop.

Every tick reads the job's process ids and lists the visible top-level windows those pids own,
on both desktops. In a hidden run a window on the visible desktop is a LEAK and ends the job at
once. Every reading is keyed on the pids the job reports, never on an image name, and nothing
here sends a key, moves the mouse or changes the foreground.

Standard library only. The suite lock's protocol is here too, because every rig that starts a
browser takes it.
"""

import ctypes
import ctypes.wintypes as w
import datetime
import json
import os
import pathlib
import subprocess
import time
import uuid

k32 = ctypes.WinDLL("kernel32", use_last_error=True)
u32 = ctypes.WinDLL("user32", use_last_error=True)
ntdll = ctypes.WinDLL("ntdll")
psapi = ctypes.WinDLL("psapi", use_last_error=True)


class STARTUPINFOW(ctypes.Structure):
    _fields_ = [("cb", w.DWORD), ("lpReserved", w.LPWSTR), ("lpDesktop", w.LPWSTR), ("lpTitle", w.LPWSTR),
                ("dwX", w.DWORD), ("dwY", w.DWORD), ("dwXSize", w.DWORD), ("dwYSize", w.DWORD),
                ("dwXCountChars", w.DWORD), ("dwYCountChars", w.DWORD), ("dwFillAttribute", w.DWORD),
                ("dwFlags", w.DWORD), ("wShowWindow", w.WORD), ("cbReserved2", w.WORD), ("lpReserved2", ctypes.c_void_p),
                ("hStdInput", w.HANDLE), ("hStdOutput", w.HANDLE), ("hStdError", w.HANDLE)]


class PROCESS_INFORMATION(ctypes.Structure):
    _fields_ = [("hProcess", w.HANDLE), ("hThread", w.HANDLE), ("dwProcessId", w.DWORD), ("dwThreadId", w.DWORD)]


class SECURITY_ATTRIBUTES(ctypes.Structure):
    _fields_ = [("nLength", w.DWORD), ("lpSecurityDescriptor", ctypes.c_void_p), ("bInheritHandle", w.BOOL)]


class BASIC_LIMIT(ctypes.Structure):
    _fields_ = [("a", ctypes.c_int64), ("b", ctypes.c_int64), ("LimitFlags", w.DWORD), ("c", ctypes.c_size_t),
                ("d", ctypes.c_size_t), ("e", w.DWORD), ("f", ctypes.c_size_t), ("g", w.DWORD), ("h", w.DWORD)]


class EXTENDED_LIMIT(ctypes.Structure):
    _fields_ = [("Basic", BASIC_LIMIT), ("Io", ctypes.c_uint64 * 6), ("m", ctypes.c_size_t * 4)]


class PROCESS_BASIC(ctypes.Structure):
    _fields_ = [("ExitStatus", ctypes.c_void_p), ("Peb", ctypes.c_void_p), ("Affinity", ctypes.c_void_p),
                ("Priority", ctypes.c_void_p), ("Pid", ctypes.c_void_p), ("Parent", ctypes.c_void_p)]


class UNICODE_STRING(ctypes.Structure):
    _fields_ = [("Length", w.WORD), ("MaximumLength", w.WORD), ("Buffer", ctypes.c_void_p)]


EnumProc = ctypes.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)

for function, result, arguments in (
    (u32.CreateDesktopW, w.HANDLE, [w.LPCWSTR, ctypes.c_void_p, ctypes.c_void_p, w.DWORD, w.DWORD, ctypes.c_void_p]),
    (u32.CloseDesktop, w.BOOL, [w.HANDLE]),
    (u32.GetProcessWindowStation, w.HANDLE, []),
    (u32.GetUserObjectInformationW, w.BOOL, [w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.DWORD, ctypes.POINTER(w.DWORD)]),
    (u32.EnumDesktopWindows, w.BOOL, [w.HANDLE, EnumProc, w.LPARAM]),
    (u32.EnumWindows, w.BOOL, [EnumProc, w.LPARAM]),
    (u32.GetWindowThreadProcessId, w.DWORD, [w.HWND, ctypes.POINTER(w.DWORD)]),
    (u32.IsWindowVisible, w.BOOL, [w.HWND]),
    (u32.GetClassNameW, ctypes.c_int, [w.HWND, w.LPWSTR, ctypes.c_int]),
    (u32.GetWindowTextW, ctypes.c_int, [w.HWND, w.LPWSTR, ctypes.c_int]),
    (u32.GetWindowRect, w.BOOL, [w.HWND, ctypes.POINTER(w.RECT)]),
    (u32.PostMessageW, w.BOOL, [w.HWND, w.UINT, w.WPARAM, w.LPARAM]),
    (k32.CreateJobObjectW, w.HANDLE, [ctypes.c_void_p, w.LPCWSTR]),
    (k32.SetInformationJobObject, w.BOOL, [w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.DWORD]),
    (k32.QueryInformationJobObject, w.BOOL, [w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.DWORD, ctypes.c_void_p]),
    (k32.AssignProcessToJobObject, w.BOOL, [w.HANDLE, w.HANDLE]),
    (k32.TerminateJobObject, w.BOOL, [w.HANDLE, w.UINT]),
    (k32.CreateProcessW, w.BOOL, [w.LPCWSTR, w.LPWSTR, ctypes.c_void_p, ctypes.c_void_p, w.BOOL, w.DWORD, ctypes.c_void_p,
                                  w.LPCWSTR, ctypes.c_void_p, ctypes.c_void_p]),
    (k32.ResumeThread, w.DWORD, [w.HANDLE]),
    (k32.WaitForSingleObject, w.DWORD, [w.HANDLE, w.DWORD]),
    (k32.GetExitCodeProcess, w.BOOL, [w.HANDLE, ctypes.POINTER(w.DWORD)]),
    (k32.CloseHandle, w.BOOL, [w.HANDLE]),
    (k32.OpenProcess, w.HANDLE, [w.DWORD, w.BOOL, w.DWORD]),
    (k32.GetProcessTimes, w.BOOL, [w.HANDLE] + [ctypes.POINTER(ctypes.c_int64)] * 4),
    (k32.QueryFullProcessImageNameW, w.BOOL, [w.HANDLE, w.DWORD, w.LPWSTR, ctypes.POINTER(w.DWORD)]),
    (k32.CreateFileW, w.HANDLE, [w.LPCWSTR, w.DWORD, w.DWORD, ctypes.c_void_p, w.DWORD, w.DWORD, w.HANDLE]),
    (ntdll.NtQueryInformationProcess, ctypes.c_long, [w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.ULONG, ctypes.POINTER(w.ULONG)]),
):
    function.restype, function.argtypes = result, arguments


def utc():
    return datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%f")[:-3] + "Z"


def _fail(what):
    raise ctypes.WinError(ctypes.get_last_error(), what)


def filetime_utc(value):
    return (datetime.datetime(1601, 1, 1, tzinfo=datetime.timezone.utc) + datetime.timedelta(microseconds=value // 10)).strftime("%Y-%m-%dT%H:%M:%S.%fZ")


def describe(pid):
    """Parent, creation time, image and command line of one pid, or None when it has gone."""
    handle = k32.OpenProcess(0x1000, False, pid)
    if not handle:
        return None
    try:
        times = [ctypes.c_int64() for _ in range(4)]
        if not k32.GetProcessTimes(handle, *[ctypes.byref(t) for t in times]):
            return None
        basic, returned = PROCESS_BASIC(), w.ULONG()
        ntdll.NtQueryInformationProcess(handle, 0, ctypes.byref(basic), ctypes.sizeof(basic), ctypes.byref(returned))
        image, size = ctypes.create_unicode_buffer(2048), w.DWORD(2048)
        k32.QueryFullProcessImageNameW(handle, 0, image, ctypes.byref(size))
        needed, command = w.ULONG(), None
        ntdll.NtQueryInformationProcess(handle, 60, None, 0, ctypes.byref(needed))
        if needed.value:
            buffer = ctypes.create_string_buffer(needed.value + 16)
            if ntdll.NtQueryInformationProcess(handle, 60, buffer, needed.value, ctypes.byref(needed)) == 0:
                text = UNICODE_STRING.from_buffer(buffer)
                command = ctypes.wstring_at(text.Buffer, text.Length // 2) if text.Length else ""
        return {"pid": pid, "ppid": basic.Parent or 0, "created": filetime_utc(times[0].value), "exe": image.value, "cmd": command}
    finally:
        k32.CloseHandle(handle)


class Job:
    def __init__(self):
        self.handle = k32.CreateJobObjectW(None, None) or _fail("CreateJobObjectW")
        limit = EXTENDED_LIMIT()
        limit.Basic.LimitFlags = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if not k32.SetInformationJobObject(self.handle, 9, ctypes.byref(limit), ctypes.sizeof(limit)):
            _fail("SetInformationJobObject")

    def pids(self):
        if not self.handle:
            return set()
        buffer = (ctypes.c_size_t * 4097)()
        if not k32.QueryInformationJobObject(self.handle, 3, buffer, ctypes.sizeof(buffer), None):
            return set()
        count = ctypes.cast(buffer, ctypes.POINTER(w.DWORD))[1]
        return {int(buffer[1 + index]) for index in range(count)}

    def end(self):
        if self.handle:
            k32.TerminateJobObject(self.handle, 1)
            k32.CloseHandle(self.handle)
            self.handle = None


def windows(desktop, pids):
    """The visible top-level windows of those pids on the given desktop, or on this thread's when it is None."""
    found = []

    def one(hwnd, _):
        pid = w.DWORD()
        u32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        if pid.value in pids and u32.IsWindowVisible(hwnd):
            name, title, rect = ctypes.create_unicode_buffer(256), ctypes.create_unicode_buffer(512), w.RECT()
            u32.GetClassNameW(hwnd, name, 256)
            u32.GetWindowTextW(hwnd, title, 512)
            u32.GetWindowRect(hwnd, ctypes.byref(rect))
            found.append({"pid": pid.value, "hwnd": hwnd, "class": name.value, "rect": [rect.left, rect.top, rect.right, rect.bottom], "title": title.value})
        return True

    callback = EnumProc(one)
    if desktop:
        u32.EnumDesktopWindows(desktop, callback, 0)
    else:
        u32.EnumWindows(callback, 0)
    return found


def clean_environment(additions=None):
    """This process's block without what tells a program who started it, and without the crash
    handler's pipe that an editor built on Chromium leaves in the shells it opens."""
    refused = ("CLAUDE", "CODEX", "VSCODE", "ANTHROPIC", "OPENAI", "ELECTRON", "CHROME_", "BREAKPAD", "MOZ_", "PLAYWRIGHT",
               "PWTEST", "PWDEBUG", "NODE_", "DEBUG", "BROWSERAI_", "UV", "VIRTUAL_ENV", "PYTHON", "MCP_", "AI_", "GIT_", "BUN_", "HEADLESS")
    block = {name: value for name, value in os.environ.items() if not name.upper().startswith(refused)}
    block.update(additions or {})
    return block


def run(command, cwd, out, *, hidden=True, environment=None, timeout=600, tick=0.25, purpose="run"):
    """Runs one command to its end and returns what was seen. `out` gets windows.log, processes.jsonl
    and the command's own stdout.txt and stderr.txt."""
    out = pathlib.Path(out)
    out.mkdir(parents=True, exist_ok=True)
    log = (out / "windows.log").open("a", encoding="utf-8")
    census = (out / "processes.jsonl").open("a", encoding="utf-8")

    def write(kind, text):
        log.write(f"{utc()} {kind} {text}\n")
        log.flush()

    desktop, startup_name = None, None
    if hidden:
        name = f"BrowserAI-parity-{purpose}-{uuid.uuid4().hex}"
        # READOBJECTS, CREATEWINDOW, CREATEMENU, HOOKCONTROL, ENUMERATE, WRITEOBJECTS, READ_CONTROL. Not SWITCHDESKTOP.
        desktop = u32.CreateDesktopW(name, None, None, 0, 0x1 | 0x2 | 0x4 | 0x8 | 0x40 | 0x80 | 0x20000, None) or _fail("CreateDesktopW")
        station, needed = ctypes.create_unicode_buffer(256), w.DWORD()
        if not u32.GetUserObjectInformationW(u32.GetProcessWindowStation(), 2, station, 512, ctypes.byref(needed)):
            _fail("GetUserObjectInformationW")
        startup_name = f"{station.value}\\{name}"
    write("DESKTOP", startup_name or "the visible one")

    job = Job()
    inherit = SECURITY_ATTRIBUTES(ctypes.sizeof(SECURITY_ATTRIBUTES), None, True)
    # CREATE_ALWAYS for the two outputs, OPEN_EXISTING for NUL as the input.
    handles = [k32.CreateFileW("NUL", 0x80000000, 3, ctypes.byref(inherit), 3, 0, None)] + [
        k32.CreateFileW(str(out / name), 0x40000000, 3, ctypes.byref(inherit), 2, 0x80, None) for name in ("stdout.txt", "stderr.txt")]
    startup = STARTUPINFOW()
    startup.cb, startup.lpDesktop, startup.dwFlags = ctypes.sizeof(startup), startup_name, 0x100
    startup.hStdInput, startup.hStdOutput, startup.hStdError = handles
    info = PROCESS_INFORMATION()
    block = environment if environment is not None else clean_environment()
    block_text = ctypes.create_unicode_buffer("".join(f"{key}={value}\0" for key, value in sorted(block.items(), key=lambda item: item[0].upper())) + "\0")
    line = ctypes.create_unicode_buffer(subprocess.list2cmdline([str(part) for part in command]))

    result = {"exit": None, "leaked": False, "timedOut": False, "left": 0, "windowTicks": 0, "maxProcesses": 0}
    try:
        # CREATE_SUSPENDED, CREATE_UNICODE_ENVIRONMENT, CREATE_NO_WINDOW.
        if not k32.CreateProcessW(str(command[0]), line, None, None, True, 0x4 | 0x400 | 0x08000000, block_text, str(cwd), ctypes.byref(startup), ctypes.byref(info)):
            _fail("CreateProcessW")
        if not k32.AssignProcessToJobObject(job.handle, info.hProcess):
            error = ctypes.get_last_error()
            subprocess.run(["taskkill", "/PID", str(info.dwProcessId), "/F"], creationflags=0x08000000, capture_output=True, check=False)
            raise ctypes.WinError(error, "AssignProcessToJobObject")
        k32.ResumeThread(info.hThread)
        write("START", f"pid={info.dwProcessId} cmd={line.value}")
        started, described, last, present = time.monotonic(), set(), None, set()

        while True:
            done = k32.WaitForSingleObject(info.hProcess, int(tick * 1000)) == 0
            pids = job.pids()
            result["maxProcesses"] = max(result["maxProcesses"], len(pids))
            for pid in pids:
                # A process that ended between the list and the look has a pid and nothing else to say.
                seen = describe(pid) or {"pid": pid, "created": None, "exe": None, "cmd": None}
                if seen["created"] is None and pid in present:
                    continue
                if seen["created"] is None or (pid, seen["created"]) not in described:
                    described.add((pid, seen["created"]))
                    census.write(json.dumps({"t": utc(), **seen}) + "\n")
                    census.flush()
            for pid in sorted(present - set(pids)):
                census.write(json.dumps({"t": utc(), "gone": pid}) + "\n")
                census.flush()
            present = set(pids)
            on_screen = windows(None, pids)
            on_hidden = windows(desktop, pids) if hidden else []
            result["windowTicks"] += 1 if (on_hidden if hidden else on_screen) else 0
            now = json.dumps([on_hidden, on_screen])
            if now != last:
                last = now
                write("HIDDEN" if hidden else "SCREEN", f"processes={len(pids)} windows={json.dumps(on_hidden if hidden else on_screen)}")
            if hidden and on_screen:
                write("LEAK", json.dumps(on_screen))
                result["leaked"] = True
                break
            if done:
                code = w.DWORD()
                k32.GetExitCodeProcess(info.hProcess, ctypes.byref(code))
                result["exit"] = code.value
                break
            if time.monotonic() - started > timeout:
                write("TIMEOUT", f"after {timeout} s")
                result["timedOut"] = True
                break
        result["left"] = len(job.pids())
        result["seconds"] = round(time.monotonic() - started, 1)
        write("SUMMARY", json.dumps(result))
    finally:
        job.end()
        for handle in [*handles, info.hThread, info.hProcess]:
            if handle:
                k32.CloseHandle(handle)
        if desktop:
            u32.CloseDesktop(desktop)
        log.close()
        census.close()
    return result
