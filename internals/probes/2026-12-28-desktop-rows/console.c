/* SPDX-FileCopyrightText: 2026 Jori Huisman */
/* SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr */
/* Row 114 in the slot: a console child with and without CREATE_NO_WINDOW, both output streams redirected, from a
   parent that called FreeConsole, on the ordinary desktop, two rounds of each. Every new visible top-level window is
   recorded whatever its class, with the program that owns it; titles are not. THIS PUTS A CONSOLE WINDOW ON THE SCREEN. */
#include <windows.h>
#include <stdio.h>
#include <wchar.h>
static HWND had[8192], made[64]; static int nHad, nMade, fresh; static FILE *out; static ULONGLONG t0;
static int known(HWND h) { for (int i = 0; i < nHad; i++) if (had[i] == h) return 1; return 0; }
static BOOL CALLBACK note(HWND h, LPARAM p) { if (IsWindowVisible(h) && nHad < 8192) had[nHad++] = h; return TRUE; }
static BOOL CALLBACK see(HWND h, LPARAM p) { if (!IsWindowVisible(h) || known(h)) return TRUE; if (nHad < 8192) had[nHad++] = h; fresh++;
  wchar_t c[128], img[1024] = L"?"; DWORD pid = 0, n = 1024; GetClassNameW(h, c, 128); GetWindowThreadProcessId(h, &pid);
  HANDLE q = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid); if (q) { QueryFullProcessImageNameW(q, 0, img, &n); CloseHandle(q); } wchar_t *s = wcsrchr(img, L'\\');
  if (!wcscmp(c, L"CASCADIA_HOSTING_WINDOW_CLASS") && nMade < 64) made[nMade++] = h;
  fprintf(out, "  %llu ms: new visible window, class %ls, of %ls\n", GetTickCount64() - t0, c, s ? s + 1 : img); return TRUE; }
int wmain(int argc, wchar_t **argv) {
  if (argc != 2) return 64; if (_wfopen_s(&out, argv[1], L"a")) return 65; setvbuf(out, NULL, _IONBF, 0); BOOL freed = FreeConsole(); fprintf(out, "FreeConsole=%d, GetConsoleWindow=%p\n", freed, (void *)GetConsoleWindow());
  for (int i = 0; i < 4; i++) {
    int flag = i & 1; SECURITY_ATTRIBUTES sa = {sizeof sa, NULL, TRUE}; HANDLE r1, w1, r2, w2; CreatePipe(&r1, &w1, &sa, 0); CreatePipe(&r2, &w2, &sa, 0); SetHandleInformation(r1, HANDLE_FLAG_INHERIT, 0); SetHandleInformation(r2, HANDLE_FLAG_INHERIT, 0);
    STARTUPINFOW si = {sizeof si}; si.dwFlags = STARTF_USESTDHANDLES; si.hStdOutput = w1; si.hStdError = w2; PROCESS_INFORMATION pi; wchar_t line[] = L"C:\\Windows\\System32\\cmd.exe /d /c ping -n 3 127.0.0.1 >nul";
    nHad = fresh = nMade = 0; EnumWindows(note, 0); t0 = GetTickCount64();
    if (!CreateProcessW(L"C:\\Windows\\System32\\cmd.exe", line, NULL, NULL, TRUE, flag ? CREATE_NO_WINDOW : 0, NULL, NULL, &si, &pi)) { fprintf(out, "CreateProcess %lu\n", GetLastError()); return 70; }
    CloseHandle(w1); CloseHandle(w2);
    while (WaitForSingleObject(pi.hProcess, 50) == WAIT_TIMEOUT) { EnumWindows(see, 0); if (GetTickCount64() - t0 > 6000) { TerminateProcess(pi.hProcess, 9); break; } }
    int left = 0; for (int k = 0; k < 30; k++) { left = 0; for (int m = 0; m < nMade; m++) left += IsWindow(made[m]) && IsWindowVisible(made[m]); if (!left) break; Sleep(100); }
    for (int m = 0; m < nMade; m++) if (IsWindow(made[m]) && IsWindowVisible(made[m])) PostMessageW(made[m], WM_CLOSE, 0, 0);
    fprintf(out, "round %d, CREATE_NO_WINDOW %s: new visible windows %d; terminal windows still there 3 s after the child, asked to close: %d\n", i / 2 + 1, flag ? "set" : "not set", fresh, left);
    CloseHandle(pi.hProcess); CloseHandle(pi.hThread); CloseHandle(r1); CloseHandle(r2); }
  fclose(out); return 0; }
