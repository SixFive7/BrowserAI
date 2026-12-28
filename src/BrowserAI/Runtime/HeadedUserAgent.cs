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

/// <summary>
/// The user agent a headed Chromium sends, read from the provisioned browser
/// itself, so a hidden one can send it too.
/// </summary>
/// <remarks>
/// <para>
/// <b>6 b, decided 2026-10-04 by the maintainer, in his words verbatim: <i>"6
/// b"</i></b>, on the lifetime review's question whether a switch between a
/// visible and a hidden browser should change what a server sees, whose option b
/// was <i>"Give headless the headed user agent, derived from the browser"</i>.
/// Measured 2026-10-04 at Chrome for Testing 155.0.8059.12 (<c>chromium-1247</c>):
/// a hidden Chromium (<c>chrome.exe --headless</c>) sends
/// <c>HeadlessChrome/155.0.0.0</c> where a headed one sends <c>Chrome/155.0.0.0</c>,
/// and <c>Sec-CH-UA</c> is the same in both.
/// </para>
/// <para>
/// <b>Derived from the browser and never written down</b>, the maintainer's own
/// condition. The provisioned <c>chrome.exe</c> is asked once for the user agent it
/// sends hidden, by rendering a page that writes <c>navigator.userAgent</c> with
/// <c>--headless --dump-dom</c>, and its product token <c>HeadlessChrome/</c> is
/// replaced by <c>Chrome/</c>. Every version number in the result is the
/// browser's own. Measured 2026-10-04: the ask took 708 to 832 ms over 3 runs and
/// answered exactly the headless string the browser sends to a server.
/// </para>
/// <para>
/// <b>Asked once per browser build and kept beside it</b>, in
/// <see cref="CacheFileName"/> inside the revision's own directory, so a reinstall
/// or a new revision deletes it with the tree it describes. The file carries the
/// executable's length and last write time, and a value that does not match them,
/// or does not read as a Chromium user agent, is asked again.
/// </para>
/// <para>
/// <b>Delivered as Chromium's <c>--user-agent</c> switch on a hidden launch.</b>
/// Measured 2026-10-04 against Playwright's own <c>contextOptions.userAgent</c>:
/// that one is applied page by page after a page exists, so the first request of
/// every tab a session restore reopens still carried <c>HeadlessChrome</c>, and so
/// did a service worker's script fetch. The switch is the browser's own and
/// covers every request from the first. <b>What it costs</b>: with it, Chromium
/// answers the high-entropy client hints -- the full version list, the platform
/// version, the architecture and the bitness -- with empty values, to a page that
/// asks and in the headers a server asks for with <c>Accept-CH</c>; the default
/// hints (<c>Sec-CH-UA</c>, <c>Sec-CH-UA-Mobile</c>, <c>Sec-CH-UA-Platform</c>) are
/// unchanged. See <see href="../../../internals/kb/chromium/fingerprinting.md">kb</see>.
/// </para>
/// <para>
/// <b>When it cannot be asked, the hidden browser sends <see cref="Expected"/></b>:
/// a browser that is not installed yet, an ask that fails or answers something
/// that is not a Chromium user agent. The session's log says why. ⚠️ <i>Corrected
/// 2026-12-28 (previously "the hidden browser keeps its own user agent")</i>: the
/// configuration is written when the session opens and the browser server reads it once, so
/// a session opened while Chromium was still being downloaded, the first one on a new PC,
/// told every site HeadlessChrome until its next resume. <b>An ask that failed is asked again by the
/// next hidden launch</b>: one that ran out of time since 2026-12-26, and one that could
/// not start or gave no user agent since 2026-12-28. A slow moment of the machine, or a
/// virus scanner that holds a new <c>chrome.exe</c> for a second, says nothing about the
/// browser, and the background that would have remembered it runs for days. <b>After
/// <see cref="FailedAsksInARow"/> in a row it is not asked again</b> in this process, so a
/// browser that hangs on the ask costs a hidden launch the bound that often and no more.
/// </para>
/// </remarks>
internal static class HeadedUserAgent
{
    /// <summary>The file, inside a Chromium revision's directory, that keeps the answer.</summary>
    public const string CacheFileName = "browserai-user-agent.txt";

    /// <summary>The product token a hidden Chromium sends.</summary>
    public const string HeadlessProduct = "HeadlessChrome/";

    /// <summary>The product token a headed Chromium sends in its place.</summary>
    public const string HeadedProduct = "Chrome/";

    /// <summary>The Chromium switch that sets the user agent for every request the browser makes.</summary>
    public const string Switch = "--user-agent=";

    /// <summary>
    /// How long the ask may take before BrowserAI stops waiting and launches the
    /// browser with <see cref="Expected"/>: a hang detector, never a promptness claim.
    /// </summary>
    /// <remarks>
    /// The ask is spent once per browser build, because the answer is kept, and it is
    /// often the first start of a freshly extracted browser, whose files are read from
    /// the disk then. ⚠️ <i>Corrected 2026-12-26 (previously thirty seconds, "room for a
    /// first start of a freshly extracted browser on a slow disk with a virus scanner
    /// reading every file")</i>: on a loaded machine the ask was measured at 8.1, 16.4 and
    /// 21.5 s at Normal priority, and since that day it runs at Low disk priority, at which
    /// it took up to 15.4 s with the browser's files out of memory on a machine in ordinary
    /// use. Waiting costs one call its time; giving up sends what the browser is expected to
    /// say and not what it says, <i>since 2026-12-28 (previously the name HeadlessChrome)</i>.
    /// </remarks>
    public static TimeSpan AskBound { get; } = SessionTimes.HeadedUserAgentAskBound;

    /// <summary>How many asks of one build may fail one after the other before it is not asked again in this process.</summary>
    /// <remarks>
    /// ⚠️ <i>Corrected 2026-12-28 (previously <c>AsksOutOfTimeInARow</c>, which counted only the
    /// asks that ran out of time)</i>: any other failure used to be the last ask of its process.
    /// </remarks>
    internal const int FailedAsksInARow = 3;

    /// <summary>The page the browser renders: it writes its own user agent as its body.</summary>
    private const string Page = "data:text/html,<title>ua</title><script>document.write(navigator.userAgent)</script>";

    /// <summary>
    /// Builds an ask failed for in this process, by executable and stamp, so a build
    /// is not asked again on every launch and a reinstalled one is.
    /// </summary>
    private static readonly ConcurrentDictionary<string, bool> Failed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One ask at a time per executable in this process.</summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Asking = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// How many asks of a build have ended in this process, how many of the last ones failed
    /// and what the last one gave, by executable and stamp, written while its turn is held.
    /// </summary>
    /// <remarks>
    /// <b>A launch that waited while another asked takes that ask's outcome</b>, since
    /// 2026-12-26, so that several sessions opened at once wait for one ask and not for one
    /// each: an ask can take <see cref="AskBound"/>, and a client gives a call five minutes.
    /// </remarks>
    private static readonly ConcurrentDictionary<string, (int Ended, int FailedInARow, string? Headed)> Outcomes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The user agent the Chromium at <paramref name="executable"/> sends headed,
    /// from the file beside it or asked of it.
    /// </summary>
    /// <param name="executable">The provisioned <c>chrome.exe</c>, absolute.</param>
    /// <param name="scratchDirectory">Where the ask's throwaway profile goes: this run's own directory.</param>
    /// <param name="logger">Where a failure is said.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <param name="askBound">How long the ask may take, or <see langword="null"/> for <see cref="AskBound"/>. The suite's seam.</param>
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

        // Read before anything is awaited: an ask that ends after this launch arrived is one
        // it waited for.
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
    /// The headed user agent for a hidden one: its one <see cref="HeadlessProduct"/>
    /// token replaced by <see cref="HeadedProduct"/>, and nothing else touched.
    /// </summary>
    /// <param name="headless">What the hidden browser said it sends.</param>
    /// <returns>The headed string, or <see langword="null"/> when the input is not a hidden Chromium's user agent.</returns>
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

    /// <summary>
    /// The user agent a visible Chromium of this build's revision is expected to send, for a
    /// hidden launch whose browser cannot be asked.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28, the build's choice, for the maintainer's review</b> beside his 6 b.
    /// It is what the Playwright of the same payload sends for its device <i>Desktop Chrome</i>,
    /// with the version cut to the major number as Chromium cuts it, so no version is written
    /// down here and an update of the payload moves it. It is read from the tool list compiled
    /// in, so it needs no browser.
    /// </para>
    /// <para>
    /// <b>The browser's own answer comes first</b> whenever it can be had
    /// (<see cref="ForAsync"/>). <c>HeadedUserAgentTests.AgainstARealChromiumTheExpectedUserAgentIsTheOneItSends</c>
    /// holds the two equal, so a Chromium that words its user agent in another way is a red run.
    /// </para>
    /// </remarks>
    /// <returns>The user agent, or <see langword="null"/> when Playwright's list has none that reads as one.</returns>
    public static string? Expected() => DeviceCatalogue.Find(DesktopDevice) is { } desktop ? Reduced(desktop.UserAgent) : null;

    /// <summary>Playwright's name for a Chromium on a desktop computer.</summary>
    internal const string DesktopDevice = "Desktop Chrome";

    /// <summary>A Chromium user agent with its version cut as Chromium cuts it: the major number, and three zeros.</summary>
    /// <param name="userAgent">A user agent that names a full version, <c>Chrome/160.0.8195.19</c>.</param>
    /// <returns>The same with <c>Chrome/160.0.0.0</c>, or <see langword="null"/> when it is not a visible Chromium's.</returns>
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

    /// <summary>The body text of a page <c>--dump-dom</c> wrote to standard output.</summary>
    /// <param name="dumped">What the browser printed.</param>
    /// <returns>The text between <c>&lt;body&gt;</c> and <c>&lt;/body&gt;</c>, trimmed, or <see langword="null"/>.</returns>
    public static string? BodyOf(string dumped)
    {
        ArgumentNullException.ThrowIfNull(dumped);

        var open = dumped.IndexOf("<body>", StringComparison.Ordinal);
        var close = open < 0 ? -1 : dumped.IndexOf("</body>", open, StringComparison.Ordinal);

        return close < 0 ? null : dumped[(open + "<body>".Length)..close].Trim();
    }

    /// <summary>Whether a string reads as a Chromium user agent and is safe on a command line.</summary>
    /// <param name="value">The string.</param>
    /// <returns>Printable ASCII with no quote, of a sane length, naming Mozilla and Chrome.</returns>
    internal static bool IsPlausible(string value) =>
        value.Length is >= 32 and <= 512
        && value.All(character => character is >= ' ' and <= '~' and not '"')
        && value.StartsWith("Mozilla/5.0 ", StringComparison.Ordinal)
        && value.Contains(HeadedProduct, StringComparison.Ordinal);

    /// <summary>Where the answer for one executable is kept: its revision's own directory.</summary>
    /// <param name="executable">The <c>chrome.exe</c>, two levels below the revision directory.</param>
    /// <returns>The file's path.</returns>
    internal static string CacheFileFor(string executable) =>
        Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(executable)!)!, CacheFileName);

    /// <summary>What identifies the build the answer was asked of: the executable's length and last write.</summary>
    /// <param name="executable">The <c>chrome.exe</c>.</param>
    /// <returns>The stamp.</returns>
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
            // Waits out another process reading the cache at the instant of the move since
            // 2026-10-13, the maintainer's 157 a; before that the first refusal kept nothing.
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
                // Litter in a directory the next ask writes over.
            }
        }
    }

    /// <summary>Asks the browser, hidden, for the user agent it sends.</summary>
    /// <param name="executable">The <c>chrome.exe</c>.</param>
    /// <param name="scratchDirectory">Where the throwaway profile goes.</param>
    /// <param name="logger">Where the job's own failures are said.</param>
    /// <param name="bound">How long all of it may take, from the start to the last of its output.</param>
    /// <returns>What it said, or <see langword="null"/>; whether it ran out of time; and why it could not be started or read, or <see langword="null"/> when it could.</returns>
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
            // The deadline, met while the output was read: a process of the browser's that
            // outlived it holds the pipe.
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
            // The pipe was closed under the read, which ending the job does to an
            // ask that ran out of time.
            return string.Empty;
        }
    }
}

/// <summary>What the derivation of the headed user agent says.</summary>
internal static partial class UserAgentLog
{
    /// <summary>The headed user agent was asked of the browser and kept.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="executable">The browser.</param>
    /// <param name="userAgent">What a hidden launch will send.</param>
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Asked {Executable} for the user agent it sends hidden, and a hidden launch now sends the headed one: {UserAgent}")]
    public static partial void Derived(ILogger logger, string executable, string userAgent);

    /// <summary>The browser answered something that is not a hidden Chromium's user agent.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="executable">The browser.</param>
    /// <param name="answer">What it answered.</param>
    /// <param name="next">Whether the next launch asks again.</param>
    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Asked {Executable} for the user agent it sends hidden and could not read one from its answer ({Answer}), so this hidden launch sends the one Playwright has for a visible Chromium. {Next}")]
    public static partial void NotDerived(ILogger logger, string executable, string answer, string next);

    /// <summary>The ask did not finish inside its bound.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="executable">The browser.</param>
    /// <param name="bound">The bound.</param>
    /// <param name="next">Whether the next launch asks again.</param>
    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Asking {Executable} for its user agent did not finish in {Bound}, so it was ended and this hidden launch sends the one Playwright has for a visible Chromium. {Next}")]
    public static partial void AskHung(ILogger logger, string executable, TimeSpan bound, string next);

    /// <summary>The ask could not be started or read.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="executable">The browser.</param>
    /// <param name="reason">What failed.</param>
    /// <param name="next">Whether the next launch asks again.</param>
    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Asking {Executable} for its user agent failed ({Reason}), so this hidden launch sends the one Playwright has for a visible Chromium. {Next}")]
    public static partial void AskFailed(ILogger logger, string executable, string reason, string next);

    /// <summary>The answer could not be kept beside the browser.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="file">The file.</param>
    /// <param name="reason">What failed.</param>
    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "The headed user agent could not be kept in {File} ({Reason}); this launch uses it and the next process asks the browser again.")]
    public static partial void NotKept(ILogger logger, string file, string reason);

    /// <summary>The ask of another launch, which this one waited for, gave nothing.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="executable">The browser.</param>
    [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Another session was asking {Executable} for its user agent, and this launch waited for it. No user agent came of it, so this hidden launch sends the one Playwright has for a visible Chromium.")]
    public static partial void AnothersAskFailed(ILogger logger, string executable);

    /// <summary>The browser is not installed yet, so there is nothing to ask.</summary>
    /// <param name="logger">Where to write.</param>
    /// <param name="browser">The family.</param>
    [LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "{Browser} is not installed yet and cannot be asked for its user agent, so this hidden launch sends the one Playwright has for a visible Chromium; a resume once it is installed asks the browser.")]
    public static partial void NotInstalledYet(ILogger logger, string browser);
}
