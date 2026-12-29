// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// What a browser server writes to stderr: a line that looks like an error becomes a warning in the log, and
/// every other line does not.
/// </summary>
/// <remarks>
/// <c>@playwright/mcp</c> prints a harmless <c>Session: &lt;path&gt;</c> line on a healthy start with
/// <c>saveSession</c> on. If that were a warning, people would learn to ignore the warnings that matter. That
/// line comes from a real start here, because only that shows that upstream still prints it.
/// </remarks>
internal sealed class StandardErrorClassifierTests
{
    /// <summary>The log's event ids for a harmless line and for an error line.</summary>
    private const int BenignEventId = 11;

    private const int DiagnosticEventId = 14;

    /// <summary>
    /// An option that <c>@playwright/mcp</c> does not have. It writes an error to stderr and ends with a non-zero
    /// exit code.
    /// </summary>
    private static readonly string[] DeadFlag = ["--output-mode", "tokens"];

    [Test]
    public async Task TheTwoRegexesAreByteIdenticalToTheReferenceImplementations()
    {
        // The reference file is read here in the simplest way, without the product's code, so that both sides
        // cannot share a mistake.
        var reference = new FileInfo(Path.Combine(
            RepositoryLayout.Root.FullName, "src", "BrowserAI", "Protocol", "StandardErrorClassifier.reference.ps1"));

        await Assert.That(reference.Exists).IsTrue();

        var lines = await File.ReadAllLinesAsync(reference.FullName);
        var excerpt = lines.SkipWhile(line => !line.Contains("begin verbatim excerpt", StringComparison.Ordinal)).Skip(1);

        var patterns = excerpt
            .Where(line => line.Contains("-match", StringComparison.Ordinal))
            .Select(line => line[(line.IndexOf('\'', StringComparison.Ordinal) + 1)..line.LastIndexOf('\'', StringComparison.Ordinal)])
            .ToList();

        // Exactly two, in the reference's own order. Another number means that the excerpt changed.
        await Assert.That(patterns.Count).IsEqualTo(2);
        await Assert.That(patterns[0]).IsEqualTo(StandardErrorClassifier.ErrorPrefixPattern);
        await Assert.That(patterns[1]).IsEqualTo(StandardErrorClassifier.ErrorPhrasePattern);

        // The file says where the copy came from, so that it can be checked again.
        var provenance = string.Join('\n', lines);
        await Assert.That(provenance).Contains("Workspace657");
        await Assert.That(provenance).Contains("a9ac74738fe63ca8aee588489313b77574e2e504");
    }

    [Test]
    [Arguments("error: unknown option '--output-mode'")]
    [Arguments("Error: something went wrong")]
    [Arguments("  fatal: could not read the config")]
    [Arguments("unknown option --nope")]
    [Arguments("Browser \"chromium\" is not installed; expected executable at C:\\x\\chrome.exe")]
    [Arguments("Error: ENOENT: no such file or directory, open 'C:\\x'")]
    [Arguments("EACCES: permission denied")]
    [Arguments("Cannot find module 'playwright-core'")]
    public async Task AnErrorShapedLineIsClassifiedAsAnError(string line) =>
        await Assert.That(StandardErrorClassifier.LooksLikeError(line)).IsTrue();

    [Test]
    [Arguments("Session: C:\\sessions\\alpha\\output\\session-1786895796938")]
    [Arguments("")]
    [Arguments("   ")]
    [Arguments("Listening on stdio")]
    // A word like "errors" in a sentence is no error. The pattern needs it at the start of a line.
    [Arguments("no errors were found")]
    [Arguments("the run completed with 0 errors")]
    public async Task BenignOutputIsNotClassifiedAsAnError(string line) =>
        await Assert.That(StandardErrorClassifier.LooksLikeError(line)).IsFalse();

    [Test]
    public async Task ATextClassifiesTheSameWholeAsItDoesLineByLine()
    {
        // The reference looks at the whole of stderr and the product at one line at a time. Both have to give the
        // same answer.
        string[] buffers =
        [
            "Session: C:\\x\nSession: C:\\y",
            "Session: C:\\x\nerror: unknown option '--output-mode'",
            "no errors\nnothing to report",
            "  \n\nerror: late diagnostic\n",
            "Browser \"chromium\" is not installed; expected executable at C:\\x\nSession: C:\\y",
        ];

        foreach (var buffer in buffers)
        {
            var whole = StandardErrorClassifier.LooksLikeError(buffer);
            var anyLine = buffer.Split('\n').Any(StandardErrorClassifier.LooksLikeError);

            await Assert.That(whole).IsEqualTo(anyLine);
        }
    }

    [Test]
    public async Task AStartupDiagnosticFromARealChildReachesTheLogAtAWarning()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var scratch = await ScratchDirectory.CreateAsync("stderr-diagnostic");
        using var capture = new CapturingLoggerProvider();
        using var factory = Factory(capture);

        // The product's own launch options with one unknown option added. The child ends before it starts a
        // browser, so no browser is needed.
        var options = WithArguments(await LaunchOptionsAsync(scratch.Path, saveSession: false), DeadFlag);
        var transport = new DirectStdioClientTransport(options, factory);
        var session = (ChildProcessSession)await transport.ConnectAsync();

        try
        {
            await WaitForAsync(capture, DiagnosticEventId);
        }
        finally
        {
            await session.DisposeAsync();
        }

        var diagnostics = Records(capture, DiagnosticEventId);

        // The level is what the classifier decides, and the text shows that it was about the right line.
        await Assert.That(diagnostics.Count).IsGreaterThan(0);
        await Assert.That(diagnostics.All(record => record.Level >= LogLevel.Warning)).IsTrue();
        await Assert.That(diagnostics.Any(record => record.Message.Contains("unknown option", StringComparison.Ordinal))).IsTrue();

        // The line was not logged a second time as harmless.
        await Assert.That(Records(capture, BenignEventId)
            .Any(record => record.Message.Contains("unknown option", StringComparison.Ordinal))).IsFalse();

        // The child ended because of it, and its exit code can still be read after disposal.
        await Assert.That(session.ExitCode).IsEqualTo(1);
    }

    [Test]
    [Property("Ring", "Browser")]
    public async Task ARealHealthyStartPrintsTheBenignSessionLineAndIsNotWarnedAbout()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var scratch = await ScratchDirectory.CreateAsync("stderr-benign");
        using var capture = new CapturingLoggerProvider();
        using var factory = Factory(capture);

        // Upstream writes the line only with saveSession on, and only when it opens a browser context. So this
        // starts a real browser.
        var options = await LaunchOptionsAsync(scratch.Path, saveSession: true);
        var transport = new DirectStdioClientTransport(options, factory);

        await using (var child = await ChildConnection.ConnectAsync(
            transport,
            factory,
            "stderr-benign/",
            (_, _) => ValueTask.CompletedTask))
        {
            var answer = await child.AskAsync(
                "tools/call",
                new JsonObject
                {
                    ["name"] = "browser_navigate",
                    ["arguments"] = new JsonObject { ["url"] = SliceRun.TargetUrl },
                },
                CancellationToken.None);

            // If the navigation failed, this was no healthy start.
            await Assert.That(answer.TransportFailure?.ToString()).IsNull();
            await Assert.That(answer.ProtocolFailure?.Message).IsNull();
            await Assert.That((bool?)answer.Response?.Result?["isError"]).IsNotEqualTo(true);

            await WaitForAsync(capture, BenignEventId, record => record.Message.Contains("Session: ", StringComparison.Ordinal));
        }

        var session = Records(capture, BenignEventId)
            .FirstOrDefault(record => record.Message.Contains("Session: ", StringComparison.Ordinal));

        // Upstream still prints it.
        await Assert.That(session).IsNotNull();
        await Assert.That(session!.Level).IsEqualTo(LogLevel.Debug);

        // The line exactly as the child wrote it, taken from the log.
        var line = session.Message[session.Message.IndexOf("Session: ", StringComparison.Ordinal)..];

        await Assert.That(Path.IsPathFullyQualified(line["Session: ".Length..])).IsTrue();
        await Assert.That(StandardErrorClassifier.LooksLikeError(line)).IsFalse();

        // Nothing about this start became a warning.
        var warned = Records(capture, DiagnosticEventId);

        await Assert.That(string.Join(" | ", warned.Select(record => record.Message))).IsEmpty();
    }

    private static ILoggerFactory Factory(CapturingLoggerProvider capture) =>
        LoggerFactory.Create(builder =>
        {
            // The harmless lines are logged at Debug, which the default level leaves out. Then a classifier that logs
            // nothing at all would pass.
            _ = builder.SetMinimumLevel(LogLevel.Trace);
            _ = builder.AddProvider(capture);
        });

    private static async Task<ChildProcessOptions> LaunchOptionsAsync(string root, bool saveSession)
    {
        var work = Path.Combine(root, "work");
        _ = Directory.CreateDirectory(work);

        return await ChildLaunch.CreateAsync(
            RepositoryPayload.Layout,
            BrowserAiPaths.BrowsersDirectory,
            work,
            Path.Combine(work, "playwright-mcp.config.json"),
            BrowserConfiguration.Generate(new BrowserConfigurationRequest
            {
                Browser = ProvisionedBrowsers.Chromium,
                Headless = true,
                UserDataDirectory = Path.Combine(work, SessionLayout.ProfileFolderName),
                OutputDirectory = Path.Combine(work, SessionLayout.OutputFolderName),
                DownloadsDirectory = Path.Combine(work, SessionLayout.DownloadsFolderName),
                Capabilities = BrowserConfiguration.GrantedCapabilities,
                SaveSession = saveSession,
            }),
            name: "playwright-mcp[stderr]");
    }

    private static ChildProcessOptions WithArguments(ChildProcessOptions options, IEnumerable<string> extra) =>
        new()
        {
            Command = options.Command,
            WorkingDirectory = options.WorkingDirectory,
            Environment = options.Environment,
            Arguments = [.. options.Arguments, .. extra],
            ShutdownTimeout = options.ShutdownTimeout,
            TreeEndTimeout = options.TreeEndTimeout,
            StandardErrorLines = options.StandardErrorLines,
            Name = options.Name,
        };

    private static List<LogRecord> Records(CapturingLoggerProvider capture, int eventId) =>
        [.. capture.Records.Where(record => record.EventId.Id == eventId)];

    private static async Task WaitForAsync(
        CapturingLoggerProvider capture,
        int eventId,
        Func<LogRecord, bool>? predicate = null)
    {
        // stderr has its own reader, so the answer can come before the line. Running out of time is no failure
        // here; the checks after it say what was missing.
        var deadline = Stopwatch.StartNew();

        while (deadline.Elapsed < TestDefaults.ProcessHang)
        {
            if (Records(capture, eventId).Any(predicate ?? (_ => true)))
            {
                return;
            }

            await Task.Delay(25);
        }
    }
}
