// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BrowserAI.Interop;

namespace BrowserAI.Runtime;

/// <summary>
/// The claim on a browsers root, across processes: a session holds it shared while a browser of it can run, and
/// <c>browserai_reinstall_browser</c> holds it exclusively for the whole of a call.
/// </summary>
/// <remarks>
/// <para>
/// It is a file, because Windows' share modes are a reader/writer lock and the kernel closes the file however its holder ends. A
/// named mutex belongs to one thread, and this is held across awaits; a semaphore's count stays down when its holder dies, so
/// one crashed reinstall would refuse every session until a reboot.
/// </para>
/// <list type="bullet">
/// <item><description>Shared: read access, sharing read. Any number of these go together.</description></item>
/// <item><description>
/// Exclusive: read and write access, sharing read. Each shared holder refuses the write, and refuses to share with it once it
/// is there. It still shares read, so that a refused process can read who holds it (<see cref="DescribeAsync"/>).
/// </description></item>
/// </list>
/// <para>
/// Only a sharing violation means it is held; the file stays behind after a crash. It lies in the browsers root, so that two
/// installations with different roots do not block each other.
/// </para>
/// <para>
/// Nothing here waits. A reinstall that meets an open session is refused at once and names it, because nobody knows when a person
/// closes a session. Whoever waits for what ends by itself does so outside this lock, by asking again.
/// </para>
/// <para>
/// Take this lock before the provisioning mutexes of <see cref="BrowserProvisioner"/>, never after them, so that no cycle can
/// form.
/// </para>
/// </remarks>
internal sealed partial class MaintenanceLock : IDisposable
{
    /// <summary>The claim file's name, at the root of the browsers directory and not inside a browser's tree, because those get deleted.</summary>
    public const string FileName = "reinstall.lock";

    private readonly FileStream _held;
    private int _disposed;

    private MaintenanceLock(FileStream held) => _held = held;

    /// <summary>Where a browsers root's claim file is.</summary>
    public static string PathIn(string browsersDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(browsersDirectory);
        return Path.Combine(browsersDirectory, FileName);
    }

    /// <summary>Takes the claim shared, for a session that is about to open.</summary>
    /// <remarks>
    /// It creates the file when there is none. A session that took nothing then would let a reinstall delete the browser under it. It
    /// writes nothing, because opening for write would make two sessions exclude each other.
    /// </remarks>
    /// <param name="browsersDirectory">The browsers root. Created if absent.</param>
    /// <returns>The claim, or why it could not be taken.</returns>
    public static async Task<SharedMaintenanceClaim> TakeSharedAsync(string browsersDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(browsersDirectory);

        try
        {
            _ = await FileSystemThread.CreateDirectoryAsync(browsersDirectory).ConfigureAwait(false);

            // Opened for asynchronous I/O, and nothing is ever read through it: the handle is the claim.
#pragma warning disable CA2000 // The record owns the claim from here: the caller disposes it through its Lock.
            return new SharedMaintenanceClaim(new MaintenanceLock(new FileStream(
                PathIn(browsersDirectory),
                FileMode.OpenOrCreate,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 1,
                FileOptions.Asynchronous)), MaintenanceDenial.None, string.Empty);
#pragma warning restore CA2000
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // A sharing violation is a holder, and anything else is a file that cannot be reached: the caller
            // waits out the first and has to fix the second. The file's own text cannot tell them apart,
            // because a reinstall that crashed leaves it there.
            var denial = failure is IOException io && io.IsSharingViolation
                ? MaintenanceDenial.Contended
                : MaintenanceDenial.Unreachable;

            return new SharedMaintenanceClaim(null, denial, failure.Message);
        }
    }

    /// <summary>Takes the claim exclusively, for a reinstall.</summary>
    /// <remarks>The file is made anew, so that a line a crashed reinstall left behind is not quoted as the current one.</remarks>
    /// <param name="browsersDirectory">The browsers root. Created if absent.</param>
    /// <param name="target">What is being reinstalled, for the sentence a refused process reads.</param>
    /// <returns>The claim, or why it could not be taken.</returns>
    public static async Task<MaintenanceClaim> TryTakeExclusiveAsync(string browsersDirectory, string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(browsersDirectory);
        ArgumentNullException.ThrowIfNull(target);

        try
        {
            _ = await FileSystemThread.CreateDirectoryAsync(browsersDirectory).ConfigureAwait(false);

            var held = new FileStream(
                PathIn(browsersDirectory),
                FileMode.Create,
                FileAccess.ReadWrite,
                FileShare.Read,
                bufferSize: 0,
                FileOptions.WriteThrough | FileOptions.Asynchronous);

            try
            {
                // UTF-8 with no byte order mark.
                await held.WriteAsync(Encoding.UTF8.GetBytes(DescribeSelf(target))).ConfigureAwait(false);
            }
            catch
            {
                await held.DisposeAsync().ConfigureAwait(false);
                throw;
            }

#pragma warning disable CA2000 // The claim owns the lock from here, and the caller disposes the claim's lock.
            return new MaintenanceClaim(new MaintenanceLock(held), MaintenanceDenial.None, string.Empty);
#pragma warning restore CA2000
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Told apart for the same reason as in the shared take: a file that cannot be opened is not a
            // reinstall that is running.
            var denial = failure is IOException io && io.IsSharingViolation
                ? MaintenanceDenial.Contended
                : MaintenanceDenial.Unreachable;

            return new MaintenanceClaim(null, denial, failure.Message);
        }
    }

    /// <summary>What the last holder of the exclusive claim wrote about itself, or a sentence saying why that could not be read.</summary>
    /// <remarks>
    /// A reinstall that crashed leaves its line behind, so quote this only when the claim is known to be held and no session is open.
    /// </remarks>
    public static Task<string> DescribeAsync(string browsersDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(browsersDirectory);

        return ReadAsync(PathIn(browsersDirectory));
    }

    /// <summary>Whether what holds the claim, so that it could not be taken shared, is a reinstall: its line names a process that still runs and has the file open.</summary>
    /// <remarks>
    /// <para>
    /// The refused open says only that somebody has the file, and a virus scanner or a backup program can have it too. A reinstall
    /// shares reading, and says who it is as the first thing it does. So a file nobody may read, or a line whose process has gone,
    /// belongs to something else, and nobody knows whether that ever lets go.
    /// </para>
    /// <para>
    /// A process that runs is not enough: BrowserAI 2.1.0 leaves its line behind when a reinstall ends, and goes on running. When
    /// Windows does not say who has the file, the line is believed, because a reinstall that takes long must not be given up.
    /// </para>
    /// </remarks>
    public static async Task<bool> IsHeldByAReinstallAsync(string browsersDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(browsersDirectory);

        var line = Holder().Match(await ReadAsync(PathIn(browsersDirectory)).ConfigureAwait(false));

        return line.Success
            && int.TryParse(line.Groups["pid"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
            && DateTime.TryParseExact(line.Groups["started"].ValueSpan, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var started)
            && started.Year > 1601
            && ProcessLiveness.IsAlive(pid, started.ToFileTimeUtc())
            && FileUsers.Of(PathIn(browsersDirectory)) is var users
            && (users.Count is 0 || users.Contains(pid));
    }

    /// <summary>How far the reinstall that holds this root is, measured from outside its process, or <see langword="null"/> when there is no claim file.</summary>
    /// <remarks>
    /// The time counts from the claim file's last write. The bytes are those of the download staging folder alone, because a reinstall
    /// deletes a browser and then downloads it, so the size of the whole root falls and rises. Zero bytes does not mean a stall: the
    /// folder is empty during the delete and again once extraction has begun.
    /// </remarks>
    public static Task<MaintenanceProgress?> ProgressOfAsync(string browsersDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(browsersDirectory);

        return FileSystemThread.RunAsync(() => ProgressOfHere(browsersDirectory));
    }

    private static MaintenanceProgress? ProgressOfHere(string browsersDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(browsersDirectory);

        try
        {
            var claimed = File.GetLastWriteTimeUtc(PathIn(browsersDirectory));

            // What .NET answers for a file that does not exist.
            if (claimed.Year <= 1601)
            {
                return null;
            }

            var elapsed = DateTime.UtcNow - claimed;

            return new MaintenanceProgress(
                FolderWeight.WithoutSessionsHere(Path.Combine(browsersDirectory, BrowserProvisioner.DownloadDirectoryName)) ?? 0,
                elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed);
        }
#pragma warning disable CA1031 // The clause only decorates a refusal, and may not make it fail.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>Whether this claim has not been given up yet.</summary>
    public bool IsHeld => Volatile.Read(ref _disposed) is 0;

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        // Only a reinstall can write. Its line goes with it: while this process lives, a program that has the file
        // open would be taken for a reinstall that never ends.
        if (_held.CanWrite)
        {
            try
            {
                _held.SetLength(0);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // The claim is given up all the same, or no session could open.
            }
        }

        _held.Dispose();
    }

    /// <summary>What this process is doing, for a refused process to quote.</summary>
    /// <remarks>
    /// The process id goes with the creation time, because Windows uses ids again. <see cref="Holder"/> reads the beginning, in every
    /// version of BrowserAI, so that stays as it is.
    /// </remarks>
    private static string DescribeSelf(string target)
    {
        using var self = System.Diagnostics.Process.GetCurrentProcess();

        return $"PID {self.Id.ToString(CultureInfo.InvariantCulture)}, started {self.StartTime.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)}, is reinstalling '{target}'; it took this claim at {DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture)}";
    }

    /// <summary>The beginning of what <see cref="DescribeSelf"/> writes.</summary>
    [GeneratedRegex(@"^PID (?<pid>[0-9]+), started (?<started>[^,]+), is reinstalling ", RegexOptions.CultureInvariant)]
    private static partial Regex Holder();

    private static async Task<string> ReadAsync(string path)
    {
        try
        {
            // Shares write, because a writer has it open for writing and this open would be refused otherwise.
            using var reader = new StreamReader(
                new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous));

            var said = (await reader.ReadToEndAsync().ConfigureAwait(false)).Trim();

            return said.Length is 0
                ? $"'{path}' is empty, so its holder has not said what it is"
                : said;
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            return $"there is no '{path}', so no reinstall has ever run against this root";
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The refusal stands: the sharing violation decided it, and this only names who.
            return $"its holder could not be identified from '{path}' ({failure.Message})";
        }
    }
}

/// <summary>How far a reinstall is, as a process that was refused by it can measure.</summary>
/// <param name="StagedBytes">What the download staging folder weighs now. Zero means that the archive is not on disk, and never that nothing is happening.</param>
/// <param name="Elapsed">How long ago the claim was taken.</param>
internal readonly record struct MaintenanceProgress(long StagedBytes, TimeSpan Elapsed);

/// <summary>What <see cref="MaintenanceLock.TakeSharedAsync"/> answers.</summary>
/// <param name="Lock">The claim, or <see langword="null"/> when it could not be taken.</param>
/// <param name="Denial">What the kernel said, when the claim was not taken.</param>
/// <param name="Detail">Windows' own message, when the claim was not taken.</param>
internal sealed record SharedMaintenanceClaim(MaintenanceLock? Lock, MaintenanceDenial Denial, string Detail);

/// <summary>What <see cref="MaintenanceLock.TryTakeExclusiveAsync"/> answers.</summary>
/// <param name="Lock">The claim, or <see langword="null"/> when it could not be taken.</param>
/// <param name="Denial">What the kernel said, when the claim was not taken.</param>
/// <param name="Detail">Windows' own message, when the claim was not taken.</param>
internal readonly record struct MaintenanceClaim(MaintenanceLock? Lock, MaintenanceDenial Denial, string Detail);

/// <summary>Why a claim on the browsers root could not be taken.</summary>
/// <remarks>
/// A holder always shows as <see cref="Contended"/>, so nobody who is behind a reinstall is told that the file is unreachable. The
/// reverse can happen: a virus scanner or a backup program that holds the file reads as contended too. To wait and look again is
/// right for both, and <see cref="MaintenanceLock.IsHeldByAReinstallAsync"/> tells the one that ends by itself from the one that may not.
/// </remarks>
internal enum MaintenanceDenial
{
    /// <summary>Nothing was denied.</summary>
    None,

    /// <summary>Somebody holds it in a mode that excludes this one.</summary>
    Contended,

    /// <summary>It could not be opened at all.</summary>
    Unreachable,
}

/// <summary>What has this machine's browsers and lets them go by itself, so that a call that needs them waits for it.</summary>
/// <remarks>An open session is not among them: when it closes is somebody's choice, and a reinstall is refused for it.</remarks>
internal enum BrowsersHeldBy
{
    /// <summary>A reinstall, which holds the claim to itself.</summary>
    AReinstall,

    /// <summary>An install that is running, which writes the tree a reinstall would delete.</summary>
    AnInstall,

    /// <summary>The browser of a session that was closed, which is still ending.</summary>
    AClosingBrowser,
}
