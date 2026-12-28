# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

# Before the box: is the rig's desktop really in a station of its own, with no screen? Starts nothing.
import ctypes as C
import desk as D


class FLAGS(C.Structure):
    _fields_ = [("inherit", D.W.BOOL), ("res", D.W.BOOL), ("flags", D.W.DWORD)]


def visible(h):
    f = FLAGS()
    D.check(D.GetUserObjectInformationW(h, 1, C.byref(f), C.sizeof(f), None))
    return bool(f.flags & 1)  # WSF_VISIBLE


d = D.Desk("BrowserAIRollback")
print("ours:", d.path, "has a screen:", visible(d.station), "thread on it:", d.thread_ok)
print("the process's own:", D.object_name(D.GetProcessWindowStation()), "has a screen:", visible(D.GetProcessWindowStation()))
print("windows on ours:", d.windows())
his = D.his_windows(set())
print("the screen's desktop:", his["desktop"], "windows:", his["all"], "taskbar found:", his["taskbar found"])
