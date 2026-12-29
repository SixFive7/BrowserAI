// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Tests.Harness;

/// <summary>What Windows reported about a window, or what the sweep at the end found.</summary>
internal enum WindowEventKind
{
    /// <summary><c>EVENT_OBJECT_CREATE</c>, for a window that was visible at once.</summary>
    Created,

    /// <summary><c>EVENT_OBJECT_SHOW</c>.</summary>
    Shown,

    /// <summary><c>EVENT_SYSTEM_FOREGROUND</c>.</summary>
    Foreground,

    /// <summary>Still visible at the end of the session.</summary>
    StillOpen,
}

/// <summary>Whose a window is.</summary>
internal enum WindowOwnership
{
    /// <summary>Somebody else's.</summary>
    NotOurs,

    /// <summary>Visible before the session started.</summary>
    Baseline,

    /// <summary>The test host's own.</summary>
    Host,

    /// <summary>Of a process that descends from the test host.</summary>
    Descendant,

    /// <summary>Of an image under a folder only the suite runs from.</summary>
    UnderSuiteRoot,
}

/// <summary>What the watch concluded about a run.</summary>
internal enum WindowWatchVerdict
{
    /// <summary>The watch did not run, so the run cannot say what it showed.</summary>
    Unwatched,

    /// <summary>The suite showed nothing and took no foreground.</summary>
    Clean,

    /// <summary>The suite showed a window or took the foreground.</summary>
    Shown,
}

/// <summary>Whether a run may pass.</summary>
internal enum WindowWatchDecision
{
    /// <summary>It may.</summary>
    Proceed,

    /// <summary>The session hook fails the run after the coverage block.</summary>
    Refuse,
}

/// <summary>A process by pid and creation time, because Windows reuses pids.</summary>
internal readonly record struct ProcessMark(int ProcessId, long CreatedFileTime);

/// <summary>
/// One visible root window, read when it was reported. <c>CreatedFileTime</c> is
/// <see langword="null"/> when its process could not be opened, and then the thread identifies
/// it. <c>Ancestry</c> is the chain of living parents, nearest first.
/// </summary>
internal sealed record WindowSighting(
    WindowEventKind Kind,
    long Window,
    int ProcessId,
    long? CreatedFileTime,
    int ThreadId,
    string ClassName,
    string Title,
    string Rectangle,
    string? ImagePath,
    DateTime At,
    IReadOnlyList<ProcessMark> Ancestry);

/// <summary>What a window is judged against. The baseline is what was visible at the start.</summary>
internal sealed record WindowWatchContext(
    ProcessMark Host,
    IReadOnlyList<string> SuiteRoots,
    string SharedBrowsersRoot,
    IReadOnlySet<(long Window, int ProcessId)> Baseline);

/// <summary>What the watch has seen so far. <c>Events</c> counts every event before any filter.</summary>
internal sealed record WindowWatchReading(
    bool Watched,
    string? Failure,
    string Desktop,
    int Events,
    int VisibleRoots,
    int Baseline,
    IReadOnlyList<(WindowSighting Sighting, WindowOwnership Ownership)> Offences);

/// <summary>
/// Watches the desktop for the whole session and fails a run whose own processes show a window
/// or take the foreground, because the tests run while somebody uses this PC.
/// </summary>
/// <remarks>
/// <para>
/// It runs in the session hooks, which no test filter can leave out. One thread installs two
/// WinEvent hooks and pumps messages. <c>WINEVENT_SKIPOWNPROCESS</c> is left out, because a
/// window of the test host counts too. Create, show and foreground are kept apart, because a
/// watch that remembers only the handle misses a window that is created first and shown
/// later.
/// </para>
/// <para>
/// A window is the suite's when it belongs to the test host, to a process that descends from
/// it, or to an image under a folder only the suite runs from. The machine's browsers folder
/// is none of those, because the user's own sessions run Chromium from it.
/// </para>
/// <para>
/// It sees only the desktop it runs on, so a child on a <see cref="PrivateDesktop"/> is
/// invisible to it. A console window that Windows Terminal draws, or a toast that the shell
/// draws, belongs to neither, and other tests cover those.
/// </para>
/// </remarks>
internal static partial class WindowWatch
{
    /// <summary>The row's label in the coverage block.</summary>
    public const string Title = "windows";

    /// <summary>The word for a run that showed nothing.</summary>
    public const string CleanState = "CLEAN  ";

    /// <summary>The word for a run that showed something of its own.</summary>
    public const string ShownState = "SHOWN  ";

    /// <summary>The word for a run that was not watched.</summary>
    public const string UnwatchedState = "UNWATCH";

    /// <summary>A sentence only the refusal has, so that a test can look for it in a child's console.</summary>
    public const string RefusalMarker = "No suite run may put a window on the screen or take the foreground.";

    /// <summary>
    /// The variable that makes a child test host show a window of this class, set only by
    /// <c>WindowWatchTests</c> for a child on a private desktop.
    /// </summary>
    public const string PlantVariable = "BROWSERAI_SUITE_WINDOW_PLANT";

    private const uint EventSystemForeground = 0x0003;
    private const uint EventObjectCreate = 0x8000;
    private const uint EventObjectShow = 0x8002;
    private const uint WinEventOutOfContext = 0x0000;
    private const int ObjectIdWindow = 0;
    private const int ChildIdSelf = 0;
    private const uint GetAncestorRoot = 2;
    private const uint WmQuit = 0x0012;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int UoiName = 2;

    /// <summary>How many parents are followed at most.</summary>
    private const int AncestryLimit = 32;

    private static readonly Lock Gate = new();
    private static readonly List<(WindowSighting Sighting, WindowOwnership Ownership)> OffenceList = [];
    private static readonly HashSet<string> SeenClasses = [with(StringComparer.Ordinal)];

    /// <summary>Completed by the hook thread once its hooks are in or have failed.</summary>
    private static readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completed by the hook thread once its message loop has ended.</summary>
    private static readonly TaskCompletionSource Ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static Thread? _thread;
    private static uint _threadId;
    private static WindowWatchContext? _context;
    private static string? _failure;
    private static bool _watched;
    private static bool _stopped;
    private static string _desktop = "<unread>";
    private static int _events;
    private static int _visibleRoots;

    /// <summary>What the watch has seen until now.</summary>
    public static WindowWatchReading Reading
    {
        get
        {
            lock (Gate)
            {
                return new WindowWatchReading(
                    _watched,
                    _failure,
                    _desktop,
                    Volatile.Read(ref _events),
                    _visibleRoots,
                    _context?.Baseline.Count ?? 0,
                    [.. OffenceList]);
            }
        }
    }

    /// <summary>This run's row in the coverage block.</summary>
    public static string CoverageRow => RowFor(Reading);

    /// <summary>Whether this run may pass.</summary>
    public static WindowWatchDecision Decision => Decide(Judge(Reading), SuiteEnvironment.IsReleaseRun);

    /// <summary>Whether a visible root window of this class was seen, whoever owned it.</summary>
    public static bool SawClass(string className)
    {
        lock (Gate)
        {
            return SeenClasses.Contains(className);
        }
    }

    /// <summary>Records what is visible now and starts the hook thread. Called once, from the session hook.</summary>
    public static async Task StartAsync()
    {
        lock (Gate)
        {
            if (_thread is not null || _failure is not null)
            {
                return;
            }

            try
            {
                _context = new WindowWatchContext(
                    new ProcessMark(Environment.ProcessId, ProcessIdentity.CreationTimeOf(Environment.ProcessId)),
                    SuiteRoots(),
                    BrowserAiPaths.BrowsersDirectory,
                    TakeTheBaseline());
            }
            catch (Exception failure) when (failure is Win32Exception or InvalidOperationException or IOException)
            {
                _failure = $"the baseline could not be taken: {failure.Message}";
                return;
            }
        }

        var thread = new Thread(Pump)
        {
            IsBackground = true,
            Name = "BrowserAI suite window watch",
        };

        lock (Gate)
        {
            _thread = thread;
        }

        thread.Start();

        // The thread reports in any case, so running out of time means that it never got that far.
        try
        {
            await Ready.Task.WaitAsync(TestDefaults.ProcessHang);
        }
        catch (TimeoutException)
        {
            lock (Gate)
            {
                _failure = "the hook thread did not report within the suite's own hang detector";
            }
        }
    }

    /// <summary>
    /// Stops the hook thread and looks for windows of the suite that are still open. Called once,
    /// from the session hook, before the coverage block is written.
    /// </summary>
    public static async Task StopAsync()
    {
        Thread? thread;
        uint threadId;
        bool watched;

        lock (Gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            thread = _thread;
            threadId = _threadId;
            watched = _watched;
        }

        if (thread is not null)
        {
            // WM_QUIT comes after the events that are already in the queue, so those still count.
            if (watched)
            {
                _ = PostThreadMessageW(threadId, WmQuit, nint.Zero, nint.Zero);
            }

            try
            {
                await Ended.Task.WaitAsync(TestDefaults.ProcessHang);
            }
            catch (TimeoutException)
            {
                // The loop did not end. The sweep below runs all the same.
            }
        }

        if (_context is not { } context)
        {
            return;
        }

        // A window that is still open was shown by this run, also when its event was missed.
        foreach (var window in TopLevelWindows.All())
        {
            if (!TopLevelWindows.IsVisible(window) || GetAncestor(window, GetAncestorRoot) != window)
            {
                continue;
            }

            var sighting = Read(WindowEventKind.StillOpen, window);
            var ownership = Classify(sighting, context);

            if (!IsOffence(ownership))
            {
                continue;
            }

            lock (Gate)
            {
                if (!OffenceList.Exists(offence => offence.Sighting.Window == sighting.Window && offence.Sighting.ProcessId == sighting.ProcessId))
                {
                    OffenceList.Add((sighting, ownership));
                    _ = SeenClasses.Add(sighting.ClassName);
                }
            }
        }
    }

    /// <summary>Whose a window is. A pure function, so that both answers can be tested on every run.</summary>
    public static WindowOwnership Classify(WindowSighting sighting, WindowWatchContext context)
    {
        ArgumentNullException.ThrowIfNull(sighting);
        ArgumentNullException.ThrowIfNull(context);

        if (context.Baseline.Contains((sighting.Window, sighting.ProcessId)))
        {
            return WindowOwnership.Baseline;
        }

        if (sighting.ProcessId == context.Host.ProcessId
            && (sighting.CreatedFileTime is null || sighting.CreatedFileTime == context.Host.CreatedFileTime))
        {
            return WindowOwnership.Host;
        }

        if (sighting.CreatedFileTime is { } created
            && DescendsFrom(new ProcessMark(sighting.ProcessId, created), sighting.Ancestry, context.Host))
        {
            return WindowOwnership.Descendant;
        }

        return sighting.ImagePath is { } image
            && !IsUnder(image, context.SharedBrowsersRoot)
            && context.SuiteRoots.Any(root => IsUnder(image, root))
            ? WindowOwnership.UnderSuiteRoot
            : WindowOwnership.NotOurs;
    }

    /// <summary>
    /// Whether a chain of parents reaches the host. A "parent" that was created after its child
    /// only has the reused pid of the real one, so the chain ends there.
    /// </summary>
    public static bool DescendsFrom(ProcessMark self, IReadOnlyList<ProcessMark> ancestry, ProcessMark host)
    {
        ArgumentNullException.ThrowIfNull(ancestry);

        var child = self;

        foreach (var parent in ancestry)
        {
            if (parent.CreatedFileTime > child.CreatedFileTime)
            {
                return false;
            }

            if (parent == host)
            {
                return true;
            }

            child = parent;
        }

        return false;
    }

    /// <summary>Whether a path lies under a folder, compared by whole names.</summary>
    public static bool IsUnder(string path, string root)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root))
        {
            return false;
        }

        var normalisedRoot = root.Replace('/', '\\').TrimEnd('\\') + "\\";

        return path.Replace('/', '\\').StartsWith(normalisedRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether the window is the suite's.</summary>
    public static bool IsOffence(WindowOwnership ownership) =>
        ownership is WindowOwnership.Host or WindowOwnership.Descendant or WindowOwnership.UnderSuiteRoot;

    /// <summary>What a reading says about the run.</summary>
    public static WindowWatchVerdict Judge(WindowWatchReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        return !reading.Watched
            ? WindowWatchVerdict.Unwatched
            : reading.Offences.Count is not 0 ? WindowWatchVerdict.Shown : WindowWatchVerdict.Clean;
    }

    /// <summary>
    /// Whether a verdict lets a run pass. A run that was not watched fails as well, because it
    /// cannot say that it left the screen alone. <paramref name="isReleaseRun"/> changes nothing.
    /// </summary>
    public static WindowWatchDecision Decide(WindowWatchVerdict verdict, bool isReleaseRun) => verdict switch
    {
        WindowWatchVerdict.Clean => WindowWatchDecision.Proceed,
        _ => WindowWatchDecision.Refuse,
    };

    /// <summary>The word for a verdict, seven characters wide.</summary>
    public static string StateWord(WindowWatchVerdict verdict) => verdict switch
    {
        WindowWatchVerdict.Clean => CleanState,
        WindowWatchVerdict.Shown => ShownState,
        _ => UnwatchedState,
    };

    /// <summary>The row, with one line for each window the suite showed.</summary>
    public static string RowFor(WindowWatchReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);

        var verdict = Judge(reading);
        var row = new StringBuilder("  ").Append(Title.PadRight(20)).Append(StateWord(verdict)).Append("  ");

        switch (verdict)
        {
            case WindowWatchVerdict.Clean:
                _ = row.Append(CultureInfo.InvariantCulture, $"nothing this run started showed a window or took the foreground on desktop '{reading.Desktop}': ")
                    .Append(CultureInfo.InvariantCulture, $"{reading.Events} events, {reading.VisibleRoots} about visible root windows and none of them this run's, {reading.Baseline} windows in the baseline");
                break;

            case WindowWatchVerdict.Shown:
                _ = row.Append(CultureInfo.InvariantCulture, $"⚠️ {reading.Offences.Count} window event(s) of this run's own on desktop '{reading.Desktop}':");

                foreach (var (sighting, ownership) in reading.Offences)
                {
                    _ = row.Append('\n').Append("      ").Append(Describe(sighting, ownership));
                }

                _ = row.Append('\n')
                    .Append("      ⚠️  THIS RUN PUT A WINDOW ON THE SCREEN OR TOOK THE FOREGROUND, and it fails for it.\n")
                    .Append("      The maintainer, 2026-09-24: \"make sure this focus stealing is not something that\n")
                    .Append("      ends up in the testbed.\" Start a Windows-subsystem child on a PrivateDesktop.");
                break;

            default:
                _ = row.Append(reading.Failure ?? "the watch was never started")
                    .Append(", so this run cannot say whether it showed a window, and it fails for it (Q290 a)");
                break;
        }

        return row.ToString();
    }

    /// <summary>The sentence a run fails with, or <see langword="null"/>.</summary>
    public static string? Refusal(WindowWatchReading reading, bool isReleaseRun)
    {
        ArgumentNullException.ThrowIfNull(reading);

        var verdict = Judge(reading);

        if (Decide(verdict, isReleaseRun) is WindowWatchDecision.Proceed)
        {
            return null;
        }

        if (verdict is WindowWatchVerdict.Unwatched)
        {
            return $"The window watch did not run ({reading.Failure ?? "never started"}), and no run may claim a screen it never watched (Q290 a). "
                + "Run where SetWinEventHook answers: an interactive session, on the desktop the run is started from.";
        }

        var shown = string.Join(
            "; ",
            reading.Offences.Select(offence =>
                $"{offence.Sighting.ClassName} '{offence.Sighting.Title}' from {offence.Sighting.ImagePath ?? "an image that could not be read"}"));

        return $"This run showed {reading.Offences.Count} window event(s) from its own processes on desktop '{reading.Desktop}': {shown}. "
            + RefusalMarker
            + " The maintainer, 2026-09-24: \"make sure this focus stealing is not something that ends up in the testbed.\" "
            + $"The coverage block's {Title} row names each one with its pid and time; start the child on a PrivateDesktop, or stop it showing.";
    }

    /// <summary>One window as the row prints it.</summary>
    public static string Describe(WindowSighting sighting, WindowOwnership ownership)
    {
        ArgumentNullException.ThrowIfNull(sighting);

        var identity = sighting.CreatedFileTime is { } created
            ? $"pid {sighting.ProcessId.ToString(CultureInfo.InvariantCulture)}@{created.ToString(CultureInfo.InvariantCulture)}"
            : $"pid {sighting.ProcessId.ToString(CultureInfo.InvariantCulture)} thread {sighting.ThreadId.ToString(CultureInfo.InvariantCulture)}";

        var why = ownership switch
        {
            WindowOwnership.Host => "the test host's own",
            WindowOwnership.Descendant => "a descendant of the test host",
            WindowOwnership.UnderSuiteRoot => "an image under a suite root",
            WindowOwnership.Baseline => "in the baseline",
            _ => "not the suite's",
        };

        var what = sighting.Kind switch
        {
            WindowEventKind.Created => "created visible",
            WindowEventKind.Shown => "shown",
            WindowEventKind.Foreground => "took the foreground",
            _ => "still open at the end",
        };

        return $"{what}: {sighting.ClassName} '{sighting.Title}' {identity} "
            + $"{sighting.ImagePath ?? "<image unread>"} at {sighting.Rectangle}, "
            + $"{sighting.At.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)}Z, {why}";
    }

    /// <summary>The folders only the suite runs from.</summary>
    private static List<string> SuiteRoots() =>
    [
        RepositoryLayout.Root.FullName,

        // The paths without the sweep, which a session hook of a child test host may not run.
        ScratchRoot.PathAsComposed,
        ScratchRoot.ProfileScratchAsComposed,
    ];

    /// <summary>Every top-level window that is visible now.</summary>
    private static HashSet<(long Window, int ProcessId)> TakeTheBaseline() =>
    [
        .. TopLevelWindows.All()
            .Where(TopLevelWindows.IsVisible)
            .Select(window => ((long)window, TopLevelWindows.ProcessIdOf(window))),
    ];

    /// <summary>The hook thread: two hooks and a message loop until WM_QUIT.</summary>
    private static unsafe void Pump()
    {
        var threadId = GetCurrentThreadId();
        var desktop = DesktopName(GetThreadDesktop(threadId));

        var objects = SetWinEventHook(EventObjectCreate, EventObjectShow, nint.Zero, &OnEvent, 0, 0, WinEventOutOfContext);
        var objectsError = Marshal.GetLastPInvokeError();
        var foreground = SetWinEventHook(EventSystemForeground, EventSystemForeground, nint.Zero, &OnEvent, 0, 0, WinEventOutOfContext);
        var foregroundError = Marshal.GetLastPInvokeError();

        lock (Gate)
        {
            _threadId = threadId;
            _desktop = desktop;

            if (objects == nint.Zero || foreground == nint.Zero)
            {
                _failure = $"SetWinEventHook refused: object events {(objects == nint.Zero ? $"failed with Win32 error {objectsError}" : "installed")}, "
                    + $"foreground events {(foreground == nint.Zero ? $"failed with Win32 error {foregroundError}" : "installed")}";
            }
            else
            {
                _watched = true;
            }
        }

        _ = Ready.TrySetResult();

        try
        {
            if (objects == nint.Zero || foreground == nint.Zero)
            {
                return;
            }

            while (GetMessageW(out var message, nint.Zero, 0, 0) > 0)
            {
                _ = DispatchMessageW(ref message);
            }
        }
        finally
        {
            if (objects != nint.Zero)
            {
                _ = UnhookWinEvent(objects);
            }

            if (foreground != nint.Zero)
            {
                _ = UnhookWinEvent(foreground);
            }

            _ = Ended.TrySetResult();
        }
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(nint hook, uint eventType, nint window, int objectId, int childId, uint eventThread, uint eventTime)
    {
        _ = Interlocked.Increment(ref _events);

        try
        {
            var kind = eventType switch
            {
                EventObjectCreate => WindowEventKind.Created,
                EventObjectShow => WindowEventKind.Shown,
                EventSystemForeground => WindowEventKind.Foreground,
                _ => (WindowEventKind?)null,
            };

            if (kind is null
                || window == nint.Zero
                || objectId is not ObjectIdWindow
                || childId is not ChildIdSelf
                || GetAncestor(window, GetAncestorRoot) != window
                || !TopLevelWindows.IsVisible(window)
                || Volatile.Read(ref _context) is not { } context)
            {
                return;
            }

            var sighting = Read(kind.Value, window);
            var ownership = Classify(sighting, context);

            lock (Gate)
            {
                _visibleRoots++;
                _ = SeenClasses.Add(sighting.ClassName);

                if (IsOffence(ownership))
                {
                    OffenceList.Add((sighting, ownership));
                }
            }
        }
#pragma warning disable CA1031 // An exception that leaves this method ends the process, so one event is lost instead.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    /// <summary>Reads a window and its owner.</summary>
    private static WindowSighting Read(WindowEventKind kind, nint window)
    {
        var threadId = GetWindowThreadProcessId(window, out var processId);
        var owner = (int)processId;

        long? created = null;

        try
        {
            created = ProcessIdentity.CreationTimeOf(owner);
        }
        catch (Win32Exception)
        {
        }

        return new WindowSighting(
            kind,
            window,
            owner,
            created,
            (int)threadId,
            TopLevelWindows.ClassNameOf(window),
            TitleOf(window),
            RectangleOf(window),
            ImageOf(owner),
            DateTime.UtcNow,
            created is null ? [] : AncestryOf(owner));
    }

    /// <summary>
    /// The living parents of a process, nearest first. <see cref="SafeModeWatch"/> uses it too, so
    /// that the two agree on what descends from the test host.
    /// </summary>
    internal static List<ProcessMark> AncestryOf(int processId)
    {
        var chain = new List<ProcessMark>();
        var current = processId;

        for (var depth = 0; depth < AncestryLimit; depth++)
        {
            try
            {
                var parent = ParentProcess.IdOf(current);

                if (parent is 0 || parent == current)
                {
                    break;
                }

                chain.Add(new ProcessMark(parent, ProcessIdentity.CreationTimeOf(parent)));
                current = parent;
            }
            catch (Exception failure) when (failure is Win32Exception or InvalidOperationException)
            {
                // A parent that is gone or cannot be opened ends the chain.
                break;
            }
        }

        return chain;
    }

    /// <summary>A window's title, read without sending it a message, which could hang.</summary>
    private static unsafe string TitleOf(nint window)
    {
        var buffer = new char[256];

        fixed (char* start = buffer)
        {
            var copied = InternalGetWindowText(window, start, buffer.Length);

            return copied <= 0 ? string.Empty : new string(start, 0, copied);
        }
    }

    private static string RectangleOf(nint window) =>
        GetWindowRect(window, out var rectangle)
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{rectangle.Left},{rectangle.Top} {rectangle.Right - rectangle.Left}x{rectangle.Bottom - rectangle.Top}")
            : "<unread>";

    private static unsafe string? ImageOf(int processId)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, (uint)processId);

        if (process.IsInvalid)
        {
            return null;
        }

        var buffer = new char[1024];
        var length = (uint)buffer.Length;

        fixed (char* start = buffer)
        {
            return QueryFullProcessImageNameW(process, 0, start, ref length) ? new string(start, 0, (int)length) : null;
        }
    }

    private static unsafe string DesktopName(nint desktop)
    {
        var buffer = new char[256];

        fixed (char* start = buffer)
        {
            return desktop != nint.Zero && GetUserObjectInformationW(desktop, UoiName, start, (uint)(buffer.Length * sizeof(char)), out _)
                ? new string(start)
                : "<unread>";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowMessage
    {
        public nint Window;
        public uint Message;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRectangle
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    // Every P/Invoke in this repository loads from System32 only (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static unsafe partial nint SetWinEventHook(
        uint eventMin,
        uint eventMax,
        nint module,
        delegate* unmanaged<nint, uint, nint, int, int, uint, uint, void> callback,
        uint processId,
        uint threadId,
        uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWinEvent(nint hook);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial int GetMessageW(out WindowMessage message, nint window, uint filterMin, uint filterMax);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(ref WindowMessage message);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostThreadMessageW(uint threadId, uint message, nint wParam, nint lParam);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint GetThreadDesktop(uint threadId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint GetAncestor(nint window, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    private static unsafe partial int InternalGetWindowText(nint window, char* text, int maxCount);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out WindowRectangle rectangle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, char* name, ref uint size);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetUserObjectInformationW(nint handle, int index, char* information, uint length, out uint needed);
}
