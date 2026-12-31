// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.TestProbe;

/// <summary>The contenders and holders of the session tests that need more than one process.</summary>
/// <remarks>
/// What a session lock promises is about several processes: a named mutex is shared between them, a sharing
/// violation is what one does to another, and a mutex is abandoned only by a holder that died. The
/// assertions are in the test host. Every wait here ends at <see cref="Patience"/>, so a probe whose host
/// died still exits.
/// </remarks>
internal static class SessionProbe
{
    /// <summary>
    /// The longest any probe waits before it gives up and exits. It must be far longer than any test: one that
    /// fires while its test still runs reads as a holder that vanished. The test's job object is what ends the
    /// probe; this is for one started by hand.
    /// </summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Writes what the one path function makes of a spelling, a refusal included. It is a process of its own
    /// because a relative spelling is judged against the working directory, which the test host cannot change
    /// while other tests run.
    /// </summary>
    public static async Task<int> IdentityAsync(string spelling, string reportPath)
    {
        var verdict = CanonicalPath.Of(spelling, PathOrigin.Named, "directory");
        var path = verdict.Canonical is null ? null : SessionPath.For(verdict.Canonical);

        await WriteAsync(reportPath, new JsonObject
        {
            ["spelling"] = spelling,
            ["workingDirectory"] = Environment.CurrentDirectory,
            ["canonical"] = verdict.Canonical,
            ["refusal"] = verdict.Refusal,
            ["unestablished"] = verdict.Unestablished,
            ["fullPath"] = path?.FullPath,
            ["key"] = path?.Key,
            ["hash"] = path?.Hash,
            ["mutexName"] = path?.MutexName,
            ["indexKey"] = path?.IndexKey,
            ["lockFile"] = path?.LockFile,
        });

        return 0;
    }

    /// <summary>
    /// One contender in the race: waits for the start event all of them share, tries the directory once, and
    /// writes what it got. The winner holds until the host creates <paramref name="releasePath"/>.
    /// </summary>
    public static async Task<int> RaceAsync(string directory, string startEventName, string reportPath, string releasePath)
    {
        var path = SessionPath.For(directory);

        using (var start = EventWaitHandle.OpenExisting(startEventName))
        {
            // The host waits for every contender's ready file before it sets the event. Otherwise a late starter
            // finds the event already set, and the race is a queue.
            await File.WriteAllTextAsync($"{reportPath}.ready", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            _ = await HandleWaits.WhenSignaledAsync(start, Patience);
        }

        var request = new SessionLockRequest
        {
            Browser = "chromium",
            Purpose = $"race contender {Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}",
        };

        // The fields below tell the three refusals other than `Held` apart when a run fails:
        //
        //   Busy       the per-directory gate expired. `elapsedMilliseconds` sits at the gate's timeout and
        //              the lock file is readable and names a live holder.
        //   Unreadable the record could not be parsed or written. `lockFile` carries its bytes.
        //   Refused    the machine-wide mutex could not be created. Nothing is on disk, and the message names
        //              the Win32 cause.
        var clock = Stopwatch.StartNew();
        SessionLockResult? result = null;
        string? failure = null;

        try
        {
            result = await SessionLock.TryAcquireAsync(path, request, NullLogger.Instance);
        }
#pragma warning disable CA1031 // Unwritten, a throw reads to the host as a report that never appeared.
        catch (Exception thrown)
#pragma warning restore CA1031
        {
            failure = $"{thrown.GetType().Name}: {thrown.Message}";
        }

        var elapsed = clock.Elapsed;

        // Taken directly after the attempt, so that it shows the state at the outcome.
        var onDisk = await StateOfTheLockFileAsync(path.LockFile);

        try
        {
            await WriteAsync(reportPath, new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["createdFileTime"] = ProcessLiveness.CreationTimeOfThisProcess(),
                ["outcome"] = result?.Outcome.ToString(),
                ["taken"] = result?.Taken ?? false,
                ["message"] = result?.Message,
                ["failure"] = failure,
                ["holderPid"] = result?.Guard?.ProcessId,
                ["holderCreatedFileTime"] = result?.Guard?.ProcessCreatedFileTime,
                ["gateWasAbandoned"] = result?.Acquired?.GateWasAbandoned ?? false,
                ["elapsedMilliseconds"] = elapsed.TotalMilliseconds,
                ["gateTimeoutMilliseconds"] = LockScopes.PerDirectoryGate.TotalMilliseconds,
                ["lockFile"] = onDisk,
            });

            // The winner must still hold when the losers try, or a second acquire would be correct.
            if (result?.Taken is true)
            {
                await WaitForFileAsync(releasePath);
            }
        }
        finally
        {
            if (result?.Acquired is { } acquired)
            {
                await acquired.DisposeAsync();
            }
        }

        return 0;
    }

    /// <summary>What <c>browserai.lock</c> looked like when an attempt on it ended.</summary>
    /// <remarks>
    /// It opens with every share flag, because another process may hold the file or be renaming over it. The
    /// count of <c>browserai.lock.new-&lt;guid&gt;</c> files matters when the guard is absent: the writer's one
    /// exists only while an acquisition runs.
    /// </remarks>
    private static async Task<JsonObject> StateOfTheLockFileAsync(string lockFile)
    {
        var state = new JsonObject { ["exists"] = File.Exists(lockFile) };
        var directory = Path.GetDirectoryName(lockFile);

#pragma warning disable CA1031 // No catch here is narrowed: this is the only evidence of a failed run, and a throw would lose it.
        try
        {
            var file = new FileInfo(lockFile);
            state["length"] = file.Exists ? file.Length : -1;
        }
        catch (Exception thrown)
        {
            state["length"] = -2;
            state["lengthFailure"] = thrown.Message;
        }

        try
        {
            using var stream = new FileStream(
                lockFile,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 1,
                FileOptions.Asynchronous);

            using var reader = new StreamReader(stream);
            state["text"] = await reader.ReadToEndAsync();
        }
        catch (Exception thrown)
        {
            state["text"] = null;
            state["textFailure"] = $"{thrown.GetType().Name}: {thrown.Message}";
        }

        try
        {
            state["rewriteTempsPresent"] = directory is null
                ? -1
                : Directory.EnumerateFiles(directory, $"{SessionLayout.LockFileName}.new-*").Count();

            state["entries"] = directory is null
                ? null
                : string.Join(", ", Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        }
        catch (Exception thrown)
        {
            state["rewriteTempsPresent"] = -2;
            state["entriesFailure"] = $"{thrown.GetType().Name}: {thrown.Message}";
        }
#pragma warning restore CA1031

        return state;
    }

    /// <summary>
    /// Takes the directory and holds it until the host kills this process, which is what the reclaim is tested
    /// with.
    /// </summary>
    public static async Task<int> HoldAsync(string directory, string readyPath, string purpose)
    {
        var path = SessionPath.For(directory);

        var result = await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = "chromium", Purpose = purpose },
            NullLogger.Instance);

        try
        {
            await WriteAsync(readyPath, new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["outcome"] = result.Outcome.ToString(),
                ["taken"] = result.Taken,
                ["message"] = result.Message,
            });

            if (!result.Taken)
            {
                return 1;
            }

            // The end of this wait means that the host failed to kill it, and the exit code says so.
            await Task.Delay(Patience);
            return 2;
        }
        finally
        {
            if (result.Acquired is { } acquired)
            {
                await acquired.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Takes only the per-directory mutex and holds it, so that killing this process abandons it. A mutex is
    /// abandoned when the thread that owns it dies, which only a real process death produces.
    /// </summary>
    public static async Task<int> HoldGateAsync(string directory, string readyPath)
    {
        var path = SessionPath.For(directory);

        using var gate = MachineMutex.Create(path.MutexName);
        // The whole patience: this probe has to be the holder, and one that gave up early would read as a defect
        // of the product. The gate's own thread holds the mutex, and a kill ends that thread.
        var acquisition = (await gate.HoldAsync(Patience)).Acquisition;

        await WriteAsync(readyPath, new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["mutexName"] = gate.Name,
            ["acquisition"] = acquisition.ToString(),
        });

        if (acquisition is MutexAcquisition.NotAcquired)
        {
            return 1;
        }

        await Task.Delay(Patience);
        return 2;
    }

    /// <summary>Takes the machine-wide mutex the caller names and holds it until it is killed.</summary>
    /// <remarks>
    /// It waits, unlike <see cref="SweepAsync"/>: it has to end up as the holder even when another process
    /// uses the name for a moment.
    /// </remarks>
    public static async Task<int> HoldNamedAsync(string mutexName, string readyPath)
    {
        using var mutex = MachineMutex.Create(mutexName);
        // The mutex's own thread holds it, and a kill ends that thread.
        var acquisition = (await mutex.HoldAsync(Patience)).Acquisition;

        await WriteAsync(readyPath, new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["mutexName"] = mutex.Name,
            ["acquisition"] = acquisition.ToString(),
        });

        if (acquisition is MutexAcquisition.NotAcquired)
        {
            return 1;
        }

        await Task.Delay(Patience);
        return 2;
    }

    /// <summary>
    /// One of several processes that try a machine-wide mutex at once and skip when it is taken. The report
    /// carries the timeout the acquire was given and not how long it took, because a loaded PC can make the
    /// latter anything.
    /// </summary>
    public static async Task<int> SweepAsync(string mutexName, string startEventName, string reportPath, string releasePath)
    {
        using var mutex = MachineMutex.Create(mutexName);

        using (var start = EventWaitHandle.OpenExisting(startEventName))
        {
            await File.WriteAllTextAsync($"{reportPath}.ready", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            _ = await HandleWaits.WhenSignaledAsync(start, Patience);
        }

        var held = await mutex.HoldAsync(LockScopes.NeverWaits);
        var acquisition = held.Acquisition;

        try
        {
            await WriteAsync(reportPath, new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["acquisition"] = acquisition.ToString(),

                // The wait this acquire was given, read back off the gate.
                ["acquireTimeoutTicks"] = mutex.LastAcquireTimeout?.Ticks,
            });

            if (acquisition is not MutexAcquisition.NotAcquired)
            {
                await WaitForFileAsync(releasePath);
            }
        }
        finally
        {
            await held.DisposeAsync();
        }

        return 0;
    }

    /// <summary>
    /// Runs one real stray sweep in a process of its own, so that the host can count what it writes to
    /// <c>stdout</c>: zero bytes. This probe writes nothing there itself.
    /// </summary>
    /// <remarks>
    /// <paramref name="images"/> are the image paths that count as BrowserAI's, separated by <c>;</c>. The host
    /// gives the patience for the machine-wide gate, because this project cannot see the suite's times.
    /// </remarks>
    public static async Task<int> StraySweepPassAsync(string reportPath, string images, int gatePatienceMilliseconds)
    {
        var sweep = new StraySweep(
            [.. images.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            index: null,
            NullLogger.Instance);

        // It waits, because the test needs the pass to have run and every BrowserAI that starts holds the
        // machine-wide gate for a few milliseconds. The product itself never waits there.
        var result = await sweep.RunAsync(TimeSpan.FromMilliseconds(gatePatienceMilliseconds));

        await WriteAsync(reportPath, new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["outcome"] = result.Outcome.ToString(),
            ["summary"] = result.Summary,
            ["candidates"] = result.Candidates,
            ["terminated"] = result.Terminated.Count,
            ["spared"] = new JsonArray([.. result.Spared.Select(spared => (JsonNode)new JsonObject { ["pid"] = spared.ProcessId, ["why"] = spared.Why })]),
            ["windows"] = result.WindowsWalked,

            // The titles and not only their count, so that a test can see that the guard refused a real one.
            ["rejectedTitles"] = new JsonArray([.. result.RejectedTitles.Select(title => (JsonNode)title)]),
        });

        return 0;
    }

    /// <summary>
    /// Holds the directory and appends to its record over and over, so that a reader in another process can be
    /// shown never to see it half-written or absent.
    /// </summary>
    public static async Task<int> RewriteAsync(string directory, string readyPath, int rewrites, string donePath)
    {
        var path = SessionPath.For(directory);

        var result = await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = "chromium", Purpose = "rewrite probe" },
            NullLogger.Instance);

        try
        {
            await WriteAsync(readyPath, new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["outcome"] = result.Outcome.ToString(),
                ["taken"] = result.Taken,
            });

            if (result.Acquired is not { } held)
            {
                return 1;
            }

            // The host starts its reader first, and says when it has seen a rewrite. Without the two the rewrites can be
            // over before a reader on a busy PC has looked at one.
            await WaitForFileAsync($"{readyPath}.go");

            var seen = $"{readyPath}.seen";

            var completed = 0;
            string? failure = null;

            try
            {
                for (var i = 0; i < rewrites || !File.Exists(seen); i++)
                {
                    var round = i;

                    // A different value each round, or a reader could not tell that the record changed under it.
                    await held.AppendPurposeAsync($"rewrite {round.ToString(CultureInfo.InvariantCulture)}");

                    completed++;
                }
            }
#pragma warning disable CA1031 // Unreported, a crash here reads to the host as a timeout.
            catch (Exception thrown)
#pragma warning restore CA1031
            {
                failure = $"{thrown.GetType().Name}: {thrown.Message}";
            }

            await WriteAsync(donePath, new JsonObject
            {
                ["rewrites"] = completed,
                ["requested"] = rewrites,
                ["failure"] = failure,
            });

            return failure is null ? 0 : 3;
        }
        finally
        {
            if (result.Acquired is { } acquired)
            {
                await acquired.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// One writer in the index race: waits for the shared start event, then writes the same index entry over and
    /// over, so that every write is a rename over a file another process may be renaming over too.
    /// </summary>
    /// <remarks>
    /// Recording never throws, so a failure goes to the real <see cref="ProcessLog"/>, and the host reads that
    /// log.
    /// </remarks>
    public static async Task<int> IndexAsync(string directory, string root, string startEventName, string reportPath, int writes)
    {
        var path = SessionPath.For(directory);
        var paths = new LocalAppDataPaths(root);

        using var log = ProcessLog.Create(paths, LogLevel.Trace);
        var index = new SessionIndex(paths, log.Factory.CreateLogger("BrowserAI.TestProbe"));

        using (var start = EventWaitHandle.OpenExisting(startEventName))
        {
            await File.WriteAllTextAsync($"{reportPath}.ready", Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            _ = await HandleWaits.WhenSignaledAsync(start, Patience);
        }

        var clock = Stopwatch.StartNew();

        for (var i = 0; i < writes; i++)
        {
            await index.RecordAsync(path);
        }

        var elapsed = clock.Elapsed;

        await WriteAsync(reportPath, new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["writes"] = writes,
            ["indexRoot"] = index.Root,
            ["elapsedMilliseconds"] = elapsed.TotalMilliseconds,
        });

        return 0;
    }

    /// <summary>Holds a file open the way Firefox holds <c>parent.lock</c>: read and write, no sharing.</summary>
    /// <remarks>
    /// A process of its own: the Restart Manager would name the test host for a lock held there, and the test is
    /// about which process is named.
    /// </remarks>
    public static async Task<int> HoldFileAsync(string path, string readyPath)
    {
        using var held = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.Asynchronous);

        await WriteAsync(readyPath, new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["path"] = path,
            ["startedFileTime"] = Process.GetCurrentProcess().StartTime.ToFileTime(),
        });

        // The end of this wait means that the host failed to kill it, and the exit code says so.
        await Task.Delay(Patience);
        return 2;
    }

    /// <summary>
    /// Takes the shared claim on a browsers root through the product's own code and holds it until this process
    /// is killed.
    /// </summary>
    /// <remarks>
    /// A reader that dies releases the claim with nothing left to clean up, because Windows closes the handle. A
    /// named semaphore would keep its count, which is why the claim is a file.
    /// </remarks>
    public static async Task<int> HoldBrowsersClaimAsync(string browsersRoot, string readyPath)
    {
        using var claim = (await BrowserAI.Runtime.MaintenanceLock.TakeSharedAsync(browsersRoot)).Lock;

        await WriteAsync(readyPath, new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["path"] = browsersRoot,
            ["held"] = claim is not null,
            ["startedFileTime"] = Process.GetCurrentProcess().StartTime.ToFileTime(),
        });

        // The end of this wait means that the host failed to kill it, and the exit code says so.
        await Task.Delay(Patience);
        return 2;
    }

    private static async Task WaitForFileAsync(string path)
    {
        var clock = Stopwatch.StartNew();

        while (!File.Exists(path) && clock.Elapsed < Patience)
        {
            await Task.Delay(10);
        }
    }

    /// <summary>
    /// Writes a report the host polls for. It is renamed into place, or the host could read it half-written.
    /// </summary>
    private static async Task WriteAsync(string path, JsonObject report)
    {
        var temp = $"{path}.writing";
        await File.WriteAllTextAsync(temp, report.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await PublishAsync(temp, path);
    }

    /// <summary>
    /// Renames a report into place. Something outside this repository can hold a file for a moment after it was
    /// closed, and the rename then fails with <c>ACCESS_DENIED</c>, so it is tried again.
    /// </summary>
    private static async Task PublishAsync(string temp, string path)
    {
        var waited = Stopwatch.StartNew();

        while (true)
        {
            try
            {
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception failure) when (failure is UnauthorizedAccessException or IOException)
            {
                if (waited.Elapsed > Patience)
                {
                    throw new InvalidOperationException(
                        $"'{path}' could not be replaced by a rename within {Patience}. Something outside this repository is holding it.",
                        failure);
                }

                await Task.Delay(10);
            }
        }
    }
}
