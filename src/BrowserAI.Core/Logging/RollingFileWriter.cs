// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using BrowserAI.Interop;
using BrowserAI.Runtime;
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
/// outage.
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

    /// <summary>How long a file is kept.</summary>
    private const int RetentionDays = ProcessBounds.ProcessLogRetentionDays;

    private const string FilePrefix = "browserai-";
    private const string FileSuffix = ".log";

    private readonly Lock _gate = new();
    private readonly string _directory;

    private SafeFileHandle? _handle;
    private string _currentDay = string.Empty;
    private int _currentIndex;
    private bool _disabled;

    /// <summary>Creates the writer and starts to delete expired files.</summary>
    /// <param name="directory">Where the log files live.</param>
    public RollingFileWriter(string directory)
    {
        _directory = directory;

        // Before anything touches the folder: a share that does not answer costs 21 seconds for one call,
        // and this runs while BrowserAI starts. It reads only the characters, which is enough, because the
        // folder is BrowserAI's own and not a caller's.
        if (VolumeIdentity.IsUncOrDeviceSpelling(directory))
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
    /// Whether this writer refused its folder for being a network path. Apart from
    /// <see cref="CurrentFile"/>, which is also empty before the first record and after a failed write.
    /// </summary>
    public bool RefusedNetworkDirectory { get; }

    /// <inheritdoc />
    /// <remarks>
    /// A written record survives the end of this process, a kill included. A power cut can still take
    /// the last ones, because nothing here forces them onto the disk.
    /// </remarks>
    public void Write(string record)
    {
        lock (_gate)
        {
            if (_disabled)
            {
                return;
            }

            try
            {
                // Turns over at most once for each file that is full.
                while (true)
                {
                    var handle = EnsureOpen();

                    if (TryAppend(handle, record))
                    {
                        return;
                    }

                    Close();
                    _currentIndex++;
                }
            }
#pragma warning disable CA1031 // Logging never passes on a failure; see the class remarks.
            catch (Exception)
#pragma warning restore CA1031
            {
                // The record is dropped. The handle is closed, so that the next write opens a new one, and because
                // closing also releases a write lock that could not be released otherwise.
                Close();
            }
        }
    }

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
    /// Writes one record, or answers <see langword="false"/> when the file is full and the caller must
    /// go on to the next.
    /// </summary>
    /// <remarks>
    /// The length is read and the time is taken inside the lock, so the limit is exact and the records
    /// stand in the order of their times. A record that is larger than the limit on its own goes into
    /// an empty file, or it would never be written.
    /// </remarks>
    private static bool TryAppend(SafeFileHandle handle, string record)
    {
        using var claim = NativeFile.TakeGate(handle);

        var length = RandomAccess.GetLength(handle);

        // LF and not CRLF, like every other file BrowserAI writes.
        var bytes = Encoding.UTF8.GetBytes(FileLoggerProvider.WriteStamp(DateTime.UtcNow) + record + "\n");

        if (length > 0 && length + bytes.Length > MaxBytesPerFile)
        {
            return false;
        }

#pragma warning disable RS0030 // ILogger.Log is synchronous, and a record is in the file before it returns.
        RandomAccess.Write(handle, bytes, length);
#pragma warning restore RS0030
        return true;
    }

    private SafeFileHandle EnsureOpen()
    {
        var today = DateTime.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        if (_handle is not null && _currentDay == today)
        {
            return _handle;
        }

        if (_currentDay != today)
        {
            Close();
            _currentDay = today;
            _currentIndex = 0;
        }

#pragma warning disable RS0030 // ILogger.Log is synchronous, and the folder a record goes in is made in that write.
        _ = Directory.CreateDirectory(_directory);
#pragma warning restore RS0030

        // Skips files that are full already. TryAppend decides for certain, under the lock.
        while (true)
        {
            var candidate = Path.Combine(_directory, $"{FilePrefix}{_currentDay}-{_currentIndex:D3}{FileSuffix}");
            var existing = new FileInfo(candidate);

            if (existing.Exists && existing.Length >= MaxBytesPerFile)
            {
                _currentIndex++;
                continue;
            }

            // Shared for reading and writing, and not for deleting. FileMode.Append would lose records here;
            // see NativeFile.
            _handle = NativeFile.OpenForLockedAppend(candidate, shareDelete: false);
            CurrentFile = candidate;
            return _handle;
        }
    }

    private void SweepExpired()
    {
        try
        {
            _ = FileSystemThread.Here.CreateDirectory(_directory);
            var cutoff = DateTime.UtcNow.AddDays(-RetentionDays);

            foreach (var file in FileSystemThread.Here.Files(_directory, $"{FilePrefix}*{FileSuffix}"))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    // Refused while another BrowserAI has the file open. The next start tries again.
                    FileSystemThread.Here.DeleteFile(file);
                }
            }
        }
#pragma warning disable CA1031 // Deleting old files is best effort: one that another process holds is skipped.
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
            _handle = null;
            CurrentFile = null;
        }
    }
}
