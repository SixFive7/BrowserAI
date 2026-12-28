// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// Whether a file or a folder is open, and which processes have it open.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-28 for the look an update takes at the program folder</b>
/// (<see cref="Updates.InstallFolderLook"/>). Windows refuses to rename a folder while any
/// process has a file or a folder inside it open, however that process shares it, and answers
/// neither which file nor which process.
/// </para>
/// <para>
/// <b>Two questions, because the exact one is slow.</b> <see cref="Of"/> names the processes and
/// took about 0.25 s for one path on a computer with 600,000 open handles;
/// <see cref="IsOpenElsewhere"/> says only whether somebody has it open, and took 0.2 ms
/// ([kb](../../../internals/kb/windows/processes.md#what-keeps-a-folder-from-being-renamed-and-who-holds-it----measured-2026-12-28)).
/// </para>
/// </remarks>
internal static partial class FileUsers
{
    private const uint FileReadData = 0x0001;

    private const uint FileReadAttributes = 0x0080;

    private const uint Delete = 0x00010000;

    private const uint ShareNothing = 0;

    /// <summary><c>FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE</c>.</summary>
    private const uint ShareAll = 0x7;

    private const uint OpenExisting = 3;

    /// <summary><c>FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT</c>: a folder opens too, and a link is itself and not what it points at.</summary>
    private const uint FoldersTooAndNoLinkFollowed = 0x02200000;

    private const int ErrorSharingViolation = 32;

    /// <summary><c>FileProcessIdsUsingFileInformation</c>, in Microsoft's <c>ntifs.h</c>.</summary>
    private const int FileProcessIdsUsingFile = 47;

    /// <summary>How many processes one answer has room for. A list that does not fit is answered as nobody.</summary>
    private const int MostUsers = 8191;

    /// <summary>
    /// Whether any process has a file or a folder open for its content, a listing or a deletion,
    /// or has the folder as its current one.
    /// </summary>
    /// <remarks>
    /// It asks for the path alone, for the moment of the question, and Windows refuses that while
    /// somebody has it. <b>Two uses are not seen</b>: a program that merely runs, whose file is
    /// closed again, and a handle that was opened for the attributes only, which is rare and does
    /// keep a folder from being renamed.
    /// </remarks>
    /// <param name="path">The file or folder, absolute.</param>
    /// <returns><see langword="true"/> when it is; <see langword="false"/> when it is not, or when Windows refused for another reason.</returns>
    public static bool IsOpenElsewhere(string path) => IsRefusedForSharing(path, FileReadData, ShareNothing);

    /// <summary>
    /// Whether the way a folder itself is held keeps it from being renamed. What is held inside
    /// it is another question.
    /// </summary>
    /// <remarks>
    /// An Explorer window that shows the folder has it open and shares its deletion, and the
    /// rename goes through; a process that has it as its current folder does not.
    /// </remarks>
    /// <param name="folder">The folder, absolute.</param>
    /// <returns>Whether it does.</returns>
    public static bool IsHeldInPlace(string folder) => IsRefusedForSharing(folder, Delete, ShareAll);

    /// <summary>The processes that have a file or a folder open, run it, or have it as their current folder.</summary>
    /// <param name="path">The file or folder, absolute.</param>
    /// <returns>Their ids, which may be empty: nobody, or Windows would not say.</returns>
    public static IReadOnlyList<int> Of(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        using var handle = CreateFileW(path, FileReadAttributes, ShareAll, 0, OpenExisting, FoldersTooAndNoLinkFollowed, 0);

        if (handle.IsInvalid)
        {
            return [];
        }

        // FILE_PROCESS_IDS_USING_FILE_INFORMATION: a ULONG that counts, and from the next
        // pointer on one ULONG_PTR for each process.
        var answer = new nuint[MostUsers + 1];

        if (NtQueryInformationFile(handle, new nuint[2], answer, (uint)(answer.Length * nuint.Size), FileProcessIdsUsingFile) is not 0)
        {
            return [];
        }

        var count = Math.Min((int)(uint)answer[0], MostUsers);

        return [.. answer.Skip(1).Take(count).Select(static id => (int)id)];
    }

    private static bool IsRefusedForSharing(string path, uint access, uint share)
    {
        ArgumentNullException.ThrowIfNull(path);

        using var handle = CreateFileW(path, access, share, 0, OpenExisting, FoldersTooAndNoLinkFollowed, 0);
        var error = Marshal.GetLastPInvokeError();

        return handle.IsInvalid && error is ErrorSharingViolation;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationFile(
        SafeFileHandle fileHandle,
        [Out] nuint[] ioStatusBlock,
        [Out] nuint[] fileInformation,
        uint length,
        int fileInformationClass);
}
