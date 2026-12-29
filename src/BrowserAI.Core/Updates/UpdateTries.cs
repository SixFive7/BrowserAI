// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Runtime;

namespace BrowserAI.Updates;

/// <summary>The last try to install one version.</summary>
/// <param name="Version">The version, as the update source names it.</param>
/// <param name="Count">How many tries of that version there have been in a row, one or more.</param>
/// <param name="At">When the last of them handed the package to the installer.</param>
internal sealed record UpdateTry(string Version, int Count, DateTimeOffset At)
{
    /// <summary>The try that follows this record: one more of the same version, or the first of another.</summary>
    public static UpdateTry After(UpdateTry? last, string version, DateTimeOffset at) =>
        new(version, last is not null && last.IsOf(version) && last.Count < int.MaxValue ? last.Count + 1 : 1, at);

    /// <summary>Whether this is a try of a version, without regard to case, as the update core compares versions.</summary>
    public bool IsOf(string version) => string.Equals(Version, version, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Until when that version is not installed unasked, or <see langword="null"/> when it may be now. A
    /// try later than now makes nothing wait: a clock was set back, and a wait counted from it could last
    /// for as long as the clock was wrong.
    /// </summary>
    public DateTimeOffset? WaitsUntil(DateTimeOffset now) =>
        At <= now && UpdateBudgets.FailedUpdateWait(Count) is var wait && now - At < wait ? At + wait : null;
}

/// <summary>What the record of the last try said when it was read.</summary>
/// <param name="Last">The try, or <see langword="null"/> when there is no usable record.</param>
/// <param name="Unreadable">Why a record that exists could not be used, or <see langword="null"/>.</param>
internal readonly record struct UpdateTriesReading(UpdateTry? Last, string? Unreadable);

/// <summary>Where the background keeps its last try to install an update.</summary>
/// <remarks>
/// Every try ends the process that made it. When the updater cannot replace the program folder,
/// because a program outside BrowserAI has something in it open, it starts the old version again, and
/// that one finds the same package. Without this record it would hand it over again at once, about
/// every fifteen seconds. It is written before the hand-over, so that a try nobody comes back from is
/// recorded as well, and the version that installs removes it.
/// </remarks>
internal interface IUpdateTries
{
    /// <summary>Where the record is, for the log.</summary>
    string Where { get; }

    /// <summary>The last try, or why it is not known.</summary>
    Task<UpdateTriesReading> ReadAsync();

    /// <summary>Records a try, in place of the one before.</summary>
    /// <exception cref="IOException">The record could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The record could not be written.</exception>
    Task WriteAsync(UpdateTry made);

    /// <summary>Removes the record, which is no failure when there is none.</summary>
    /// <exception cref="IOException">The record could not be removed.</exception>
    /// <exception cref="UnauthorizedAccessException">The record could not be removed.</exception>
    Task ForgetAsync();
}

/// <summary>
/// The record of the last try: the version, the number of tries and the time of the last, on one line
/// in a file under the data root. Not in the install root, which an update replaces. A file that does
/// not hold those makes nothing wait.
/// </summary>
/// <param name="path">The file.</param>
internal sealed class UpdateTriesFile(string path) : IUpdateTries
{
    /// <summary>The record's file name, directly under the data root.</summary>
    public const string FileName = "update-tries.txt";

    /// <summary>The longest part of an unreadable record that a log line quotes.</summary>
    private const int QuotedLength = 60;

    /// <inheritdoc />
    public string Where => path;

    /// <summary>The record for one data root.</summary>
    public static UpdateTriesFile In(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        return new UpdateTriesFile(Path.Combine(dataRoot, FileName));
    }

    /// <inheritdoc />
    public async Task<UpdateTriesReading> ReadAsync()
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
            return new UpdateTriesReading(null, failure.Message);
        }
        catch (UnauthorizedAccessException failure)
        {
            return new UpdateTriesReading(null, failure.Message);
        }

        var line = text.Trim();

        return line.Split(' ') is [{ Length: > 0 } version, var tries, var time]
            && int.TryParse(tries, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            && count > 0
            && DateTimeOffset.TryParseExact(time, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                ? new UpdateTriesReading(new UpdateTry(version, count, at), null)
                : new UpdateTriesReading(null, $"it holds '{(line.Length <= QuotedLength ? line : line[..QuotedLength] + "...")}', which is not a version, a number of tries and a time");
    }

    /// <inheritdoc />
    /// <remarks>Written beside itself and moved into place, so a reader never meets half a line.</remarks>
    public async Task WriteAsync(UpdateTry made)
    {
        ArgumentNullException.ThrowIfNull(made);

        var temporary = path + ".partial";
        var line = string.Create(CultureInfo.InvariantCulture, $"{made.Version} {made.Count} {made.At.ToUniversalTime():O}\n");

        await File.WriteAllTextAsync(temporary, line).ConfigureAwait(false);
        await FileSystemThread.ReplaceFileAsync(temporary, path).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task ForgetAsync() => FileSystemThread.DeleteFileAsync(path);
}
