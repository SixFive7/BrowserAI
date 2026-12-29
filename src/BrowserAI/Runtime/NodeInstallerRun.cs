// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Runtime;

/// <summary>One running installer, with no more than the watching loop needs, so that a test's double is enough.</summary>
internal interface IInstallerRun : IDisposable
{
    /// <summary>Whether the installer has finished, however it finished.</summary>
    bool HasExited { get; }

    /// <summary>Its exit code, valid once <see cref="HasExited"/> is true.</summary>
    int ExitCode { get; }

    /// <summary>Everything it has written so far, for a failure message to quote.</summary>
    string Output { get; }

    /// <summary>How it was told to reach the internet.</summary>
    InstallerNetwork Network { get; }

    /// <summary>
    /// Completes once all it wrote is in <see cref="Output"/>. Asked after it has exited, and it never
    /// waits long: a process the installer started can keep the pipes open.
    /// </summary>
    Task OutputEndedAsync();

    /// <summary>Stops it and everything it started.</summary>
    void Stop();
}

/// <summary>The real installer: upstream's own <c>install-browser</c>, run out of the payload, inside a job.</summary>
/// <remarks>
/// The job is needed because upstream downloads in a process of its own, which would go on when only the
/// installer is ended. Both output streams are read from the start, because an installer whose pipe is
/// full stands still, which looks like a dead network.
/// </remarks>
internal sealed class NodeInstallerRun : IInstallerRun
{
    private readonly JobObject _job;
    private readonly LaunchedProcess _process;
    private readonly StringBuilder _output = new();
    private readonly Task _read;
    private int _disposed;

    private NodeInstallerRun(JobObject job, LaunchedProcess process, InstallerNetwork network)
    {
        _job = job;
        _process = process;
        Network = network;

        _read = Task.WhenAll(PumpAsync(_process.StandardOutput), PumpAsync(_process.StandardError));
    }

    /// <summary>Empties the download folder and starts the installer.</summary>
    /// <param name="payload">Where <c>node.exe</c> and <c>cli.js</c> lie.</param>
    /// <param name="browser">The family to install.</param>
    /// <param name="browsersDirectory">The absolute browsers root.</param>
    /// <param name="logger">Told when Windows refuses the low priority, and which way out the installer has.</param>
    /// <param name="windowsProxyFor">Windows' proxy for an address, by default what Windows is set to.</param>
    /// <returns>The running installer.</returns>
    public static async Task<IInstallerRun> StartAsync(
        PayloadLayout payload,
        string browser,
        string browsersDirectory,
        ILogger logger,
        Func<Uri, Uri?>? windowsProxyFor = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(browsersDirectory);

        var downloads = await FileSystemThread.RunAsync(() =>
        {
            payload.Verify();
            return DownloadDirectory(browsersDirectory, browser, logger);
        }).ConfigureAwait(false);

        var guard = await InstallerGuard.WriteAsync(downloads).ConfigureAwait(false);
        var network = await InstallerNetwork.ReadAsync(ChildEnvironment.Build(), logger, windowsProxyFor).ConfigureAwait(false);
        var job = JobObject.CreateKillOnCloseAtLowPriority(logger);

        try
        {
            var process = await JobLauncher.Start(
                job,
                payload.NodeExecutable,
                [
                    // The process that upstream downloads in gets it too.
                    "--require",
                    guard,

                    payload.PlaywrightMcpCli,
                    "install-browser",
                    browser,

                    // The headless shell is never installed, which is why every config names the Chromium channel.
                    "--no-shell",

                    // Nobody reads a progress bar here.
                    "--no-progress",
                ],
                browsersDirectory,

                // The environment every child gets, and the absolute browsers root. No PLAYWRIGHT_DOWNLOAD_HOST, so
                // that upstream's own list of mirrors holds, and no PLAYWRIGHT_DOWNLOAD_CONNECTION_TIMEOUT, so that its
                // timeout per socket holds.
                ChildEnvironment.Build(
                [
                    new KeyValuePair<string, string>(ChildLaunch.BrowsersPathVariable, browsersDirectory),

                    // Node downloads into the temporary folder, which has to lie inside the browsers root for the
                    // progress to be seen; see DownloadDirectoryName. Both names, because Node reads TEMP first and TMP
                    // after it.
                    new KeyValuePair<string, string>("TEMP", downloads),
                    new KeyValuePair<string, string>("TMP", downloads),
                    .. network.Variables,
                ])).ConfigureAwait(false);

            return new NodeInstallerRun(job, process, network);
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    /// <summary>Empties and makes the folder this install downloads into.</summary>
    /// <remarks>
    /// Emptied, because an installer that was stopped leaves its archive there, which would stay on the disk
    /// for nothing. One folder per family, so that the progress of one counts nothing of the other. What
    /// cannot be deleted is ignored. With a session in it, which older versions of BrowserAI let somebody make
    /// there, nothing is deleted: the download goes into a folder of its own beside it.
    /// </remarks>
    private static string DownloadDirectory(string browsersDirectory, string browser, ILogger logger)
    {
        var downloads = BrowserProvisioner.DownloadDirectoryOf(browsersDirectory, browser);

        if (SessionLayout.HoldsASessionHere(downloads))
        {
            ProvisioningLog.DownloadFolderKept(logger, downloads);
        }
        else
        {
            TreeDelete.RemoveHere(downloads, []);
        }

        _ = FileSystemThread.Here.CreateDirectory(downloads);

        return downloads;
    }

    /// <inheritdoc />
    public bool HasExited
    {
        get
        {
            if (!_process.HasExited)
            {
                return false;
            }

            // Kept as soon as it exists, because it cannot be read any more after disposal.
            ExitCode = _process.TryReadExitCode() ?? ExitCode;
            return true;
        }
    }

    /// <inheritdoc />
    public int ExitCode { get; private set; } = -1;

    /// <inheritdoc />
    public string Output
    {
        get
        {
            lock (_output)
            {
                return _output.ToString();
            }
        }
    }

    /// <inheritdoc />
    public InstallerNetwork Network { get; }

    /// <inheritdoc />
    public async Task OutputEndedAsync()
    {
        try
        {
            await _read.WaitAsync(SessionTimes.ChildStandardErrorDrain).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is TimeoutException or IOException)
        {
            // What was read so far is what there is to say.
        }
    }

    /// <inheritdoc />
    public void Stop() => _job.Dispose();

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
        {
            return;
        }

        _process.Dispose();

        // Last, because closing the job ends whatever still runs, and the streams should be closed before that.
        _job.Dispose();
    }

    private Task PumpAsync(Stream stream) =>
        Task.Run(async () =>
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);

            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (line.Length is 0)
                {
                    continue;
                }

                lock (_output)
                {
                    _ = _output.AppendLine(line);
                }
            }
        });
}
