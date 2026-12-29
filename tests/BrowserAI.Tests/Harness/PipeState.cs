// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Tests.Harness;

/// <summary>Whether somebody serves a pipe, asked without connecting to it.</summary>
internal static partial class PipeState
{
    /// <summary>
    /// The shortest bound <c>WaitNamedPipeW</c> takes, in milliseconds. Zero would mean the pipe's own
    /// default.
    /// </summary>
    private const uint ShortestPipeWait = 1;

    /// <summary>
    /// Whether a pipe of that name has a free instance at this moment. To wait for one, ask again after a
    /// delay.
    /// </summary>
    public static bool HasFreeInstanceNow(string name) => WaitNamedPipeW(name, ShortestPipeWait);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "WaitNamedPipeW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WaitNamedPipeW(string lpNamedPipeName, uint nTimeOut);
}
