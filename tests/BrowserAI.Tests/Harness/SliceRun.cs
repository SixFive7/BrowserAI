// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>One live process seen from outside. What could not be read is <see langword="null"/>.</summary>
internal sealed record ObservedProcess(int ProcessId, long CreatedFileTime, string? ImagePath, string? CommandLine, int? ParentProcessId = null);

/// <summary>
/// Everything one run of the published binary with a real browser produced. It is captured
/// once and many tests assert on it, so that every fact is about the same launch.
/// </summary>
/// <remarks>
/// Do not assert on <paramref name="StandardError"/> that a record was written. The run kills
/// BrowserAI, and the console logger loses what it still holds at that moment. Use
/// <paramref name="ProcessLog"/>, which is written unbuffered. <paramref name="Processes"/> is
/// the job while the browser is up, and <paramref name="Survivors"/> what still ran after the
/// kill.
/// </remarks>
internal sealed record SliceRun(
    JsonObject InitializeResult,
    IReadOnlyList<string> ToolNames,
    JsonArray ToolList,
    JsonObject NavigateEnvelope,
    string NavigateText,
    JsonObject ScreenshotEnvelope,
    string ScreenshotFile,
    byte[] ScreenshotBytes,
    IReadOnlyList<ObservedProcess> Processes,
    int BrowserAiProcessId,
    IReadOnlyList<ObservedProcess> Survivors,
    string StandardError,
    string ProcessLog,
    string SessionDirectory,
    string InitText)
{
    private static readonly Lazy<Task<SliceRun>> Shared = new(CaptureAsync);

    /// <summary>
    /// The page every browser assertion opens. Not <c>about:blank</c>: its snapshot is empty, so
    /// a proxy that returned nothing would pass.
    /// </summary>
    public const string TargetUrl = "data:text/html,<h1>ok</h1>";

    /// <summary>The protocol revision the raw client offers.</summary>
    public const string OfferedProtocolVersion = "2025-11-25";

    /// <summary>The one capture, made at most once per test process.</summary>
    public static async Task<SliceRun> SharedAsync()
    {
        await SuiteEnvironment.RequireWhatASharedRunStartsAsync().ConfigureAwait(false);

        return await Shared.Value.ConfigureAwait(false);
    }

    /// <summary>Every process that runs the Chromium under a browsers root, the browser and its children.</summary>
    public IReadOnlyList<ObservedProcess> ChromiumProcesses(string browsersDirectory) =>
    [
        .. Processes.Where(process => process.ImagePath is { } path
            && path.StartsWith(browsersDirectory, StringComparison.OrdinalIgnoreCase)),
    ];

    /// <summary>
    /// The Playwright servers of this run's sessions: each payload <c>node.exe</c> that started a
    /// browser. The stray sweep and an installer also start a node in the same job, and neither
    /// of those starts a browser.
    /// </summary>
    public static IReadOnlyList<ObservedProcess> SessionServersIn(IReadOnlyList<ObservedProcess> processes, string browsersDirectory)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(browsersDirectory);

        var parents = processes
            .Where(process => process.ImagePath is { } path
                && path.StartsWith(browsersDirectory, StringComparison.OrdinalIgnoreCase)
                && process.CommandLine is { } line
                && line.Contains("--remote-debugging-pipe", StringComparison.Ordinal)
                && !line.Contains("--type=", StringComparison.Ordinal))
            .Select(browser => browser.ParentProcessId)
            .ToHashSet();

        return
        [
            .. processes.Where(process => process.ImagePath?.EndsWith(@"payload\node\node.exe", StringComparison.OrdinalIgnoreCase) is true
                && parents.Contains(process.ProcessId)),
        ];
    }

    /// <summary>
    /// The browser process itself, and not its renderers and utilities. They all run the same
    /// image; only the browser has <c>--remote-debugging-pipe</c> without a <c>--type=</c>.
    /// </summary>
    public ObservedProcess BrowserProcess(string browsersDirectory) =>
        ChromiumProcesses(browsersDirectory).SingleOrDefault(process =>
            process.CommandLine is { } line
            && line.Contains("--remote-debugging-pipe", StringComparison.Ordinal)
            && !line.Contains("--type=", StringComparison.Ordinal))
        ?? throw new InvalidOperationException(
            "No Chromium process in the job looks like the browser process. Members: "
            + string.Join("; ", Processes.Select(process => $"{process.ProcessId} {process.ImagePath}")));

    private static async Task<SliceRun> CaptureAsync()
    {
        using var scratch = await ScratchDirectory.CreateAsync("slice");

        // The client's job also contains what is started here: when anything below throws, the
        // job closes and ends the browser.
        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            scratch.Path,
            PublishedSlice.InheritedEnvironment());

        // The background holds the session, so this run's log and its containment are about that
        // process. The relay that the client starts holds none.
        var relay = client.ProcessId;
        var browserAi = client.BackgroundProcessId
            ?? throw new InvalidOperationException("The slice's published relay was started with no background beside it.");
        var browserAiCreated = ProcessIdentity.CreationTimeOf(browserAi);

        var initialize = await client.InitializeAsync(OfferedProtocolVersion).ConfigureAwait(false);

        var tools = await client.RoundTripAsync("tools/list", new JsonObject()).ConfigureAwait(false);
        var toolList = tools["tools"]!.AsArray();
        var names = toolList.Select(tool => (string)tool!["name"]!).ToList();

        var session = Path.Combine(scratch.Path, "slice-session");

        var init = await client.EnvelopeAsync("tools/call", new JsonObject
        {
            ["name"] = "browserai_init",
            ["arguments"] = new JsonObject
            {
                ["directory"] = session,
                ["purpose"] = "the vertical slice's own session",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            },
        }).ConfigureAwait(false);

        var initText = string.Join(
            "\n",
            (init["result"]?["content"]?.AsArray() ?? [])
                .Where(block => (string?)block!["type"] == "text")
                .Select(block => (string?)block!["text"] ?? string.Empty));

        var navigate = await client.EnvelopeAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_navigate",
            ["arguments"] = new JsonObject { ["url"] = TargetUrl, ["session"] = session, ["why"] = "the suite exercising this call" },
        }).ConfigureAwait(false);

        var text = string.Join(
            "\n",
            (navigate["result"]?["content"]?.AsArray() ?? [])
                .Where(block => (string?)block!["type"] == "text")
                .Select(block => (string?)block!["text"] ?? string.Empty));

        // No filename, on purpose: Playwright puts the image into the answer only when none is
        // given. Asked again while Playwright's limit on a screenshot runs out.
        var screenshot = (await AskedAgain.WhileUpstreamsTimeRunsOutAsync("browser_take_screenshot", () => client.EnvelopeAsync("tools/call", new JsonObject
        {
            ["name"] = "browser_take_screenshot",
            ["arguments"] = new JsonObject { ["session"] = session, ["why"] = "the suite exercising this call" },
        })).ConfigureAwait(false)).Envelope;

        var screenshotFile = ArtifactPathIn(screenshot, Path.Combine(session, SessionLayout.OutputFolderName));

        // Read here, because the scratch folder is gone when this method returns.
        var screenshotBytes = screenshotFile.Length is not 0 && File.Exists(screenshotFile)
            ? await File.ReadAllBytesAsync(screenshotFile).ConfigureAwait(false)
            : [];

        // Read while the browser is up. Everything after this line is teardown.
        var processes = Observe(client.JobProcessIds());

        // BrowserAI is killed from outside and runs no code after that, so only Windows closing
        // its last job handle can clean up.
        ProcessIdentity.Terminate(browserAi, browserAiCreated);

        // The relay outlives its background by design and waits for another one, so it is no
        // survivor. The job's close ends it.
        var survivors = await WaitForNoneAliveAsync(
            [.. processes.Where(process => process.ProcessId != browserAi && process.ProcessId != relay)],
            TestDefaults.ProcessHang).ConfigureAwait(false);

        // Read to the end of the pipe, after the wait above: every process that could hold the
        // background's write end is gone, so the end comes. A snapshot of what the pump has read
        // so far is cut short on a busy machine. The relay's own pipe would never end here,
        // because the relay still runs.
        var standardError = await client.DrainedBackgroundStandardErrorAsync().ConfigureAwait(false);

        return new SliceRun(
            initialize,
            names,
            toolList,
            navigate,
            text,
            screenshot,
            screenshotFile,
            screenshotBytes,
            processes,
            browserAi,
            survivors,
            standardError,
            await ProcessLogRecords.ForAsync(browserAi, browserAiCreated),
            session,
            initText);
    }

    /// <summary>
    /// The absolute path of the file a tool's answer names, or an empty string when it names
    /// none. It is read from the answer and not composed: Playwright puts its own time stamp in
    /// the name, and what the tests check is that the path in the answer is where the file is.
    /// </summary>
    public static string ArtifactPathIn(JsonObject envelope, string outputRoot)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(outputRoot);

        var text = string.Join(
            "\n",
            (envelope["result"]?["content"]?.AsArray() ?? [])
                .Where(block => (string?)block!["type"] == "text")
                .Select(block => (string?)block!["text"] ?? string.Empty));

        // The answer has `- [Title](path)`. The path is absolute or relative to the output folder,
        // and Path.Combine handles both. A target without an extension is no file. It ends at the last
        // parenthesis of its line, because a folder's name can hold one: Playwright escapes nothing.
        foreach (var line in text.Split('\n'))
        {
            var opened = line.IndexOf("](", StringComparison.Ordinal);

            if (opened < 0)
            {
                continue;
            }

            var closed = line.LastIndexOf(')', StringComparison.Ordinal);

            if (closed < opened)
            {
                continue;
            }

            var relative = line[(opened + 2)..closed].Trim();

            if (relative.Length is 0 || !Path.HasExtension(relative))
            {
                continue;
            }

            return Path.GetFullPath(Path.Combine(outputRoot, relative));
        }

        return string.Empty;
    }

    private static List<ObservedProcess> Observe(IEnumerable<int> processIds)
    {
        var observed = new List<ObservedProcess>();

        foreach (var processId in processIds)
        {
            long created;

            try
            {
                created = ProcessIdentity.CreationTimeOf(processId);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // It ended after the job reported it, and its pid may be reused.
                continue;
            }

            int? parent;

            try
            {
                parent = ParentProcess.IdOf(processId);
            }
            catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                // Ended since, or not readable.
                parent = null;
            }

            observed.Add(new ObservedProcess(
                processId,
                created,
                ProcessCommandLine.ImagePathOf(processId),
                ProcessCommandLine.Of(processId),
                parent));
        }

        return observed;
    }

    private static async Task<IReadOnlyList<ObservedProcess>> WaitForNoneAliveAsync(
        IReadOnlyList<ObservedProcess> recorded,
        TimeSpan patience)
    {
        var deadline = Stopwatch.StartNew();

        while (true)
        {
            var alive = recorded
                .Where(process => ProcessIdentity.IsAlive(process.ProcessId, process.CreatedFileTime))
                .ToList();

            if (alive.Count is 0)
            {
                Patience.WaitedFor("the end of node and the browser after BrowserAI was ended from outside", deadline.Elapsed);
                return alive;
            }

            if (deadline.Elapsed > patience)
            {
                _ = Patience.RanOut("the end of node and the browser after BrowserAI was ended from outside", deadline.Elapsed, patience);
                return alive;
            }

            await Task.Delay(100).ConfigureAwait(false);
        }
    }
}

/// <summary>The repository's assembled payload, for tests that start a child without the proxy.</summary>
internal static class RepositoryPayload
{
    /// <summary>The <c>payload</c> folder at the repository root.</summary>
    public static PayloadLayout Layout { get; } =
        new(Path.Combine(RepositoryLayout.Root.FullName, "payload"));

    /// <summary>Whether <c>build/payload/Build-Payload.ps1</c> has been run.</summary>
    public static bool IsPresent =>
        File.Exists(Path.Combine(Layout.Root, "payload.json"))
        && File.Exists(Layout.NodeExecutable)
        && File.Exists(Layout.PlaywrightMcpCli);

    /// <summary>Whether there is no payload folder at all, as on a clean clone.</summary>
    public static bool IsAbsentAsAWhole => !Directory.Exists(Layout.Root);

    /// <summary>The RegisterAI in the payload, at the place where an install has it too.</summary>
    public static string RegisterAi { get; } =
        Path.Combine(Layout.Root, Registration.RegisterAiTool.FolderName, Registration.RegisterAiTool.FileName);
}
