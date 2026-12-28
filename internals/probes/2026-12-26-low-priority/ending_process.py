# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""What Windows says of a process that has been told to end and has not finished ending.

ending_process.py <an empty folder>

Starts a copy of its own interpreter, in a job, that holds one file open and shares it with nobody
and has a second one mapped into its memory with every handle to it closed, debugs it, and ends it. Windows tells the debugger that the process is ending and lets it go no
further until the debugger answers, so everything can be read at that point: the job's own list
and count, the exit code, the process's handle, and whether its files can be deleted. Then it is
let go and the same is read again. Two rounds: the process ended by itself through
TerminateProcess, and by the close of its job. Nothing else is touched.
"""
import ctypes, ctypes.wintypes as w, os, subprocess, sys, time

k = ctypes.WinDLL('kernel32', use_last_error=True)
k.CreateJobObjectW.restype = w.HANDLE; k.CreateJobObjectW.argtypes = (ctypes.c_void_p, w.LPCWSTR)
k.SetInformationJobObject.argtypes = (w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.DWORD)
k.QueryInformationJobObject.argtypes = (w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.DWORD, ctypes.c_void_p)
k.AssignProcessToJobObject.argtypes = (w.HANDLE, w.HANDLE); k.TerminateProcess.argtypes = (w.HANDLE, w.UINT)
k.IsProcessInJob.argtypes = (w.HANDLE, w.HANDLE, ctypes.POINTER(w.BOOL)); k.CloseHandle.argtypes = (w.HANDLE,)
k.WaitForSingleObject.argtypes = (w.HANDLE, w.DWORD); k.GetExitCodeProcess.argtypes = (w.HANDLE, ctypes.POINTER(w.DWORD))
k.ContinueDebugEvent.argtypes = (w.DWORD, w.DWORD, w.DWORD); k.WaitForDebugEvent.argtypes = (ctypes.c_void_p, w.DWORD)

class Basic(ctypes.Structure):
    _fields_ = [('a', ctypes.c_int64), ('b', ctypes.c_int64), ('LimitFlags', w.DWORD), ('mn', ctypes.c_size_t), ('mx', ctypes.c_size_t), ('ap', w.DWORD), ('af', ctypes.c_size_t), ('pc', w.DWORD), ('sc', w.DWORD)]
class Ext(ctypes.Structure):
    _fields_ = [('B', Basic), ('io', ctypes.c_uint64 * 6), ('m', ctypes.c_size_t * 4)]
class Pids(ctypes.Structure):
    _fields_ = [('assigned', w.DWORD), ('listed', w.DWORD), ('pid', ctypes.c_size_t * 64)]
class Count(ctypes.Structure):
    _fields_ = [('t', ctypes.c_int64 * 4), ('faults', w.DWORD), ('total', w.DWORD), ('active', w.DWORD), ('ended', w.DWORD)]
class Event(ctypes.Structure):
    _fields_ = [('code', w.DWORD), ('pid', w.DWORD), ('tid', w.DWORD), ('pad', w.DWORD), ('first', w.DWORD), ('rest', ctypes.c_byte * 200)]

def read(what, job, p, path):
    if job:
        ids, count, member = Pids(), Count(), w.BOOL()
        assert k.QueryInformationJobObject(job, 3, ctypes.byref(ids), ctypes.sizeof(ids), None), ctypes.get_last_error()
        assert k.QueryInformationJobObject(job, 1, ctypes.byref(count), ctypes.sizeof(count), None), ctypes.get_last_error()
        assert k.IsProcessInJob(int(p._handle), job, ctypes.byref(member)), ctypes.get_last_error()
        says = f"in the job's list: {p.pid in list(ids.pid[:ids.listed])}; the job's active count: {count.active}; IsProcessInJob: {bool(member.value)}"
    else: says = 'the job is closed'
    code = w.DWORD(); k.GetExitCodeProcess(int(p._handle), ctypes.byref(code))
    signalled = k.WaitForSingleObject(int(p._handle), 0) == 0
    def delete(name):
        try: os.remove(name); return 'deleted'
        except FileNotFoundError: return 'gone already'
        except OSError as x: return f'refused, error {x.winerror}'
    print(f"  {what}: {says}; exit code {code.value}; handle signalled: {signalled}; the open file: {delete(path)}; the mapped file: {delete(path + '.mapped')}", flush=True)

HOLD = "import ctypes,mmap,sys,time;k=ctypes.WinDLL('kernel32');k.CreateFileW.restype=ctypes.c_void_p;h=k.CreateFileW(sys.argv[1],0xC0000000,0,None,2,0,None);f=open(sys.argv[1]+'.mapped','w+b');f.write(b'x'*65536);f.flush();m=mmap.mmap(f.fileno(),65536);m[0];f.close();print(h,flush=True);time.sleep(600)"
folder = sys.argv[1]
for how in ('TerminateProcess', 'the close of its job'):
    print(how)
    path = os.path.join(folder, 'held.bin'); job = k.CreateJobObjectW(None, None); e = Ext(); e.B.LimitFlags = 0x2000
    assert k.SetInformationJobObject(job, 9, ctypes.byref(e), ctypes.sizeof(e))
    p = subprocess.Popen([sys._base_executable, '-I', '-c', HOLD, path], stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW)
    assert k.AssignProcessToJobObject(job, int(p._handle)), ctypes.get_last_error()
    p.stdout.readline(); assert k.DebugActiveProcess(p.pid), ctypes.get_last_error()
    ended = False; ev = Event()
    while k.WaitForDebugEvent(ctypes.byref(ev), 30000):
        if ev.code == 5: break
        k.ContinueDebugEvent(ev.pid, ev.tid, 0x00010002)
        if ev.code == 1 and not ended:
            read('running', job, p, path); ended = True
            if how == 'TerminateProcess': assert k.TerminateProcess(int(p._handle), 1)
            else: k.CloseHandle(job); job = None
    else: raise SystemExit('no end was seen')
    time.sleep(1); read('told to end, a second ago', job, p, path)
    k.ContinueDebugEvent(ev.pid, ev.tid, 0x00010002); k.WaitForSingleObject(int(p._handle), 30000)
    read('let go', job, p, path); job and k.CloseHandle(job); p.stdout.close(); p.wait()
