// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Runtime;

namespace BrowserAI.Updates;

/// <summary>What the record of the last update check said when it was read.</summary>
/// <param name="At">When the last check started, or <see langword="null"/> when there is no usable record.</param>
/// <param name="Unreadable">Why a record that exists could not be used, or <see langword="null"/>.</param>
internal readonly record struct UpdateCheckStampReading(DateTimeOffset? At, string? Unreadable);

/// <summary>
/// Where the background keeps the time of its last update check. Velopack keeps none, so this record
/// alone carries the rate limit across a restart.
/// </summary>
internal interface IUpdateCheckStamp
{
    /// <summary>Where the record is, for the log.</summary>
    string Where { get; }

    /// <summary>When the last check started, or why that is not known.</summary>
    Task<UpdateCheckStampReading> ReadAsync();

    /// <summary>Records that a check started at <paramref name="at"/>.</summary>
    /// <exception cref="IOException">The record could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The record could not be written.</exception>
    Task WriteAsync(DateTimeOffset at);
}

/// <summary>The record of the last update check: one line with a time, in a file under the data root.</summary>
/// <remarks>
/// Not in the install root, which a repair install empties. A file that holds no time makes the core
/// check at once: a wrong answer here costs one check too many, never one too few.
/// </remarks>
/// <param name="path">The file.</param>
internal sealed class UpdateCheckStampFile(string path) : IUpdateCheckStamp
{
    /// <summary>The record's file name, directly under the data root.</summary>
    public const string FileName = "last-update-check.txt";

    /// <summary>The longest part of an unreadable record that a log line quotes.</summary>
    private const int QuotedLength = 40;

    /// <inheritdoc />
    public string Where => path;

    /// <summary>The record for one data root.</summary>
    public static UpdateCheckStampFile In(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        return new UpdateCheckStampFile(Path.Combine(dataRoot, FileName));
    }

    /// <inheritdoc />
    public async Task<UpdateCheckStampReading> ReadAsync()
    {
        string text;

        try
        {
            text = await File.ReadAllTextAsync(path).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return default;
        }
        catch (DirectoryNotFoundException)
        {
            return default;
        }
        catch (IOException failure)
        {
            return new UpdateCheckStampReading(null, failure.Message);
        }
        catch (UnauthorizedAccessException failure)
        {
            return new UpdateCheckStampReading(null, failure.Message);
        }

        var line = text.Trim();

        return DateTimeOffset.TryParseExact(line, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? new UpdateCheckStampReading(at, null)
            : new UpdateCheckStampReading(null, $"it holds '{Quoted(line)}', which is not a time");
    }

    /// <inheritdoc />
    /// <remarks>Written beside itself and moved into place, so a reader never meets half a line.</remarks>
    public async Task WriteAsync(DateTimeOffset at)
    {
        var temporary = path + ".partial";

        await File.WriteAllTextAsync(temporary, at.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) + "\n").ConfigureAwait(false);
        await FileSystemThread.ReplaceFileAsync(temporary, path).ConfigureAwait(false);
    }

    /// <summary>Enough of an unreadable record to recognise it, and no more.</summary>
    private static string Quoted(string line) =>
        line.Length <= QuotedLength ? line : line[..QuotedLength] + "...";
}
