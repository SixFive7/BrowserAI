// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The two aliases a path can have inside a volume: a junction and an 8.3 short name.
/// Neither needs a privilege. The drive-letter aliases are <see cref="DosDeviceAlias"/>'s.
/// </summary>
internal static partial class PathAliases
{
    /// <summary>
    /// Creates a directory junction, which .NET has no API for. A junction needs no privilege,
    /// a symbolic link does.
    /// </summary>
    public static async Task JunctionAsync(string link, string target)
    {
        var made = await ChildRunner.RunAsync(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            ["/c", "mklink", "/J", link, target],
            Path.GetDirectoryName(link)!,
            TestDefaults.ProcessHang);

        var output = made.StandardOutput;
        var error = made.StandardError;

        if (made.ExitCode is not 0 || !Directory.Exists(link))
        {
            throw new InvalidOperationException(
                $"mklink /J could not create '{link}' -> '{target}'. This test proves nothing without one. {output} {error}");
        }
    }

    /// <summary>
    /// The 8.3 spelling the volume keeps for a path, or the path unchanged when the volume
    /// makes no short names. The caller has to check that the two differ.
    /// </summary>
    public static unsafe string ShortNameOf(string path)
    {
        const int Capacity = 1024;
        var buffer = stackalloc char[Capacity];
        var written = GetShortPathNameW(path, buffer, Capacity);

        return written is 0 or >= Capacity ? path : new string(buffer, 0, (int)written);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint GetShortPathNameW(string lpszLongPath, char* lpszShortPath, uint cchBuffer);
}
