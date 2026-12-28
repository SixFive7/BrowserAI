# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

# Keeps a box of the browsers this rig starts silent: in the memory of that one process, MessageBeep returns at once.
# Nothing of the computer's sound settings is read or changed, and only processes in the rig's own job are touched.
import ctypes as C
import ctypes.wintypes as W

import desk as D

GetModuleHandleW = D.sig(D.k32, "GetModuleHandleW", C.c_void_p, W.LPCWSTR)
GetProcAddress = D.sig(D.k32, "GetProcAddress", C.c_void_p, C.c_void_p, C.c_char_p)
OpenProcess = D.sig(D.k32, "OpenProcess", D.H, W.DWORD, W.BOOL, W.DWORD)
ReadProcessMemory = D.sig(D.k32, "ReadProcessMemory", W.BOOL, D.H, C.c_void_p, C.c_void_p, C.c_size_t, C.c_void_p)
WriteProcessMemory = D.sig(D.k32, "WriteProcessMemory", W.BOOL, D.H, C.c_void_p, C.c_void_p, C.c_size_t, C.c_void_p)
NtQueryInformationProcess = C.WinDLL("ntdll").NtQueryInformationProcess
NtQueryInformationProcess.argtypes = [D.H, C.c_int, C.c_void_p, W.ULONG, C.c_void_p]
RET1 = bytes([0xB8, 1, 0, 0, 0, 0xC3])  # mov eax, 1; ret
C.WinDLL("user32")
C.WinDLL("win32u")
WHERE = {n: GetProcAddress(GetModuleHandleW(m), n.encode()) for m, n in (("user32.dll", "MessageBeep"), ("win32u.dll", "NtUserMessageBeep"))}
ORIGINAL = {n: C.string_at(a, 6) for n, a in WHERE.items() if a}


def command_line(h):
    b = C.create_string_buffer(65536)
    if NtQueryInformationProcess(h, 60, b, 65536, None) != 0:
        return None
    n = int.from_bytes(b.raw[0:2], "little")
    p = int.from_bytes(b.raw[8:16], "little") - C.addressof(b)
    return b.raw[p:p + n].decode("utf-16le", "replace")


def hush(pid):
    """'done', 'child' for a renderer and its kind, or 'later' while the libraries are not in the process yet."""
    h = OpenProcess(0x0400 | 0x0008 | 0x0010 | 0x0020, False, pid)
    if not h:
        return "gone"
    try:
        line = command_line(h)
        if line is None:
            return "later"
        if "--type=" in line or "-contentproc" in line:
            return "child"
        for n, a in WHERE.items():
            b = C.create_string_buffer(6)
            if not a or not ReadProcessMemory(h, a, b, 6, None):
                return "later"
            if b.raw == RET1:
                continue
            if b.raw != ORIGINAL[n]:
                return "other code there"
            if not WriteProcessMemory(h, a, RET1, 6, None) or not ReadProcessMemory(h, a, b, 6, None) or b.raw != RET1:
                return "refused"
        return "done"
    finally:
        D.CloseHandle(h)
