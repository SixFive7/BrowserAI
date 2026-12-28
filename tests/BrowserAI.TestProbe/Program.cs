// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Hosting;
using BrowserAI.Logging;
using BrowserAI.Protocol;
using Microsoft.Extensions.Logging;

namespace BrowserAI.TestProbe;

/// <summary>
/// Runs one named probe and exits. Every probe drives real product code.
/// </summary>
internal static class Program
{
    /// <summary>Runs the probe the first argument names.</summary>
    /// <remarks>
    /// <b>Asynchronous since 2026-10-11</b>, the maintainer's decision 54, in his words
    /// verbatim: <i>"Never block a worker anywhere."</i> Every probe awaits what it waits
    /// for, as the product it stands beside does.
    /// </remarks>
    /// <param name="args">The probe and its arguments.</param>
    /// <returns>The probe's exit code.</returns>
    private static async Task<int> Main(string[] args)
    {
        if (args.Length is 0)
        {
            // The shell starts a program it is handed with no argument of ours, so the
            // priority probe's report travels in the environment (2026-12-26).
            if (Environment.GetEnvironmentVariable(PriorityProbe.ReportVariable) is { Length: > 0 } told)
            {
                return await PriorityProbe.TellAsync(told);
            }

            return Usage();
        }

        return args[0] switch
        {
            "log-once" when args.Length is 3 => LogOnce(args[1], args[2]),
            "log-many" when args.Length is 4 => LogMany(args[1], args[2], int.Parse(args[3], CultureInfo.InvariantCulture)),
            "crash" when args.Length is 2 => Crash(args[1]),
            "transport-child" when args.Length is 4 =>
                await TransportChildAsync(args[1], int.Parse(args[2], CultureInfo.InvariantCulture), args[3]),
            // <outputDirectory> <readyFile> <readySeconds> <command> [arguments...].
            // The patience is the caller's, never a constant inside the probe:
            // see JobProbe.Launcher's remarks for what two nested budgets cost.
            "job-launcher" when args.Length >= 5 =>
                await JobProbe.LauncherAsync(
                    args[1],
                    args[2],
                    TimeSpan.FromSeconds(double.Parse(args[3], CultureInfo.InvariantCulture)),
                    args[4],
                    args[5..],
                    LauncherPlant.None),
            // <reportedPid> <outputDirectory> <readyFile> <readySeconds> <command> [arguments...].
            // The same launcher with one join message more, naming <reportedPid>, posted to the
            // job's port before the child starts: what the port says of a member whose pid
            // Windows has since given to a process outside the job (95 a, 2026-10-12).
            "job-launcher-told-of" when args.Length >= 6 =>
                await JobProbe.LauncherAsync(
                    args[2],
                    args[3],
                    TimeSpan.FromSeconds(double.Parse(args[4], CultureInfo.InvariantCulture)),
                    args[5],
                    args[6..],
                    new LauncherPlant(ReportedStranger: int.Parse(args[1], CultureInfo.InvariantCulture), EndsOneMember: false)),
            // <outputDirectory> <readyFile> <readySeconds> <command> [arguments...]. The same
            // launcher, ending the child's first grandchild between the walk and its rows and
            // holding it open past its exit (95 c, 2026-10-12).
            "job-launcher-ending-one" when args.Length >= 5 =>
                await JobProbe.LauncherAsync(
                    args[1],
                    args[2],
                    TimeSpan.FromSeconds(double.Parse(args[3], CultureInfo.InvariantCulture)),
                    args[4],
                    args[5..],
                    new LauncherPlant(ReportedStranger: 0, EndsOneMember: true)),
            "job-child" when args.Length is 3 =>
                await JobProbe.ChildAsync(args[1], int.Parse(args[2], CultureInfo.InvariantCulture)),
            "job-grandchild" when args.Length is 1 => await JobProbe.GrandchildAsync(),
            "session-identity" when args.Length is 3 => await SessionProbe.IdentityAsync(args[1], args[2]),
            "session-race" when args.Length is 5 => await SessionProbe.RaceAsync(args[1], args[2], args[3], args[4]),
            "session-hold" when args.Length is 4 => await SessionProbe.HoldAsync(args[1], args[2], args[3]),
            "session-hold-gate" when args.Length is 3 => await SessionProbe.HoldGateAsync(args[1], args[2]),
            "session-hold-named" when args.Length is 3 => await SessionProbe.HoldNamedAsync(args[1], args[2]),
            "hold-file" when args.Length is 3 => await SessionProbe.HoldFileAsync(args[1], args[2]),
            "browsers-claim" when args.Length is 3 => await SessionProbe.HoldBrowsersClaimAsync(args[1], args[2]),
            "window" when args.Length is 5 => await WindowProbe.PublishAsync(args[1], args[2], args[3], args[4]),
            // <className> <title> <reportPath>. Shows a window: started only on a
            // private desktop, by WindowWatchTests' child. See WindowProbe.Show.
            "window-show" when args.Length is 4 => await WindowProbe.ShowAsync(args[1], args[2], args[3]),
            "session-sweep" when args.Length is 5 => await SessionProbe.SweepAsync(args[1], args[2], args[3], args[4]),
            "stray-sweep" when args.Length is 4 =>
                await SessionProbe.StraySweepPassAsync(args[1], args[2], int.Parse(args[3], CultureInfo.InvariantCulture)),
            "session-rewrite" when args.Length is 5 =>
                await SessionProbe.RewriteAsync(args[1], args[2], int.Parse(args[3], CultureInfo.InvariantCulture), args[4]),
            // <executable> <reportPath> [arguments...]. Starts it suspended and
            // exits; see LauncherProbe for why the order has to be a fact. The
            // arguments arrived 2026-10-08 with the one executable, whose mode is
            // its argument.
            "launch-suspended" when args.Length >= 3 => await LauncherProbe.LaunchSuspendedAsync(args[1], args[2], args[3..]),
            // The same, with this probe's own three standard handles handed on to
            // the program, for a relay that has to meet a gone launcher with a pipe
            // on its standard input (2026-10-09).
            "launch-suspended-handing-on" when args.Length >= 3 => await LauncherProbe.LaunchSuspendedHandingOnAsync(args[1], args[2], args[3..]),
            // <executable> <reportPath> [arguments...]. Puts itself at Normal processor and
            // disk priority, starts the program with its own three standard handles and stays
            // until it ends: a person's own program as the starter (2026-12-26).
            "run-at-normal" when args.Length >= 3 => await LauncherProbe.RunAtNormalAsync(args[1], args[2], args[3..]),
            // <reportPath>, three times. What this process gets when it asks for more, when it
            // lowers itself, and what a program it hands to the shell gets; see PriorityProbe.
            "raise-priority" when args.Length is 2 => await PriorityProbe.RaiseAsync(args[1]),
            "raise-in-the-products-job" when args.Length is 2 => await PriorityProbe.RaiseInAJobAsync(inTheProductsJob: true, args[1]),
            "raise-in-a-free-job" when args.Length is 2 => await PriorityProbe.RaiseInAJobAsync(inTheProductsJob: false, args[1]),
            "lower-priority" when args.Length is 2 => await PriorityProbe.LowerAsync(args[1]),
            // The same for a client's server, whose disk priority goes later (2026-12-28).
            "lower-in-two-steps" when args.Length is 2 => await PriorityProbe.LowerInTwoStepsAsync(args[1]),
            "hand-over" when args.Length is 3 => await PriorityProbe.HandOverAsync(args[1], args[2]),
            // <updater> <reportPath>. What Velopack's updater gets when the product starts it;
            // and this probe in the updater's place, which Velopack starts with --silent first.
            "hand-over-update" when args.Length is 3 => await PriorityProbe.HandOverAnUpdateAsync(args[1], args[2]),
            "--silent" when Environment.GetEnvironmentVariable(PriorityProbe.ReportVariable) is { Length: > 0 } told => await PriorityProbe.TellAsync(told),
            // <browserAi> <workingDirectory> <testPid> <reportPath> <backgroundPipe>.
            // The pipe arrived 2026-10-09: the process a client starts is a relay,
            // which holds no session, and the background it reaches is the arm's.
            "client-parent" when args.Length is 6 =>
                await ClientProbe.StartAsync(args[1], args[2], int.Parse(args[3], CultureInfo.InvariantCulture), args[4], args[5]),
            "session-index" when args.Length is 6 =>
                await SessionProbe.IndexAsync(args[1], args[2], args[3], args[4], int.Parse(args[5], CultureInfo.InvariantCulture)),
            // <releaseFile> <command> [arguments...]. Runs a real @playwright/mcp
            // child behind it and holds its browser_close until the file exists;
            // see CloseRelayProbe.
            "close-relay" when args.Length >= 3 => await CloseRelayProbe.RelayAsync(args[1], args[2], args[3..]),
            // <reportPath>. A middle process and the leaf it starts, the leaf reading
            // its parent and its parent's parent as a relay does (2026-10-10); see
            // ParentChainProbe.
            "parent-chain-middle" when args.Length is 2 => await ParentChainProbe.MiddleAsync(args[1]),
            "parent-chain" when args.Length is 2 => await ParentChainProbe.LeafAsync(args[1]),
            // <pipeName> <recordPath> <readyPath> <exitCode>. A background that takes
            // its pipe and writes its record and answers nothing; see BackgroundStandIn.
            "background-standin" when args.Length is 5 =>
                await BackgroundStandIn.RunAsync(args[1], args[2], args[3], int.Parse(args[4], CultureInfo.InvariantCulture)),
            // <documentPath> <holdSeconds>. A RegisterAI that writes its document and leaves a
            // process holding its output; see LingeringOutputProbe (2026-10-10).
            "registerai-lingering" when args.Length is 3 => await LingeringOutputProbe.WriteAsync(args[1], args[2]),
            "registerai-holder" when args.Length is 2 => await LingeringOutputProbe.HoldAsync(args[1]),
            // <documentPath> <holdSeconds> <reportPath>. The same, writing the holder's
            // pid and creation time for the arm to read (64 c, 2026-10-11).
            "output-holder" when args.Length is 4 => await LingeringOutputProbe.WriteAndReportAsync(args[1], args[2], args[3]),
            // <scenario> <argument> <boundSeconds>. One scenario of the product's own, on a
            // pool of one worker (decision 54, 2026-10-11); see StarvedPoolProbe.
            "starved" when args.Length is 4 => await StarvedPoolProbe.RunAsync(args[1], args[2], args[3]),
            // <pipeName> <readyPath>. A background that answers one connection; see StarvedPoolProbe.
            "answering-background" when args.Length is 3 => await StarvedPoolProbe.AnsweringBackgroundAsync(args[1], args[2]),
            // <imagePath> <dataRoot> <sharedFolder> <start|codex-off>. A background's
            // registration pass in a process of its own (2026-12-25); see RegistrationProbe.
            "follow-settings" when args.Length is 5 => await RegistrationProbe.FollowAsync(args[1], args[2], args[3], args[4]),
            // <pid> <attachedPath> <endingPath>. Holds a process of the arm's own at its end,
            // told to end and not gone (2026-12-26); see EndingProbe.
            "hold-at-its-end" when args.Length is 4 =>
                await EndingProbe.HoldAsync(int.Parse(args[1], CultureInfo.InvariantCulture), args[2], args[3]),
            // The arguments BrowserAI asks a Chromium for its user agent with. A copy of this
            // probe stands in for the browser (2026-12-26); see UserAgentStandIn.
            "--headless" when args.Length > 2 && args[^2] is "--dump-dom" => await UserAgentStandIn.AnswerAsync(),
            // A child that writes nothing until its input ends, and one that writes a line.
            "quiet" when args.Length is 1 => await StarvedPoolProbe.QuietAsync(),
            "say" when args.Length is 2 => await StarvedPoolProbe.SayAsync(args[1]),
            _ => Usage(),
        };
    }

    /// <summary>
    /// Stands in for the <c>@playwright/mcp</c> child while the transport that
    /// starts it is being proven.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It reports what only the child can know -- its own pid and the
    /// environment block it was actually handed -- then echoes every frame it is
    /// sent, byte for byte, and lives until its stdin closes.
    /// </para>
    /// <para>
    /// A real <c>node.exe</c> would prove the same things, and the suite
    /// deliberately does not use one: <c>payload/</c> is a build output that a
    /// clean clone does not have, and build-order step 1 requires the suite to
    /// pass there. The hazards under test -- an interposed shell, a merged
    /// environment block, an exit code read after <c>Dispose()</c> -- are
    /// properties of how Windows starts a process, not of which process it is.
    /// </para>
    /// </remarks>
    /// <param name="reportPath">Where to write the pid-and-environment report.</param>
    /// <param name="standardErrorLines">How many lines to write to stderr before anything else.</param>
    /// <param name="framePath">Where to append every frame received, exactly as its bytes arrived.</param>
    private static async Task<int> TransportChildAsync(string reportPath, int standardErrorLines, string framePath)
    {
        // First, before the report and before a single frame is read. A child
        // that only writes to stderr once it has work to do would never catch a
        // handler attached after Start().
        //
        // Console's handle instead of ILogger, deliberately: what is under test is
        // the pipe, and a logger here would prove the logging stack instead. The
        // console ban is enforced in src/ by an analyzer this test asset does not
        // reference, which is why no suppression is needed and why one must never
        // be copied from here into src/. The bytes are Console.Error's own, in its
        // encoding and with its line ends, written by the product's pump since
        // 2026-10-11 (previously Console.Error.WriteLine, a write that held the
        // thread it ran on).
#pragma warning disable CA2000 // The pump disposes the stream it wraps.
        await using (var error = StdioChannel.PumpWrites(Console.OpenStandardError()))
#pragma warning restore CA2000
        {
            for (var i = 0; i < standardErrorLines; i++)
            {
                await error.WriteAsync(Console.OutputEncoding.GetBytes($"probe-stderr#{i.ToString(CultureInfo.InvariantCulture)}{Environment.NewLine}"));
            }

            await error.FlushAsync();
        }

        var environment = new JsonObject();

        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            environment[(string)entry.Key] = (string?)entry.Value;
        }

        var report = new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["workingDirectory"] = Environment.CurrentDirectory,
            ["environment"] = environment,
        };

        await File.WriteAllTextAsync(reportPath, report.ToJsonString(new JsonSerializerOptions { WriteIndented = false }), Encoding.UTF8);

        using var channel = StdioChannel.OpenStandardStreams();
        await using var frames = new FileStream(framePath, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 0, FileOptions.Asynchronous);
        using var reader = new StreamReader(channel.Input, StdioChannel.Utf8NoBom);

        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.Length is 0)
            {
                continue;
            }

            // The bytes as they arrived, recorded so the test can assert that
            // nothing escaped them on the way down.
            var bytes = StdioChannel.Utf8NoBom.GetBytes(line);
            await frames.WriteAsync(bytes);
            await frames.WriteAsync("\n"u8.ToArray());
            await frames.FlushAsync();

            await channel.WriteFrameAsync(bytes);
        }

        return 0;
    }

    /// <summary>Writes one record through the real stack and exits cleanly.</summary>
    private static int LogOnce(string root, string message)
    {
        using var log = ProcessLog.Create(new LocalAppDataPaths(root), LogLevel.Trace);
        var logger = log.Factory.CreateLogger("BrowserAI.TestProbe");
        ProbeLog.Message(logger, message);
        return 0;
    }

    /// <summary>
    /// Writes many records so several concurrent processes can be shown not to
    /// lose each other's lines.
    /// </summary>
    private static int LogMany(string root, string tag, int count)
    {
        using var log = ProcessLog.Create(new LocalAppDataPaths(root), LogLevel.Trace);
        var logger = log.Factory.CreateLogger("BrowserAI.TestProbe");

        for (var i = 0; i < count; i++)
        {
            var marker = $"{tag}#{i.ToString(CultureInfo.InvariantCulture)}";
            ProbeLog.Message(logger, marker);
        }

        return 0;
    }

    /// <summary>
    /// Throws past the process boundary. Deliberately not inside a
    /// <c>using</c>: an unhandled exception is not guaranteed to unwind, so a
    /// last line that survives here proves the crash handler instead of a
    /// <c>finally</c>.
    /// </summary>
    private static int Crash(string root)
    {
        var log = ProcessLog.Create(new LocalAppDataPaths(root), LogLevel.Trace);
        var logger = log.Factory.CreateLogger("BrowserAI.TestProbe");
        ProbeLog.Message(logger, "about to throw");
        throw new InvalidOperationException("Deliberate unhandled exception from the crash probe.");
    }

    private static int Usage() => 2;
}

/// <summary>Source-generated log messages for the probe.</summary>
internal static partial class ProbeLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "probe: {Text}")]
    public static partial void Message(ILogger logger, string text);
}
