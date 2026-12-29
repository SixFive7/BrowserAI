// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;
using BrowserAI.Runtime;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The <c>current\</c> folder of an installed BrowserAI, made out of bytes. The product checks the
/// file it registers, so a test about registration needs one that is there.
/// </summary>
/// <remarks>
/// The files are PE headers and no programs. <see cref="PeSubsystem"/> reads a few bytes at fixed
/// offsets, so a test can make a console binary, a Windows one or no PE file at all, without a
/// publish. <c>ReleaseScriptTests</c> runs the same reader on the real binaries.
/// </remarks>
internal static class InstalledLayout
{
    /// <summary>
    /// The MCP server's file name in older builds. No build ships it, but registrations still name
    /// it; RegisterAI replaces such an entry of ours at the next register.
    /// </summary>
    public const string RetiredServerFileName = "BrowserAI.Server.exe";

    /// <summary>
    /// Makes <c>current\</c> with the one executable, and returns its path, which is what a hook
    /// runs as.
    /// </summary>
    public static async Task<string> CreateAsync(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);

        var current = Directory.CreateDirectory(
            Path.Combine(root, RegistrationTarget.CurrentDirectoryName));

        var app = Path.Combine(current.FullName, RegistrationTarget.AppFileName);

        await WritePortableExecutableAsync(app, PeSubsystem.WindowsGui);

        return app;
    }

    /// <summary>
    /// Makes <c>current\</c> with a Windows executable under another name and no
    /// <c>BrowserAI.exe</c>, so that the file to register is missing. It returns the path of that
    /// executable.
    /// </summary>
    public static async Task<string> CreateUnderAnotherNameAsync(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);

        var current = Directory.CreateDirectory(
            Path.Combine(root, RegistrationTarget.CurrentDirectoryName));

        var renamed = Path.Combine(current.FullName, "BrowserAI.Renamed.exe");
        await WritePortableExecutableAsync(renamed, PeSubsystem.WindowsGui);

        return renamed;
    }

    /// <summary>The path of the executable to register, whether or not it is there.</summary>
    public static string ServerIn(string root) =>
        Path.Combine(root, RegistrationTarget.CurrentDirectoryName, RegistrationTarget.AppFileName);

    /// <summary>
    /// Writes the smallest file whose PE header can be read and gives this subsystem. It is PE32+,
    /// as a win-x64 publish is, and cannot be run.
    /// </summary>
    public static async Task WritePortableExecutableAsync(string path, int subsystem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        // The DOS header, the PE signature, the COFF header of 20 bytes, and the optional header up
        // to Subsystem at +68.
        const int PeHeaderAt = 0x80;
        const int OptionalAt = PeHeaderAt + 4 + 20;
        const int SubsystemAt = OptionalAt + 68;

        var bytes = new byte[SubsystemAt + 2];

        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';

        // e_lfanew, little-endian.
        bytes[0x3C] = PeHeaderAt;

        bytes[PeHeaderAt] = (byte)'P';
        bytes[PeHeaderAt + 1] = (byte)'E';

        // The magic of the optional header: PE32+.
        bytes[OptionalAt] = 0x0B;
        bytes[OptionalAt + 1] = 0x02;

        bytes[SubsystemAt] = (byte)(subsystem & 0xFF);
        bytes[SubsystemAt + 1] = (byte)((subsystem >> 8) & 0xFF);

        await File.WriteAllBytesAsync(path, bytes);
    }

    public static async Task WriteSomethingThatIsNotAnExecutableAsync(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        await File.WriteAllTextAsync(path, "This is not an executable. It is a text file wearing an executable's name.\n");
    }
}
