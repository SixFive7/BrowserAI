// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Background;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Logging;
using BrowserAI.Protocol;
using BrowserAI.Registration;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI;

/// <summary>The relay: what an AI app starts, <c>BrowserAI.exe --mcp</c>.</summary>
internal static partial class Program
{
    /// <summary>
    /// The relay: answers the handshake and the tool list from the binary, and passes every call to the
    /// background, holding it while there is none.
    /// </summary>
    /// <remarks>There is one relay per client process, and it starts nothing: no background, no task, no child.</remarks>
    private static async Task<int> RunTheRelayAsync(string[] args, LocalAppDataPaths paths, ProcessLog log, ILogger logger)
    {
        var relayLogger = log.Factory.CreateLogger("BrowserAI.Relay");
        var installRoot = InstallLocation.RootAppDir;
        var pipeName = StartArguments.ValueOf(args, BackgroundPipe.PipeArgument) is { Length: > 0 } named
            ? named
            : BackgroundPipe.NameFor(installRoot, paths.RootAppDir);

        // Asked again for every sentence, because the relay lives as long as its app and each day has a log of its own.
        string logAt(DateTimeOffset moment) => RollingFileWriter.LogOf(paths.LogDirectory, moment);

        using var finder = new BackgroundFinder(
            new BackgroundFinderSettings
            {
                PipeName = pipeName,
                RecordPath = BackgroundRecord.PathFor(paths.RootAppDir, pipeName),
                InstallRoot = installRoot,
                DataRoot = paths.RootAppDir,
                TaskName = installRoot is { } root && InstallLocation.AppId is { Length: > 0 } appId ? SignInTask.NameFor(appId, root) : null,
                Executable = Environment.ProcessPath ?? string.Empty,
                Build = BuildVersion.Current,
                LogAt = logAt,

                // A shipping copy outside the standard folder answers every call with why it was not set up.
                NotSetUp = StandardLocation.Judge(InstallLocation.AppId, installRoot)?.AsRootRefusal(),
            },
            relayLogger);

        var handshake = SdkHandshake.Start();

        await using var handshakeScope = handshake.ConfigureAwait(false);

        using var stopping = new CancellationTokenSource();
        using var client = ClientLivenessWatcher.ForParentProcess(stopping.Cancel, logger);
        using var channel = StdioChannel.OpenStandardStreams();

        var engine = new RelayEngine(
            channel.Input,
            channel.Output,
            finder,
            handshake,
            static () => SessionToolSurface.Rewrite(UpstreamToolList.Compiled.Result(), ToolVerdicts.Compiled),

            // The parent is read here and not in the loop: its command line decides how the client reconnects,
            // and its creation time and its own parent say which conversation and which VS Code window it is.
            static clientName => ClientRecognition.Read(clientName, ProcessLiveness.ReadParent(), Environment.GetEnvironmentVariable),
            new RelayFacts(
                BuildVersion.Current,
                Environment.ProcessId,
                ProcessLiveness.ParentProcessId() is var parent and > 0 ? parent : null,
                Environment.CurrentDirectory,
                paths.RootAppDir,
                logAt,

                // A build that is not installed names the command that starts its own background, where an installed
                // one names the Start Menu.
                installRoot is null ? RelayErrors.DeveloperStart(Environment.ProcessPath ?? string.Empty, paths.RootAppDir) : null),

            // The tool list this relay's client was last answered.
            new ToolListRecordFile(paths.RootAppDir, ToolListRecordFile.Parent, Environment.CommandLine),

            // The relay lowers its own priority after its first tool list, so that the app does not wait longer
            // for it.
            ProcessPriority.Lower,
            AwakeClock.OfThisPc,
            relayLogger);

        var end = await engine.RunAsync(stopping.Token).ConfigureAwait(false);

        var why = end.InWords();

        RelayModeLog.Ended(relayLogger, why);

        return 0;
    }
}

/// <summary>Log messages for the relay mode.</summary>
/// <remarks>The ids start at 25, because this writes under the relay's logger and shares its category with <c>RelayLog</c>.</remarks>
internal static partial class RelayModeLog
{
    [LoggerMessage(EventId = 25, Level = LogLevel.Information, Message = "The relay ended: {Why}.")]
    public static partial void Ended(ILogger logger, string why);
}
