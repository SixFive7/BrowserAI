# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
#
# What Windows does with a processor priority class and an I/O priority: who inherits it,
# what a job's limit on the class holds, and what a program handed to the shell gets.
# Starts only copies of this interpreter, with no window, and puts no load on anything.
#   uv run --no-project python -I win_priority.py [--nested-only]
import ctypes, json, os, subprocess, sys, tempfile, time
from ctypes import wintypes as w

k = ctypes.WinDLL("kernel32", use_last_error=True)
n = ctypes.WinDLL("ntdll")
s = ctypes.WinDLL("shell32", use_last_error=True)
k.GetCurrentProcess.restype = w.HANDLE
k.OpenProcess.restype = w.HANDLE
k.OpenProcess.argtypes = [w.DWORD, w.BOOL, w.DWORD]
k.GetPriorityClass.argtypes = [w.HANDLE]
k.SetPriorityClass.argtypes = [w.HANDLE, w.DWORD]
k.CloseHandle.argtypes = [w.HANDLE]
k.CreateJobObjectW.restype = w.HANDLE
k.CreateJobObjectW.argtypes = [w.LPVOID, w.LPCWSTR]
k.SetInformationJobObject.argtypes = [w.HANDLE, ctypes.c_int, w.LPVOID, w.DWORD]
k.AssignProcessToJobObject.argtypes = [w.HANDLE, w.HANDLE]
n.NtQueryInformationProcess.argtypes = [w.HANDLE, ctypes.c_int, w.LPVOID, w.ULONG, w.LPVOID]
n.NtSetInformationProcess.argtypes = [w.HANDLE, ctypes.c_int, w.LPVOID, w.ULONG]
s.ShellExecuteW.restype = ctypes.c_void_p
s.ShellExecuteW.argtypes = [w.HWND, w.LPCWSTR, w.LPCWSTR, w.LPCWSTR, w.LPCWSTR, ctypes.c_int]

IDLE, BELOW, NORMAL, ABOVE, HIGH = 0x40, 0x4000, 0x20, 0x8000, 0x80
NAMES = {IDLE: "Idle", BELOW: "BelowNormal", NORMAL: "Normal", ABOVE: "AboveNormal", HIGH: "High", 0x100: "Realtime"}
IO = {0: "VeryLow", 1: "Low", 2: "Normal", 3: "High"}
NO_WINDOW, SUSPENDED = 0x08000000, 0x4
SET, QUERY = 0x0200, 0x1000
IO_PRIORITY, PAGE_PRIORITY = 33, 39
EXE = getattr(sys, "_base_executable", None) or sys.executable
EXEW = os.path.join(os.path.dirname(EXE), "pythonw.exe")


class Limit(ctypes.Structure):
    _fields_ = [("a", ctypes.c_int64), ("b", ctypes.c_int64), ("flags", w.DWORD), ("mn", ctypes.c_size_t),
                ("mx", ctypes.c_size_t), ("active", w.DWORD), ("affinity", ctypes.c_size_t),
                ("cls", w.DWORD), ("sched", w.DWORD)]


class Extended(ctypes.Structure):
    _fields_ = [("basic", Limit), ("io", ctypes.c_uint64 * 6), ("m", ctypes.c_size_t * 4)]


def level(handle=None):
    handle = handle or k.GetCurrentProcess()
    io, page = w.ULONG(99), w.ULONG(99)
    n.NtQueryInformationProcess(handle, IO_PRIORITY, ctypes.byref(io), 4, None)
    n.NtQueryInformationProcess(handle, PAGE_PRIORITY, ctypes.byref(page), 4, None)
    c = k.GetPriorityClass(handle)
    return {"class": NAMES.get(c, hex(c)), "io": IO.get(io.value, io.value), "page": page.value}


def set_class(value, handle=None):
    ctypes.set_last_error(0)
    ok = k.SetPriorityClass(handle or k.GetCurrentProcess(), value)
    return {"returned": bool(ok), "error": ctypes.get_last_error()}


def set_io(value, handle=None):
    v = w.ULONG(value)
    return hex(n.NtSetInformationProcess(handle or k.GetCurrentProcess(), IO_PRIORITY, ctypes.byref(v), 4) & 0xFFFFFFFF)


def job(cls, flags=0x2000):
    h = k.CreateJobObjectW(None, None)
    return h, limit(h, cls, flags)


def limit(h, cls, flags=0x2000):
    info = Extended()
    info.basic.flags = flags | (0x20 if cls else 0)
    info.basic.cls = cls or 0
    ctypes.set_last_error(0)
    ok = k.SetInformationJobObject(h, 9, ctypes.byref(info), ctypes.sizeof(info))
    return {"returned": bool(ok), "error": ctypes.get_last_error()}


def child(code, flags=0, into=None):
    """A copy of this interpreter that runs one mode of this file and prints JSON."""
    p = subprocess.Popen([EXE, "-I", os.path.abspath(__file__), code], stdout=subprocess.PIPE, stdin=subprocess.PIPE,
                         creationflags=flags | NO_WINDOW, text=True, stderr=sys.stderr)
    if into:
        for h in into:
            if not k.AssignProcessToJobObject(h, int(p._handle)):
                raise ctypes.WinError(ctypes.get_last_error())
    p.stdin.write("go\n"); p.stdin.flush()
    text = p.communicate()[0]
    if not text:
        raise ValueError("%s wrote nothing and ended with %#x" % (code, p.returncode & 0xFFFFFFFF))
    return json.loads(text)


def mode(name):
    sys.stdin.readline()
    if name == "tell":
        return level()
    if name == "tell-with-grandchild":
        return {"self": level(), "grandchild": child("tell")}
    if name == "raise":
        out = {"at the start": level()}
        for label, c in (("AboveNormal", ABOVE), ("High", HIGH), ("Normal", NORMAL), ("Idle", IDLE), ("BelowNormal", BELOW)):
            out["SetPriorityClass(" + label + ")"] = {**set_class(c), "then": level()["class"]}
        out["a child asked for as AboveNormal"] = child("tell", ABOVE)
        out["a child asked for as Normal"] = child("tell", NORMAL)
        out["I/O priority set to Normal"] = {"status": set_io(2), "then": level()["io"]}
        return out
    if name == "background-mode":
        out = {"at the start": level(), "begin": set_class(0x00100000)}
        out["in it"] = level()
        out["end"] = set_class(0x00200000)
        out["after it"] = level()
        return out
    if name == "nested":
        out = {}
        for label, c in (("no class limit", None), ("AboveNormal", ABOVE), ("Idle", IDLE)):
            h, made = job(c, 0x3000 if c is None else 0x2000)
            try:
                told = child("raise", into=[h])
                out["a nested job with " + label] = {"set": made, "its member at the start": told["at the start"],
                                                     "SetPriorityClass(AboveNormal)": told["SetPriorityClass(AboveNormal)"]}
            except (ValueError, OSError) as why:
                out["a nested job with " + label] = {"set": made, "failed": str(why)}
        out["background mode"] = child("background-mode")
        return out


def main():
    if "--nested-only" in sys.argv:
        set_class(NORMAL); set_io(2)
        h3, _ = job(BELOW)
        print(json.dumps(child("nested", into=[h3]), indent=1))
        return
    out = {"windows": "%d.%d.%d" % sys.getwindowsversion()[:3], "python": sys.version.split()[0], "this process": level()}
    set_class(NORMAL); set_io(2)
    out["raised to Normal and Normal I/O by itself"] = level()
    out["from a Normal parent"] = child("tell-with-grandchild")
    set_class(BELOW); out["I/O priority set to Low"] = set_io(1)
    out["lowered by itself"] = level()
    out["from a lowered parent"] = child("tell-with-grandchild")
    out["from a lowered parent, asked for as Normal"] = child("tell", NORMAL)
    out["background mode of a lowered child"] = child("background-mode")

    # A shell hand-off: the program the shell starts, from a lowered and from a raised process.
    def handed(what):
        path = tempfile.mktemp(suffix=".json", dir=os.path.dirname(os.path.abspath(__file__)))
        ctypes.windll.ole32.CoInitializeEx(None, 2)
        answer = s.ShellExecuteW(None, "open", EXEW, '-I "%s" shell "%s"' % (os.path.abspath(__file__), path), None, 1)
        end = time.time() + 20
        while time.time() < end and not os.path.exists(path + ".done"):
            time.sleep(0.05)
        told = json.load(open(path)); os.remove(path); os.remove(path + ".done")
        told["the shell answered"] = answer
        told["the parent is this process"] = told.pop("parent") == os.getpid()
        out["the shell, " + what] = told

    handed("from a lowered process")
    set_class(NORMAL)
    handed("from a process with its class raised and its I/O priority Low")
    set_io(2)
    handed("from a process raised in both")

    # A job's limit on the class. This process is Normal, and so is what it starts.
    h, made = job(BELOW)
    out["the limit set on a job"] = made
    out["a Normal process put in that job"] = child("raise", into=[h])
    h2, _ = job(None)
    q = subprocess.Popen([EXE, "-I", os.path.abspath(__file__), "tell"], stdin=subprocess.PIPE, stdout=subprocess.PIPE, creationflags=NO_WINDOW, text=True)
    k.AssignProcessToJobObject(h2, int(q._handle))
    before = level(int(q._handle))
    set_limit = limit(h2, BELOW)
    after = level(int(q._handle))
    outside = {**set_class(ABOVE, int(q._handle)), "then": level(int(q._handle))["class"]}
    q.communicate("go\n")
    out["the limit set on a job that already has a member"] = {"before": before, "set": set_limit, "after": after, "SetPriorityClass(AboveNormal) from outside": outside}
    h3, _ = job(BELOW)
    try:
        out["inside that job"] = child("nested", into=[h3])
    except ValueError as why:
        out["inside that job"] = str(why)
    print(json.dumps(out, indent=1))


if len(sys.argv) > 2 and sys.argv[1] == "shell":
    k.GetCurrentProcessId.restype = w.DWORD
    told = level(); told["parent"] = os.getppid()
    json.dump(told, open(sys.argv[2], "w")); open(sys.argv[2] + ".done", "w").close()
elif len(sys.argv) > 1 and not sys.argv[1].startswith("--"):
    print(json.dumps(mode(sys.argv[1])))
else:
    main()
