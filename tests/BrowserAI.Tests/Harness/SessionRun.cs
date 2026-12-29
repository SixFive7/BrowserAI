// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// One scripted conversation with the published binary that calls every tool BrowserAI adds.
/// It runs once, and many tests assert on what it captured.
/// </summary>
/// <remarks>
/// It uses two BrowserAI processes. A session's folder cannot be moved while it is open,
/// because Windows does not rename a folder that is a process's working directory, so the
/// moved session is closed by the first process and met again by the second.
/// </remarks>
internal sealed record SessionRun
{
    private static readonly Lazy<Task<SessionRun>> Shared = new(CaptureAsync);

    /// <summary>The scratch tree of every session in this run.</summary>
    public required string Root { get; init; }

    /// <summary>The answers, by a short label.</summary>
    public required IReadOnlyDictionary<string, JsonObject> Answers { get; init; }

    /// <summary>Whether the browser wrote into the session's own profile folder.</summary>
    public required bool ProfileWasUsed { get; init; }

    /// <summary>What the first BrowserAI's background wrote to the shared process log.</summary>
    public required string SessionLog { get; init; }

    /// <summary>The same for the second background, which resumed the moved session.</summary>
    public required string SecondSessionLog { get; init; }

    /// <summary>Whether the destroyed session's <c>browserai.lock</c> is gone.</summary>
    public required bool DestroyedLockFileIsGone { get; init; }

    /// <summary>Whether a file that was held open through the destroy survived.</summary>
    public required bool HeldFileSurvivedTheDestroy { get; init; }

    /// <summary>The one capture, made at most once per test process.</summary>
    public static Task<SessionRun> SharedAsync() => Shared.Value;

    /// <summary>The text of a tool's answer.</summary>
    public string Text(string label) =>
        string.Join(
            "\n",
            (Answers[label]["content"]?.AsArray() ?? [])
                .Where(block => (string?)block!["type"] == "text")
                .Select(block => (string?)block!["text"] ?? string.Empty));

    /// <summary>Whether a tool's answer was a refusal.</summary>
    public bool IsError(string label) => (bool?)Answers[label]["isError"] is true;

    private static async Task<SessionRun> CaptureAsync()
    {
        PublishedSlice.EnsureFresh();

        var root = Path.Combine(await ScratchRoot.PathAsync(), $"sessions-{Guid.NewGuid():N}");
        _ = Directory.CreateDirectory(root);

        var first = await FirstProcessAsync(root).ConfigureAwait(false);

        return await SecondProcessAsync(root, first).ConfigureAwait(false);
    }

    private static async Task<FirstProcess> FirstProcessAsync(string root)
    {
        var answers = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var alpha = Path.Combine(root, "alpha");
        var beta = Path.Combine(root, "beta");
        var gamma = Path.Combine(root, "gamma");
        var held = Path.Combine(beta, SessionLayout.OutputFolderName, "held.txt");

        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            root,
            PublishedSlice.InheritedEnvironment());

        var (background, backgroundCreated) = BackgroundOf(client);

        {
            _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion).ConfigureAwait(false);

            answers["init"] = await CallAsync(client, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = alpha,
                ["purpose"] = "the first session's purpose",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            }).ConfigureAwait(false);

            answers["initAgain"] = await CallAsync(client, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = alpha,
                ["purpose"] = "a second attempt on the same directory",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            }).ConfigureAwait(false);

            // This starts no browser. It returns the config the child resolved.
            answers["getConfig"] = await CallAsync(client, "browser_get_config", new JsonObject
            {
                ["session"] = alpha,
                ["why"] = "the suite exercising this call",
            }).ConfigureAwait(false);

            answers["navigate"] = await CallAsync(client, "browser_navigate", new JsonObject
            {
                ["url"] = SliceRun.TargetUrl,
                ["session"] = alpha,
                ["why"] = "the suite exercising this call",
            }).ConfigureAwait(false);

            // The page offers no WebMCP tools, so the only right answer is a refusal that says so.
            // PageToolTests covers pages that do.
            answers["pageToolOnAPlainPage"] = await CallAsync(client, SessionToolSurface.PageTool, new JsonObject
            {
                ["session"] = alpha,
                [SessionToolSurface.NameParameter] = "anything_at_all",
                [SessionToolSurface.ArgumentsParameter] = new JsonObject(),
                ["why"] = "the suite exercising this call",
            }).ConfigureAwait(false);

            // Read while the browser is up: it shows that the browser uses the folder, and not only
            // that the config names it.
            var profileUsed = Directory.Exists(Path.Combine(alpha, SessionLayout.ProfileFolderName))
                && Directory.EnumerateFileSystemEntries(Path.Combine(alpha, SessionLayout.ProfileFolderName)).Any();

            // A browser of this session is running, so the tool has to refuse. Without one it would
            // delete and download the machine's browser in the middle of the suite, so that is
            // checked first.
            var browsersLive = BrowserProcesses.RunningFrom(BrowserAiPaths.BrowsersDirectory).Count;

            answers["reinstallWhileLive"] = browsersLive is 0
                ? new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = "SKIPPED: no browser was running out of the browsers root, so browserai_reinstall_browser was not called. It would have deleted and re-downloaded the machine's install.",
                    }),
                    ["isError"] = true,
                }
                : await CallAsync(client, SessionToolSurface.ReinstallBrowser, new JsonObject
                {
                    ["browser"] = SessionManager.DefaultBrowser,
                }).ConfigureAwait(false);

            answers["setPurpose"] = await CallAsync(client, SessionToolSurface.ChangePurpose, new JsonObject
            {
                ["session"] = alpha,
                ["why"] = "the suite exercising this call",
                ["purpose"] = "a purpose set after the fact",
            }).ConfigureAwait(false);

            // Answered for a session in use. This process drives it itself, so the call does not
            // reach the lock; another process's session is not covered here.
            answers["catchUp"] = await CallAsync(client, SessionToolSurface.CatchUp, new JsonObject
            {
                ["why"] = "the suite reading back what this session did",
                [SessionToolSurface.SessionParameter] = alpha,
            }).ConfigureAwait(false);

            answers["list"] = await CallAsync(client, SessionToolSurface.List, new JsonObject
            {
                ["directory"] = root,
            }).ConfigureAwait(false);

            answers["listElsewhere"] = await CallAsync(client, SessionToolSurface.List, new JsonObject
            {
                ["directory"] = Path.Combine(root, "nothing-here"),
            }).ConfigureAwait(false);

            answers["unknownSession"] = await CallAsync(client, "browser_snapshot", new JsonObject
            {
                ["session"] = Path.Combine(root, "never-a-session"),
                ["why"] = "the suite exercising this call",
            }).ConfigureAwait(false);

            foreach (var (label, directory) in new (string Label, JsonNode? Directory)[]
            {
                ("relative", "relative\\path"),
                ("empty", string.Empty),
                ("volumeRoot", Path.GetPathRoot(root)!),
                ("absent", null),
            })
            {
                var arguments = new JsonObject { ["purpose"] = "should never be created", ["headed"] = false, ["transcript"] = false, ["captureNetwork"] = false, ["idleMinutes"] = 10 };

                if (directory is not null)
                {
                    arguments["directory"] = directory;
                }

                answers["init-" + label] = await CallAsync(client, SessionToolSurface.Init, arguments).ConfigureAwait(false);

                var resumeArguments = new JsonObject { ["why"] = "the suite exercising this call", ["headed"] = false, ["transcript"] = false, ["captureNetwork"] = false, ["idleMinutes"] = 10 };

                if (directory is not null)
                {
                    resumeArguments["directory"] = directory.DeepClone();
                }

                answers["resume-" + label] = await CallAsync(client, SessionToolSurface.Resume, resumeArguments).ConfigureAwait(false);
            }

            // The wrong type for a boolean argument.
            answers["init-badHeaded"] = await CallAsync(client, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = Path.Combine(root, "bad-headed"),
                ["purpose"] = "should never be created",
                ["headed"] = "yes",
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            }).ConfigureAwait(false);

            var notASession = Path.Combine(root, "not-a-session");
            _ = Directory.CreateDirectory(notASession);

            answers["resumeNotASession"] = await CallAsync(client, SessionToolSurface.Resume, new JsonObject
            {
                ["why"] = "the suite exercising this call",
                ["directory"] = notASession,
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            }).ConfigureAwait(false);

            // A profile belongs to the browser that made it, so a resume cannot change it.
            answers["resumeWithBrowser"] = await CallAsync(client, SessionToolSurface.Resume, new JsonObject
            {
                ["why"] = "the suite exercising this call",
                ["directory"] = alpha,
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
                ["browser"] = "firefox",
            }).ConfigureAwait(false);

            // A folder that is no session. The refusal comes before anything is touched.
            answers["destroyDocuments"] = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
            {
                ["why"] = "the suite exercising this call",
                ["directory"] = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify),
            }).ConfigureAwait(false);

            // This has to succeed for the destroy below to mean anything, and BrowserAI refuses an
            // argument that is not in the schema.
            answers["initBeta"] = await CallAsync(client, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = beta,
                ["purpose"] = "the session that gets destroyed",
                ["transcript"] = true,
                ["debug"] = true,
                ["headed"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            }).ConfigureAwait(false);

            answers["initGamma"] = await CallAsync(client, SessionToolSurface.Init, new JsonObject
            {
                ["directory"] = gamma,
                ["purpose"] = "the session that gets moved",
                ["headed"] = false,
                ["transcript"] = false,
                ["captureNetwork"] = false,
                ["idleMinutes"] = 10,
            }).ConfigureAwait(false);

            // Its browser never started. The session is moved only after this process has gone.
            answers["closeGamma"] = await CallAsync(client, SessionToolSurface.Close, new JsonObject
            {
                ["session"] = gamma,
                ["why"] = "the suite closing a session before it is moved",
            }).ConfigureAwait(false);

            // No call here is slow, so it is asked for a value nobody was given.
            answers["waitForNothing"] = await CallAsync(client, SessionToolSurface.WaitForResult, new JsonObject
            {
                ["call"] = "0123456789abcdef0123456789abcdef",
            }).ConfigureAwait(false);

            bool lockGone;
            bool heldSurvived;

            // FileShare.None, so the destroy meets a file it cannot remove and has to report it.
            await using (var _ = new FileStream(held, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.Asynchronous))
            {
                answers["destroyBeta"] = await CallAsync(client, SessionToolSurface.Destroy, new JsonObject
                {
                    ["why"] = "the suite exercising this call",
                    ["directory"] = beta,
                }).ConfigureAwait(false);

                lockGone = !File.Exists(Path.Combine(beta, SessionLayout.LockFileName));
                heldSurvived = File.Exists(held);
            }

            // The close ends the relay only. Disposing the client closes the job, which ends the
            // background and its children, and that releases the folders for the move below.
            _ = await client.CloseAndWaitForExitAsync(TestDefaults.ProcessHang).ConfigureAwait(false);
            await client.DisposeAsync().ConfigureAwait(false);

            // After the background has ended, because every record is on disk then.
            var sessionLog = await ProcessLogRecords.SinceItsCreationAsync(background, backgroundCreated).ConfigureAwait(false);

            return new FirstProcess
            {
                Answers = answers,
                ProfileWasUsed = profileUsed,
                SessionLog = sessionLog,
                DestroyedLockFileIsGone = lockGone,
                HeldFileSurvivedTheDestroy = heldSurvived,
            };
        }
    }

    /// <summary>
    /// Renames a folder once the children of the exited process have let go of it. When that
    /// never happens it says how long it waited.
    /// </summary>
    private static async Task MoveWhenReleasedAsync(string from, string to)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();

        while (true)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception failure) when (failure is UnauthorizedAccessException or IOException)
            {
                if (waited.Elapsed > TestDefaults.ProcessHang)
                {
                    throw new InvalidOperationException(
                        $"'{from}' was still pinned {waited.Elapsed.TotalSeconds:F1} s after BrowserAI exited, so it could not be renamed. "
                        + "A directory that is a live process's working directory cannot be renamed, nor can any of its ancestors -- so something the job object should have taken down is still running.",
                        failure);
                }

                await Task.Delay(25).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The process that holds a client's sessions, read while it lives.</summary>
    private static (int ProcessId, long CreatedFileTime) BackgroundOf(RawStdioClient client)
    {
        var background = client.BackgroundProcessId
            ?? throw new InvalidOperationException("The published relay was started with no background beside it.");

        return (background, ProcessIdentity.CreationTimeOf(background));
    }

    private static async Task<SessionRun> SecondProcessAsync(string root, FirstProcess first)
    {
        var answers = new Dictionary<string, JsonObject>(first.Answers, StringComparer.Ordinal);
        var gamma = Path.Combine(root, "gamma");
        var moved = Path.Combine(root, "gamma-moved");
        var copy = Path.Combine(root, "gamma-copy");

        // Tried again, because Windows reports a terminated process as ended before it has let
        // go of its working directory.
        await MoveWhenReleasedAsync(gamma, moved).ConfigureAwait(false);

        await using var client = await RawStdioClient.StartAsync(
            PublishedSlice.Executable,
            PublishedSlice.Mcp,
            root,
            PublishedSlice.InheritedEnvironment());

        var (background, backgroundCreated) = BackgroundOf(client);

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion).ConfigureAwait(false);

        answers["resumeMoved"] = await CallAsync(client, SessionToolSurface.Resume, new JsonObject
        {
            ["why"] = "the suite exercising this call",
            ["directory"] = moved,
            ["purpose"] = "and resumed after the move",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }).ConfigureAwait(false);

        // Copied after the resume. The record tells a copy from a move only while the path in it
        // is right: a copy made earlier would name a folder that is gone, and pass for a move.
        await CopyTreeAsync(moved, copy);

        // One call is enough: a copy is resumed without a question, and its answer gives the
        // folder's whole history.
        answers["resumeCopy"] = await CallAsync(client, SessionToolSurface.Resume, new JsonObject
        {
            ["why"] = "the suite exercising this call",
            ["directory"] = copy,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }).ConfigureAwait(false);

        // A real session that this process does not drive, which needs another answer than a
        // folder that is no session.
        answers["strandedSession"] = await CallAsync(client, "browser_snapshot", new JsonObject
        {
            ["session"] = Path.Combine(root, "alpha"),
            ["why"] = "the suite exercising this call",
        }).ConfigureAwait(false);

        _ = await client.CloseAndWaitForExitAsync(TestDefaults.ProcessHang).ConfigureAwait(false);

        return new SessionRun
        {
            Root = root,
            Answers = answers,
            ProfileWasUsed = first.ProfileWasUsed,
            SessionLog = first.SessionLog,
            SecondSessionLog = await ProcessLogRecords.SinceItsCreationAsync(background, backgroundCreated).ConfigureAwait(false),
            DestroyedLockFileIsGone = first.DestroyedLockFileIsGone,
            HeldFileSurvivedTheDestroy = first.HeldFileSurvivedTheDestroy,
        };
    }

    /// <summary>What the first BrowserAI process produced, before the move.</summary>
    private sealed record FirstProcess
    {
        public required IReadOnlyDictionary<string, JsonObject> Answers { get; init; }

        public required bool ProfileWasUsed { get; init; }

        public required string SessionLog { get; init; }

        public required bool DestroyedLockFileIsGone { get; init; }

        public required bool HeldFileSurvivedTheDestroy { get; init; }
    }

    private static async Task<JsonObject> CallAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var envelope = await client.EnvelopeAsync("tools/call", new JsonObject
        {
            ["name"] = tool,
            ["arguments"] = arguments,
        }).ConfigureAwait(false);

        return envelope["result"]?.AsObject()
            ?? throw new InvalidOperationException(
                $"'{tool}' answered with a JSON-RPC error rather than a result, which no authored tool may do: {envelope.ToJsonString()}");
    }

    private static async Task CopyTreeAsync(string source, string destination)
    {
        _ = Directory.CreateDirectory(destination);

        foreach (var file in Directory.EnumerateFiles(source))
        {
            await TestFiles.CopyAsync(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (var child in Directory.EnumerateDirectories(source))
        {
            await CopyTreeAsync(child, Path.Combine(destination, Path.GetFileName(child)));
        }
    }

    /// <summary>Reads a file that another process has open for writing.</summary>
    private static async Task<string> ReadSharingAsync(string path)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            return await reader.ReadToEndAsync();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return $"<could not be read: {failure.Message}>";
        }
    }
}
