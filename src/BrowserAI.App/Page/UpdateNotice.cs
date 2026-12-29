// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;

namespace BrowserAI.App.Page;

/// <summary>The version an update installed, and whether the person has opened or dismissed what is new in it.</summary>
internal sealed record UpdateNotice(string Version, bool Seen);

/// <summary>The record of the after-update notice: one line in a file under the data root.</summary>
/// <remarks>
/// <para>
/// The notice shows until the person opens the changelog page or dismisses it, and comes back only when
/// a newer version is installed. The background remembers that, because a person can open the page in
/// another browser, and the listener can get another port, where a browser remembers nothing.
/// </para>
/// <para>
/// The file is not in the install root, because an update replaces <c>current\</c> there. It holds the
/// version and a word, <c>2.0.0 waiting</c> or <c>2.0.0 seen</c>. A file that holds anything else
/// counts as no record, and the notice then shows only after the next update.
/// </para>
/// </remarks>
internal static class UpdateNoticeFile
{
    public const string FileName = "update-notice.txt";

    private const string Waiting = "waiting";

    private const string Seen = "seen";

    /// <summary>Reads the record, or <see langword="null"/> where there is none or it cannot be read.</summary>
    public static async Task<UpdateNotice?> ReadAsync(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);

        string text;

        try
        {
            text = await File.ReadAllTextAsync(Path.Combine(dataRoot, FileName)).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var parts = text.Trim().Split(' ');

        return parts is [{ Length: > 0 } version, Waiting or Seen]
            ? new UpdateNotice(version, string.Equals(parts[1], Seen, StringComparison.Ordinal))
            : null;
    }

    /// <summary>Writes the record beside itself and then moves it into place.</summary>
    /// <remarks>
    /// The move waits for a reader that holds the file (<see cref="FileSystemThread.ReplaceFileAsync"/>).
    /// Without that wait a read at that instant makes the write fail, and a notice marked seen comes back
    /// after the next start.
    /// </remarks>
    /// <exception cref="IOException">The record could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The record could not be written.</exception>
    public static async Task WriteAsync(string dataRoot, UpdateNotice notice)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        ArgumentNullException.ThrowIfNull(notice);

        var path = Path.Combine(dataRoot, FileName);
        var temporary = path + ".partial";

        _ = await FileSystemThread.CreateDirectoryAsync(dataRoot).ConfigureAwait(false);
        await File.WriteAllTextAsync(temporary, notice.Version + " " + (notice.Seen ? Seen : Waiting) + "\n").ConfigureAwait(false);
        await FileSystemThread.ReplaceFileAsync(temporary, path).ConfigureAwait(false);
    }
}
