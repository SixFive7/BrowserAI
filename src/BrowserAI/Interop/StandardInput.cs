// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Interop;

/// <summary>What is on the other end of this process's standard input: a client's pipe, or a console that nobody ever closes.</summary>
/// <remarks><c>Console.IsInputRedirected</c> would be close enough, but <c>System.Console</c> is banned here, because standard output carries the protocol.</remarks>
internal static partial class StandardInput
{
    private const int StdInputHandle = -10;

    private static readonly IntPtr InvalidHandleValue = new(-1);

    /// <summary>Whether standard input is a console, which never reports its end by itself.</summary>
    /// <remarks>
    /// <c>GetConsoleMode</c> and not <c>GetFileType</c>, which gives a console and <c>NUL</c> the same answer, while
    /// <c>NUL</c> ends at the first read. Answers <see langword="false"/> when it cannot tell, because a caller
    /// exits on <see langword="true"/>.
    /// </remarks>
    public static bool IsAConsole()
    {
        var handle = GetStdHandle(StdInputHandle);

        return handle != IntPtr.Zero
            && handle != InvalidHandleValue
            && GetConsoleMode(handle, out _);
    }

    /// <summary>Whether standard input is a pipe, which every client gives the process it starts as its MCP server.</summary>
    /// <remarks>
    /// <c>--mcp</c> needs this too: a windowless start without standard handles, as the Task Scheduler, the
    /// installer or a double-click makes one, reads the end of its input at once.
    /// </remarks>
    public static bool IsAPipe()
    {
        var handle = GetStdHandle(StdInputHandle);

        return handle != IntPtr.Zero
            && handle != InvalidHandleValue
            && GetFileType(handle) == FileTypePipe;
    }

    /// <summary><c>FILE_TYPE_PIPE</c>: a socket, a named pipe or an anonymous pipe.</summary>
    private const uint FileTypePipe = 3;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetFileType(IntPtr hFile);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr GetStdHandle(int nStdHandle);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);
}
