// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;

namespace BrowserAI.Hosting;

/// <summary>
/// Reads and replaces a small text file that BrowserAI keeps between starts. What a missing or an unreadable
/// file means, and what the text has to look like, is for the record that is kept in it.
/// </summary>
internal static class TextRecord
{
    /// <summary>
    /// The text of a file, or why it cannot be read. Both are <see langword="null"/> when the file or its folder
    /// is not there.
    /// </summary>
    public static async Task<(string? Text, string? Unreadable)> ReadAsync(string path)
    {
        try
        {
            return (await File.ReadAllTextAsync(path).ConfigureAwait(false), null);
        }
        catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
        {
            return default;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return (null, failure.Message);
        }
    }

    /// <summary>
    /// Writes the text beside the file and moves it into place, so that a reader never meets half of it. The move
    /// waits for a reader that has the old file open (<see cref="FileSystemThread.ReplaceFileAsync"/>).
    /// </summary>
    /// <param name="path">The file, in a folder that exists.</param>
    /// <param name="text">All that the file holds from now on.</param>
    /// <param name="patience">How long a reader is waited for, or <see langword="null"/> for as long as that move waits by itself.</param>
    /// <exception cref="IOException">The file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be written.</exception>
    public static async Task WriteAsync(string path, string text, TimeSpan? patience = null)
    {
        var temporary = path + ".partial";

        await File.WriteAllTextAsync(temporary, text).ConfigureAwait(false);
        await FileSystemThread.ReplaceFileAsync(temporary, path, patience).ConfigureAwait(false);
    }
}
