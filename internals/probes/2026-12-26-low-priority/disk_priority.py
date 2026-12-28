# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
"""What Low disk (I/O) priority costs, and whether one that is set from outside holds.

Four parts, each a few seconds and none of them load:

  outside   a child's own first thread times small reads, its parent sets the child's
            disk priority to Low with NtSetInformationProcess, and the same thread times
            them again; then a process the child starts says what it inherited
  levels    the same small reads at Normal, Low and Very Low, in turns
  kinds     a file that is not in the cache read through, pages of a mapped one, and
            write-through writes, at Normal and at Low
  job       a member of a job whose undocumented class 48 names a disk priority asks for
            Normal, says what it has and times the reads

    uv run --no-project python -I disk_priority.py <an empty folder>
"""
import ctypes as c
import ctypes.wintypes as w
import mmap
import os
import random
import subprocess
import sys
import threading
import time

NORMAL, LOW, VERY_LOW = 2, 1, 0
NAMES = {NORMAL: "Normal", LOW: "Low", VERY_LOW: "VeryLow"}
SIZE = 64 << 20

k = c.WinDLL("kernel32", use_last_error=True)
n = c.WinDLL("ntdll")

for name in ("CreateFileW", "GetCurrentProcess", "CreateJobObjectW", "OpenThread"):
    getattr(k, name).restype = w.HANDLE

k.CreateFileW.argtypes = [w.LPCWSTR, w.DWORD, w.DWORD, c.c_void_p, w.DWORD, w.DWORD, w.HANDLE]
k.ReadFile.argtypes = [w.HANDLE, c.c_void_p, w.DWORD, c.c_void_p, c.c_void_p]
k.WriteFile.argtypes = [w.HANDLE, c.c_void_p, w.DWORD, c.c_void_p, c.c_void_p]
k.SetFilePointerEx.argtypes = [w.HANDLE, c.c_int64, c.c_void_p, w.DWORD]
k.CloseHandle.argtypes = [w.HANDLE]
k.OpenThread.argtypes = [w.DWORD, w.BOOL, w.DWORD]
k.SetPriorityClass.argtypes = [w.HANDLE, w.DWORD]
k.CreateJobObjectW.argtypes = [c.c_void_p, w.LPCWSTR]
k.AssignProcessToJobObject.argtypes = [w.HANDLE, w.HANDLE]
n.NtSetInformationProcess.argtypes = [w.HANDLE, c.c_int, c.c_void_p, w.ULONG]
n.NtQueryInformationProcess.argtypes = [w.HANDLE, c.c_int, c.c_void_p, w.ULONG, c.c_void_p]
n.NtQueryInformationThread.argtypes = [w.HANDLE, c.c_int, c.c_void_p, w.ULONG, c.c_void_p]
n.NtSetInformationJobObject.argtypes = [w.HANDLE, c.c_int, c.c_void_p, w.ULONG]


def set_disk(level, process=None):
    value = w.ULONG(level)
    status = n.NtSetInformationProcess(process or k.GetCurrentProcess(), 33, c.byref(value), 4)
    assert status == 0, hex(status & 0xFFFFFFFF)


def disk_of(process=None):
    value = w.ULONG(99)
    status = n.NtQueryInformationProcess(process or k.GetCurrentProcess(), 33, c.byref(value), 4, None)
    return NAMES.get(value.value, value.value) if status == 0 else hex(status & 0xFFFFFFFF)


def disk_of_thread(thread_id):
    thread = k.OpenThread(0x0040, False, thread_id)
    assert thread, c.get_last_error()
    value = w.ULONG(99)
    status = n.NtQueryInformationThread(thread, 22, c.byref(value), 4, None)
    k.CloseHandle(thread)
    return NAMES.get(value.value, value.value) if status == 0 else hex(status & 0xFFFFFFFF)


def opened(path, access, disposition, flags):
    handle = k.CreateFileW(path, access, 7, None, disposition, flags, None)
    assert handle not in (None, w.HANDLE(-1).value), c.get_last_error()
    return handle


class Reads:
    """Unbuffered reads of 4 KiB at places picked at random, each timed on its own."""

    def __init__(self, path):
        self.handle = opened(path, 0x80000000, 3, 0x20000000)
        self.pages = mmap.mmap(-1, 65536)
        self.address = c.addressof(c.c_char.from_buffer(self.pages))

    def block(self, count=100):
        got = w.DWORD()
        times = []
        for _ in range(count):
            k.SetFilePointerEx(self.handle, random.randrange(SIZE // 65536) * 65536, None, 0)
            start = time.perf_counter()
            assert k.ReadFile(self.handle, self.address, 4096, c.byref(got), None), c.get_last_error()
            times.append((time.perf_counter() - start) * 1000)
        return times


def words(times):
    ordered = sorted(times)
    at = lambda part: ordered[min(len(ordered) - 1, int(part * len(ordered)))]
    return (f"n={len(ordered)} median={at(.5):.3f} p90={at(.9):.3f} p99={at(.99):.3f} "
            f"max={ordered[-1]:.3f} mean={sum(ordered) / len(ordered):.3f} ms")


def interpreter():
    return getattr(sys, "_base_executable", None) or sys.executable


def started(*arguments):
    return subprocess.Popen([interpreter(), "-I", __file__, *arguments], stdin=subprocess.PIPE,
                            stdout=subprocess.PIPE, text=True, creationflags=0x08000000)


def child(path):
    """Does what each line asks, on the thread it was started with."""
    reads = Reads(path)
    asleep = threading.Thread(target=threading.Event().wait, daemon=True)
    asleep.start()
    print(threading.get_native_id(), asleep.native_id, flush=True)
    for line in sys.stdin:
        if line.strip() == "read":
            print(words(reads.block(200)), flush=True)
        elif line.strip() == "start":
            print(started("say").communicate()[0].strip(), flush=True)


def outside(path):
    process = started("child", path)
    threads = [int(part) for part in process.stdout.readline().split()]

    def asked(what):
        process.stdin.write(what + "\n")
        process.stdin.flush()
        return process.stdout.readline().strip()

    for turn, level in enumerate((None, LOW, NORMAL, LOW)):
        if level is not None:
            set_disk(level, int(process._handle))
        print("outside", "as started" if level is None else f"set to {NAMES[level]}",
              "| the process says", disk_of(int(process._handle)),
              "| its two threads say", *[disk_of_thread(thread) for thread in threads],
              "| the first thread's reads", asked("read"), flush=True)
        if turn == 1:
            print("outside | a process it starts now says", asked("start"), flush=True)
    process.communicate()


def levels(path):
    reads = Reads(path)
    taken = {NORMAL: [], LOW: [], VERY_LOW: []}
    order = [NORMAL, LOW, VERY_LOW]
    for _ in range(6):
        for level in order:
            time.sleep(0.1)
            set_disk(level)
            taken[level] += reads.block()
        order = order[1:] + order[:1]
    set_disk(NORMAL)
    for level, times in taken.items():
        print("levels", NAMES[level], words(times), flush=True)


def kinds(path, folder):
    def uncached():
        k.CloseHandle(opened(path, 0x80000000, 3, 0x20000000))

    def buffered():
        uncached()
        start = time.perf_counter()
        with open(path, "rb", buffering=0) as file:
            for _ in range(256):
                file.read(65536)
        return start

    def mapped():
        uncached()
        with open(path, "rb") as file, mmap.mmap(file.fileno(), 0, access=mmap.ACCESS_READ) as pages:
            start = time.perf_counter()
            for number in range(300):
                pages[((number * 7919) % 16384) * 4096]
            return start, time.perf_counter()

    def through():
        handle = opened(os.path.join(folder, "written.bin"), 0x40000000, 2, 0x80000000)
        data = c.create_string_buffer(b"x" * 4096, 4096)
        got = w.DWORD()
        start = time.perf_counter()
        for _ in range(50):
            assert k.WriteFile(handle, data, 4096, c.byref(got), None), c.get_last_error()
        end = time.perf_counter()
        k.CloseHandle(handle)
        return start, end

    for name, kind in (("16 MiB not in the cache", buffered), ("300 mapped pages not in memory", mapped),
                       ("50 write-through writes of 4 KiB", through)):
        for _ in range(2):
            for level in (NORMAL, LOW):
                set_disk(level)
                answer = kind()
                start, end = answer if isinstance(answer, tuple) else (answer, time.perf_counter())
                print("kinds", name, NAMES[level], f"{(end - start) * 1000:.1f} ms", flush=True)
    set_disk(NORMAL)


def member(path):
    sys.stdin.readline()
    set_disk(NORMAL)
    print("asks for Normal and says", disk_of(), "|", words(Reads(path).block(200)), flush=True)


def job(path):
    for limit in (None, LOW, None, LOW):
        handle = k.CreateJobObjectW(None, None)
        if limit is not None:
            value = (w.ULONG * 2)(1, limit)
            status = n.NtSetInformationJobObject(handle, 48, c.byref(value), 8)
            assert status == 0, hex(status & 0xFFFFFFFF)
        process = started("member", path)
        assert k.AssignProcessToJobObject(handle, int(process._handle)), c.get_last_error()
        print("job", "without a limit" if limit is None else f"with class 48 at {NAMES[limit]}",
              "| a member", process.communicate("go\n")[0].strip(), flush=True)


def busy():
    def times():
        idle, kernel, user = w.FILETIME(), w.FILETIME(), w.FILETIME()
        k.GetSystemTimes(c.byref(idle), c.byref(kernel), c.byref(user))
        whole = lambda part: (part.dwHighDateTime << 32) | part.dwLowDateTime
        return whole(idle), whole(kernel) + whole(user)

    before = times()
    time.sleep(2)
    after = times()
    return 100 * (1 - (after[0] - before[0]) / (after[1] - before[1]))


def main(folder):
    os.makedirs(folder, exist_ok=True)
    path = os.path.join(folder, "read.bin")
    if not os.path.exists(path):
        with open(path, "wb") as file:
            for _ in range(64):
                file.write(os.urandom(1 << 20))
            file.flush()
            os.fsync(file.fileno())
    k.SetPriorityClass(k.GetCurrentProcess(), 0x20)
    set_disk(NORMAL)
    print(f"processors {busy():.0f} % busy before, {os.cpu_count()} of them", flush=True)
    outside(path)
    levels(path)
    kinds(path, folder)
    job(path)
    print(f"processors {busy():.0f} % busy after", flush=True)


if __name__ == "__main__":
    match sys.argv[1:]:
        case ["child", path]:
            child(path)
        case ["say"]:
            print(disk_of())
        case ["member", path]:
            member(path)
        case [folder]:
            main(folder)
        case _:
            sys.exit(__doc__)
