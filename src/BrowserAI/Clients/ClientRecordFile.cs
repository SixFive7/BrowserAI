// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Runtime;

namespace BrowserAI.Clients;

/// <summary>Reads a client's own records: opened read-only, read, and closed again at once.</summary>
/// <remarks>
/// The client writes and deletes these files while BrowserAI reads them, so every open shares read, write and
/// delete, and none is kept. A file that is absent, refused, or gone halfway answers <see langword="null"/>
/// or nothing, and the caller tries its next source.
/// </remarks>
internal static class ClientRecordFile
{
    /// <summary>The reads as the product makes them.</summary>
    public static ClientRecordAccess Files { get; } = new(ReadAllAsync, ReadEndsAsync, FoldersIn, ReadHeadAsync, FilesUnder, CodexState.TitleOfAsync);

    /// <summary>The first bytes of a file, as UTF-8 text, or <see langword="null"/> when it is empty or cannot be read.</summary>
    public static async Task<string?> ReadHeadAsync(string path, int bytes) => (await ReadAsync(path, bytes, tailToo: false).ConfigureAwait(false))?.Head;

    /// <summary>The files in a folder and up to three folders deep whose names match a pattern, in ordinal order; none when it cannot be read.</summary>
    /// <remarks>
    /// Three deep is what Codex needs, which keeps a rollout under a year, a month and a day. The limit also
    /// keeps a junction under the folder from sending the walk on without end.
    /// </remarks>
    /// <param name="folder">The folder.</param>
    /// <param name="pattern">A file name pattern, <c>*</c> its only wildcard.</param>
    /// <returns>Their full paths.</returns>
    public static IReadOnlyList<string> FilesUnder(string folder, string pattern)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return [];
            }

            var found = FileSystemThread.Here.Files(folder, pattern, new EnumerationOptions
            {
                RecurseSubdirectories = true,
                MaxRecursionDepth = 3,
                IgnoreInaccessible = true,
                MatchCasing = MatchCasing.CaseInsensitive,
            }).ToList();

            found.Sort(StringComparer.Ordinal);
            return found;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    /// <summary>The whole of a small file, as UTF-8 text, or <see langword="null"/> when it cannot be read.</summary>
    public static async Task<string?> ReadAllAsync(string path)
    {
        try
        {
            using var reader = new StreamReader(Open(path), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), detectEncodingFromByteOrderMarks: true);

            return await reader.ReadToEndAsync().ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The first and the last bytes of a file, each as UTF-8 text.</summary>
    /// <param name="path">The file.</param>
    /// <param name="window">How many bytes of each end.</param>
    /// <returns>
    /// Both ends; the same text twice when the file is no longer than the window; <see langword="null"/> when it is
    /// empty or cannot be read.
    /// </returns>
    public static Task<(string Head, string Tail)?> ReadEndsAsync(string path, int window) => ReadAsync(path, window, tailToo: true);

    /// <summary>The folders directly inside a folder, or none when it cannot be read.</summary>
    public static IReadOnlyList<string> FoldersIn(string path)
    {
        try
        {
            return Directory.Exists(path) ? FileSystemThread.Here.Directories(path) : [];
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    /// <summary>The first bytes of a file and, when they are asked for and the file is longer, its last.</summary>
    /// <param name="path">The file.</param>
    /// <param name="window">How many bytes of each end.</param>
    /// <param name="tailToo">
    /// Whether the last bytes are read. A reader that needs only the first asks for no more, because a second read can fail
    /// on a file that is being cut short, and take the first with it.
    /// </param>
    /// <returns>Both ends, the first twice when that is all; <see langword="null"/> when the file is empty or cannot be read.</returns>
    private static async Task<(string Head, string Tail)?> ReadAsync(string path, int window, bool tailToo)
    {
        try
        {
            var stream = Open(path);

            await using var opened = stream.ConfigureAwait(false);
            var length = stream.Length;
            var buffer = new byte[(int)Math.Min(window, length)];
            var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false).ConfigureAwait(false);

            if (read is 0)
            {
                return null;
            }

            var head = Encoding.UTF8.GetString(buffer, 0, read);

            if (!tailToo || length <= window)
            {
                return (head, head);
            }

            stream.Position = length - window;

            var tailRead = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false).ConfigureAwait(false);

            return (head, Encoding.UTF8.GetString(buffer, 0, tailRead));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Opens a record beside its writer.</summary>
    private static FileStream Open(string path) => new(path, new FileStreamOptions
    {
        Mode = FileMode.Open,
        Access = FileAccess.Read,
        Share = FileShare.ReadWrite | FileShare.Delete,
        BufferSize = 0,
        Options = FileOptions.Asynchronous,
    });
}

/// <summary>How a reader of a client's records reaches the files. The tests wrap these to hand it a record torn by a write.</summary>
/// <param name="ReadAll">The whole of a small file, or <see langword="null"/>.</param>
/// <param name="ReadEnds">The first and the last bytes of a file, or <see langword="null"/>.</param>
/// <param name="FoldersIn">The folders directly inside a folder.</param>
/// <param name="ReadHead">The first bytes of a file, or <see langword="null"/>.</param>
/// <param name="FilesUnder">The files under a folder whose names match a pattern.</param>
/// <param name="StateTitle">A Codex thread's first message from Codex's state database, or <see langword="null"/>.</param>
internal sealed record ClientRecordAccess(
    Func<string, Task<string?>> ReadAll,
    Func<string, int, Task<(string Head, string Tail)?>> ReadEnds,
    Func<string, IReadOnlyList<string>> FoldersIn,
    Func<string, int, Task<string?>> ReadHead,
    Func<string, string, IReadOnlyList<string>> FilesUnder,
    Func<string, string, Task<string?>> StateTitle);
