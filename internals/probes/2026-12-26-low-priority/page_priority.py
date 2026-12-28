# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
"""Whether a child inherits its starter's memory (page) priority.

ProcessPagePriority is information class 39 of NtQueryInformationProcess and
NtSetInformationProcess. Prints this process's value, the value after setting it to 2,
and what a child started then has.
"""
import ctypes as c
import subprocess
import sys

NT = c.WinDLL("ntdll")
SELF = c.c_void_p(-1)
FLAGS = 0x08000000  # CREATE_NO_WINDOW


def page():
    value = c.c_ulong()
    status = NT.NtQueryInformationProcess(SELF, 39, c.byref(value), 4, None)
    return value.value if status == 0 else hex(status & 0xFFFFFFFF)


if sys.argv[1:] == ["tell"]:
    print(page())
else:
    print("starter before:", page())
    value = c.c_ulong(2)
    print("set to 2 answered:", hex(NT.NtSetInformationProcess(SELF, 39, c.byref(value), 4) & 0xFFFFFFFF))
    print("starter after:", page())
    child = subprocess.run([sys.executable, __file__, "tell"], capture_output=True, text=True, creationflags=FLAGS)
    print("child:", child.stdout.strip())
