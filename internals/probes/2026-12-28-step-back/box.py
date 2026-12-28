# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

# Harmless: one message box with the same flags Firefox's own error box has, MB_OK | MB_ICONERROR. It waits for the go,
# which the proof gives only after it has read back that this process's MessageBeep does nothing.
import ctypes
import os
import sys
import time
u = ctypes.windll.user32
end = time.monotonic() + 60
while not os.path.exists(sys.argv[1]) and time.monotonic() < end:
    time.sleep(0.05)
if os.path.exists(sys.argv[1]):
    u.MessageBoxW(None, "Harmless proof of the step-back rig", "Rollback rig", 0x10)
