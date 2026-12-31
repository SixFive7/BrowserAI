// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Runtime;

/// <summary>What kind of executable a file is, read out of its own PE optional header.</summary>
/// <remarks>
/// <para>
/// Windows gives a file of subsystem 3 a console and one of subsystem 2 none, whatever its name,
/// so registration trusts this field and not the file name (<see cref="Registration.RegistrationTarget"/>).
/// </para>
/// <para>
/// Read as bytes and not through Win32, so it also works on a file that cannot be loaded or a
/// header a test wrote. It answers <see langword="null"/> for anything it cannot read: neither
/// that nor a file of the wrong kind may be registered.
/// </para>
/// </remarks>
internal static class PeSubsystem
{
    /// <summary>A Windows-subsystem binary: the loader never gives it a console.</summary>
    public const int WindowsGui = 2;

    /// <summary>A console-subsystem binary: the loader always gives it one.</summary>
    public const int WindowsCui = 3;

    /// <summary>Where the DOS header holds the offset of the PE signature.</summary>
    private const int LfaNewOffset = 0x3C;

    /// <summary>From the PE signature to the optional header: four signature bytes and a twenty-byte COFF file header.</summary>
    private const int OptionalHeaderOffset = 4 + 20;

    /// <summary>
    /// Where <c>Subsystem</c> sits inside the optional header, for PE32 and PE32+ alike: PE32+ widens
    /// <c>ImageBase</c> by four bytes and drops the four bytes of <c>BaseOfData</c>.
    /// </summary>
    private const int SubsystemOffset = 68;

    /// <summary>The smallest file that holds a DOS header.</summary>
    private const long SmallestPossible = LfaNewOffset + 4;

    /// <summary>The subsystem the file at <paramref name="path"/> declares, or <see langword="null"/> when it declares none this can read.</summary>
    /// <param name="path">The file.</param>
    /// <param name="patience">
    /// How long a file that Windows refuses is tried again, for a caller whose wrong answer would last. By default it is
    /// tried once.
    /// </param>
    /// <param name="clock">What that is counted on, or <see langword="null"/> for the PC's clock.</param>
    public static async Task<int?> OfAsync(string path, TimeSpan patience = default, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        clock ??= TimeProvider.System;

        var began = clock.GetTimestamp();
        var delay = SessionTimes.RenameRetryFirstDelayMilliseconds;

        while (true)
        {
            try
            {
                return await ReadAsync(path).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // A file that cannot be read may not be registered, the same as a file of the wrong kind.
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
#pragma warning restore CA1031
            {
                // A file that is not there, or that ends too early, is no refusal.
                if (failure is NotSupportedException or ArgumentException or FileNotFoundException or DirectoryNotFoundException or EndOfStreamException
                    || clock.GetElapsedTime(began) >= patience)
                {
                    return null;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(delay), clock).ConfigureAwait(false);
            delay = Math.Min(delay * 2, SessionTimes.RenameRetryLongestDelayMilliseconds);
        }
    }

    /// <summary>One read, which throws when Windows refuses the file.</summary>
    private static async Task<int?> ReadAsync(string path)
    {
        using var file = File.OpenHandle(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            FileOptions.Asynchronous);

        var length = RandomAccess.GetLength(file);

        if (length < SmallestPossible)
        {
            return null;
        }

        // "MZ", checked before the offset is believed: in a file that is not a PE those are four
        // arbitrary bytes.
        if (await ReadUInt16Async(file, 0).ConfigureAwait(false) is not 0x5A4D)
        {
            return null;
        }

        var peHeader = await ReadUInt32Async(file, LfaNewOffset).ConfigureAwait(false);

        if (peHeader is 0 or > (uint)(int.MaxValue - OptionalHeaderOffset - SubsystemOffset - 2))
        {
            return null;
        }

        // "PE\0\0".
        if (await ReadUInt32Async(file, (long)peHeader).ConfigureAwait(false) is not 0x0000_4550)
        {
            return null;
        }

        var optional = (long)peHeader + OptionalHeaderOffset;

        if (length < optional + SubsystemOffset + 2)
        {
            return null;
        }

        // PE32 and PE32+. In anything else Subsystem is not at the offset below.
        if (await ReadUInt16Async(file, optional).ConfigureAwait(false) is not (0x010B or 0x020B))
        {
            return null;
        }

        return await ReadUInt16Async(file, optional + SubsystemOffset).ConfigureAwait(false);
    }

    private static async Task<ushort> ReadUInt16Async(SafeFileHandle file, long offset)
    {
        var buffer = new byte[2];
        await FillAsync(file, buffer, offset).ConfigureAwait(false);
        return (ushort)(buffer[0] | (buffer[1] << 8));
    }

    private static async Task<uint> ReadUInt32Async(SafeFileHandle file, long offset)
    {
        var buffer = new byte[4];
        await FillAsync(file, buffer, offset).ConfigureAwait(false);
        return (uint)(buffer[0] | (buffer[1] << 8) | (buffer[2] << 16) | (buffer[3] << 24));
    }

    /// <summary>
    /// Fills the buffer from an absolute offset, or throws. One read is not enough: a short one would
    /// leave zeros, and zero is a real value of <c>Subsystem</c>.
    /// </summary>
    private static async Task FillAsync(SafeFileHandle file, Memory<byte> buffer, long offset)
    {
        while (!buffer.IsEmpty)
        {
            var read = await RandomAccess.ReadAsync(file, buffer, offset).ConfigureAwait(false);

            if (read is 0)
            {
                throw new EndOfStreamException();
            }

            buffer = buffer[read..];
            offset += read;
        }
    }
}
