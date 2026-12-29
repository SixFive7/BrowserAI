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
using BrowserAI.Relay;
using Microsoft.Extensions.Logging;

namespace BrowserAI.TestProbe;

/// <summary>Runs one named probe and exits. Every probe drives real product code.</summary>
internal static class Program
{
    /// <summary>Runs the probe the first argument names.</summary>
    private static async Task<int> Main(string[] args)
    {
        if (args.Length is 0)
        {
            // The shell starts a program it is handed with no argument of ours, so the priority probe's report
            // path travels in the environment.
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
            // <outputDirectory> <readyFile> <readySeconds> <command> [arguments...]. The patience is the
            // caller's: see JobProbe.LauncherAsync.
            "job-launcher" when args.Length >= 5 =>
                await JobProbe.LauncherAsync(
                    args[1],
                    args[2],
                    TimeSpan.FromSeconds(double.Parse(args[3], CultureInfo.InvariantCulture)),
                    args[4],
                    args[5..],
                    LauncherPlant.None),
            // <reportedPid> <outputDirectory> <readyFile> <readySeconds> <command> [arguments...]. The same
            // launcher with one more join message, naming <reportedPid>, posted before the child starts: what the
            // port says of a member whose pid now names a process outside the job.
            "job-launcher-told-of" when args.Length >= 6 =>
                await JobProbe.LauncherAsync(
                    args[2],
                    args[3],
                    TimeSpan.FromSeconds(double.Parse(args[4], CultureInfo.InvariantCulture)),
                    args[5],
                    args[6..],
                    new LauncherPlant(ReportedStranger: int.Parse(args[1], CultureInfo.InvariantCulture), EndsOneMember: false)),
            // <outputDirectory> <readyFile> <readySeconds> <command> [arguments...]. The same launcher, ending the
            // child's first grandchild between the walk and its rows and holding it open past its exit.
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
            // <className> <title> <reportPath>. Shows a window, so it is started only on a private desktop, by
            // WindowWatchTests' child.
            "window-show" when args.Length is 4 => await WindowProbe.ShowAsync(args[1], args[2], args[3]),
            "session-sweep" when args.Length is 5 => await SessionProbe.SweepAsync(args[1], args[2], args[3], args[4]),
            "stray-sweep" when args.Length is 4 =>
                await SessionProbe.StraySweepPassAsync(args[1], args[2], int.Parse(args[3], CultureInfo.InvariantCulture)),
            "session-rewrite" when args.Length is 5 =>
                await SessionProbe.RewriteAsync(args[1], args[2], int.Parse(args[3], CultureInfo.InvariantCulture), args[4]),
            // <executable> <reportPath> [arguments...]. Starts it suspended and exits.
            "launch-suspended" when args.Length >= 3 => await LauncherProbe.LaunchSuspendedAsync(args[1], args[2], args[3..]),
            // The same, handing this probe's own three standard handles on to the program.
            "launch-suspended-handing-on" when args.Length >= 3 => await LauncherProbe.LaunchSuspendedHandingOnAsync(args[1], args[2], args[3..]),
            // <executable> <reportPath> [arguments...]. Puts itself at Normal priority, starts the program with its
            // own three standard handles and stays until it ends, as a person's own program would.
            "run-at-normal" when args.Length >= 3 => await LauncherProbe.RunAtNormalAsync(args[1], args[2], args[3..]),
            // <reportPath>. What this process gets when it asks for more and when it lowers itself, and what a
            // program it hands to the shell gets.
            "raise-priority" when args.Length is 2 => await PriorityProbe.RaiseAsync(args[1]),
            "raise-in-the-products-job" when args.Length is 2 => await PriorityProbe.RaiseInAJobAsync(inTheProductsJob: true, args[1]),
            "raise-in-a-free-job" when args.Length is 2 => await PriorityProbe.RaiseInAJobAsync(inTheProductsJob: false, args[1]),
            "lower-priority" when args.Length is 2 => await PriorityProbe.LowerAsync(args[1]),
            // The same for a client's server, which lowers itself later.
            "lower-later" when args.Length is 2 => await PriorityProbe.LowerLaterAsync(args[1]),
            "hand-over" when args.Length is 3 => await PriorityProbe.HandOverAsync(args[1], args[2]),
            // <updater> <reportPath>. What Velopack's updater gets when the product starts it, and this probe in
            // the updater's place, which Velopack starts with --silent first.
            "hand-over-update" when args.Length is 3 => await PriorityProbe.HandOverAnUpdateAsync(args[1], args[2]),
            "--silent" when Environment.GetEnvironmentVariable(PriorityProbe.ReportVariable) is { Length: > 0 } told => await PriorityProbe.TellAsync(told),
            // <browserAi> <workingDirectory> <testPid> <reportPath> <backgroundPipe>.
            "client-parent" when args.Length is 6 =>
                await ClientProbe.StartAsync(args[1], args[2], int.Parse(args[3], CultureInfo.InvariantCulture), args[4], args[5]),
            "session-index" when args.Length is 6 =>
                await SessionProbe.IndexAsync(args[1], args[2], args[3], args[4], int.Parse(args[5], CultureInfo.InvariantCulture)),
            // <releaseFile> <command> [arguments...]. Runs a real @playwright/mcp child behind it and holds its
            // browser_close until the file exists.
            "close-relay" when args.Length >= 3 => await CloseRelayProbe.RelayAsync(args[1], args[2], args[3..]),
            // <reportPath>. A middle process and the leaf it starts, which reads its parent and its parent's parent
            // as a relay does.
            "parent-chain-middle" when args.Length is 2 => await ParentChainProbe.MiddleAsync(args[1]),
            "parent-chain" when args.Length is 2 => await ParentChainProbe.LeafAsync(args[1]),
            // <pipeName> <recordPath> <readyPath> <exitCode>. A background that takes its pipe, writes its record
            // and answers nothing.
            "background-standin" when args.Length is 5 =>
                await BackgroundStandIn.RunAsync(args[1], args[2], args[3], int.Parse(args[4], CultureInfo.InvariantCulture)),
            // <documentPath> <holdSeconds> <reportPath>. A RegisterAI that writes its document and leaves a process
            // behind that holds its output. The report names that process by its pid and creation time.
            "output-holder" when args.Length is 4 => await LingeringOutputProbe.WriteAndReportAsync(args[1], args[2], args[3]),
            "registerai-holder" when args.Length is 2 => await LingeringOutputProbe.HoldAsync(args[1]),
            // <scenario> <argument> <boundSeconds>. One scenario of the product's own, on a pool of one worker.
            "starved" when args.Length is 4 => await StarvedPoolProbe.RunAsync(args[1], args[2], args[3]),
            // <pipeName> <readyPath>. A background that answers one connection.
            "answering-background" when args.Length is 3 => await StarvedPoolProbe.AnsweringBackgroundAsync(args[1], args[2]),
            // <imagePath> <dataRoot> <sharedFolder> <start|codex-off>. A background's registration pass in a
            // process of its own.
            "follow-settings" when args.Length is 5 => await RegistrationProbe.FollowAsync(args[1], args[2], args[3], args[4]),
            // <pid> <attachedPath> <endingPath>. Holds a process of the test's own at its end, told to end and not
            // gone.
            "hold-at-its-end" when args.Length is 4 =>
                await EndingProbe.HoldAsync(int.Parse(args[1], CultureInfo.InvariantCulture), args[2], args[3]),
            // The arguments BrowserAI asks a Chromium for its user agent with. A copy of this probe stands in for
            // the browser.
            "--headless" when args.Length > 2 && args[^2] is "--dump-dom" => await UserAgentStandIn.AnswerAsync(),
            // A child that writes nothing until its input ends, and one that writes a line.
            "quiet" when args.Length is 1 => await StarvedPoolProbe.QuietAsync(),
            "say" when args.Length is 2 => await StarvedPoolProbe.SayAsync(args[1]),
            _ => Usage(),
        };
    }

    /// <summary>
    /// Stands in for the <c>@playwright/mcp</c> child in the tests of the transport that starts it: reports its
    /// pid and the environment it was given, echoes every frame byte for byte, and lives until its stdin closes.
    /// </summary>
    /// <remarks>
    /// It is no real <c>node.exe</c>, because a clean clone has no <c>payload/</c> and the suite has to pass
    /// there. What is tested is how Windows starts a process, not which process it is.
    /// </remarks>
    private static async Task<int> TransportChildAsync(string reportPath, int standardErrorLines, string framePath)
    {
        // Written before the report and before any frame is read, or a handler that is attached after the start
        // would never be caught. Console's handle, and not a logger: what is under test is the pipe. The console
        // ban holds in src/ only, so do not copy this there.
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

        // It throws on bytes that are no UTF-8, because a character replaced without a word would hide the damage.
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        using var channel = StdioChannel.OpenStandardStreams();
        await using var frames = new FileStream(framePath, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 0, FileOptions.Asynchronous);
        using var reader = new StreamReader(channel.Input, utf8);

        while (await reader.ReadLineAsync() is { } line)
        {
            if (line.Length is 0)
            {
                continue;
            }

            // The bytes as they arrived, so that the test can see that nothing escaped them on the way down.
            var bytes = utf8.GetBytes(line);
            await frames.WriteAsync(bytes);
            await frames.WriteAsync("\n"u8.ToArray());
            await frames.FlushAsync();

            await RelayLines.WriteAsync(channel.Output, bytes, CancellationToken.None);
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
    /// Writes many records, so that several processes at once can be shown not to lose each other's lines.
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
    /// Throws past the process boundary. The log is not in a <c>using</c>: an unhandled exception need not
    /// unwind, so a last line that is there proves the crash handler and not a <c>finally</c>.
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

internal static partial class ProbeLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "probe: {Text}")]
    public static partial void Message(ILogger logger, string text);
}
