// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Logging;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Tests;

/// <summary>
/// The release of a session whose client went, when a part of it fails. The background goes on, the log has
/// the failure, and nobody who asks for the session waits for a release that never ends.
/// </summary>
internal sealed class ReleaseFailureTests
{
    /// <summary>What the release fails with, which has to be the failure in the log.</summary>
    private const string Said = "the suite's session log does not close";

    /// <summary>
    /// The session's log throws as it is closed, which is the last thing a release does that can. The next
    /// client opens the session and works in it.
    /// </summary>
    [Test]
    public async Task AReleaseThatFailsIsInTheLogAndTheNextClientOpensTheSession()
    {
        var opened = 0;

        await using var sessions = await RigSessionEnvironment.CreateAsync(
            static child =>
            {
                child.Tools["browser_navigate"] = new FakeToolBehaviour();
                child.Tools[LiveSession.BrowserCloseTool] = new FakeToolBehaviour();
            },
            opensDefaultSession: false);

        await using var rig = await SessionHostRig.StartAsync(sessions, environment => environment with
        {
            OpenSessionLog = (directory, level) =>
            {
                var log = environment.OpenSessionLog(directory, level);

                // Only the first one breaks, so that the session can be opened again.
#pragma warning disable CA2000 // The SessionLogging disposes the factory it is given, and the session disposes that.
                return Interlocked.Increment(ref opened) is 1
                    ? new SessionLogging(new EndsWith(log.Factory, static () => throw new IOException(Said)))
                    : log;
#pragma warning restore CA2000
            },
        });

        var directory = Path.Combine(sessions.Root, "release-fails");
        var first = await rig.ConnectAsync("the client that goes");

        await AssertAnsweredAsync(await first.CallAsync(SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "a session whose release fails",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));

        // No browser is up, so the session is let go together with its client.
        await first.EndAsync();

        var logged = rig.Logs.Records.Where(static record => record.Message.StartsWith("Releasing the session at ", StringComparison.Ordinal)).ToList();

        await Assert.That(logged.Count).IsEqualTo(1);
        await Assert.That(logged[0].Level).IsEqualTo(LogLevel.Error);
        await Assert.That(logged[0].Exception?.Message).IsEqualTo(Said);

        // Nothing of it is held any more, also not the browsers folder, which a reinstall waits for.
        await Assert.That(rig.Host.Sessions.HeldCount).IsEqualTo(0);
        await Assert.That(await sessions.BrowsersAreFreeAsync()).IsTrue();
        await BackgroundServerRig.WaitUntilAsync(() => sessions.SessionChildren.Single().HasStopped, "the released session's browser server was never ended");

        var second = await rig.ConnectAsync("the next client");

        await AssertAnsweredAsync(await second.CallAsync(SessionToolSurface.Resume, new JsonObject
        {
            ["directory"] = directory,
            ["why"] = "the suite resuming a session whose release failed",
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        }));

        await AssertAnsweredAsync(await second.CallAsync("browser_navigate", new JsonObject
        {
            ["session"] = directory,
            ["why"] = "the suite calling a browser in the session it opened again",
            ["url"] = "data:text/html,<h1>ok</h1>",
        }));
    }

    private static async Task AssertAnsweredAsync(JsonObject answer) =>
        await Assert.That((bool?)answer["isError"]).IsNotEqualTo(true).Because(HostConnection.TextOf(answer));

    /// <summary>A logger factory whose end is the test's.</summary>
    private sealed class EndsWith(ILoggerFactory inner, Action end) : ILoggerFactory
    {
        /// <inheritdoc />
        public ILogger CreateLogger(string categoryName) => inner.CreateLogger(categoryName);

        /// <inheritdoc />
        public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);

        /// <inheritdoc />
        public void Dispose() => end();
    }
}
