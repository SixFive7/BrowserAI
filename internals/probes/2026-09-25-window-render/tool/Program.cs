// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

// Scratch tool for the Q303 rendering pass. Not part of the repository.
// Renders a Windows-subsystem child on a private desktop that is never switched
// to, captures its windows with PrintWindow, and closes it through its own path.

using System.ComponentModel;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace Render;

internal static class Program
{
    private static TextWriter _log = Console.Out;

    private static int Main(string[] args)
    {
        // Per-monitor V2 before anything else, so window rectangles and bitmaps
        // are physical pixels and never virtualised.
        _ = N.SetProcessDpiAwarenessContext(new IntPtr(-4));

        // Inherited by every child: no Windows Error Reporting dialog, anywhere.
        _ = N.SetErrorMode(N.SEM_FAILCRITICALERRORS | N.SEM_NOGPFAULTERRORBOX);

        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: Render monitors | desktops | run <options> -- <steps>");
            return 2;
        }

        try
        {
            return args[0] switch
            {
                "monitors" => Monitors(),
                "desktops" => Desktops(),
                "run" => Run(args.Skip(1).ToArray()),
                _ => throw new ArgumentException($"unknown command {args[0]}"),
            };
        }
        catch (Exception e)
        {
            _log.WriteLine($"FATAL {e}");
            return 1;
        }
    }

    private static int Monitors()
    {
        var found = new List<string>();
        N.MonitorEnumProc cb = (h, _, _, _) =>
        {
            var info = new N.MONITORINFOEXW { cbSize = Marshal.SizeOf<N.MONITORINFOEXW>() };
            _ = N.GetMonitorInfoW(h, ref info);
            _ = N.GetDpiForMonitor(h, 0, out var dx, out var dy);
            found.Add($"monitor {info.szDevice} primary={(info.dwFlags & 1) == 1} rect={info.rcMonitor} work={info.rcWork} effectiveDpi={dx}x{dy} scale={dx * 100 / 96}%");
            return true;
        };
        _ = N.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
        GC.KeepAlive(cb);
        foreach (var line in found)
        {
            Console.WriteLine(line);
        }

        Console.WriteLine($"system dpi {N.GetDpiForSystem()}");
        Console.WriteLine($"window station {StationName()}");
        return 0;
    }

    private static int Desktops()
    {
        foreach (var name in DesktopNames())
        {
            Console.WriteLine(name);
        }

        return 0;
    }

    private static List<string> DesktopNames()
    {
        var names = new List<string>();
        N.EnumDesktopProc cb = (name, _) =>
        {
            names.Add(name);
            return true;
        };
        _ = N.EnumDesktopsW(N.GetProcessWindowStation(), cb, IntPtr.Zero);
        GC.KeepAlive(cb);
        return names;
    }

    private static string StationName()
    {
        var buffer = new char[256];
        return N.GetUserObjectInformationW(N.GetProcessWindowStation(), 2, buffer, (uint)(buffer.Length * 2), out _)
            ? new string(buffer).TrimEnd('\0')
            : throw new Win32Exception(Marshal.GetLastWin32Error(), "GetUserObjectInformationW");
    }

    private sealed class Options
    {
        public string Label = "render";
        public string Exe = string.Empty;
        public List<string> Args = [];
        public string? Cwd;
        public Dictionary<string, string?> Env = new(StringComparer.OrdinalIgnoreCase);
        public string? LogFile;
        public bool NoActivateFlag = true;
        public bool HangListener;
        public List<string> Steps = [];
    }

    private static Options Parse(string[] args)
    {
        var o = new Options();
        var i = 0;
        for (; i < args.Length; i++)
        {
            var a = args[i];
            if (a == "--")
            {
                i++;
                break;
            }

            switch (a)
            {
                case "--label": o.Label = args[++i]; break;
                case "--exe": o.Exe = args[++i]; break;
                case "--arg": o.Args.Add(args[++i]); break;
                case "--cwd": o.Cwd = args[++i]; break;
                case "--env":
                    {
                        var kv = args[++i];
                        var eq = kv.IndexOf('=');
                        o.Env[kv[..eq]] = kv[(eq + 1)..];
                        break;
                    }

                case "--unset": o.Env[args[++i]] = null; break;
                case "--log": o.LogFile = args[++i]; break;
                case "--show-default": o.NoActivateFlag = false; break;
                case "--hang-listener": o.HangListener = true; break;
                default: throw new ArgumentException($"unknown option {a}");
            }
        }

        for (; i < args.Length; i++)
        {
            o.Steps.Add(args[i]);
        }

        return o;
    }

    private static int Run(string[] args)
    {
        var o = Parse(args);
        StreamWriter? file = null;
        if (o.LogFile is { } lf)
        {
            file = new StreamWriter(lf, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            _log = new Tee(Console.Out, file);
        }

        System.Net.Sockets.TcpListener? listener = null;
        var held = new List<System.Net.Sockets.TcpClient>();
        if (o.HangListener)
        {
            // Loopback only: accepts a connection and never answers it, so an
            // update check against it stays in flight.
            listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            foreach (var key in o.Env.Keys.ToList())
            {
                if (o.Env[key] is { } v && v.Contains("{PORT}", StringComparison.Ordinal))
                {
                    o.Env[key] = v.Replace("{PORT}", port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
                }
            }

            var accepting = new Thread(() =>
            {
                try
                {
                    while (true)
                    {
                        var client = listener.AcceptTcpClient();
                        lock (held)
                        {
                            held.Add(client);
                        }

                        _log.WriteLine($"[{Now()}] hang listener accepted a connection and will not answer it");
                    }
                }
                catch (Exception)
                {
                }
            })
            { IsBackground = true };
            accepting.Start();
            _log.WriteLine($"[{Now()}] hang listener on 127.0.0.1:{port}");
        }

        var station = StationName();
        var full = $"BrowserAI-render-{o.Label}-{Guid.NewGuid():N}";
        var name = full[..Math.Min(90, full.Length)];
        _log.WriteLine($"[{Now()}] station={station} desktop={name}");

        // The rights the suite's PrivateDesktop uses and nothing else:
        // DESKTOP_SWITCHDESKTOP is deliberately absent, so this handle cannot
        // put the desktop on the screen.
        const uint access = 0x0001 | 0x0002 | 0x0004 | 0x0008 | 0x0040 | 0x0080 | 0x00020000;
        var desk = N.CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, access, IntPtr.Zero);
        if (desk == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateDesktopW");
        }

        var job = N.CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObjectW");
        }

        var limits = new N.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        limits.BasicLimitInformation.LimitFlags = 0x2000 /* KILL_ON_JOB_CLOSE */ | 0x0400 /* DIE_ON_UNHANDLED_EXCEPTION */;
        if (!N.SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<N.JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetInformationJobObject");
        }

        var pi = default(N.PROCESS_INFORMATION);
        var exitCode = -1;
        var dialog = IntPtr.Zero;
        var closed = false;

        try
        {
            pi = Launch(o, $"{station}\\{name}", job);
            _log.WriteLine($"[{Now()}] launched pid={pi.dwProcessId} exe={o.Exe} args=[{string.Join(" ", o.Args)}] cwd={o.Cwd}");

            foreach (var step in o.Steps)
            {
                var colon = step.IndexOf(':');
                var verb = colon < 0 ? step : step[..colon];
                var value = colon < 0 ? string.Empty : step[(colon + 1)..];

                switch (verb)
                {
                    case "wait":
                        dialog = WaitForDialog(desk, pi.dwProcessId, TimeSpan.FromSeconds(value.Length > 0 ? int.Parse(value) : 90));
                        _log.WriteLine($"[{Now()}] dialog=0x{dialog.ToInt64():X} title='{TitleOf(dialog)}'");
                        break;

                    case "sleep":
                        Thread.Sleep(int.Parse(value));
                        break;

                    case "shot":
                        Shot(desk, dialog, value);
                        break;

                    case "click":
                        {
                            var id = int.Parse(value);
                            var posted = OnDesktop(desk, () => N.PostMessageW(dialog, 0x0400 + 102 /* TDM_CLICK_BUTTON */, new IntPtr(id), IntPtr.Zero));
                            _log.WriteLine($"[{Now()}] click id={id} posted={posted}");
                            break;
                        }

                    case "waitrect":
                        WaitForRectChange(dialog, int.Parse(value));
                        break;

                    case "modal":
                        Modal(desk, pi.dwProcessId, dialog, value);
                        break;

                    case "children":
                        Children(desk, dialog);
                        break;

                    case "dpi":
                        LogDpi(desk, dialog);
                        break;

                    case "move":
                        {
                            var xy = value.Split(',');
                            var x = int.Parse(xy[0]);
                            var y = int.Parse(xy[1]);
                            var moved = OnDesktop(desk, () => N.SetWindowPos(dialog, IntPtr.Zero, x, y, 0, 0, 0x0001 /* NOSIZE */ | 0x0004 /* NOZORDER */ | 0x0010 /* NOACTIVATE */));
                            _log.WriteLine($"[{Now()}] move to {x},{y} ok={moved}");
                            break;
                        }

                    case "close":
                        {
                            var posted = OnDesktop(desk, () => N.PostMessageW(dialog, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero));
                            _log.WriteLine($"[{Now()}] WM_CLOSE posted={posted}");
                            closed = true;
                            var wait = N.WaitForSingleObject(pi.hProcess, (uint)(value.Length > 0 ? int.Parse(value) : 30000));
                            _log.WriteLine($"[{Now()}] after close wait={(wait == 0 ? "exited" : "STILL RUNNING")}");
                            break;
                        }

                    case "waitexit":
                        {
                            var wait = N.WaitForSingleObject(pi.hProcess, (uint)(value.Length > 0 ? int.Parse(value) : 60000));
                            _log.WriteLine($"[{Now()}] waitexit={(wait == 0 ? "exited" : "STILL RUNNING")}");
                            closed = true;
                            break;
                        }

                    default:
                        throw new ArgumentException($"unknown step {step}");
                }
            }
        }
        finally
        {
            if (pi.hProcess != IntPtr.Zero)
            {
                if (!closed && dialog != IntPtr.Zero)
                {
                    var posted = OnDesktop(desk, () => N.PostMessageW(dialog, 0x0010, IntPtr.Zero, IntPtr.Zero));
                    _log.WriteLine($"[{Now()}] cleanup WM_CLOSE posted={posted}");
                    _ = N.WaitForSingleObject(pi.hProcess, 20000);
                }

                if (N.WaitForSingleObject(pi.hProcess, 0) != 0)
                {
                    _log.WriteLine($"[{Now()}] process {pi.dwProcessId} still running; terminating the job this tool created");
                    _ = N.TerminateJobObject(job, 0xDEAD);
                    _ = N.WaitForSingleObject(pi.hProcess, 20000);
                }

                _ = N.GetExitCodeProcess(pi.hProcess, out var code);
                exitCode = (int)code;
                _log.WriteLine($"[{Now()}] exit code {exitCode} (0x{code:X})");
            }

            var accounting = new N.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION();
            if (N.QueryInformationJobObject(job, 1, ref accounting, (uint)Marshal.SizeOf<N.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(), out _))
            {
                _log.WriteLine($"[{Now()}] job: total processes {accounting.TotalProcesses}, still active {accounting.ActiveProcesses}");
            }

            if (pi.hThread != IntPtr.Zero)
            {
                _ = N.CloseHandle(pi.hThread);
            }

            if (pi.hProcess != IntPtr.Zero)
            {
                _ = N.CloseHandle(pi.hProcess);
            }

            // KILL_ON_JOB_CLOSE: anything still in the job goes with the handle.
            _ = N.CloseHandle(job);
            _ = N.CloseDesktop(desk);

            Thread.Sleep(500);
            var reopened = N.OpenDesktopW(name, 0, false, 0x0001);
            if (reopened == IntPtr.Zero)
            {
                _log.WriteLine($"[{Now()}] desktop {name} is gone (OpenDesktopW error {Marshal.GetLastWin32Error()})");
            }
            else
            {
                _log.WriteLine($"[{Now()}] WARNING desktop {name} still exists");
                _ = N.CloseDesktop(reopened);
            }

            if (listener is not null)
            {
                listener.Stop();
                lock (held)
                {
                    foreach (var c in held)
                    {
                        c.Dispose();
                    }
                }

                _log.WriteLine($"[{Now()}] hang listener stopped");
            }

            var leftovers = DesktopNames().Where(n => n.StartsWith("BrowserAI-render-", StringComparison.Ordinal)).ToList();
            _log.WriteLine($"[{Now()}] render desktops remaining in {station}: {leftovers.Count}{(leftovers.Count > 0 ? " " + string.Join(",", leftovers) : string.Empty)}");
            file?.Dispose();
        }

        return exitCode;
    }

    private static N.PROCESS_INFORMATION Launch(Options o, string desktop, IntPtr job)
    {
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            env[(string)e.Key] = (string?)e.Value ?? string.Empty;
        }

        foreach (var (k, v) in o.Env)
        {
            if (v is null)
            {
                _ = env.Remove(k);
            }
            else
            {
                env[k] = v;
            }
        }

        var block = new StringBuilder();
        foreach (var (k, v) in env)
        {
            if (k.Length == 0 || k.StartsWith('='))
            {
                continue;
            }

            _ = block.Append(k).Append('=').Append(v).Append('\0');
        }

        _ = block.Append('\0');

        var commandLine = new StringBuilder(Quote(o.Exe));
        foreach (var a in o.Args)
        {
            _ = commandLine.Append(' ').Append(Quote(a));
        }

        var desktopName = Marshal.StringToHGlobalUni(desktop);
        var envBlock = Marshal.StringToHGlobalUni(block.ToString());

        try
        {
            var si = new N.STARTUPINFOW
            {
                cb = Marshal.SizeOf<N.STARTUPINFOW>(),
                lpDesktop = desktopName,
            };

            if (o.NoActivateFlag)
            {
                si.dwFlags = 0x00000001; // STARTF_USESHOWWINDOW
                si.wShowWindow = 4;      // SW_SHOWNOACTIVATE, as the suite's JobLauncher
            }

            const uint flags = 0x00000004 /* CREATE_SUSPENDED */ | 0x00000400 /* CREATE_UNICODE_ENVIRONMENT */ | 0x08000000 /* CREATE_NO_WINDOW */;

            if (!N.CreateProcessW(o.Exe, commandLine, IntPtr.Zero, IntPtr.Zero, false, flags, envBlock, o.Cwd, ref si, out var pi))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"CreateProcessW {o.Exe}");
            }

            if (!N.AssignProcessToJobObject(job, pi.hProcess))
            {
                var err = Marshal.GetLastWin32Error();
                _ = N.TerminateProcess(pi.hProcess, 1);
                throw new Win32Exception(err, "AssignProcessToJobObject");
            }

            _ = N.ResumeThread(pi.hThread);
            return pi;
        }
        finally
        {
            Marshal.FreeHGlobal(desktopName);
            Marshal.FreeHGlobal(envBlock);
        }
    }

    private static string Quote(string s)
    {
        if (s.Length > 0 && s.IndexOfAny([' ', '\t', '"']) < 0)
        {
            return s;
        }

        var sb = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in s)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            if (c == '"')
            {
                _ = sb.Append('\\', (backslashes * 2) + 1).Append('"');
            }
            else
            {
                _ = sb.Append('\\', backslashes).Append(c);
            }

            backslashes = 0;
        }

        _ = sb.Append('\\', backslashes * 2).Append('"');
        return sb.ToString();
    }

    private static IntPtr WaitForDialog(IntPtr desk, int pid, TimeSpan limit)
    {
        var deadline = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < deadline)
        {
            foreach (var w in TopWindows(desk))
            {
                if (PidOf(w) == pid && N.IsWindowVisible(w) && ClassOf(w) == "#32770" && N.GetWindow(w, 4) == IntPtr.Zero)
                {
                    return w;
                }
            }

            Thread.Sleep(100);
        }

        throw new TimeoutException($"no dialog from pid {pid} within {limit}");
    }

    private static void WaitForRectChange(IntPtr dialog, int ms)
    {
        _ = N.GetWindowRect(dialog, out var before);
        var deadline = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < deadline)
        {
            _ = N.GetWindowRect(dialog, out var now);
            if (!now.Equals(before))
            {
                _log.WriteLine($"[{Now()}] rect changed {before} -> {now}");
                return;
            }

            Thread.Sleep(50);
        }

        _log.WriteLine($"[{Now()}] rect unchanged after {ms} ms ({before})");
    }

    private static void Modal(IntPtr desk, int pid, IntPtr owner, string png)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        var modal = IntPtr.Zero;
        while (DateTime.UtcNow < deadline && modal == IntPtr.Zero)
        {
            foreach (var w in TopWindows(desk))
            {
                if (w != owner && PidOf(w) == pid && N.IsWindowVisible(w) && ClassOf(w) == "#32770")
                {
                    modal = w;
                    break;
                }
            }

            if (modal == IntPtr.Zero)
            {
                Thread.Sleep(100);
            }
        }

        if (modal == IntPtr.Zero)
        {
            _log.WriteLine($"[{Now()}] no modal window appeared");
            return;
        }

        _log.WriteLine($"[{Now()}] modal=0x{modal.ToInt64():X} title='{TitleOf(modal)}' owner=0x{N.GetWindow(modal, 4).ToInt64():X}");
        Thread.Sleep(2500);
        Shot(desk, modal, png);
        Children(desk, modal);

        // Cancel, never OK: IDCANCEL through the dialog's own command path.
        var posted = OnDesktop(desk, () => N.PostMessageW(modal, 0x0111 /* WM_COMMAND */, new IntPtr(2) /* IDCANCEL */, IntPtr.Zero));
        _log.WriteLine($"[{Now()}] IDCANCEL posted to modal={posted}");

        var gone = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < gone && N.IsWindow(modal))
        {
            Thread.Sleep(100);
        }

        _log.WriteLine($"[{Now()}] modal {(N.IsWindow(modal) ? "STILL OPEN" : "closed")}");
    }

    private static void Shot(IntPtr desk, IntPtr window, string png)
    {
        var result = OnDesktop(desk, () => Capture(window, png));
        _log.WriteLine($"[{Now()}] shot {png}: {result}");
    }

    private static string Capture(IntPtr window, string png)
    {
        _ = N.GetWindowRect(window, out var wr);
        var frame = wr;
        var hr = N.DwmGetWindowAttribute(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var fr, Marshal.SizeOf<N.RECT>());
        if (hr == 0)
        {
            frame = fr;
        }

        var w = wr.Right - wr.Left;
        var h = wr.Bottom - wr.Top;
        var dpi = N.GetDpiForWindow(window);

        foreach (var flags in new uint[] { 2 /* PW_RENDERFULLCONTENT */, 0 })
        {
            var pixels = Print(window, w, h, flags, out var ok);
            if (!ok)
            {
                _log.WriteLine($"  PrintWindow flags={flags} returned FALSE (error {Marshal.GetLastWin32Error()})");
                continue;
            }

            if (IsBlank(pixels))
            {
                _log.WriteLine($"  PrintWindow flags={flags} produced a blank bitmap");
                continue;
            }

            var x0 = Math.Max(0, frame.Left - wr.Left);
            var y0 = Math.Max(0, frame.Top - wr.Top);
            var cw = Math.Min(w - x0, frame.Right - frame.Left);
            var ch = Math.Min(h - y0, frame.Bottom - frame.Top);

            var rgb = new byte[cw * ch * 3];
            for (var y = 0; y < ch; y++)
            {
                for (var x = 0; x < cw; x++)
                {
                    var s = (((y + y0) * w) + x + x0) * 4;
                    var d = ((y * cw) + x) * 3;
                    rgb[d] = pixels[s + 2];
                    rgb[d + 1] = pixels[s + 1];
                    rgb[d + 2] = pixels[s];
                }
            }

            Png.Write(png, cw, ch, rgb);
            return $"flags={flags} window={w}x{h} frame={cw}x{ch} dpi={dpi}";
        }

        return "FAILED: every PrintWindow variant was blank or refused";
    }

    private static byte[] Print(IntPtr window, int w, int h, uint flags, out bool ok)
    {
        var mem = N.CreateCompatibleDC(IntPtr.Zero);
        var bi = new N.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<N.BITMAPINFOHEADER>(),
            biWidth = w,
            biHeight = -h,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0,
        };

        var bmp = N.CreateDIBSection(mem, ref bi, 0, out var bits, IntPtr.Zero, 0);
        var old = N.SelectObject(mem, bmp);
        ok = N.PrintWindow(window, mem, flags);
        _ = N.GdiFlush();
        var buffer = new byte[w * h * 4];
        Marshal.Copy(bits, buffer, 0, buffer.Length);
        _ = N.SelectObject(mem, old);
        _ = N.DeleteObject(bmp);
        _ = N.DeleteDC(mem);
        return buffer;
    }

    private static bool IsBlank(byte[] pixels)
    {
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0)
            {
                return false;
            }
        }

        return true;
    }

    private static void Children(IntPtr desk, IntPtr parent)
    {
        var lines = OnDesktop(desk, () =>
        {
            var found = new List<string>();
            N.EnumWindowsProc cb = (h, unused) =>
            {
                var style = N.GetWindowLongPtrW(h, -16).ToInt64();
                _ = N.GetWindowRect(h, out var r);
                var sb = new StringBuilder(4096);
                _ = N.SendMessageTimeoutW(h, 0x000D /* WM_GETTEXT */, new IntPtr(sb.Capacity), sb, 0x0002, 2000, out _);
                found.Add($"  child 0x{h.ToInt64():X} class={ClassOf(h)} visible={N.IsWindowVisible(h)} style=0x{style:X8} rect={r} text='{sb.ToString().Replace("\n", "\\n").Replace("\r", "\\r")}'");
                return true;
            };
            _ = N.EnumChildWindows(parent, cb, IntPtr.Zero);
            GC.KeepAlive(cb);
            return found;
        });

        foreach (var line in lines)
        {
            _log.WriteLine(line);
        }
    }

    private static void LogDpi(IntPtr desk, IntPtr window)
    {
        var text = OnDesktop(desk, () =>
        {
            var dpi = N.GetDpiForWindow(window);
            var mon = N.MonitorFromWindow(window, 2);
            _ = N.GetDpiForMonitor(mon, 0, out var mx, out _);
            _ = N.GetWindowRect(window, out var r);
            return $"window dpi={dpi} monitor dpi={mx} rect={r}";
        });
        _log.WriteLine($"[{Now()}] {text}");
    }

    private static T OnDesktop<T>(IntPtr desk, Func<T> work)
    {
        T result = default!;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (!N.SetThreadDesktop(desk))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "SetThreadDesktop");
                }

                result = work();
            }
            catch (Exception e)
            {
                failure = e;
            }
        })
        {
            IsBackground = true,
            Name = "render desktop-bound",
        };
        thread.Start();
        thread.Join();
        return failure is null ? result : throw new InvalidOperationException("desktop-bound work failed", failure);
    }

    private static List<IntPtr> TopWindows(IntPtr desk)
    {
        var list = new List<IntPtr>();
        N.EnumWindowsProc cb = (h, unused) =>
        {
            list.Add(h);
            return true;
        };
        _ = N.EnumDesktopWindows(desk, cb, IntPtr.Zero);
        GC.KeepAlive(cb);
        return list;
    }

    private static int PidOf(IntPtr w)
    {
        _ = N.GetWindowThreadProcessId(w, out var pid);
        return (int)pid;
    }

    private static string ClassOf(IntPtr w)
    {
        var sb = new StringBuilder(256);
        _ = N.GetClassNameW(w, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string TitleOf(IntPtr w)
    {
        var sb = new StringBuilder(512);
        _ = N.GetWindowTextW(w, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string Now() => DateTime.Now.ToString("HH:mm:ss.fff");

    private sealed class Tee(TextWriter a, TextWriter b) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            a.Write(value);
            b.Write(value);
        }

        public override void WriteLine(string? value)
        {
            a.WriteLine(value);
            b.WriteLine(value);
        }
    }
}

internal static class Png
{
    private static readonly uint[] Table = BuildTable();

    public static void Write(string path, int width, int height, byte[] rgb)
    {
        using var file = File.Create(path);
        file.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        var header = new byte[13];
        BigEndian(header, 0, (uint)width);
        BigEndian(header, 4, (uint)height);
        header[8] = 8;  // bit depth
        header[9] = 2;  // RGB
        header[10] = 0;
        header[11] = 0;
        header[12] = 0;
        Chunk(file, "IHDR", header);

        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            for (var y = 0; y < height; y++)
            {
                z.WriteByte(0);
                z.Write(rgb, y * width * 3, width * 3);
            }
        }

        Chunk(file, "IDAT", compressed.ToArray());
        Chunk(file, "IEND", []);
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var length = new byte[4];
        BigEndian(length, 0, (uint)data.Length);
        s.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = 0xFFFFFFFFu;
        foreach (var b in typeBytes)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        foreach (var b in data)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        var tail = new byte[4];
        BigEndian(tail, 0, crc ^ 0xFFFFFFFFu);
        s.Write(tail);
    }

    private static void BigEndian(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }
}

internal static class N
{
    public const uint SEM_FAILCRITICALERRORS = 0x0001;
    public const uint SEM_NOGPFAULTERRORBOX = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;

        public override readonly string ToString() => $"({Left},{Top})-({Right},{Bottom}) {Right - Left}x{Bottom - Top}";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFOEXW
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct STARTUPINFOW
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct IO_COUNTERS
    {
        public ulong a, b, c, d, e, f;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct JOBOBJECT_BASIC_ACCOUNTING_INFORMATION
    {
        public long TotalUserTime, TotalKernelTime, ThisPeriodTotalUserTime, ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount, TotalProcesses, ActiveProcesses, TotalTerminatedProcesses;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)]
    public delegate bool EnumDesktopProc([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr lParam);

    public delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr devmode, uint flags, uint access, IntPtr sa);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr OpenDesktopW(string name, uint flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool CloseDesktop(IntPtr desk);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool EnumDesktopsW(IntPtr station, EnumDesktopProc cb, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool GetUserObjectInformationW(IntPtr obj, int index, [Out] char[] info, uint length, out uint needed);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool EnumDesktopWindows(IntPtr desk, EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint GetWindowThreadProcessId(IntPtr w, out uint pid);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern int GetClassNameW(IntPtr w, StringBuilder sb, int max);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr w, StringBuilder sb, int max);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr w);
    [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr w, uint cmd);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool GetWindowRect(IntPtr w, out RECT r);
    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr GetWindowLongPtrW(IntPtr w, int index);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool PostMessageW(IntPtr w, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeoutW(IntPtr w, uint msg, IntPtr wParam, StringBuilder lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetThreadDesktop(IntPtr desk);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool PrintWindow(IntPtr w, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr w);
    [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr w, uint flags);
    [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFOEXW info);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowPos(IntPtr w, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr w, int attribute, out RECT value, int size);
    [DllImport("gdi32.dll", SetLastError = true)] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll", SetLastError = true)] public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern bool GdiFlush();
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr CreateJobObjectW(IntPtr sa, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool SetInformationJobObject(IntPtr job, int cls, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint length);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool QueryInformationJobObject(IntPtr job, int cls, ref JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info, uint length, out uint returned);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool TerminateJobObject(IntPtr job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool CreateProcessW(string? app, StringBuilder commandLine, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string? cwd, ref STARTUPINFOW si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(IntPtr handle);
}
