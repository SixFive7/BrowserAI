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

    /// <summary>
    /// How many files in a row one record may find that cannot be opened. After that it tries the file that a record
    /// went past before, and is dropped when there is none or that one does not take it. The next record starts over.
    /// </summary>
    internal const int FilesTried = 3;

    /// <summary>How long a file is kept.</summary>
    private const int RetentionDays = ProcessBounds.ProcessLogRetentionDays;

    private const string FilePrefix = "browserai-";
    private const string FileSuffix = ".log";

    private readonly Lock _gate = new();
    private readonly string _directory;
    private readonly long _maxBytesPerFile;
    private readonly TimeProvider _clock;

    private SafeFileHandle? _handle;
    private SafeFileHandle? _lockHandle;
    private string _currentDay = string.Empty;
    private int _currentIndex;

    /// <summary>The first file that could not be opened and that a record went past, or <see langword="null"/> when there is none.</summary>
    private int? _heldIndex;

    /// <summary>Today's files whose lock a record waited for in vain. No record waits for one of them again.</summary>
    private readonly HashSet<int> _locked = [];

    private bool _saidThatTheDayIsFull;
    private bool _disabled;

    /// <summary>Creates the writer and starts to delete expired files.</summary>
    /// <param name="directory">Where the log files live.</param>
    /// <param name="maxBytesPerFile">At what size a file is full. Only a test gives another one.</param>
    /// <param name="volumeOf">What a drive letter names. Only a test gives another reading.</param>
    /// <param name="clock">What time a record gets, and which day's file. Only a test gives another one.</param>
    public RollingFileWriter(string directory, long maxBytesPerFile = MaxBytesPerFile, Func<string, VolumeReading>? volumeOf = null, TimeProvider? clock = null)
    {
        _directory = directory;
        _maxBytesPerFile = maxBytesPerFile;
        _clock = clock ?? TimeProvider.System;

        // Before anything touches the folder, because this runs while BrowserAI starts.
        if (IsOnANetwork(directory, volumeOf))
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
    /// Whether a folder is on another computer, also when its drive letter only leads there through another letter.
    /// </summary>
    /// <remarks>
    /// Asked before every file call on the folder, because one costs 21 seconds on a share that does not answer.
    /// This reads the characters and what the letters stand for, and opens nothing.
    /// </remarks>
    private static bool IsOnANetwork(string directory, Func<string, VolumeReading>? volumeOf) =>
        VolumeIdentity.IsUncOrDeviceSpelling(directory) || (volumeOf ?? VolumeIdentity.Through)(directory).Kind is VolumeKind.Network;

    /// <summary>
    /// Where a person finds what was logged around a moment: the file of that day, a pattern for all of them when
    /// the day has more than one, or the folder when it has none (any more).
    /// </summary>
    /// <remarks>
    /// The day counts, because a process can live for weeks and every day has files of its own. No file is picked
    /// out of a day. What a crashed process wrote last can stand before the last file, because whoever starts after
    /// it writes too. And the moment does not find it either: it can be the one at which the crash was found.
    /// </remarks>
    /// <param name="directory">Where the log files live.</param>
    /// <param name="moment">The moment.</param>
    /// <param name="volumeOf">What a drive letter names. Only a test gives another reading.</param>
    public static string LogOf(string directory, DateTimeOffset moment, Func<string, VolumeReading>? volumeOf = null)
    {
        if (IsOnANetwork(directory, volumeOf))
        {
            return directory;
        }

        var day = DayOf(moment.UtcDateTime);

        // Every number, because one can be missing: a writer goes past a file that it cannot open.
        return Enumerable.Range(0, FilesForWarnings).Select(index => FileNamed(directory, day, index)).Where(File.Exists).Take(2).ToArray() switch
        {
            [] => directory,
            [var only] => only,
            _ => Path.Combine(directory, $"{FilePrefix}{day}-*{FileSuffix}"),
        };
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
                else if (!TryWrite(record, FilesForEverything) && _currentIndex >= FilesForEverything && _heldIndex is not < FilesForEverything && !_saidThatTheDayIsFull)
                {
                    // Not when one of those files could not be opened: the next record tries it again.
                    _saidThatTheDayIsFull = true;

                    var day = _currentDay;

                    // The wait for a lock can pass midnight. This line is then not true of the new day, whose files take
                    // the record itself.
                    if (!TryWrite(FileLoggerProvider.RecordOf(LogLevel.Warning, "BrowserAI.Log", DayIsFull), FilesForWarnings, onlyOn: day) && _currentDay != day)
                    {
                        _ = TryWrite(record, FilesForEverything);
                    }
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
    /// <param name="record">The record.</param>
    /// <param name="files">How many of the day's files it may go into.</param>
    /// <param name="onlyOn">The one day whose files it may go into, or <see langword="null"/> for a record of any day.</param>
    private bool TryWrite(string record, int files, string? onlyOn = null)
    {
        if (writeInTheFirstThatTakesIt())
        {
            return true;
        }

        if (_heldIndex is not { } held || held >= files || ofAnotherDay())
        {
            return false;
        }

        // Back to the file that a record went past, because it may be free again, also when a later one is held now.
        // Once for each record: with every other file full and that one still held, this would go round without end.
        Close();
        _currentIndex = held;
        _heldIndex = null;

        return writeInTheFirstThatTakesIt();

        bool writeInTheFirstThatTakesIt()
        {
            // Turns over at most once for each file that is full or whose lock is not to be had. That lock is
            // not waited for again: whoever holds it may never let go.
            while (!ofAnotherDay() && EnsureOpen(files) is { } handle)
            {
                if (TryAppend(handle, _lockHandle!, record))
                {
                    return true;
                }

                Close();
                _currentIndex++;

                // The wait for the lock can have passed midnight, and the line gets the time of after it.
                StartTheDay();
            }

            return false;
        }

        bool ofAnotherDay() => onlyOn is not null && onlyOn != _currentDay;
    }

    /// <summary>
    /// Writes one record, or answers <see langword="false"/> when the caller must go on to the next file:
    /// this one is full or of another day, or somebody holds its lock.
    /// </summary>
    /// <remarks>
    /// The length is read and the time is taken inside the lock, so the limit is exact and the records
    /// stand in the order of their times.
    /// </remarks>
    private bool TryAppend(SafeFileHandle handle, SafeFileHandle lockHandle, string record)
    {
        using var claim = NativeFile.TakeGate(lockHandle, ProcessBounds.LogLockPatience);

        if (!claim.Taken)
        {
            _ = _locked.Add(_currentIndex);
            return false;
        }

        var now = _clock.GetUtcNow().UtcDateTime;

        if (DayOf(now) != _currentDay)
        {
            return false;
        }

        var length = RandomAccess.GetLength(handle);
        var bytes = LineOf(now, record);

        if (length + bytes.Length > _maxBytesPerFile)
        {
            return false;
        }

#pragma warning disable RS0030 // ILogger.Log is synchronous, and a record is in the file before it returns.
        RandomAccess.Write(handle, bytes, length);
#pragma warning restore RS0030
        return true;
    }

    /// <summary>
    /// What is written for one record: the time, the record and a line end. A line that is longer than a whole file
    /// is cut to what an empty one holds, and says so.
    /// </summary>
    /// <remarks>
    /// An AI decides how long the reason of a call is, and that reason is in the log. Without the cut one line would
    /// take a file past its size, and a day past what <see cref="FilesForWarnings"/> files hold.
    /// </remarks>
    private byte[] LineOf(DateTime now, string record)
    {
        // LF and not CRLF, like every other file BrowserAI writes.
        var line = Encoding.UTF8.GetBytes(FileLoggerProvider.WriteStamp(now) + record + "\n");

        if (line.Length <= _maxBytesPerFile)
        {
            return line;
        }

        var end = Encoding.UTF8.GetBytes(string.Create(
            CultureInfo.InvariantCulture,
            $" [The rest of this line is left out. It had {line.Length} bytes, and a file of the log takes {_maxBytesPerFile}.]\n"));

        var kept = (int)_maxBytesPerFile - end.Length;

        // A byte that starts with the bits 10 belongs to the character before it, and no character is cut in two.
        while ((line[kept] & 0xC0) is 0x80)
        {
            kept--;
        }

        return [.. line.AsSpan(0, kept), .. end];
    }

    /// <summary>The day in a file's name, in UTC.</summary>
    private static string DayOf(DateTime utc) => utc.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    private static string FileNamed(string directory, string day, int index) =>
        Path.Combine(directory, $"{FilePrefix}{day}-{index:D3}{FileSuffix}");

    /// <summary>Goes back to the first file when a new day has begun.</summary>
    private void StartTheDay()
    {
        var today = DayOf(_clock.GetUtcNow().UtcDateTime);

        if (_currentDay != today)
        {
            Close();
            _currentDay = today;
            _currentIndex = 0;
            _heldIndex = null;
            _locked.Clear();
            _saidThatTheDayIsFull = false;
        }
    }

    /// <summary>
    /// The file that takes the next record, opened when none is open, or <see langword="null"/> when none of the
    /// first <paramref name="files"/> of today does. They are full when <see cref="_currentIndex"/> is then past them,
    /// and otherwise one of them could not be opened.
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

        // Skips files that are full already, and locked ones. TryAppend decides for certain, under the lock.
        var refused = 0;
        int? firstRefused = null;

        for (var index = _currentIndex; index < files; index++)
        {
            var candidate = FileNamed(_directory, _currentDay, index);
            var existing = new FileInfo(candidate);

            if (_locked.Contains(index) || (existing.Exists && existing.Length >= _maxBytesPerFile))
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
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Another program has it open for itself alone, or it may only be read. The next number will do.
                Close();

                if (++refused == FilesTried)
                {
                    return null;
                }

                firstRefused ??= index;
                continue;
            }

            // One that was gone past before stands before this one.
            _heldIndex ??= firstRefused;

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
