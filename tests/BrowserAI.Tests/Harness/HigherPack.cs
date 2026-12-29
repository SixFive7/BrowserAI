// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.IO.Compression;
using System.Text;
using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The suite's pack once more, with a higher version: the update that an install of the suite's pack finds in
/// its feed.
/// </summary>
/// <remarks>
/// It is packed from the files of the pack the gate made, so it takes no second publish. BrowserAI reads its
/// version from its own program, and a program that still says the old one is an update that failed. So the
/// version is changed in the program too, in the one place it is read from.
/// </remarks>
internal static class HigherPack
{
    /// <summary>The files that <c>vpk</c> adds to every pack by itself.</summary>
    private static readonly string[] AddedByThePacker = ["sq.version", "Squirrel.exe"];

    /// <summary>What the packer's own starter for the program ends in.</summary>
    private const string StarterSuffix = "_ExecutionStub.exe";

    /// <summary>The folder of a package that holds the program's files.</summary>
    private const string ProgramFolder = "lib/app/";

    /// <summary>The longest text whose length the metadata keeps in one byte.</summary>
    private const int LongestShortText = 63;

    /// <summary>Packs the update into a feed and gives its version.</summary>
    /// <param name="feed">The feed's folder.</param>
    /// <param name="scratch">A folder for the files that are packed.</param>
    public static async Task<string> PackAsync(string feed, string scratch)
    {
        var package = ReleaseLayout.FullPackage(test: true)
            ?? throw new InvalidOperationException($"There is no {ReleaseLayout.TestPackId} package under {ReleaseLayout.TestDirectory}, so there is nothing to pack an update from.");
        var installed = PublishedSlice.BakedVersion();
        var version = VersionAfter(installed);
        var files = Path.Combine(scratch, "files");

        await UnpackAsync(package.FullName, files);

        var program = Path.Combine(files, RegistrationTarget.AppFileName);
        var bytes = await File.ReadAllBytesAsync(program);

        if (ChangeVersion(bytes, installed, version) is 0)
        {
            throw new InvalidDataException(
                $"The version {installed} is not found in {RegistrationTarget.AppFileName} the way a program compiled by NativeAOT keeps a text, so no update can be made from it. Look how BuildVersion.Current reads it in this SDK.");
        }

        await File.WriteAllBytesAsync(program, bytes);

        // The release script's own arguments, without the portable archive. The installer that comes along is not
        // used: vpk refuses to leave out both.
        var exit = await Vpk.RunAsync(
        [
            "pack",
            "--packId", ReleaseLayout.TestPackId,
            "--packVersion", version,
            "--packDir", files,
            "--packTitle", ReleaseLayout.TestPackTitle,
            "--packAuthors", ReleaseLayout.TestPackTitle,
            "--channel", ReleaseLayout.Channel,
            "--outputDir", feed,
            "--icon", Path.Combine(RepositoryLayout.Root.FullName, "assets", "BrowserAI.ico"),
            "--mainExe", RegistrationTarget.AppFileName,
            "--shortcuts", "StartMenuRoot",
            "--delta", "None",
            "--noPortable",
        ]);

        return exit is 0
            ? version
            : throw new InvalidOperationException($"vpk ended with {exit} while it packed {version}, so there is no update to install. What it said is in this test's output.");
    }

    /// <summary>A higher version of the same length, which a program's metadata has room for.</summary>
    /// <remarks>
    /// Of a pre-release the first letter of its label is raised, and of a release the last number that has room
    /// for it.
    /// </remarks>
    internal static string VersionAfter(string version)
    {
        ArgumentNullException.ThrowIfNull(version);

        var characters = version.ToCharArray();
        var label = version.IndexOf('-', StringComparison.Ordinal) + 1;

        if (label > 0)
        {
            if (label < characters.Length && characters[label] is >= 'a' and < 'z')
            {
                characters[label]++;
                return new string(characters);
            }
        }
        else
        {
            for (var at = characters.Length - 1; at >= 0; at--)
            {
                // Only the last digit of a number, so that no other digit has to change with it.
                if (characters[at] is >= '0' and < '9' && (at + 1 == characters.Length || characters[at + 1] is '.'))
                {
                    characters[at]++;
                    return new string(characters);
                }
            }
        }

        throw new ArgumentException($"There is no higher version of the same length after '{version}'.", nameof(version));
    }

    /// <summary>
    /// Changes the version in a program compiled by NativeAOT, and gives the number of places it was found in.
    /// </summary>
    /// <remarks>
    /// The metadata keeps an attribute's text as its length, doubled, in one byte, and then the text in UTF-8.
    /// The version stands in the program in other forms as well, such as Windows' version resource, which
    /// BrowserAI does not read.
    /// </remarks>
    internal static int ChangeVersion(byte[] program, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);

        if (from.Length != to.Length || from.Length > LongestShortText)
        {
            throw new ArgumentException($"'{to}' does not fit where '{from}' stands.", nameof(to));
        }

        var old = AsMetadata(from);
        var changed = AsMetadata(to);
        var rest = program.AsSpan();
        var found = 0;

        for (var at = rest.IndexOf(old); at >= 0; at = rest.IndexOf(old))
        {
            changed.CopyTo(rest[at..]);
            rest = rest[(at + old.Length)..];
            found++;
        }

        return found;
    }

    private static byte[] AsMetadata(string text) => [(byte)(text.Length * 2), .. Encoding.UTF8.GetBytes(text)];

    /// <summary>Unpacks the program's own files, without those the packer adds again.</summary>
    private static async Task UnpackAsync(string package, string folder)
    {
        await using var archive = await ZipFile.OpenReadAsync(package);

        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;

        foreach (var entry in archive.Entries)
        {
            if (!entry.FullName.StartsWith(ProgramFolder, StringComparison.Ordinal))
            {
                continue;
            }

            var name = entry.FullName[ProgramFolder.Length..];

            if (AddedByThePacker.Contains(name, StringComparer.OrdinalIgnoreCase) || name.EndsWith(StarterSuffix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var path = Path.GetFullPath(Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar)));

            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"'{entry.FullName}' in {package} lies outside the folder it is unpacked to.");
            }

            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            await using var from = await entry.OpenAsync();
            await using var to = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 81920, FileOptions.Asynchronous);

            await from.CopyToAsync(to);
        }
    }
}
