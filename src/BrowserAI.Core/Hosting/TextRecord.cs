// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;
using BrowserAI.Sessions;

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
    /// <remarks>
    /// A refusal is tried again for <see cref="SessionTimes.TextRecordPatience"/>. A move into place, a virus scanner
    /// and a backup each hold a file for a moment, and without the wait a switch that is on would count as off then.
    /// </remarks>
    /// <param name="path">The file.</param>
    /// <param name="clock">What that patience is counted on, or <see langword="null"/> for the PC's clock.</param>
    public static async Task<(string? Text, string? Unreadable)> ReadAsync(string path, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;

        var began = clock.GetTimestamp();
        var delay = SessionTimes.RenameRetryFirstDelayMilliseconds;

        while (true)
        {
            try
            {
                return (await File.ReadAllTextAsync(path).ConfigureAwait(false), null);
            }
            catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
            {
                return default;
            }
            catch (Exception held) when (held is UnauthorizedAccessException or IOException { IsSharingViolation: true } && clock.GetElapsedTime(began) < SessionTimes.TextRecordPatience)
            {
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                return (null, failure.Message);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(delay), clock).ConfigureAwait(false);
            delay = Math.Min(delay * 2, SessionTimes.RenameRetryLongestDelayMilliseconds);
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
