// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Relay;
using BrowserAI.Updates;

namespace BrowserAI.Tests;

/// <summary>
/// What a relay tells the background its client needs after an update has ended the relay: a new
/// conversation for Codex, Reconnect in <c>/mcp</c> for a terminal Claude Code, nothing for a client that
/// starts BrowserAI again by itself, and unknown when it cannot tell.
/// </summary>
internal sealed class ClientRecognitionTests
{
    /// <summary>
    /// The parent's command line decides over the entrypoint variable, because a terminal inside VS Code
    /// inherits <c>claude-vscode</c> and still needs Reconnect. The command lines are spelled as Windows hands
    /// them over, the program quoted when its path has a space, because the program itself is skipped.
    /// </summary>
    /// <param name="clientName">What the client called itself.</param>
    /// <param name="parent">The parent's command line, or <see langword="null"/> when it could not be read.</param>
    /// <param name="entrypoint">The entrypoint variable, or <see langword="null"/>.</param>
    /// <param name="expected">What the relay tells the background.</param>
    [Test]
    [Arguments(ClientRecognition.Codex, null, null, RelayReconnect.NewConversation)]
    [Arguments(ClientRecognition.Codex, "codex exec --json", "cli", RelayReconnect.NewConversation)]
    [Arguments(ClientRecognition.Codex, "codex app-server", "claude-vscode", RelayReconnect.NewConversation)]
    [Arguments(ClientRecognition.ClaudeCode, "claude -p \"open the page\"", "cli", RelayReconnect.None)]
    [Arguments(ClientRecognition.ClaudeCode, "\"C:\\Program Files\\Claude\\claude.exe\" --print --output-format stream-json", null, RelayReconnect.None)]
    [Arguments(ClientRecognition.ClaudeCode, "\"C:\\Program Files\\Claude\\claude.exe\"", "cli", RelayReconnect.McpReconnect)]
    [Arguments(ClientRecognition.ClaudeCode, "claude --resume 7f1c", "claude-vscode", RelayReconnect.McpReconnect)]
    [Arguments(ClientRecognition.ClaudeCode, "claude --append-system-prompt \"-p is not a flag in here\"", null, RelayReconnect.McpReconnect)]
    [Arguments(ClientRecognition.ClaudeCode, "\"C:\\odd -p\\claude.exe\" --continue", null, RelayReconnect.McpReconnect)]
    [Arguments(ClientRecognition.ClaudeCode, "claude --output-format stream-json --input-format stream-json", "claude-vscode", RelayReconnect.None)]
    [Arguments(ClientRecognition.ClaudeCode, "claude --output-format=stream-json", "cli", RelayReconnect.Unknown)]
    [Arguments(ClientRecognition.ClaudeCode, "claude --sdk-url ws://127.0.0.1:9", null, RelayReconnect.Unknown)]
    [Arguments(ClientRecognition.ClaudeCode, "claude --init-only", "sdk-cli", RelayReconnect.Unknown)]
    [Arguments(ClientRecognition.ClaudeCode, null, "cli", RelayReconnect.McpReconnect)]
    [Arguments(ClientRecognition.ClaudeCode, "", "cli", RelayReconnect.McpReconnect)]
    [Arguments(ClientRecognition.ClaudeCode, null, "sdk-cli", RelayReconnect.None)]
    [Arguments(ClientRecognition.ClaudeCode, null, "claude-vscode", RelayReconnect.None)]
    [Arguments(ClientRecognition.ClaudeCode, null, "something-newer", RelayReconnect.Unknown)]
    [Arguments(ClientRecognition.ClaudeCode, null, null, RelayReconnect.Unknown)]
    [Arguments("Claude-Code", null, "cli", RelayReconnect.Unknown)]
    [Arguments("cursor-vscode", "claude -p", "cli", RelayReconnect.Unknown)]
    [Arguments(null, null, "cli", RelayReconnect.Unknown)]
    public async Task OptionDReadsTheClientTheParentAndThenTheEntrypoint(string? clientName, string? parent, string? entrypoint, RelayReconnect expected) =>
        await Assert.That(ClientRecognition.Reconnect(clientName, parent, entrypoint)).IsEqualTo(expected);

    /// <summary>
    /// <see cref="ClientRecognition.ReadsTheParent"/> is the one switch between the two behaviours, and the
    /// product has it on.
    /// </summary>
    [Test]
    public async Task WithTheParentUnreadEveryClaudeCodeSessionIsUnknownAndCodexIsNot()
    {
        await Assert.That(ClientRecognition.ReadsTheParent).IsTrue().Because("the product runs option d until the maintainer says otherwise");

        (string Parent, string Entrypoint)[] sessions =
        [
            ("claude -p \"open the page\"", "sdk-cli"),
            ("\"C:\\Program Files\\Claude\\claude.exe\"", "cli"),
            ("claude --output-format stream-json", "claude-vscode"),
        ];

        foreach (var (parent, entrypoint) in sessions)
        {
            // Read, each is told.
            await Assert.That(ClientRecognition.Reconnect(ClientRecognition.ClaudeCode, parent, entrypoint, readsTheParent: true)).IsNotEqualTo(RelayReconnect.Unknown);

            // Unread, none is.
            await Assert.That(ClientRecognition.Reconnect(ClientRecognition.ClaudeCode, parent, entrypoint, readsTheParent: false)).IsEqualTo(RelayReconnect.Unknown);
            await Assert.That(ClientRecognition.Reconnect(ClientRecognition.ClaudeCode, parentCommandLine: null, entrypoint, readsTheParent: false)).IsEqualTo(RelayReconnect.Unknown);
        }

        await Assert.That(ClientRecognition.Reconnect(ClientRecognition.Codex, "codex exec", "cli", readsTheParent: false)).IsEqualTo(RelayReconnect.NewConversation);
    }

    /// <summary>
    /// A VS Code tab and <c>claude -p</c> both need nothing after an update and are two kinds, because only the
    /// tab has a window.
    /// </summary>
    /// <param name="clientName">What the client called itself.</param>
    /// <param name="parent">The parent's command line, or <see langword="null"/>.</param>
    /// <param name="entrypoint">The entrypoint variable, or <see langword="null"/>.</param>
    /// <param name="expected">The kind.</param>
    [Test]
    [Arguments(ClientRecognition.ClaudeCode, "claude --output-format stream-json --verbose --input-format stream-json", "claude-vscode", ClientKind.ClaudeCodeVsCode)]
    [Arguments(ClientRecognition.ClaudeCode, "claude -p \"open the page\"", "claude-vscode", ClientKind.ClaudeCodePrint)]
    [Arguments(ClientRecognition.ClaudeCode, "claude", "claude-vscode", ClientKind.ClaudeCodeTerminal)]
    [Arguments(ClientRecognition.ClaudeCode, null, "claude-vscode", ClientKind.ClaudeCodeVsCode)]
    [Arguments(ClientRecognition.ClaudeCode, null, "sdk-cli", ClientKind.ClaudeCodePrint)]
    [Arguments(ClientRecognition.ClaudeCode, null, "sdk-ts", ClientKind.ClaudeCode)]
    [Arguments(ClientRecognition.Codex, "codex app-server", null, ClientKind.Codex)]
    [Arguments("cursor-vscode", "claude", "cli", ClientKind.Unknown)]
    public async Task TheKindTellsAVsCodeTabFromClaudeDashP(string clientName, string? parent, string? entrypoint, ClientKind expected)
    {
        var kind = ClientRecognition.KindOf(clientName, parent, entrypoint);

        await Assert.That(kind).IsEqualTo(expected);
        await Assert.That(ClientRecognition.ReconnectOf(kind)).IsEqualTo(ClientRecognition.Reconnect(clientName, parent, entrypoint));
    }

    /// <summary>
    /// The relay reads what only it can see, the environment its client gave it and its parent.
    /// <c>CLAUDE_CONFIG_DIR</c> moves Claude Code's folder. <c>CODEX_HOME</c> never reaches a server, so Codex's
    /// home is read as the profile's <c>.codex</c>.
    /// </summary>
    [Test]
    public async Task TheRelayReadsWhereItsClientKeepsTheConversation()
    {
        const string Profile = @"C:\Users\someone";
        const string Session = "aaaaaaaa-1111-4111-8111-111111111111";
        const string Resumed = "cccccccc-3333-4333-8333-333333333333";

        var host = new ProcessStamp(1200, 134360600000000000);
        var vsCodeTab = new ParentReading(2424, 134360637732277608, "claude.exe --output-format stream-json --verbose --input-format stream-json --resume=" + Resumed, host);
        var terminal = new ParentReading(2424, 134360637732277608, "claude.exe", host);

        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [ClientRecognition.EntrypointVariable] = "claude-vscode",
            [ClientRecognition.SessionIdVariable] = Session,
            [ClientRecognition.ProfileVariable] = Profile,
            ["CLAUDE_CODE_MESSAGING_SOCKET_TOKEN"] = "a decoy nothing may read",
        };

        var tab = ClientRecognition.Read(ClientRecognition.ClaudeCode, vsCodeTab, environment.GetValueOrDefault);

        await Assert.That(tab.Reconnect).IsEqualTo(RelayReconnect.None);
        await Assert.That(tab.Conversation).IsEqualTo(new ConversationFacts(Profile + @"\.claude", 134360637732277608, Session, Resumed, null));
        await Assert.That(tab.Window).IsEqualTo("1200-134360600000000000");

        // CLAUDE_CONFIG_DIR moves the folder; a terminal has no window.
        environment[ClientRecognition.ConfigFolderVariable] = @"D:\Elsewhere\claude-config";

        var moved = ClientRecognition.Read(ClientRecognition.ClaudeCode, terminal, environment.GetValueOrDefault);

        await Assert.That(moved.Reconnect).IsEqualTo(RelayReconnect.McpReconnect);
        await Assert.That(moved.Conversation?.ClaudeConfig).IsEqualTo(@"D:\Elsewhere\claude-config");
        await Assert.That(moved.Window).IsNull();

        // A session id of the wrong shape is no session id. Without its parent the relay knows no creation
        // time and no window.
        environment[ClientRecognition.SessionIdVariable] = @"..\..\not-a-session";

        var unread = ClientRecognition.Read(ClientRecognition.ClaudeCode, parent: null, environment.GetValueOrDefault);

        await Assert.That(unread.Conversation).IsEqualTo(new ConversationFacts(@"D:\Elsewhere\claude-config", null, null, null, null));
        await Assert.That(unread.Window).IsNull();

        // Codex: its home, and nothing of Claude Code's.
        var codex = ClientRecognition.Read(ClientRecognition.Codex, terminal, environment.GetValueOrDefault);

        await Assert.That(codex.Reconnect).IsEqualTo(RelayReconnect.NewConversation);
        await Assert.That(codex.Conversation).IsEqualTo(new ConversationFacts(null, null, null, null, Profile + @"\.codex"));
        await Assert.That(codex.Window).IsNull();

        // Any other client: nothing.
        var other = ClientRecognition.Read("cursor-vscode", vsCodeTab, environment.GetValueOrDefault);

        await Assert.That(other.Conversation).IsNull();
        await Assert.That(other.Window).IsNull();
    }

    /// <summary>
    /// A fork's command line names the session it forked from and not its own, so nothing is read from it.
    /// </summary>
    /// <param name="commandLine">The command line.</param>
    /// <param name="expected">The session it names, or <see langword="null"/>.</param>
    [Test]
    [Arguments("claude --resume cccccccc-3333-4333-8333-333333333333", "cccccccc-3333-4333-8333-333333333333")]
    [Arguments("claude.exe --output-format stream-json --resume=cccccccc-3333-4333-8333-333333333333", "cccccccc-3333-4333-8333-333333333333")]
    [Arguments("claude -r cccccccc-3333-4333-8333-333333333333", "cccccccc-3333-4333-8333-333333333333")]
    [Arguments("claude -p --session-id aaaaaaaa-1111-4111-8111-111111111111 \"open it\"", "aaaaaaaa-1111-4111-8111-111111111111")]
    [Arguments("claude --resume cccccccc-3333-4333-8333-333333333333 --fork-session", null)]
    [Arguments("claude --continue", null)]
    [Arguments("claude --resume", null)]
    [Arguments("claude --resume \"not a session\"", null)]
    [Arguments("\"C:\\odd --resume cccccccc-3333-4333-8333-333333333333\\claude.exe\"", null)]
    public async Task ASessionIdIsReadOffTheCommandLineOnlyWhereAnOptionNamesOne(string commandLine, string? expected) =>
        await Assert.That(ClientRecognition.SessionIdOnCommandLine(commandLine)).IsEqualTo(expected);
}
