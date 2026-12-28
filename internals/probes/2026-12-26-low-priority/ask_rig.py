# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""Times the ask for the headed user agent, as BrowserAI makes it, at Normal and at low priority.

ask_rig.py <a copy of a provisioned chrome-win64 folder> <an empty folder> <seconds> [label]

Each round asks four times: at Normal in both priorities and at Below Normal with Low disk
priority, with the browser's files in memory and with them put out of it first. The browser is
started suspended, given its level, and let go, in a job that ends with this process. The folder
must be a copy: it is opened for writing, which is what puts a program's pages out of memory.
"""
import ctypes, ctypes.wintypes as w, os, shutil, subprocess, sys, tempfile, time

k = ctypes.WinDLL('kernel32', use_last_error=True); nt = ctypes.WinDLL('ntdll')
k.CreateFileW.restype = w.HANDLE; k.CreateFileW.argtypes = (w.LPCWSTR, w.DWORD, w.DWORD, ctypes.c_void_p, w.DWORD, w.DWORD, w.HANDLE)
k.CloseHandle.argtypes = (w.HANDLE,); k.GetCurrentProcess.restype = w.HANDLE; k.SetPriorityClass.argtypes = (w.HANDLE, w.DWORD)
k.CreateJobObjectW.restype = w.HANDLE; k.CreateJobObjectW.argtypes = (ctypes.c_void_p, w.LPCWSTR)
k.SetInformationJobObject.argtypes = (w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.DWORD); k.AssignProcessToJobObject.argtypes = (w.HANDLE, w.HANDLE)
nt.NtSetInformationProcess.argtypes = (w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.ULONG); nt.NtResumeProcess.argtypes = (w.HANDLE,)

class Basic(ctypes.Structure):
    _fields_ = [('a', ctypes.c_int64), ('b', ctypes.c_int64), ('LimitFlags', w.DWORD), ('mn', ctypes.c_size_t), ('mx', ctypes.c_size_t), ('ap', w.DWORD), ('af', ctypes.c_size_t), ('PriorityClass', w.DWORD), ('sc', w.DWORD)]
class Ext(ctypes.Structure):
    _fields_ = [('B', Basic), ('io', ctypes.c_uint64 * 6), ('m', ctypes.c_size_t * 4)]
def job(flags, priority):
    j = k.CreateJobObjectW(None, None); e = Ext(); e.B.LimitFlags = flags; e.B.PriorityClass = priority
    assert k.SetInformationJobObject(j, 9, ctypes.byref(e), ctypes.sizeof(e)), ctypes.get_last_error()
    return j
def disk(handle, level):
    v = ctypes.c_int(level); return nt.NtSetInformationProcess(handle, 33, ctypes.byref(v), 4)

me = k.GetCurrentProcess(); outer = job(0x2000, 0); assert k.AssignProcessToJobObject(outer, me); k.SetPriorityClass(me, 0x20); disk(me, 2)
chrome, work, seconds = sys.argv[1], sys.argv[2], float(sys.argv[3]); label = sys.argv[4] if len(sys.argv) > 4 else ''
PAGE = "data:text/html,<title>ua</title><script>document.write(navigator.userAgent)</script>"

def evict():
    refused = 0
    for folder, _, files in os.walk(chrome):
        for name in files:
            h = k.CreateFileW(os.path.join(folder, name), 0xC0000000, 0, None, 3, 0x20000000, None)
            if h == ctypes.c_void_p(-1).value: refused += 1
            else: k.CloseHandle(h)
    return refused

def ask(low, cold):
    refused = evict() if cold else 0
    profile = tempfile.mkdtemp(dir=work); j = job(0x2020 if low else 0x2000, 0x4000 if low else 0)
    env = dict(os.environ, TEMP=profile, TMP=profile); start = time.perf_counter()
    p = subprocess.Popen([os.path.join(chrome, 'chrome.exe'), '--headless', '--no-first-run', '--no-default-browser-check', '--disable-background-networking', '--disable-component-update', '--disable-sync', '--disable-extensions', '--user-data-dir=' + profile, '--dump-dom', PAGE],
                         cwd=profile, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, creationflags=0x4 | subprocess.CREATE_NO_WINDOW | (0x4000 if low else 0x20))
    h = int(p._handle); assert k.AssignProcessToJobObject(j, h); disk(h, 1 if low else 2); nt.NtResumeProcess(h)
    try: out, _ = p.communicate(timeout=240); took = time.perf_counter() - start; good = b'HeadlessChrome/' in out
    except subprocess.TimeoutExpired: took, good = None, False
    k.CloseHandle(j); p.wait(30); time.sleep(0.5); shutil.rmtree(profile, ignore_errors=True)
    print(label, 'low' if low else 'normal', 'cold' if cold else 'warm', 'none' if took is None else round(took, 2), 'answered' if good else 'NO ANSWER', f'{refused} files kept in memory' if refused else '', flush=True)

begin = time.monotonic(); n = 0
ask(False, False)
while time.monotonic() - begin < seconds:
    order = [(False, False), (True, False), (False, True), (True, True)]
    for low, cold in order[n % 4:] + order[:n % 4]:
        if time.monotonic() - begin < seconds: ask(low, cold)
    n += 1
