// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Runtime;

/// <summary>The user agent a visible Chromium sends, read from the provisioned browser itself, so that a hidden one can send it too.</summary>
/// <remarks>
/// <para>
/// A hidden Chromium sends <c>HeadlessChrome/</c> where a visible one sends <c>Chrome/</c>. The browser is asked once per
/// build, hidden, for <c>navigator.userAgent</c>, and only that token is replaced, so no version is written down here. The
/// answer is kept in the revision's own directory (<see cref="CacheFileName"/>), so it goes with the browser it describes,
/// and is asked again when the executable's length or last write time no longer matches.
/// </para>
/// <para>
/// It is delivered as Chromium's own <c>--user-agent</c> switch, not as Playwright's <c>contextOptions.userAgent</c>.
/// Playwright applies that page by page after a page exists, so the first request of each tab a session restore reopens, and
/// a service worker's script fetch, still said <c>HeadlessChrome</c> at Chrome for Testing 155. The switch has a price: with
/// it Chromium answers the high-entropy client hints, the full version list, platform version, architecture and bitness, with
/// empty values. <c>internals/kb/chromium/fingerprinting.md</c> says how to check it again.
/// </para>
/// <para>
/// When the browser cannot be asked, the hidden one sends <see cref="Expected"/>. A failed ask is tried again by the next
/// hidden launch, because a slow moment or a virus scanner says nothing about the browser. After
/// <see cref="FailedAsksInARow"/> failures in a row this process stops asking, so a browser that hangs on it costs no more
/// than that.
/// </para>
/// </remarks>
internal static class HeadedUserAgent
{
    /// <summary>The file, inside a Chromium revision's directory, that keeps the answer.</summary>
    public const string CacheFileName = "browserai-user-agent.txt";

    /// <summary>The product token a hidden Chromium sends.</summary>
    public const string HeadlessProduct = "HeadlessChrome/";

    /// <summary>The product token a visible Chromium sends in its place.</summary>
    public const string HeadedProduct = "Chrome/";

    /// <summary>The Chromium switch that sets the user agent for every request the browser makes.</summary>
    public const string Switch = "--user-agent=";

    /// <summary>How long the ask may take before the browser is launched with <see cref="Expected"/>.</summary>
    /// <remarks>
    /// Long on purpose: the ask is often the first start of a freshly extracted browser, and it took up to 21.5 s on a loaded
    /// machine. Waiting costs one call its time, once per browser build.
    /// </remarks>
    public static TimeSpan AskBound { get; } = SessionTimes.HeadedUserAgentAskBound;

    /// <summary>How many asks of one build may fail one after the other before it is not asked again in this process.</summary>
    internal const int FailedAsksInARow = 3;

    /// <summary>The page the browser renders: it writes its own user agent as its body.</summary>
    private const string Page = "data:text/html,<title>ua</title><script>document.write(navigator.userAgent)</script>";

    /// <summary>Builds that are not asked again in this process, by executable and stamp, so that a reinstalled one is.</summary>
    private static readonly ConcurrentDictionary<string, bool> Failed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One ask at a time per executable in this process.</summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Asking = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// How many asks of a build have ended in this process, how many of the last ones failed and what the last one gave, by
    /// executable and stamp. Written while the turn is held.
    /// </summary>
    /// <remarks>A launch that waited while another asked takes that ask's outcome, so sessions opened together wait for one ask and not for one each.</remarks>
    private static readonly ConcurrentDictionary<string, (int Ended, int FailedInARow, string? Headed)> Outcomes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The user agent the Chromium at <paramref name="executable"/> sends when it is visible, from the file beside it or asked of it.</summary>
    /// <param name="executable">The provisioned <c>chrome.exe</c>, absolute.</param>
    /// <param name="scratchDirectory">Where the ask's throwaway profile goes: this run's own directory.</param>
    /// <param name="logger">Where a failure is said.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <param name="askBound">How long the ask may take, or <see langword="null"/> for <see cref="AskBound"/>; for the tests.</param>
    /// <returns>The user agent, or <see langword="null"/> when it cannot be had.</returns>
    public static async Task<string?> ForAsync(string executable, string scratchDirectory, ILogger logger, CancellationToken cancellationToken, TimeSpan? askBound = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentException.ThrowIfNullOrWhiteSpace(scratchDirectory);
        ArgumentNullException.ThrowIfNull(logger);

        if (!File.Exists(executable))
        {
            return null;
        }

        var cache = CacheFileFor(executable);
        var stamp = StampOf(executable);
        var build = $"{executable}|{stamp}";

        // Read before anything is awaited: an ask that ends after this launch arrived is one it waited for.
        var asksBefore = Outcomes.GetValueOrDefault(build).Ended;

        if (Failed.ContainsKey(build))
        {
            return null;
        }

        if (await ReadCacheAsync(cache, stamp).ConfigureAwait(false) is { } kept)
        {
            return kept;
        }

        var gate = Asking.GetOrAdd(executable, static _ => new SemaphoreSlim(1, 1));

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // Another call in this process may have asked while this one waited.
            if (await ReadCacheAsync(cache, stamp).ConfigureAwait(false) is { } meanwhile)
            {
                return meanwhile;
            }

            // One did, and nothing was kept: it got no answer, or could not keep it.
            var outcome = Outcomes.GetValueOrDefault(build);

            if (outcome.Ended != asksBefore)
            {
                if (outcome.Headed is null)
                {
                    UserAgentLog.AnothersAskFailed(logger, executable);
                }

                return outcome.Headed;
            }

            var bound = askBound ?? AskBound;
            var (answer, ranOut, failure) = await AskAsync(executable, scratchDirectory, logger, bound).ConfigureAwait(false);
            var headed = Headed(answer);
            var failedInARow = headed is null ? outcome.FailedInARow + 1 : 0;

            Outcomes[build] = (outcome.Ended + 1, failedInARow, headed);

            if (headed is null)
            {
                var givenUp = failedInARow >= FailedAsksInARow;

                if (givenUp)
                {
                    _ = Failed.TryAdd(build, true);
                }

                var next = givenUp
                    ? $"{failedInARow.ToString(CultureInfo.InvariantCulture)} asks in a row have failed, so it is not asked again in this process."
                    : "The next hidden launch asks again.";

                if (ranOut)
                {
                    UserAgentLog.AskHung(logger, executable, bound, next);
                }
                else if (failure is not null)
                {
                    UserAgentLog.AskFailed(logger, executable, failure, next);
                }
                else
                {
                    UserAgentLog.NotDerived(logger, executable, answer ?? "nothing", next);
                }

                return null;
            }

            await WriteCacheAsync(cache, stamp, headed, logger).ConfigureAwait(false);
            UserAgentLog.Derived(logger, executable, headed);

            return headed;
        }
        finally
        {
            _ = gate.Release();
        }
    }

    /// <summary>
    /// A hidden browser's user agent with its one <see cref="HeadlessProduct"/> token replaced by <see cref="HeadedProduct"/>, or
    /// <see langword="null"/> when the input is not a hidden Chromium's user agent.
    /// </summary>
    public static string? Headed(string? headless)
    {
        if (headless is null || !IsPlausible(headless))
        {
            return null;
        }

        var at = headless.IndexOf(HeadlessProduct, StringComparison.Ordinal);

        if (at < 0 || headless.IndexOf(HeadlessProduct, at + 1, StringComparison.Ordinal) >= 0)
        {
            return null;
        }

        var headed = string.Concat(headless.AsSpan(0, at), HeadedProduct, headless.AsSpan(at + HeadlessProduct.Length));

        return IsPlausible(headed) ? headed : null;
    }

    /// <summary>The user agent a visible Chromium of this build's revision is expected to send, for a hidden launch whose browser cannot be asked.</summary>
    /// <remarks>
    /// What the payload's Playwright sends for its device <c>Desktop Chrome</c>, with the version cut the way Chromium cuts it.
    /// <c>HeadedUserAgentTests.AgainstARealChromiumTheExpectedUserAgentIsTheOneItSends</c> holds it equal to the browser's own
    /// answer, which comes first whenever it can be had.
    /// </remarks>
    public static string? Expected() => DeviceCatalogue.Find(DesktopDevice) is { } desktop ? Reduced(desktop.UserAgent) : null;

    /// <summary>Playwright's name for a Chromium on a desktop computer.</summary>
    internal const string DesktopDevice = "Desktop Chrome";

    /// <summary>
    /// A visible Chromium's user agent with its version cut as Chromium cuts it: <c>Chrome/160.0.8195.19</c> becomes
    /// <c>Chrome/160.0.0.0</c>. <see langword="null"/> for any other string.
    /// </summary>
    internal static string? Reduced(string userAgent)
    {
        ArgumentNullException.ThrowIfNull(userAgent);

        if (!IsPlausible(userAgent) || userAgent.Contains(HeadlessProduct, StringComparison.Ordinal))
        {
            return null;
        }

        var version = userAgent.IndexOf(HeadedProduct, StringComparison.Ordinal) + HeadedProduct.Length;
        var end = userAgent.IndexOf(' ', version, StringComparison.Ordinal);
        var dot = userAgent.IndexOf('.', version, StringComparison.Ordinal);

        return dot > version && dot < end && !userAgent.AsSpan(version, dot - version).ContainsAnyExceptInRange('0', '9')
            ? string.Concat(userAgent.AsSpan(0, dot), ".0.0.0", userAgent.AsSpan(end))
            : null;
    }

    /// <summary>The body text of a page that <c>--dump-dom</c> wrote to standard output, trimmed, or <see langword="null"/>.</summary>
    public static string? BodyOf(string dumped)
    {
        ArgumentNullException.ThrowIfNull(dumped);

        var open = dumped.IndexOf("<body>", StringComparison.Ordinal);
        var close = open < 0 ? -1 : dumped.IndexOf("</body>", open, StringComparison.Ordinal);

        return close < 0 ? null : dumped[(open + "<body>".Length)..close].Trim();
    }

    /// <summary>Whether a string reads as a Chromium user agent and is safe on a command line.</summary>
    internal static bool IsPlausible(string value) =>
        value.Length is >= 32 and <= 512
        && value.All(character => character is >= ' ' and <= '~' and not '"')
        && value.StartsWith("Mozilla/5.0 ", StringComparison.Ordinal)
        && value.Contains(HeadedProduct, StringComparison.Ordinal);

    /// <summary>Where the answer for one executable is kept: its revision's own directory, two levels above <c>chrome.exe</c>.</summary>
    internal static string CacheFileFor(string executable) =>
        Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(executable)!)!, CacheFileName);

    /// <summary>What identifies the build the answer was asked of: the executable's length and last write.</summary>
    internal static string StampOf(string executable)
    {
        var file = new FileInfo(executable);

        return $"{file.Length.ToString(CultureInfo.InvariantCulture)} {file.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)}";
    }

    private static async Task<string?> ReadCacheAsync(string cache, string stamp)
    {
        try
        {
            var lines = await File.ReadAllLinesAsync(cache).ConfigureAwait(false);

            return lines is [var kept, var value] && string.Equals(kept, stamp, StringComparison.Ordinal) && IsPlausible(value)
                && !value.Contains(HeadlessProduct, StringComparison.Ordinal)
                ? value
                : null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task WriteCacheAsync(string cache, string stamp, string headed, ILogger logger)
    {
        var partial = $"{cache}.{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}.partial";

        try
        {
            await File.WriteAllTextAsync(partial, $"{stamp}\n{headed}\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).ConfigureAwait(false);
            // Waits out another process that reads the file at the moment of the move.
            await FileSystemThread.ReplaceFileAsync(partial, cache).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Kept or not, the answer is good for this launch; the next process asks again.
            UserAgentLog.NotKept(logger, cache, failure.Message);

            try
            {
                await FileSystemThread.DeleteFileAsync(partial).ConfigureAwait(false);
            }
            catch (Exception litter) when (litter is IOException or UnauthorizedAccessException)
            {
                // Litter in a directory that goes with the browser.
            }
        }
    }

    /// <summary>Asks the browser, hidden, for the user agent it sends.</summary>
    /// <param name="executable">The <c>chrome.exe</c>.</param>
    /// <param name="scratchDirectory">Where the throwaway profile goes.</param>
    /// <param name="logger">Where the job's own failures are said.</param>
    /// <param name="bound">How long all of it may take, from the start to the last of its output.</param>
    /// <returns>What it said, or <see langword="null"/>; whether it ran out of time; and why it could not be started or read, if it could not.</returns>
    private static async Task<(string? Answer, bool RanOut, string? Failure)> AskAsync(string executable, string scratchDirectory, ILogger logger, TimeSpan bound)
    {
        var profile = Path.Combine(scratchDirectory, $"user-agent-ask-{Guid.NewGuid():N}");

        try
        {
            _ = await FileSystemThread.CreateDirectoryAsync(profile).ConfigureAwait(false);

            using var deadline = new CancellationTokenSource(bound);
            using var job = JobObject.CreateKillOnCloseAtLowPriority(logger);
            using var process = await JobLauncher.Start(
                job,
                executable,
                [
                    "--headless",
                    "--no-first-run",
                    "--no-default-browser-check",
                    "--disable-background-networking",
                    "--disable-component-update",
                    "--disable-sync",
                    "--disable-extensions",
                    $"--user-data-dir={profile}",
                    "--dump-dom",
                    Page,
                ],
                profile,
                ChildEnvironment.Build(
                [
                    new KeyValuePair<string, string>("TEMP", profile),
                    new KeyValuePair<string, string>("TMP", profile),
                ])).ConfigureAwait(false);

            var output = ReadAllAsync(process.StandardOutput);
            var errors = ReadAllAsync(process.StandardError);

            if (!await process.WaitForExitAsync(bound).ConfigureAwait(false))
            {
                return (null, true, null);
            }

            // Drained before the job goes, so nothing the browser wrote is cut.
            var printed = await output.WaitAsync(deadline.Token).ConfigureAwait(false);
            _ = await errors.WaitAsync(deadline.Token).ConfigureAwait(false);

            return (BodyOf(printed), false, null);
        }
        catch (OperationCanceledException)
        {
            // The deadline, met while the output was read: a process of the browser's that outlived it holds
            // the pipe.
            return (null, true, null);
        }
        catch (Exception failure) when (failure is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return (null, false, failure.Message);
        }
        finally
        {
            List<string> failures = [];
            await TreeDelete.RemoveAsync(profile, failures).ConfigureAwait(false);
        }
    }

    private static async Task<string> ReadAllAsync(Stream stream)
    {
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);

            return await reader.ReadToEndAsync().ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or ObjectDisposedException)
        {
            // The pipe was closed under the read, which ending the job does to an ask that ran out of time.
            return string.Empty;
        }
    }
}

/// <summary>What the derivation of the visible browser's user agent says.</summary>
internal static partial class UserAgentLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Asked {Executable} for the user agent it sends hidden, and a hidden launch now sends the headed one: {UserAgent}")]
    public static partial void Derived(ILogger logger, string executable, string userAgent);

    /// <summary>The browser answered something that is not a hidden Chromium's user agent.</summary>
    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Asked {Executable} for the user agent it sends hidden and could not read one from its answer ({Answer}), so this hidden launch sends the one Playwright has for a visible Chromium. {Next}")]
    public static partial void NotDerived(ILogger logger, string executable, string answer, string next);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Asking {Executable} for its user agent did not finish in {Bound}, so it was ended and this hidden launch sends the one Playwright has for a visible Chromium. {Next}")]
    public static partial void AskHung(ILogger logger, string executable, TimeSpan bound, string next);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Asking {Executable} for its user agent failed ({Reason}), so this hidden launch sends the one Playwright has for a visible Chromium. {Next}")]
    public static partial void AskFailed(ILogger logger, string executable, string reason, string next);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "The headed user agent could not be kept in {File} ({Reason}); this launch uses it and the next process asks the browser again.")]
    public static partial void NotKept(ILogger logger, string file, string reason);

    /// <summary>The ask of another launch, which this one waited for, gave nothing.</summary>
    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Another session was asking {Executable} for its user agent, and this launch waited for it. No user agent came of it, so this hidden launch sends the one Playwright has for a visible Chromium.")]
    public static partial void AnothersAskFailed(ILogger logger, string executable);

    [LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "{Browser} is not installed yet and cannot be asked for its user agent, so this hidden launch sends the one Playwright has for a visible Chromium; a resume once it is installed asks the browser.")]
    public static partial void NotInstalledYet(ILogger logger, string browser);
}
