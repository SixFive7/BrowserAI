// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;

namespace BrowserAI.Logging;

/// <summary>
/// The process log's file: one a day, shared by every BrowserAI process on the computer and written
/// under a lock across processes.
/// </summary>
/// <remarks>
/// <para>
/// It appends and never truncates, because a start would otherwise delete the record of the crash
/// before it. Every record is written before the call returns, because a queue would lose the very
/// line that explains an abnormal end.
/// </para>
/// <para>
/// Every failure is swallowed and no network path is accepted: logging must never become the
/// outage. A day takes so many files and no more, or a fault that repeats would fill the disk. The
/// last of them are kept for warnings and errors, so that such a flood does not push out what
/// explains it.
/// </para>
/// <para>
/// A file that cannot be used costs no record: one that another program shares with nobody, or whose
/// lock a suspended BrowserAI holds. The record goes into the file with the next number. So records of
/// one time can stand in two files.
/// </para>
/// <para>
/// Nobody can delete today's file while a BrowserAI runs. Sharing deletion would let writers go on
/// into a file that no longer has a name, with every write reporting success. So
/// <see cref="SweepExpired"/> has to accept a refusal.
/// </para>
/// </remarks>
internal sealed class RollingFileWriter : ILogSink, IDisposable
{
    /// <summary>
    /// A file is closed and the next one begun before a record would take it past this size. Small
    /// enough to open in an editor.
    /// </summary>
    private const long MaxBytesPerFile = 8L * 1024 * 1024;

    /// <summary>How many files a day takes for records of every level.</summary>
    internal const int FilesForEverything = 12;

    /// <summary>How many files a day takes in all. Those past <see cref="FilesForEverything"/> are for warnings and errors.</summary>
    internal const int FilesForWarnings = 16;

    /// <summary>How many files in a row one record may find that cannot be opened. After that it is dropped, and the next one starts over.</summary>
    internal const int FilesTried = 3;

    /// <summary>How long a file is kept.</summary>
    private const int RetentionDays = ProcessBounds.ProcessLogRetentionDays;

    private const string FilePrefix = "browserai-";
    private const string FileSuffix = ".log";

    private readonly Lock _gate = new();
    private readonly string _directory;
    private readonly long _maxBytesPerFile;

    private SafeFileHandle? _handle;
    private SafeFileHandle? _lockHandle;
    private string _currentDay = string.Empty;
    private int _currentIndex;
    private bool _saidThatTheDayIsFull;
    private bool _disabled;

    /// <summary>Creates the writer and starts to delete expired files.</summary>
    /// <param name="directory">Where the log files live.</param>
    /// <param name="maxBytesPerFile">At what size a file is full. Only a test gives another one.</param>
    /// <param name="volumeOf">What a drive letter names. Only a test gives another reading.</param>
    public RollingFileWriter(string directory, long maxBytesPerFile = MaxBytesPerFile, Func<string, VolumeReading>? volumeOf = null)
    {
        _directory = directory;
        _maxBytesPerFile = maxBytesPerFile;

        // Before anything touches the folder: a share that does not answer costs 21 seconds for one call,
        // and this runs while BrowserAI starts. It reads the characters and what the drive letter names, and
        // opens nothing.
        if (VolumeIdentity.IsUncOrDeviceSpelling(directory) || (volumeOf ?? VolumeIdentity.Of)(directory).Kind is VolumeKind.Network)
        {
            RefusedNetworkDirectory = true;
            _disabled = true;
            return;
        }

        // On the file-system thread, because it lists and deletes. Nothing waits for it.
        Swept = FileSystemThread.RunAsync(SweepExpired);
    }

    /// <summary>
    /// The deletion of expired files that the constructor started, for a caller that waits for it.
    /// </summary>
    internal Task Swept { get; } = Task.CompletedTask;

    /// <summary>The file records are appended to now, or <see langword="null"/> when none is open.</summary>
    public string? CurrentFile { get; private set; }

    /// <summary>
    /// Where a person finds what was logged at a moment: the last file of that day, or the folder when it has none
    /// (any more).
    /// </summary>
    /// <remarks>
    /// The day counts, because a process can live for weeks and every day has files of its own. A file is only removed
    /// at the end of <see cref="RetentionDays"/>, so the files of one day have no gaps.
    /// </remarks>
    /// <param name="directory">Where the log files live.</param>
    /// <param name="moment">The moment.</param>
    public static string LastFileOf(string directory, DateTimeOffset moment)
    {
        // For the reason given in the constructor.
        if (VolumeIdentity.IsUncOrDeviceSpelling(directory))
        {
            return directory;
        }

        var day = DayOf(moment.UtcDateTime);
        var last = directory;

        for (var index = 0; FileNamed(directory, day, index) is var file && File.Exists(file); index++)
        {
            last = file;
        }

        return last;
    }

    /// <summary>
    /// Whether this writer refused its folder for being a network path. Apart from
    /// <see cref="CurrentFile"/>, which is also empty before the first record and after a failed write.
    /// </summary>
    public bool RefusedNetworkDirectory { get; }

    /// <inheritdoc />
    /// <remarks>
    /// A written record survives the end of this process, a kill included. A power cut can still take
    /// the last ones, because nothing here forces them onto the disk.
    /// </remarks>
    public void Write(LogLevel level, string record)
    {
        lock (_gate)
        {
            if (_disabled)
            {
                return;
            }

            try
            {
                StartTheDay();

                if (level >= LogLevel.Warning)
                {
                    _ = TryWrite(record, FilesForWarnings);
                }
                else if (!TryWrite(record, FilesForEverything) && !_saidThatTheDayIsFull)
                {
                    _saidThatTheDayIsFull = true;
                    _ = TryWrite(FileLoggerProvider.RecordOf(LogLevel.Warning, "BrowserAI.Log", DayIsFull), FilesForWarnings);
                }
            }
#pragma warning disable CA1031 // Logging never passes on a failure; see the class remarks.
            catch (Exception)
#pragma warning restore CA1031
            {
                // The record is dropped. The handles are closed, so that the next write opens new ones, and because
                // closing also releases a write lock that could not be released otherwise.
                Close();
            }
        }
    }

    /// <summary>What the log says once in each process where ordinary records are left out.</summary>
    internal static string DayIsFull { get; } = string.Create(
        CultureInfo.InvariantCulture,
        $"Today's log has filled {FilesForEverything} files, so from here to the end of the day, by UTC, only warnings and errors are written. What fills it stands in those files.");

    // No Flush() on purpose: nothing is buffered, so it would do nothing and look like a guarantee.

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            _disabled = true;
            Close();
        }
    }

    /// <summary>
    /// Writes one record into the first of today's files that takes it, or answers <see langword="false"/>
    /// when none of the first <paramref name="files"/> does.
    /// </summary>
    private bool TryWrite(string record, int files)
    {
        // Turns over at most once for each file that is full or whose lock is not to be had. That lock is
        // not waited for again: whoever holds it may never let go.
        while (EnsureOpen(files) is { } handle)
        {
            if (TryAppend(handle, _lockHandle!, record))
            {
                return true;
            }

            Close();
            _currentIndex++;
        }

        return false;
    }

    /// <summary>
    /// Writes one record, or answers <see langword="false"/> when the caller must go on to the next file:
    /// this one is full, or somebody holds its lock.
    /// </summary>
    /// <remarks>
    /// The length is read and the time is taken inside the lock, so the limit is exact and the records
    /// stand in the order of their times. A record that is larger than the limit on its own goes into
    /// an empty file, or it would never be written.
    /// </remarks>
    private bool TryAppend(SafeFileHandle handle, SafeFileHandle lockHandle, string record)
    {
        using var claim = NativeFile.TakeGate(lockHandle, ProcessBounds.LogLockPatience);

        if (!claim.Taken)
        {
            return false;
        }

        var length = RandomAccess.GetLength(handle);

        // LF and not CRLF, like every other file BrowserAI writes.
        var bytes = Encoding.UTF8.GetBytes(FileLoggerProvider.WriteStamp(DateTime.UtcNow) + record + "\n");

        if (length > 0 && length + bytes.Length > _maxBytesPerFile)
        {
            return false;
        }

#pragma warning disable RS0030 // ILogger.Log is synchronous, and a record is in the file before it returns.
        RandomAccess.Write(handle, bytes, length);
#pragma warning restore RS0030
        return true;
    }

    /// <summary>The day in a file's name, in UTC.</summary>
    private static string DayOf(DateTime utc) => utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    private static string FileNamed(string directory, string day, int index) =>
        Path.Combine(directory, $"{FilePrefix}{day}-{index:D3}{FileSuffix}");

    /// <summary>Goes back to the first file when a new day has begun.</summary>
    private void StartTheDay()
    {
        var today = DayOf(DateTime.UtcNow);

        if (_currentDay != today)
        {
            Close();
            _currentDay = today;
            _currentIndex = 0;
            _saidThatTheDayIsFull = false;
        }
    }

    /// <summary>
    /// The file that takes the next record, opened when none is open, or <see langword="null"/> when the first
    /// <paramref name="files"/> of today are full.
    /// </summary>
    private SafeFileHandle? EnsureOpen(int files)
    {
        if (_currentIndex >= files)
        {
            return null;
        }

        if (_handle is not null)
        {
            return _handle;
        }

#pragma warning disable RS0030 // ILogger.Log is synchronous, and the folder a record goes in is made in that write.
        _ = Directory.CreateDirectory(_directory);
#pragma warning restore RS0030

        // Skips files that are full already. TryAppend decides for certain, under the lock.
        var refused = 0;

        for (var index = _currentIndex; index < files; index++)
        {
            var candidate = FileNamed(_directory, _currentDay, index);
            var existing = new FileInfo(candidate);

            if (existing.Exists && existing.Length >= _maxBytesPerFile)
            {
                continue;
            }

            try
            {
                // Shared for reading and writing, and not for deleting. FileMode.Append would lose records here;
                // see NativeFile.
                _handle = NativeFile.OpenForLockedAppend(candidate, shareDelete: false);
                _lockHandle = NativeFile.OpenForTheGate(_handle);
            }
            catch (Exception failure) when ((failure is IOException or UnauthorizedAccessException) && ++refused < FilesTried)
            {
                // Another program has it open for itself alone, or it may only be read. The next number will do.
                Close();
                continue;
            }

            CurrentFile = candidate;
            _currentIndex = index;
            return _handle;
        }

        // With a refused file among them they are not known to be full, so the next record looks again.
        if (refused is 0)
        {
            _currentIndex = files;
        }

        return null;
    }

    private void SweepExpired()
    {
        try
        {
            _ = FileSystemThread.Here.CreateDirectory(_directory);
            var cutoff = DateTime.UtcNow.AddDays(-RetentionDays);

            foreach (var file in FileSystemThread.Here.Files(_directory, $"{FilePrefix}*{FileSuffix}"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff)
                    {
                        FileSystemThread.Here.DeleteFile(file);
                    }
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    // Somebody has it open, or it may only be read. The next start tries it again, and the
                    // others go now.
                }
            }
        }
#pragma warning disable CA1031 // Deleting old files is best effort: a folder that cannot be listed is left for the next start.
        catch (Exception)
#pragma warning restore CA1031
        {
            // Nowhere to say it: this runs before the logger that is being built.
        }
    }

    private void Close()
    {
        try
        {
            _lockHandle?.Dispose();
            _handle?.Dispose();
        }
#pragma warning disable CA1031 // See Write.
        catch (Exception)
#pragma warning restore CA1031
        {
            // A handle that will not close is abandoned.
        }
        finally
        {
            _lockHandle = null;
            _handle = null;
            CurrentFile = null;
        }
    }
}
