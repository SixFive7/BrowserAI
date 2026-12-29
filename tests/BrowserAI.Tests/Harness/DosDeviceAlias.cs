// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.InteropServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A real drive letter, defined for this logon session: a <c>subst</c> or a mapped network drive.
/// </summary>
/// <remarks>
/// <para>
/// <c>DefineDosDeviceW</c> is what <c>subst</c> calls, and with <c>DDD_RAW_TARGET_PATH</c> it
/// writes the same link as <c>net use</c>, so <c>GetDriveTypeW</c> answers <c>DRIVE_REMOTE</c>. It
/// needs no administrator rights, contacts no server, and the letter goes with
/// <see cref="Dispose"/>.
/// </para>
/// <para>
/// Letters are taken upward from E:, while <c>SessionIndexTests.FirstUnmountedDriveLetter</c>
/// searches downward from Z:, so that the two do not meet when they run at the same time.
/// </para>
/// </remarks>
internal sealed partial class DosDeviceAlias : IDisposable
{
    private const uint RawTargetPath = 0x00000001;
    private const uint RemoveDefinition = 0x00000002;

    private static readonly Lock Gate = new();

    private bool _removed;

    private DosDeviceAlias(string letter, string target)
    {
        Letter = letter;
        Target = target;
    }

    /// <summary>The device name, such as <c>X:</c>, without a backslash.</summary>
    public string Letter { get; }

    /// <summary>What the letter was defined as.</summary>
    public string Target { get; }

    public string Root => Letter + @"\";

    /// <summary>A <c>subst</c>: a letter that stands for a local folder, or for a share written as <c>\\host\share</c>.</summary>
    public static DosDeviceAlias Substituting(string directory) => Define(directory, raw: false);

    /// <summary>
    /// A mapped network drive: a letter that resolves through the SMB redirector.
    /// </summary>
    /// <param name="hostAndShare">
    /// The <c>host\share</c> part. Name one that fails fast: a dead host name costs more than
    /// twenty seconds if a test ever reaches it.
    /// </param>
    public static DosDeviceAlias MappedTo(string hostAndShare) =>
        Define($@"\Device\LanmanRedirector\;{{letter}}0000000000012345\{hostAndShare}", raw: true);

    public string PathTo(string relative) => Root + relative;

    /// <inheritdoc />
    public void Dispose()
    {
        string? surviving;

        lock (Gate)
        {
            if (_removed)
            {
                return;
            }

            // IntPtr.Zero and not a null string: a null that is marshalled from a string parameter
            // leaves the definition in place and still returns TRUE. The removal is checked below,
            // because a leaked letter stays on the machine.
            _ = DefineDosDeviceW(RemoveDefinition, Letter, IntPtr.Zero);
            _removed = true;

            // Read back before the lock is let go: another test can take the letter as soon as it
            // is free.
            surviving = TargetOf(Letter);
        }

        if (surviving is not null)
        {
            throw new InvalidOperationException(
                $"The alias '{Letter}' -> '{Target}' could not be removed and is still defined as '{surviving}'. Remove it before running this suite again: subst {Letter} /d.");
        }
    }

    private static DosDeviceAlias Define(string target, bool raw)
    {
        lock (Gate)
        {
            foreach (var candidate in "EFGHIJKLMNOPQRSTUVWXYZ")
            {
                var letter = $"{candidate}:";

                if (TargetOf(letter) is not null)
                {
                    continue;
                }

                var resolved = target.Replace("{letter}", letter, StringComparison.Ordinal);

                if (!DefineDosDeviceW(raw ? RawTargetPath : 0, letter, resolved))
                {
                    throw new InvalidOperationException(
                        $"DefineDosDeviceW could not define '{letter}' as '{resolved}' (error {Marshal.GetLastPInvokeError()}). This test proves nothing without a real alias.");
                }

                // Checked, because with a letter that holds something else every test proves
                // nothing. A definition that is not raw reads back with `\??\` in front, the object
                // manager's prefix for a DOS path, which is also how VolumeIdentity knows a subst.
                var stored = raw ? resolved : @"\??\" + (resolved.StartsWith(@"\\", StringComparison.Ordinal) ? @"UNC\" + resolved[2..] : resolved);
                var actual = TargetOf(letter);

                return string.Equals(actual, stored, StringComparison.Ordinal)
                    ? new DosDeviceAlias(letter, stored)
                    : throw new InvalidOperationException(
                        $"'{letter}' was defined as '{resolved}' and reads back as '{actual ?? "(nothing)"}' rather than as '{stored}'.");
            }
        }

        throw new InvalidOperationException(
            "Every drive letter from E: to Z: is already defined, so a drive-letter alias cannot be created on this machine.");
    }

    /// <summary>
    /// What the letter stands for now, or <see langword="null"/> when nothing is defined on it.
    /// </summary>
    /// <remarks>
    /// It refuses a caller that does not hold <see cref="Gate"/>, because outside the lock the
    /// letter may already be another test's.
    /// </remarks>
    private static unsafe string? TargetOf(string letter)
    {
        if (!Gate.IsHeldByCurrentThread)
        {
            throw new InvalidOperationException(
                "A drive letter was read outside the lock that hands the letters out, so what it stands for may be another arm's alias.");
        }

        const int Capacity = 1024;
        var buffer = stackalloc char[Capacity];

        return QueryDosDeviceW(letter, buffer, Capacity) is 0 ? null : new string(buffer);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DefineDosDeviceW(uint dwFlags, string lpDeviceName, string lpTargetPath);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DefineDosDeviceW(uint dwFlags, string lpDeviceName, IntPtr lpTargetPath);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint QueryDosDeviceW(string lpDeviceName, char* lpTargetPath, uint ucchMax);
}
