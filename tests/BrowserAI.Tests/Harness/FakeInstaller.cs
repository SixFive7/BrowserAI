// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A scripted <see cref="IInstallerRun"/>, so that the provisioning and its caps can be tested
/// without downloading a browser for every test.
/// </summary>
/// <remarks>
/// <para>
/// It stands in for one process and nothing else: the marker check, the machine-wide mutex, the
/// phase watcher, the caps and the removal of a partial tree are the product's own. Whether
/// upstream's installer works is tested by the run of the published binary on an empty root, which
/// downloads for real.
/// </para>
/// <para>
/// It writes what the real installer writes, in the same order: the browser's folder first and
/// <c>INSTALLATION_COMPLETE</c> last. The watcher takes the folder's appearance for the start of
/// the extraction, and an install without the marker is done again.
/// </para>
/// </remarks>
internal sealed class FakeInstaller : IInstallerRun
{
    private readonly CancellationTokenSource _stopped = new();
    private int _disposed;

    private FakeInstaller()
    {
    }

    private static int _starts;

    /// <summary>
    /// How many times any double was started. It is static because two provisioners over one
    /// browsers root must make one install together, which a count per instance cannot show.
    /// </summary>
    public static int Starts => Volatile.Read(ref _starts);

    /// <summary>
    /// Whether the run has ended. It is always set last: the watcher reads this and then the exit
    /// code, and would otherwise read -1 for a run that succeeded.
    /// </summary>
    public bool HasExited { get; private set; }

    /// <inheritdoc />
    public int ExitCode { get; private set; } = -1;

    /// <inheritdoc />
    public string Output { get; private set; } = string.Empty;

    /// <inheritdoc />
    public InstallerNetwork Network { get; set; } = InstallerNetwork.Direct;

    /// <summary>What this run writes only once it has exited, as a pipe that is still being read delivers it.</summary>
    private string? LastWords { get; set; }

    /// <inheritdoc />
    public Task OutputEndedAsync()
    {
        if (LastWords is { } late)
        {
            Output += late;
        }

        return Task.CompletedTask;
    }

    /// <summary>Whether <see cref="Stop"/> was called, which is what a cap does.</summary>
    public bool WasStopped { get; private set; }

    /// <summary>
    /// How many of its writes have landed, so that a test about a slow install can show that it was
    /// slow.
    /// </summary>
    public int StepsWritten { get; private set; }

    /// <summary>
    /// An installer that lays down a complete tree after <paramref name="after"/>.
    /// </summary>
    public static FakeInstaller Succeeding(string directory, TimeSpan after) =>
        Scripted(directory, after, createDirectory: true, writeMarker: true, exitCode: 0, "Downloading a browser\nDone");

    /// <summary>
    /// An installer that lays down several complete trees, each with its own marker, as one
    /// <c>install-browser ffmpeg</c> does for <c>ffmpeg</c> and <c>winldd</c>. The product checks
    /// every component for itself.
    /// </summary>
    public static FakeInstaller SucceedingForAll(IReadOnlyList<string> directories, TimeSpan after) =>
        Scripted(directories, after, createDirectory: true, writeMarker: true, exitCode: 0, "Downloading a browser\nDone");

    /// <summary>
    /// An installer that finishes when the test completes <paramref name="release"/>.
    /// </summary>
    /// <remarks>
    /// A test that a call is refused during the download and succeeds after it needs this. With a
    /// fixed duration, a fast machine finishes the install before the first call.
    /// </remarks>
    public static FakeInstaller SucceedingWhenReleased(string directory, Task release) =>
        Scripted(directory, TimeSpan.Zero, createDirectory: true, writeMarker: true, exitCode: 0, "Downloading a browser\nDone", release: release);

    /// <summary>
    /// An installer that fails as it does with a dead mirror, when the test completes
    /// <paramref name="release"/>. <paramref name="said"/> is what it wrote before it ended.
    /// </summary>
    public static FakeInstaller FailingWhenReleased(string directory, string said, Task release) =>
        Scripted(directory, TimeSpan.Zero, createDirectory: true, writeMarker: false, exitCode: 1, said, release: release);

    /// <summary>
    /// An installer that exits with 0 and has written no marker. The browser it leaves fails with
    /// <c>spawn EFTYPE</c>.
    /// </summary>
    public static FakeInstaller ExitingCleanWithoutTheMarker(string directory) =>
        Scripted(directory, TimeSpan.Zero, createDirectory: true, writeMarker: false, exitCode: 0, "Downloading a browser");

    /// <summary>
    /// An installer that fails as it does with a dead mirror. <paramref name="said"/> is what it
    /// wrote before it ended, <paramref name="lastWords"/> what is read only after that, and
    /// <paramref name="network"/> how it reached the internet.
    /// </summary>
    public static FakeInstaller Failing(string directory, string said, string? lastWords = null, InstallerNetwork? network = null)
    {
        var installer = Scripted(directory, TimeSpan.Zero, createDirectory: true, writeMarker: false, exitCode: 1, said);

        installer.LastWords = lastWords;
        installer.Network = network ?? InstallerNetwork.Direct;
        return installer;
    }

    /// <summary>
    /// An installer that completes the browser and then fails on the helpers it fetches after it.
    /// </summary>
    /// <remarks>
    /// Upstream marks the browser before it starts on <c>ffmpeg</c> and <c>winldd</c>, and exits
    /// with 1 when one of those has failed five times.
    /// </remarks>
    public static FakeInstaller FailingAfterTheBrowser(string directory, string said) =>
        Scripted([directory], TimeSpan.Zero, createDirectory: true, writeMarker: true, exitCode: 1, said, writeHelpers: false);

    /// <summary>
    /// An installer that completes the browser at once and goes on to the helpers when the test completes
    /// <paramref name="release"/>, as upstream fetches them after the browser.
    /// </summary>
    /// <param name="directory">The browser folder.</param>
    /// <param name="release">When the helpers are there, or fail.</param>
    /// <param name="failure">What it says when it fails on them, or <see langword="null"/> when it brings them.</param>
    /// <param name="browser">When the browser is there, or <see langword="null"/> for at once.</param>
    public static FakeInstaller BringingTheHelpersLater(string directory, Task release, string? failure = null, Task? browser = null)
    {
        var installer = new FakeInstaller();

        _ = Interlocked.Increment(ref _starts);

        _ = Task.Run(async () =>
        {
            try
            {
                await (browser ?? Task.CompletedTask).WaitAsync(installer._stopped.Token).ConfigureAwait(false);
                await PlantPartialTreeAsync(directory);
                await InstallationMarker.WriteAsync(directory);

                await release.WaitAsync(installer._stopped.Token).ConfigureAwait(false);

                if (failure is null)
                {
                    await InstallationMarker.WriteHelpersAsync(Path.GetDirectoryName(directory)!);
                }

                installer.Output = failure ?? "Downloading a browser\nDone";
                installer.ExitCode = failure is null ? 0 : 1;
                installer.HasExited = true;
            }
            catch (OperationCanceledException)
            {
                // Disposed with the rig before the test released it.
            }
        });

        return installer;
    }

    /// <summary>
    /// An installer that never finishes and never creates the folder: a stalled download.
    /// </summary>
    public static FakeInstaller Hanging() =>
        Scripted(directory: null, TimeSpan.Zero, createDirectory: false, writeMarker: false, exitCode: 0, "Downloading a browser", thenHang: true);

    /// <summary>An installer that creates the folder and then stalls: a stuck extraction.</summary>
    public static FakeInstaller StallingInExtraction(string directory) =>
        Scripted(directory, TimeSpan.Zero, createDirectory: true, writeMarker: false, exitCode: 0, "Downloading a browser", thenHang: true);

    /// <summary>
    /// An installer that is slow but working: it writes a little every step, for much longer than
    /// the stall cap it runs under, and then completes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The stall cap measures the time between writes. A cap on the whole install would end this
    /// one.
    /// </para>
    /// <para>
    /// Each step is a new file and not an append, because an append can still be in a buffer when
    /// the product adds up the file lengths.
    /// </para>
    /// </remarks>
    /// <param name="directory">The browser folder it creates and fills.</param>
    /// <param name="step">How long between writes.</param>
    /// <param name="steps">How many writes.</param>
    public static FakeInstaller CreepingForward(string directory, TimeSpan step, int steps)
    {
        var installer = new FakeInstaller();

        _ = Interlocked.Increment(ref _starts);

        // It awaits a timer, as the watcher does. If a busy machine delayed this more than the
        // watcher, the stall cap would fire on the scheduler and not on what the test is about.
        _ = Task.Run(async () =>
        {
            _ = Directory.CreateDirectory(directory);

            for (var index = 0; index < steps; index++)
            {
                try
                {
                    await Task.Delay(step, installer._stopped.Token);
                }
                catch (OperationCanceledException)
                {
                    // Stopped by a cap.
                    return;
                }

                await PlantPartAsync(directory, index);
                installer.StepsWritten = index + 1;
            }

            await InstallationMarker.WriteAsync(directory);
            await InstallationMarker.WriteHelpersAsync(Path.GetDirectoryName(directory)!);

            installer.Output = "Downloading a browser\nDone";
            installer.ExitCode = 0;
            installer.HasExited = true;
        });

        return installer;
    }

    /// <summary>
    /// An installer that writes a known number of bytes into a file and then waits, so that a
    /// progress sentence has a fixed number in it. It never creates the browser folder, which keeps
    /// the product in its download phase.
    /// </summary>
    public static FakeInstaller WritingThenWaiting(string file, int bytes, Task release)
    {
        var installer = new FakeInstaller();

        _ = Interlocked.Increment(ref _starts);

        _ = Task.Run(async () =>
        {
            try
            {
                await PlantArchiveAsync(file, bytes);
                installer.StepsWritten = 1;

                await release.WaitAsync(installer._stopped.Token).ConfigureAwait(false);

                installer.Output = "Downloading a browser";
                installer.ExitCode = 1;
                installer.HasExited = true;
            }
            catch (OperationCanceledException)
            {
                // Disposed with the rig before the test released it.
            }
        });

        return installer;
    }

    /// <inheritdoc />
    public void Stop()
    {
        WasStopped = true;
        _stopped.Cancel();
        HasExited = true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        _stopped.Cancel();
        _stopped.Dispose();
    }

    /// <summary>
    /// Creates a partial browser tree. It has a file in it, so that a test that it was removed is
    /// about more than an empty folder.
    /// </summary>
    private static async Task PlantPartialTreeAsync(string directory)
    {
        _ = Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "chrome.exe"), "not really a browser");
    }

    private static async Task PlantPartAsync(string directory, int index) =>
        await File.WriteAllTextAsync(
            Path.Combine(directory, $"part-{index.ToString(System.Globalization.CultureInfo.InvariantCulture)}.bin"),
            new string('x', 512));

    /// <summary>
    /// A download that is under way, as bytes in the folder upstream downloads into.
    /// </summary>
    private static async Task PlantArchiveAsync(string file, int bytes)
    {
        _ = Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, new byte[bytes]);
    }

    private static FakeInstaller Scripted(
        string? directory,
        TimeSpan after,
        bool createDirectory,
        bool writeMarker,
        int exitCode,
        string said,
        bool thenHang = false,
        Task? release = null) =>
        Scripted(directory is null ? [] : [directory], after, createDirectory, writeMarker, exitCode, said, thenHang, release);

    private static FakeInstaller Scripted(
        IReadOnlyList<string> directories,
        TimeSpan after,
        bool createDirectory,
        bool writeMarker,
        int exitCode,
        string said,
        bool thenHang = false,
        Task? release = null,
        bool writeHelpers = true)
    {
        _ = Interlocked.Increment(ref _starts);

        var installer = new FakeInstaller();

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(after, installer._stopped.Token).ConfigureAwait(false);

                if (release is not null)
                {
                    // The test says when this install lands, so its order against the calls does
                    // not depend on a duration.
                    await release.WaitAsync(installer._stopped.Token).ConfigureAwait(false);
                }

                if (createDirectory)
                {
                    foreach (var directory in directories)
                    {
                        await PlantPartialTreeAsync(directory);
                    }
                }

                if (thenHang)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, installer._stopped.Token).ConfigureAwait(false);
                }

                if (writeMarker)
                {
                    // Last, as upstream writes it: without the marker, an interrupted install is
                    // done again.
                    foreach (var directory in directories)
                    {
                        await InstallationMarker.WriteAsync(directory);
                    }

                    // The two helpers come after the browser, as upstream fetches them. The product
                    // looks for them, so without them the install would never count as finished.
                    if (writeHelpers)
                    {
                        await InstallationMarker.WriteHelpersAsync(Path.GetDirectoryName(directories[0])!);
                    }
                }

                installer.Output = said;
                installer.ExitCode = exitCode;

                // Last: the watcher reads HasExited and then ExitCode, and would otherwise read -1
                // for a run that succeeded.
                installer.HasExited = true;
            }
            catch (OperationCanceledException)
            {
                // Stopped by a cap or by the disposal.
            }
        });

        return installer;
    }
}
