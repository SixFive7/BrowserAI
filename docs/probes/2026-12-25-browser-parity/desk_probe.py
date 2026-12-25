# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

"""The hidden desktop's harmless control: writes the name of the desktop this process is on, then
shows one 64x64 window for three seconds, off every monitor, without activating it. A census over
both desktops has to find it on the hidden one and nothing on the visible one."""

import ctypes
import ctypes.wintypes as w
import sys
import time

u32, k32 = ctypes.WinDLL("user32"), ctypes.WinDLL("kernel32")
u32.GetThreadDesktop.restype = w.HANDLE
u32.GetUserObjectInformationW.argtypes = [w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.DWORD, ctypes.POINTER(w.DWORD)]
u32.CreateWindowExW.restype = w.HWND
u32.CreateWindowExW.argtypes = [w.DWORD, w.LPCWSTR, w.LPCWSTR, w.DWORD] + [ctypes.c_int] * 4 + [ctypes.c_void_p] * 4
name, needed = ctypes.create_unicode_buffer(256), w.DWORD()
u32.GetUserObjectInformationW(u32.GetThreadDesktop(k32.GetCurrentThreadId()), 2, name, 512, ctypes.byref(needed))
# WS_EX_TOOLWINDOW and WS_EX_NOACTIVATE, WS_POPUP, then SW_SHOWNOACTIVATE.
hwnd = u32.CreateWindowExW(0x80 | 0x08000000, "STATIC", "parity desk probe", 0x80000000, -32000, -32000, 64, 64, None, None, None, None)
u32.ShowWindow(w.HWND(hwnd), 4)
print(f"desktop={name.value} window={bool(hwnd)}", flush=True)
time.sleep(3)
u32.DestroyWindow(w.HWND(hwnd))
sys.exit(0)
