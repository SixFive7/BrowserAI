// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>When the person signed in to the Windows session this process runs in, and when Windows started.</summary>
/// <remarks>
/// The sign-in tells two starts of Windows apart where a clock does not. Its time stays the same through a sleep, a
/// hibernation and a reconnected remote session, and it is another one after a sign-out, a restart and a start with
/// Fast Startup, which signs the person out and goes on with the old kernel.
/// </remarks>
internal static partial class WindowsSession
{
    /// <summary><c>WTS_CURRENT_SESSION</c>.</summary>
    private const uint CurrentSession = 0xFFFFFFFF;

    /// <summary><c>WTSSessionInfo</c>: the class that answers a <see cref="SessionInfo"/>.</summary>
    private const int SessionInfoClass = 24;

    /// <summary>
    /// The time of the sign-in, a Windows FILETIME, or <see langword="null"/> when there is none to read: a service's
    /// session has no sign-in, and Windows answers 0 for it.
    /// </summary>
    /// <remarks>Compare two of them for equality and not with a clock, which Windows may have set right in between.</remarks>
    public static unsafe long? SignedInAt()
    {
        if (!WTSQuerySessionInformationW(0, CurrentSession, SessionInfoClass, out var buffer, out var length) || buffer is 0)
        {
            return null;
        }

        try
        {
            return length >= sizeof(SessionInfo) && ((SessionInfo*)buffer)->LogonTime is > 0 and var signedInAt ? signedInAt : null;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    /// <summary>When Windows last started, by the PC's clock.</summary>
    /// <remarks>
    /// Through Windows' own tick, which counts the time asleep; <see cref="Environment.TickCount64"/> leaves it out. After
    /// a start with Fast Startup it is still the start before it, because the kernel goes on.
    /// </remarks>
    public static DateTimeOffset StartedAt() => DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(GetTickCount64());

    // WTSINFOW, of which one field is read. InteropLayoutTests holds the size and the offset against Microsoft's
    // metadata.
    [StructLayout(LayoutKind.Explicit, Size = 216)]
    private struct SessionInfo
    {
        [FieldOffset(200)]
        public long LogonTime;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSQuerySessionInformationW(nint hServer, uint sessionId, int wtsInfoClass, out nint ppBuffer, out uint pBytesReturned);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wtsapi32.dll")]
    private static partial void WTSFreeMemory(nint pMemory);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial ulong GetTickCount64();
}
