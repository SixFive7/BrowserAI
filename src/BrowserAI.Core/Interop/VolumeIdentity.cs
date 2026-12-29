// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Interop;

/// <summary>
/// What kind of volume a path is on and what Windows calls the path, found out without waiting for
/// a network.
/// </summary>
/// <remarks>
/// <para>
/// Opening a file on a share that does not answer takes about 22 seconds, through a mapped drive
/// letter too. So ask in this order: <see cref="IsUncOrDeviceSpelling"/> reads only the characters,
/// <see cref="Of"/> reads only the drive letter's link, and <see cref="FinalNameOf"/> opens the
/// folder and may be called only once <see cref="Of"/> has said that the volume is local.
/// </para>
/// <para>
/// One hole is left. <see cref="Of"/> judges the drive letter and not the folders below it, so a
/// link or a mount point deeper in the path that points at a dead share still costs the full wait.
/// Closing it takes one extra open per level with <c>FILE_FLAG_OPEN_REPARSE_POINT</c>.
/// </para>
/// </remarks>
internal static partial class VolumeIdentity
{
    // GetDriveTypeW's return values. Every other one means some kind of local volume.
    private const uint DriveNoRootDir = 1;
    private const uint DriveRemote = 4;

    // CreateFileW without any access is enough for GetFinalPathNameByHandleW, and it opens a folder
    // this process may not read.
    private const uint NoAccess = 0;
    private const uint FileShareAll = 0x00000001 | 0x00000002 | 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;

    // GetFinalPathNameByHandleW: VOLUME_NAME_DOS | FILE_NAME_NORMALIZED, both 0, and VOLUME_NAME_NT.
    private const uint FinalPathDosNormalised = 0;
    private const uint FinalPathDevice = 0x2;

    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;

    /// <summary>The <c>\\?\</c> prefix, which every answer of <see cref="FinalNameOf"/> carries.</summary>
    public const string ExtendedLengthPrefix = @"\\?\";

    /// <summary>
    /// The object manager's prefix for a DOS path. A drive letter whose target starts with it stands
    /// for another letter's folder and not for a device.
    /// </summary>
    private const string DosPathPrefix = @"\??\";

    /// <summary>What a share's path begins with behind <see cref="DosPathPrefix"/> or <see cref="ExtendedLengthPrefix"/>.</summary>
    private const string SharePrefix = @"UNC\";

    /// <summary>
    /// How many <c>subst</c> letters one path may stand behind. A bound, because
    /// <c>DefineDosDevice</c> can build a cycle.
    /// </summary>
    public const int SubstitutionChainLimit = 8;

    /// <summary>Whether a path is spelled as a UNC or device path, decided on the characters alone.</summary>
    /// <remarks>
    /// Two leading separators is the whole test, because nothing else in a Windows path begins that
    /// way. A mapped drive letter is a share too, and only <see cref="Of"/> sees that.
    /// </remarks>
    public static bool IsUncOrDeviceSpelling(string path) =>
        path is { Length: >= 2 }
        && path[0] is '\\' or '/'
        && path[1] is '\\' or '/';

    /// <summary>
    /// What kind of volume a path's drive letter names, without opening anything. A path that does not
    /// start with <c>X:\</c> is <see cref="VolumeKind.NotADriveLetter"/>.
    /// </summary>
    public static VolumeReading Of(string path)
    {
        if (path is not { Length: >= 3 } || !char.IsAsciiLetter(path[0]) || path[1] is not ':' || path[2] is not ('\\' or '/'))
        {
            return new VolumeReading(VolumeKind.NotADriveLetter, null);
        }

        // QueryDosDeviceW takes "X:" without a separator. GetDriveTypeW needs the separator, or it reads
        // the current folder of that drive.
        var device = path[..2];

        // First, because GetDriveTypeW follows a `subst` letter to what is behind it, and takes 21 seconds
        // when that is a mapped drive that does not answer. This call reads the letter's link and nothing
        // else, so GetDriveTypeW is only asked about a letter that is no substitution.
        if (QueryTarget(device) is not { } target)
        {
            return new VolumeReading(VolumeKind.NoSuchDrive, null);
        }

        // A target that starts with `\??\` is another letter's folder, which is what `subst` makes. A real
        // volume's target is a device, such as `\Device\HarddiskVolume3`. The target goes along, so that
        // the caller can ask the same questions about it.
        if (target.StartsWith(DosPathPrefix, StringComparison.Ordinal))
        {
            var folder = target[DosPathPrefix.Length..];

            // `subst X: \\server\share` makes a letter straight onto a share.
            return folder.StartsWith(SharePrefix, StringComparison.OrdinalIgnoreCase)
                ? new VolumeReading(VolumeKind.Network, string.Concat(@"\\", folder.AsSpan(SharePrefix.Length)))
                : new VolumeReading(VolumeKind.Substituted, folder);
        }

        var kind = GetDriveTypeW(string.Concat(device, @"\"));

        return kind switch
        {
            DriveRemote => new VolumeReading(VolumeKind.Network, null),
            DriveNoRootDir => new VolumeReading(VolumeKind.NoSuchDrive, null),
            _ => new VolumeReading(VolumeKind.Local, null),
        };
    }

    /// <summary>
    /// The same as <see cref="Of"/>, following a <c>subst</c> to the volume at the end of the chain,
    /// still without opening anything.
    /// </summary>
    /// <param name="path">A path in any spelling.</param>
    /// <returns>
    /// The kind of volume at the end of the chain. A chain longer than
    /// <see cref="SubstitutionChainLimit"/> answers <see cref="VolumeKind.NoSuchDrive"/>.
    /// </returns>
    public static VolumeReading Through(string path)
    {
        var spelling = path;

        for (var hop = 0; hop < SubstitutionChainLimit; hop++)
        {
            var reading = Of(spelling);

            if (reading is not { Kind: VolumeKind.Substituted, SubstitutedFor: { } target })
            {
                return reading;
            }

            spelling = Path.Join(target, spelling.AsSpan(2));
        }

        return new VolumeReading(VolumeKind.NoSuchDrive, null);
    }

    /// <summary>
    /// What Windows itself calls a folder, with every alias resolved: an 8.3 name, a junction, a
    /// symbolic link, a <c>subst</c> letter and the <c>\\?\</c> prefix.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only for a path <see cref="Of"/> has found local, because this opens the folder. The answer
    /// carries <see cref="ExtendedLengthPrefix"/>; do not strip it from a UNC answer
    /// (<c>\\?\UNC\host\share</c>), which would then look like a local path.
    /// </para>
    /// <para>
    /// <see langword="null"/> when the folder does not exist or could not be opened.
    /// <see cref="NameDoesNotExist"/> tells the two apart.
    /// </para>
    /// </remarks>
    public static string? FinalNameOf(string directory) => NameOf(directory, FinalPathDosNormalised);

    /// <summary>
    /// What the kernel calls a folder: the same as <see cref="FinalNameOf"/>, with the volume's device in
    /// the place of the drive letter, such as <c>\Device\HarddiskVolume3\Users</c>.
    /// <see langword="null"/> when the folder does not exist or could not be opened.
    /// </summary>
    /// <remarks>Only for a path <see cref="Through"/> has found local, because this opens the folder.</remarks>
    public static string? DeviceNameOf(string directory) => NameOf(directory, FinalPathDevice);

    private static unsafe string? NameOf(string directory, uint form)
    {
        using var handle = CreateFileW(
            directory,
            NoAccess,
            FileShareAll,
            IntPtr.Zero,
            OpenExisting,
            // Without it CreateFileW refuses a folder.
            FileFlagBackupSemantics,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            return null;
        }

        // Asked for the size first. A buffer that is too short answers the needed length with the
        // terminator, and a success answers the length without it, so `written >= required` is a failure.
        var required = GetFinalPathNameByHandleW(handle, null, 0, form);

        if (required is 0)
        {
            return null;
        }

        var buffer = new char[required];

        fixed (char* target = buffer)
        {
            var written = GetFinalPathNameByHandleW(handle, target, required, form);

            return written is 0 || written >= required ? null : new string(target, 0, (int)written);
        }
    }

    /// <summary>What Windows calls the deepest part of a path that exists, and which part that was.</summary>
    /// <param name="path">The path. It need not exist.</param>
    /// <param name="walkLimit">How many levels the walk may climb. Each costs one open.</param>
    /// <returns>
    /// The final name, still with <see cref="ExtendedLengthPrefix"/>, and the ancestor it belongs to;
    /// or <see langword="null"/> and the ancestor the walk gave up on.
    /// </returns>
    /// <remarks>
    /// <para>
    /// It climbs only while the answer is that the name does not exist. A part that does not exist
    /// cannot be a link, so an unaliased ancestor proves the whole path unaliased. Any other failure,
    /// such as a denied access, stops the walk with <see langword="null"/>: climbing on would turn
    /// "unknown" into a confident answer about another folder.
    /// </para>
    /// <para>
    /// Only for a path <see cref="Of"/> has found local. The limit bounds the number of opens and not
    /// how long one takes; see the class remarks.
    /// </para>
    /// </remarks>
    public static (string? Final, string Existing) DeepestExistingFinalName(string path, int walkLimit)
    {
        var candidate = path;
        string? final = null;

        for (var level = 0; level < walkLimit; level++)
        {
            final = FinalNameOf(candidate);

            if (final is not null || !NameDoesNotExist() || Path.GetDirectoryName(candidate) is not { } parent)
            {
                break;
            }

            candidate = parent;
        }

        return (final, candidate);
    }

    /// <summary>
    /// A path in the spelling Windows reports paths in, a drive letter with every link resolved, or why
    /// that could not be established.
    /// </summary>
    /// <param name="path">The path. It need not exist.</param>
    /// <param name="walkLimit">
    /// How many levels the walk may climb, for <see cref="DeepestExistingFinalName"/>.
    /// </param>
    /// <returns>The spelling, or <see langword="null"/> with a clause that says why not.</returns>
    /// <remarks>
    /// <para>
    /// Safe for a path of any shape, because it asks the three questions in the right order itself.
    /// Compare its answer, and never a path made by <c>Path.Combine</c>, with what
    /// <c>QueryFullProcessImageNameW</c> and its kind report.
    /// </para>
    /// <para>
    /// The reason matters to the caller, who has to tell "there is nothing there" from "it could not be
    /// asked".
    /// </para>
    /// </remarks>
    public static (string? Spelling, string? Why) DosSpellingOf(string path, int walkLimit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        // 1. Characters only. `\\?\C:\...` is no share but a long spelling of a local path, so it loses its
        // prefix for the volume question. CreateFileW takes either spelling.
        var probe = path;

        if (IsUncOrDeviceSpelling(path))
        {
            var afterPrefix = path.Length > 4 && path[1] is '\\' && path[2] is '?' or '.' && path[3] is '\\'
                ? path[4..]
                : null;

            if (afterPrefix is null || afterPrefix.StartsWith(SharePrefix, StringComparison.OrdinalIgnoreCase))
            {
                return (null, $"it is a UNC or device path, and asking the filesystem what it calls one can block for as long as the share takes to answer -- measured at 22,210 ms.");
            }

            probe = afterPrefix;
        }

        // 2. The drive letter only, still without opening anything: a letter mapped to a share, or one that
        // stands for a folder on such a letter.
        if (Through(probe).Kind is VolumeKind.Network)
        {
            return (null, $"drive '{probe[..2]}' leads to a network drive, so asking the filesystem what it calls that path can block for as long as the share takes to answer -- measured at 22,210 ms.");
        }

        // 3. Only now one folder open per level climbed.
        var (final, existing) = DeepestExistingFinalName(path, walkLimit);

        if (final is null)
        {
            return (null, $"the filesystem would not say what it calls '{existing}'.");
        }

        var stripped = final.StartsWith(ExtendedLengthPrefix, StringComparison.Ordinal)
            ? final[ExtendedLengthPrefix.Length..]
            : final;

        if (stripped.StartsWith(SharePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return (null, $"the filesystem calls '{existing}' the share '{final}', which has no drive-letter spelling to compare a reported path against.");
        }

        // The part that was cut off to find an existing ancestor goes back on.
        return (Rejoined(stripped, path, existing), null);
    }

    /// <summary>
    /// Puts the part of a path that does not exist yet back behind Windows' own name for the part that
    /// does.
    /// </summary>
    /// <param name="final">Windows' name for the ancestor, without <see cref="ExtendedLengthPrefix"/>.</param>
    /// <param name="path">The path that was asked about.</param>
    /// <param name="existing">The ancestor <see cref="DeepestExistingFinalName"/> answered for.</param>
    /// <returns>The whole path in Windows' spelling.</returns>
    /// <remarks>
    /// With exactly one separator between them. Windows ends the name of a volume's root with one and
    /// the rest begins with one, and a session recorded with two would not be found under the path its
    /// caller used.
    /// </remarks>
    public static string Rejoined(string final, string path, string existing)
    {
        var tail = existing.Length <= path.Length ? path.AsSpan(existing.Length).TrimStart(@"\/") : [];

        return tail.IsEmpty ? final : Path.Join(final, tail);
    }

    /// <summary>
    /// Whether the last failure was that the name does not exist, and nothing else. Ask it right after
    /// the call that failed.
    /// </summary>
    public static bool NameDoesNotExist() =>
        Marshal.GetLastPInvokeError() is ErrorFileNotFound or ErrorPathNotFound;

    private static unsafe string? QueryTarget(string device)
    {
        // Longer than any real target. A target that does not fit makes the call fail, and the caller reads
        // that as a drive that is not there.
        const int Capacity = 1024;
        var buffer = stackalloc char[Capacity];
        var written = QueryDosDeviceW(device, buffer, Capacity);

        // The answer is a list of strings separated by NUL. Only the first is the letter's target.
        return written is 0 ? null : new string(buffer);
    }

    // System32 only, on every P/Invoke in this repository (CA5392).
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetDriveTypeW(string lpRootPathName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint QueryDosDeviceW(string lpDeviceName, char* lpTargetPath, uint ucchMax);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint GetFinalPathNameByHandleW(SafeFileHandle hFile, char* lpszFilePath, uint cchFilePath, uint dwFlags);
}

/// <summary>What a drive letter names.</summary>
/// <param name="Kind">What kind of volume it is.</param>
/// <param name="SubstitutedFor">
/// The path that a <c>subst</c> letter stands for, without the <c>\??\</c> prefix. One on a share, which is
/// <see cref="VolumeKind.Network"/>, has it as <c>\\host\share</c>. No other letter has one.
/// </param>
internal readonly record struct VolumeReading(VolumeKind Kind, string? SubstitutedFor);

/// <summary>What kind of volume a drive letter names.</summary>
internal enum VolumeKind
{
    /// <summary>An ordinary local volume.</summary>
    Local,

    /// <summary>A share behind a drive letter, as <c>net use</c> makes one.</summary>
    Network,

    /// <summary>Another folder behind a drive letter, as <c>subst</c> makes one. Local, and an alias.</summary>
    Substituted,

    /// <summary>The letter names nothing on this computer.</summary>
    NoSuchDrive,

    /// <summary>The path does not start with a drive letter and a separator.</summary>
    NotADriveLetter,
}
