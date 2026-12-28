# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

# A desktop of this rig's own, a kill-on-close job, and processes started on that desktop inside that job.
# Nothing here switches desktops, sends input or picks a process by its image name.
import ctypes as C
import ctypes.wintypes as W
import json
import os
import queue
import struct
import threading
import time

k32 = C.WinDLL("kernel32", use_last_error=True)
u32 = C.WinDLL("user32", use_last_error=True)
H = W.HANDLE
P = C.c_void_p


def sig(dll, name, res, *args):
    f = getattr(dll, name)
    f.restype, f.argtypes = res, list(args)
    return f


class SI(C.Structure):
    _fields_ = [("cb", W.DWORD), ("res", W.LPWSTR), ("desktop", W.LPWSTR), ("title", W.LPWSTR),
                ("x", W.DWORD), ("y", W.DWORD), ("xs", W.DWORD), ("ys", W.DWORD), ("xc", W.DWORD), ("yc", W.DWORD),
                ("fill", W.DWORD), ("flags", W.DWORD), ("show", W.WORD), ("cbres2", W.WORD), ("res2", P),
                ("hin", H), ("hout", H), ("herr", H)]


class PI(C.Structure):
    _fields_ = [("hp", H), ("ht", H), ("pid", W.DWORD), ("tid", W.DWORD)]


class SA(C.Structure):
    _fields_ = [("n", W.DWORD), ("sd", P), ("inherit", W.BOOL)]


class BASIC(C.Structure):
    _fields_ = [("a", C.c_int64), ("b", C.c_int64), ("LimitFlags", W.DWORD), ("mn", C.c_size_t), ("mx", C.c_size_t),
                ("apl", W.DWORD), ("aff", C.c_size_t), ("pri", W.DWORD), ("sch", W.DWORD)]


class EXT(C.Structure):
    _fields_ = [("basic", BASIC), ("io", C.c_uint64 * 6), ("pm", C.c_size_t), ("jm", C.c_size_t), ("ppm", C.c_size_t), ("pjm", C.c_size_t)]


ENUM = C.WINFUNCTYPE(W.BOOL, W.HWND, W.LPARAM)
CreateDesktopW = sig(u32, "CreateDesktopW", H, W.LPCWSTR, P, P, W.DWORD, W.DWORD, P)
SetThreadDesktop = sig(u32, "SetThreadDesktop", W.BOOL, H)
GetThreadDesktop = sig(u32, "GetThreadDesktop", H, W.DWORD)
OpenInputDesktop = sig(u32, "OpenInputDesktop", H, W.DWORD, W.BOOL, W.DWORD)
CreateWindowStationW = sig(u32, "CreateWindowStationW", H, W.LPCWSTR, W.DWORD, W.DWORD, P)
SetProcessWindowStation = sig(u32, "SetProcessWindowStation", W.BOOL, H)
CloseDesktop = sig(u32, "CloseDesktop", W.BOOL, H)
GetUserObjectInformationW = sig(u32, "GetUserObjectInformationW", W.BOOL, H, C.c_int, P, W.DWORD, P)
GetProcessWindowStation = sig(u32, "GetProcessWindowStation", H)
EnumDesktopWindows = sig(u32, "EnumDesktopWindows", W.BOOL, H, ENUM, W.LPARAM)
EnumChildWindows = sig(u32, "EnumChildWindows", W.BOOL, W.HWND, ENUM, W.LPARAM)
GetWindowThreadProcessId = sig(u32, "GetWindowThreadProcessId", W.DWORD, W.HWND, P)
IsWindowVisible = sig(u32, "IsWindowVisible", W.BOOL, W.HWND)
GetClassNameW = sig(u32, "GetClassNameW", C.c_int, W.HWND, W.LPWSTR, C.c_int)
InternalGetWindowText = sig(u32, "InternalGetWindowText", C.c_int, W.HWND, W.LPWSTR, C.c_int)
SendMessageTimeoutW = sig(u32, "SendMessageTimeoutW", W.LPARAM, W.HWND, W.UINT, W.WPARAM, P, W.UINT, W.UINT, P)
PostMessageW = sig(u32, "PostMessageW", W.BOOL, W.HWND, W.UINT, W.WPARAM, W.LPARAM)
CreateJobObjectW = sig(k32, "CreateJobObjectW", H, P, W.LPCWSTR)
SetInformationJobObject = sig(k32, "SetInformationJobObject", W.BOOL, H, C.c_int, P, W.DWORD)
QueryInformationJobObject = sig(k32, "QueryInformationJobObject", W.BOOL, H, C.c_int, P, W.DWORD, P)
AssignProcessToJobObject = sig(k32, "AssignProcessToJobObject", W.BOOL, H, H)
TerminateJobObject = sig(k32, "TerminateJobObject", W.BOOL, H, W.UINT)
CreateProcessW = sig(k32, "CreateProcessW", W.BOOL, W.LPCWSTR, W.LPWSTR, P, P, W.BOOL, W.DWORD, P, W.LPCWSTR, P, P)
ResumeThread = sig(k32, "ResumeThread", W.DWORD, H)
WaitForSingleObject = sig(k32, "WaitForSingleObject", W.DWORD, H, W.DWORD)
GetExitCodeProcess = sig(k32, "GetExitCodeProcess", W.BOOL, H, P)
CloseHandle = sig(k32, "CloseHandle", W.BOOL, H)
CreatePipe = sig(k32, "CreatePipe", W.BOOL, P, P, P, W.DWORD)
SetHandleInformation = sig(k32, "SetHandleInformation", W.BOOL, H, W.DWORD, W.DWORD)
CreateFileW = sig(k32, "CreateFileW", H, W.LPCWSTR, W.DWORD, W.DWORD, P, W.DWORD, W.DWORD, H)
ReadFile = sig(k32, "ReadFile", W.BOOL, H, P, W.DWORD, P, P)
WriteFile = sig(k32, "WriteFile", W.BOOL, H, P, W.DWORD, P, P)


def check(ok):
    if not ok:
        raise C.WinError(C.get_last_error())
    return ok


def object_name(h):
    b = C.create_unicode_buffer(256)
    check(GetUserObjectInformationW(h, 2, b, 512, None))
    return b.value


class Desk:
    """One desktop made for this run, with a thread that lives on it and reads its windows."""

    def __init__(self, name):
        # The desktop stands in a window station of its own. Such a station is never connected to a screen, a keyboard
        # or a mouse, so what stands on it cannot be shown, whatever a program on it asks for.
        self.name = name
        home = GetProcessWindowStation()
        self.station = check(CreateWindowStationW(None, 0, 0x10000000, None))
        check(SetProcessWindowStation(self.station))
        try:
            self.h = check(CreateDesktopW(name, None, None, 0, 0x10000000, None))
            self.path = object_name(self.station) + "\\" + name
            self.q = queue.Queue()
            threading.Thread(target=self._loop, daemon=True).start()
            self.on_it(lambda: None)  # the thread is on the desktop before the process goes back to its own station
        finally:
            check(SetProcessWindowStation(home))

    def _loop(self):
        ok = SetThreadDesktop(self.h)
        self.thread_ok = bool(ok)
        while True:
            fn, out = self.q.get()
            try:
                out.put((True, fn()))
            except Exception as e:
                out.put((False, e))

    def on_it(self, fn):
        out = queue.Queue()
        self.q.put((fn, out))
        ok, v = out.get(timeout=60)
        if not ok:
            raise v
        return v

    def windows(self):
        return self.on_it(lambda: windows_of(self.h, texts=True))

    def close_window(self, hwnd):
        return self.on_it(lambda: bool(PostMessageW(hwnd, 0x10, 0, 0)))


def windows_of(hdesk, texts=False):
    r = []

    def one(h, _):
        pid = W.DWORD()
        GetWindowThreadProcessId(h, C.byref(pid))
        c = C.create_unicode_buffer(256)
        GetClassNameW(h, c, 256)
        w = {"hwnd": int(h), "pid": pid.value, "class": c.value, "visible": bool(IsWindowVisible(h))}
        if texts:
            t = C.create_unicode_buffer(512)
            InternalGetWindowText(h, t, 512)
            w["title"] = t.value
            if c.value == "#32770":
                w["texts"] = child_texts(h)
        r.append(w)
        return True

    cb = ENUM(one)
    EnumDesktopWindows(hdesk, cb, 0)
    return r


def child_texts(h):
    r = []

    def one(c, _):
        b = C.create_unicode_buffer(2048)
        out = C.c_size_t()
        SendMessageTimeoutW(c, 0x0D, 2048, C.cast(b, P), 2, 2000, C.byref(out))  # WM_GETTEXT
        if b.value:
            r.append(b.value)
        return True

    cb = ENUM(one)
    EnumChildWindows(h, cb, 0)
    return r


def his_windows(pids):
    """The windows on the desktop that has the screen that belong to the pids given. Nobody else's are returned, only counted."""
    h = check(OpenInputDesktop(0, False, 0x0041))  # DESKTOP_READOBJECTS | DESKTOP_ENUMERATE
    try:
        name = object_name(h)
        w = windows_of(h)
        return {"desktop": name, "all": len(w), "visible": sum(1 for x in w if x["visible"]),
                "taskbar found": any(x["class"] == "Shell_TrayWnd" for x in w),
                "ours": [x for x in w if x["pid"] in pids]}
    finally:
        CloseDesktop(h)


class Proc:
    """One process tree in a kill-on-close job, on the desktop given, with the pipes a node child gets on 3 and 4."""

    def __init__(self, desk, app, args, env, cwd, log, pipes):
        self.job = check(CreateJobObjectW(None, None))
        e = EXT()
        e.basic.LimitFlags = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        check(SetInformationJobObject(self.job, 9, C.byref(e), C.sizeof(e)))
        sa = SA(C.sizeof(SA), None, True)
        nul = CreateFileW("NUL", 0x80000000, 3, C.byref(sa), 3, 0, None)
        out = CreateFileW(log, 0x40000000, 7, C.byref(sa), 2, 0x80, None)
        if out in (None, C.c_void_p(-1).value):
            raise C.WinError(C.get_last_error())
        si = SI()
        si.cb = C.sizeof(SI)
        si.desktop = desk.path
        si.flags = 0x100 | 0x1  # STARTF_USESTDHANDLES | STARTF_USESHOWWINDOW
        si.show = 0 if not pipes == "shown" else 4
        si.hin, si.hout, si.herr = nul, out, out
        theirs = [nul, out]
        self.w = self.r = None
        self.messages = []
        if pipes:
            a, b, c, d = H(), H(), H(), H()
            check(CreatePipe(C.byref(a), C.byref(b), C.byref(sa), 1 << 20))  # we write b, it reads a on 3
            check(CreatePipe(C.byref(c), C.byref(d), C.byref(sa), 1 << 20))  # it writes d on 4, we read c
            SetHandleInformation(b, 1, 0)
            SetHandleInformation(c, 1, 0)
            self.w, self.r = b.value, c.value
            fds = [nul, out, out, a.value, d.value]
            blob = struct.pack("<i", 5) + bytes([0x41, 0x41, 0x41, 0x09, 0x09]) + struct.pack("<5q", *fds)
            self._blob = C.create_string_buffer(blob, len(blob))
            si.cbres2, si.res2 = len(blob), C.cast(self._blob, P)
            theirs += [a.value, d.value]
        block = "\0".join(f"{k}={v}" for k, v in sorted(env.items(), key=lambda x: x[0].upper())) + "\0\0"
        self._env = C.create_unicode_buffer(block, len(block))
        self.line = " ".join(quote(x) for x in [app, *args])
        pi = PI()
        check(CreateProcessW(app, C.create_unicode_buffer(self.line), None, None, True,
                             0x4 | 0x400 | 0x08000000, self._env, cwd, C.byref(si), C.byref(pi)))  # suspended, unicode env, no console window
        if not AssignProcessToJobObject(self.job, pi.hp):
            err = C.WinError(C.get_last_error())
            k32.TerminateProcess(H(pi.hp), 1)
            raise err
        ResumeThread(pi.ht)
        CloseHandle(pi.ht)
        for h in theirs:
            CloseHandle(h)
        self.h, self.pid = pi.hp, pi.pid
        if self.r:
            threading.Thread(target=self._read, daemon=True).start()

    def _read(self):
        buf, got = b"", W.DWORD()
        b = C.create_string_buffer(65536)
        while ReadFile(self.r, b, 65536, C.byref(got), None) and got.value:
            buf += b.raw[:got.value]
            while b"\0" in buf:
                m, buf = buf.split(b"\0", 1)
                try:
                    self.messages.append(json.loads(m))
                except ValueError:
                    self.messages.append({"raw": m[:200].decode("utf8", "replace")})
        self.messages.append({"pipe": "closed"})

    def send(self, msg):
        b = json.dumps(msg).encode() + b"\0"
        n = W.DWORD()
        return bool(WriteFile(self.w, b, len(b), C.byref(n), None))

    def answer(self, id, secs):
        end = time.monotonic() + secs
        while time.monotonic() < end:
            for m in list(self.messages):
                if m.get("id") == id:
                    return m
                if m.get("pipe") == "closed":
                    return m
            time.sleep(0.1)
        return None

    def pids(self):
        class L(C.Structure):
            _fields_ = [("n", W.DWORD), ("m", W.DWORD), ("ids", C.c_size_t * 512)]
        x = L()
        if not QueryInformationJobObject(self.job, 3, C.byref(x), C.sizeof(x), None):
            return []
        return [x.ids[i] for i in range(x.m)]

    def exit_code(self):
        if WaitForSingleObject(self.h, 0) != 0:
            return None
        c = W.DWORD()
        GetExitCodeProcess(self.h, C.byref(c))
        return c.value

    def wait_tree_gone(self, secs):
        end = time.monotonic() + secs
        while time.monotonic() < end:
            if not self.pids():
                return True
            time.sleep(0.2)
        return False

    def end(self):
        left = self.pids()
        TerminateJobObject(self.job, 1)
        self.wait_tree_gone(30)
        CloseHandle(self.job)
        CloseHandle(self.h)
        if self.w:
            CloseHandle(self.w)
        return len(left)


def quote(s):
    if s and not any(c in s for c in ' \t"'):
        return s
    r, bs = '"', 0
    for ch in s:
        if ch == "\\":
            bs += 1
            continue
        if ch == '"':
            r += "\\" * (bs * 2 + 1) + '"'
        else:
            r += "\\" * bs + ch
        bs = 0
    return r + "\\" * (bs * 2) + '"'
