// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;
using ModelContextProtocol.Client;

namespace BrowserAI.Tests.Harness;

/// <summary>The time limits and protocol revisions that the whole suite shares.</summary>
/// <remarks>
/// Every duration here only catches something that hangs, so a slow machine must never reach
/// it. The suite runs many tests at once, and .NET's thread pool then adds about one thread a
/// second, so an exchange of a few milliseconds can wait tens of seconds. A test that needs
/// to know that something happened waits for an event and not for a clock: a handle, an exit,
/// a file, or a <see cref="ManualClock"/> it drives.
/// </remarks>
internal static class TestDefaults
{
    /// <summary>
    /// For one exchange between two objects in this process, which takes milliseconds. It is for
    /// one exchange and not for a whole conversation.
    /// </summary>
    public static TimeSpan InProcessHang { get; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// For anything with another process: a probe that starts, a file it writes, a tree that ends
    /// when its job closes. It is longer than <see cref="InProcessHang"/>, because starting
    /// processes is what a busy Windows machine is slowest at.
    /// </summary>
    public static TimeSpan ProcessHang { get; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The <c>--timeout</c> a test gives the real RegisterAI in place of the product's 30 seconds, through
    /// <see cref="PatientRegisterAi"/>. RegisterAI starts the real AI apps, and a busy machine makes each of those
    /// starts slow.
    /// </summary>
    public static TimeSpan RegisterAiTimeout { get; } = ProcessHang;

    /// <summary>
    /// How long a test waits for such a run: its own limit and one more <see cref="McpRegistrar.ToolTimeout"/>,
    /// so that RegisterAI's limit ends the run first. A RegisterAI ended from outside while it starts an app
    /// leaves that app suspended for good. RegisterAI 0.3.0 waits up to five seconds past its limit for the
    /// app's output.
    /// </summary>
    public static TimeSpan RegisterAiWait { get; } = RegisterAiTimeout + McpRegistrar.ToolTimeout;

    /// <summary>
    /// For a real browser, or a whole conversation with one. It has to be longer than Playwright's
    /// own launch timeout of three minutes. A shorter one would end first and hide Playwright's
    /// message.
    /// </summary>
    public static TimeSpan BrowserHang { get; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// For the MCP <c>initialize</c> handshake, on both sides. It is set because the SDK's own
    /// default is 60 s (<c>ModelContextProtocol.Core</c> 2.2.0), which a busy machine reaches.
    /// </summary>
    public static TimeSpan InitializationHang { get; } = ProcessHang;

    /// <summary>
    /// For a whole run of a real client. It has to be longer than the client's own time limits, so
    /// that a failure shows the client's message.
    /// </summary>
    public static TimeSpan RealClientHang { get; } = BrowserHang;

    /// <summary>
    /// How long a run waits for <c>.work\installer.lock</c> while somebody else holds it. After
    /// that the installer tests are skipped, or fail in a release run. See
    /// <see cref="InstallerLock"/>.
    /// </summary>
    public static TimeSpan InstallerLockWait { get; } = BrowserHang;

    /// <summary>
    /// How long a test client waits for an answer to <c>server/discover</c>. It is short, because
    /// every peer here answers at once, so only a defect in a double ever reaches it. A client
    /// asks only when no protocol version is set, and the product always sets one.
    /// </summary>
    public static TimeSpan DiscoverProbeTimeout { get; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// The revision a test client offers BrowserAI. Not <c>2026-07-28</c>, because that one has no
    /// <c>initialize</c>.
    /// </summary>
    public const string CallerProtocolVersion = "2025-11-25";

    /// <summary>
    /// The highest revision <see cref="FakePlaywrightChild"/> agrees to, the same as the real
    /// child (measured with <c>@playwright/mcp</c> 0.0.79). Neither refuses a version: they answer
    /// with this one instead.
    /// </summary>
    public const string ChildProtocolCeiling = "2025-11-25";

    /// <summary>
    /// Client options with these limits. Without a protocol version the client asks
    /// <c>server/discover</c> first.
    /// </summary>
    public static McpClientOptions ClientOptions(string? protocolVersion) => new()
    {
        ClientInfo = new ModelContextProtocol.Protocol.Implementation { Name = "BrowserAI.Tests", Version = "1" },
        ProtocolVersion = protocolVersion,
        DiscoverProbeTimeout = DiscoverProbeTimeout,

        // Never the SDK's 60 s: see InitializationHang.
        InitializationTimeout = InitializationHang,
    };
}
