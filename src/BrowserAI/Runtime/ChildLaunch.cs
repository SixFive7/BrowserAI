// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Protocol;
using BrowserAI.Sessions;

namespace BrowserAI.Runtime;

/// <summary>
/// How one <c>@playwright/mcp</c> child is started: the command line, the working directory, the
/// generated config and the variable that says where browsers live.
/// </summary>
/// <remarks>
/// The config always sets both <c>browserName</c> and an explicit Chromium channel. Without them upstream uses
/// <c>channel: "chrome"</c>, the user's own Google Chrome, and nothing fails: with an empty browsers directory a
/// navigation still succeeds.
/// </remarks>
internal static class ChildLaunch
{
    /// <summary>The flag that turns the Chromium sandbox on.</summary>
    /// <remarks>
    /// <para>
    /// It stays on the command line, so that the sandbox does not rest on upstream's reading of a config key:
    /// <c>@playwright/mcp</c> 0.0.79 ignored <c>chromiumSandbox</c> in the config file and started Chromium with
    /// <c>--no-sandbox</c>, and 0.0.80 honours it. The generator leaves the key out.
    /// </para>
    /// <para>
    /// Only the live browser's own command line proves that the sandbox is on, which <c>SandboxFlagTests</c> reads.
    /// </para>
    /// </remarks>
    public const string SandboxFlag = "--sandbox";

    /// <summary>The flag that names the device a session acts as, by Playwright's own name for it.</summary>
    /// <remarks>
    /// Upstream refuses a name it does not have. A session's name is checked against <see cref="DeviceCatalogue"/> first, so
    /// that the refusal can give names that are near.
    /// </remarks>
    public const string DeviceFlag = "--device";

    /// <summary>The environment variable that points the child at BrowserAI's browsers and not at Playwright's own per-user cache.</summary>
    public const string BrowsersPathVariable = "PLAYWRIGHT_BROWSERS_PATH";

    private static int _launches;

    /// <summary>Where the config file of one launch goes: a name that no other launch of this process has.</summary>
    /// <remarks>
    /// A virus scanner or a backup can hold the files of the last launch while the next one starts, and a held file cannot
    /// be written over. The session would then stay closed for as long as that program holds it.
    /// </remarks>
    /// <param name="directory">The folder of this run.</param>
    /// <param name="name">What the file is about, for a reader of the folder.</param>
    public static string ConfigFileIn(string directory, string name) =>
        Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"{name}-{Interlocked.Increment(ref _launches)}.json"));

    /// <summary>Builds the options one child is started with.</summary>
    /// <param name="payload">Where <c>node.exe</c> and <c>cli.js</c> live.</param>
    /// <param name="browsersDirectory">The browsers root. It has to be absolute, because a relative one resolves against <c>INIT_CWD</c> first.</param>
    /// <param name="workingDirectory">The child's working directory, which must already exist: a session's output folder.</param>
    /// <param name="configFile">
    /// Where to write the generated config. Never directly inside a session directory, where <c>browserai.lock</c> and
    /// <c>browserai.data</c> have to be the only files.
    /// </param>
    /// <param name="config">The generated config, from <see cref="BrowserConfiguration"/>.</param>
    /// <param name="name">The transport's name in diagnostics.</param>
    /// <param name="standardErrorLines">Where the child's stderr is delivered.</param>
    /// <param name="temporaryDirectory">
    /// The child's <c>TEMP</c> and <c>TMP</c>, created here, or <see langword="null"/> to inherit this process's. A session's
    /// child gets the session's own (<see cref="Sessions.SessionLayout.TemporaryFolderName"/>), because Playwright removes its
    /// <c>playwright-artifacts-*</c> folder only on a clean close, and a killed browser would otherwise leave one in the
    /// user's <c>%TEMP%</c> for ever.
    /// </param>
    /// <returns>Everything <see cref="DirectStdioClientTransport"/> needs.</returns>
    /// <exception cref="ArgumentException"><paramref name="browsersDirectory"/> is not absolute.</exception>
    /// <exception cref="FileNotFoundException">The payload is incomplete.</exception>
    public static async Task<ChildProcessOptions> CreateAsync(
        PayloadLayout payload,
        string browsersDirectory,
        string workingDirectory,
        string configFile,
        GeneratedConfig config,
        string name = "playwright-mcp",
        Action<string>? standardErrorLines = null,
        string? temporaryDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(browsersDirectory);
        ArgumentNullException.ThrowIfNull(workingDirectory);
        ArgumentNullException.ThrowIfNull(configFile);
        ArgumentNullException.ThrowIfNull(config);

        if (!Path.IsPathFullyQualified(browsersDirectory))
        {
            throw new ArgumentException(
                $"The browsers root must be absolute, and '{browsersDirectory}' is not: a relative {BrowsersPathVariable} resolves against INIT_CWD before it resolves against the child's own directory.",
                nameof(browsersDirectory));
        }

        payload.Verify(toInstall: false);

        // Before anything is spawned: a Firefox that meets a held profile does not fail, it puts a dialog
        // on the desktop and waits out Playwright's three-minute launch timeout with nothing on stderr.
        // Here, because this method is the one route to a child.
        if (FirefoxProfileLockedException.For(config) is { } collision)
        {
            throw collision;
        }

        // A folder no browser can use, of either family: Chromium answers one with a box on the desktop it
        // waits behind, or with an exit code Playwright calls a browser in use. See ProfileFolder.
        if (await ProfileFolder.WhyUnusableAsync(config.ProfileDirectory).ConfigureAwait(false) is { } why)
        {
            throw new ProfileUnusableException(SessionErrors.ProfileCannotBeUsed(config.ProfileDirectory, why));
        }

        await BrowserConfiguration.WriteToAsync(configFile, config).ConfigureAwait(false);

        var guard = await LinkGuard.WriteAsync(configFile).ConfigureAwait(false);

        // The names that a program under the guard can use. Not for the folders of the session: CanonicalPath gave them
        // such a name, and a link that somebody put into one of them has to stay a link.
        var (node, cli, configName, guardName, browsers) = await FileSystemThread.RunAsync(() => (
            LinkGuard.RealNameOf(payload.NodeExecutable),
            LinkGuard.RealNameOf(payload.PlaywrightMcpCli),
            LinkGuard.RealNameOf(configFile),
            LinkGuard.RealNameOf(guard),
            LinkGuard.RealNameOf(browsersDirectory))).ConfigureAwait(false);

        List<KeyValuePair<string, string>> variables = [new(BrowsersPathVariable, browsers)];

        if (temporaryDirectory is not null)
        {
            _ = await FileSystemThread.CreateDirectoryAsync(temporaryDirectory).ConfigureAwait(false);

            // Both names: Node reads TEMP first and TMP second, and an inherited one would win otherwise.
            variables.Add(new("TEMP", temporaryDirectory));
            variables.Add(new("TMP", temporaryDirectory));
        }

        return new ChildProcessOptions
        {
            Command = node,
            Arguments =
            [
                .. LinkGuard.Arguments(guardName),

                cli,
                "--config",
                configName,

                // On the command line, never in the file above.
                SandboxFlag,

                // The config file has no key for this one either. Its context options are laid over the file's.
                .. config.Device is { } device ? new[] { DeviceFlag, device } : [],

                // Never pass --caps: it replaces the config file's list of capabilities and does not merge with it.
            ],
            WorkingDirectory = workingDirectory,
            Environment = ChildEnvironment.Build(variables),
            StandardErrorLines = standardErrorLines,
            Name = name,
        };
    }

    /// <summary>Deletes what <see cref="CreateAsync"/> wrote for one child, once that child has ended. Never throws.</summary>
    /// <remarks>
    /// Each file by itself, because one that another program holds must cost neither the other nor the session. What stays
    /// is litter in the folder of this run, which the next run sweeps, and no later launch has its name.
    /// </remarks>
    /// <param name="configFile">The config file that the child was started with.</param>
    public static async Task DeleteFilesAsync(string configFile)
    {
        foreach (var file in (string[])[configFile, LinkGuard.BesideOf(configFile)])
        {
            try
            {
                await FileSystemThread.DeleteFileAsync(file).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // It runs while a session is taken apart, and what comes after it has to run too.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }
}
