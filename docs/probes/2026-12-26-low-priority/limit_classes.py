# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
"""Which priority classes Windows takes as a job's limit from a process without the privilege.

Makes one unnamed job per class, sets JOB_OBJECT_LIMIT_PRIORITY_CLASS beside
KILL_ON_JOB_CLOSE, reads the limits back and closes the job. Starts nothing.
"""
import ctypes as c, ctypes.wintypes as w
k=c.WinDLL('kernel32',use_last_error=True)
class B(c.Structure): _fields_=[('PerProcessUserTimeLimit',c.c_int64),('PerJobUserTimeLimit',c.c_int64),('LimitFlags',w.DWORD),('Min',c.c_size_t),('Max',c.c_size_t),('Active',w.DWORD),('Affinity',c.c_size_t),('PriorityClass',w.DWORD),('SchedulingClass',w.DWORD)]
class E(c.Structure): _fields_=[('b',B),('io',c.c_uint64*6),('a',c.c_size_t),('d',c.c_size_t),('e',c.c_size_t),('f',c.c_size_t)]
k.CreateJobObjectW.restype=w.HANDLE
k.SetInformationJobObject.argtypes=[w.HANDLE,c.c_int,c.c_void_p,w.DWORD]
k.QueryInformationJobObject.argtypes=[w.HANDLE,c.c_int,c.c_void_p,w.DWORD,c.c_void_p]
for v in (0,1,3,0x20,0x40,0x4000,0x8000,0x80,0x100,0x12345,0xFFFFFFFF):
    h=k.CreateJobObjectW(None,None); e=E(); e.b.LimitFlags=0x2020; e.b.PriorityClass=v
    c.set_last_error(0); ok=k.SetInformationJobObject(h,9,c.byref(e),c.sizeof(e)); err=c.get_last_error()
    q=E(); k.QueryInformationJobObject(h,9,c.byref(q),c.sizeof(q),None)
    print(hex(v),'set',bool(ok),'error',err if not ok else 0,'then flags',hex(q.b.LimitFlags),'class',hex(q.b.PriorityClass)); k.CloseHandle(w.HANDLE(h))
