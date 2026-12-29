// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using BrowserAI.Interop;
using BrowserAI.Updates;

namespace BrowserAI.Relay;

/// <summary>Which kind of client started a relay.</summary>
internal enum ClientKind
{
    /// <summary>A client this build does not know, or one that did not say what it is.</summary>
    Unknown,

    /// <summary>Claude Code in a mode that cannot be told.</summary>
    ClaudeCode,

    /// <summary>Claude Code in a terminal.</summary>
    ClaudeCodeTerminal,

    /// <summary>Claude Code in VS Code: one tab of a window.</summary>
    ClaudeCodeVsCode,

    ClaudeCodePrint,

    /// <summary>Codex, in every mode: they cannot be told apart and need the same after an update.</summary>
    Codex,
}

/// <summary>Finds out which client started a relay, what that client needs after an update has ended the relay, and where it keeps the conversation.</summary>
/// <remarks>
/// <para>
/// Before an update, the toast and the dashboard name the sessions that need a reconnect after it: Claude Code in a
/// terminal needs <c>/mcp</c>, and Codex needs a new conversation.
/// </para>
/// <para>
/// Every mode of Claude Code gives the same name at <c>initialize</c>, so the mode comes from the command line of the process
/// that started the relay. <c>CLAUDE_CODE_ENTRYPOINT</c> alone is not enough: a terminal opened in VS Code can inherit the
/// value of VS Code. Checked with Claude Code 2.1.292 and 2.1.294, codex-cli 0.161.0 and Codex's app-server
/// 0.159.0-alpha.12.1. The flags are no contract, so a release of the client can change them.
/// </para>
/// </remarks>
internal static class ClientRecognition
{
    /// <summary>What Claude Code calls itself in <c>clientInfo.name</c>.</summary>
    public const string ClaudeCode = "claude-code";

    /// <summary>What Codex calls itself in <c>clientInfo.name</c>.</summary>
    public const string Codex = "codex-mcp-client";

    /// <summary>The variable Claude Code sets for the processes it starts, naming how it was started.</summary>
    public const string EntrypointVariable = "CLAUDE_CODE_ENTRYPOINT";

    /// <summary>The variable that moves Claude Code's configuration folder away from <c>%USERPROFILE%\.claude</c>.</summary>
    public const string ConfigFolderVariable = "CLAUDE_CONFIG_DIR";

    /// <summary>The variable Claude Code sets for a server to the session it serves at that moment. It does not change at <c>/clear</c>.</summary>
    public const string SessionIdVariable = "CLAUDE_CODE_SESSION_ID";

    /// <summary>The variable that names the user's profile folder.</summary>
    public const string ProfileVariable = "USERPROFILE";

    /// <summary>The options that name a session on Claude Code's command line.</summary>
    private static readonly string[] SessionOptions = ["--resume", "-r", "--session-id"];

    /// <summary>Whether the parent's command line is used. Without it no mode of Claude Code can be told.</summary>
    public static bool ReadsTheParent { get; } = true;

    /// <summary>The arguments of a Claude Code that does not run in a terminal.</summary>
    private static readonly string[] HeadlessMarks = ["-p", "--print", "--input-format", "--output-format", "--sdk-url", "--init-only"];

    /// <summary>What the client needs once an update has ended its relay, or <see cref="RelayReconnect.Unknown"/>.</summary>
    public static RelayReconnect Reconnect(string? clientName, string? parentCommandLine, string? entrypoint) =>
        Reconnect(clientName, parentCommandLine, entrypoint, ReadsTheParent);

    /// <summary>The same, with the choice of <see cref="ReadsTheParent"/> as a parameter, for the tests.</summary>
    internal static RelayReconnect Reconnect(string? clientName, string? parentCommandLine, string? entrypoint, bool readsTheParent) =>
        ReconnectOf(KindOf(clientName, parentCommandLine, entrypoint, readsTheParent));

    /// <summary>Which kind of client started the relay.</summary>
    /// <param name="clientName">What the client put in <c>clientInfo.name</c>, or <see langword="null"/>.</param>
    /// <param name="parentCommandLine">The command line of the process that started the relay, or <see langword="null"/> when it could not be read.</param>
    /// <param name="entrypoint">The value of <see cref="EntrypointVariable"/>, or <see langword="null"/>.</param>
    /// <returns>The kind.</returns>
    public static ClientKind KindOf(string? clientName, string? parentCommandLine, string? entrypoint) =>
        KindOf(clientName, parentCommandLine, entrypoint, ReadsTheParent);

    /// <summary>The same, with the choice of <see cref="ReadsTheParent"/> as a parameter, for the tests.</summary>
    internal static ClientKind KindOf(string? clientName, string? parentCommandLine, string? entrypoint, bool readsTheParent)
    {
        if (string.Equals(clientName, Codex, StringComparison.Ordinal))
        {
            return ClientKind.Codex;
        }

        if (!string.Equals(clientName, ClaudeCode, StringComparison.Ordinal))
        {
            return ClientKind.Unknown;
        }

        if (!readsTheParent)
        {
            return ClientKind.ClaudeCode;
        }

        if (parentCommandLine is { Length: > 0 })
        {
            var arguments = Split(parentCommandLine);

            // The first element is the program.
            var given = arguments.Skip(1).ToList();

            if (given.Exists(argument => argument is "-p" or "--print"))
            {
                return ClientKind.ClaudeCodePrint;
            }

            if (!given.Exists(argument => Array.Exists(HeadlessMarks, mark => IsTheFlag(argument, mark))))
            {
                return ClientKind.ClaudeCodeTerminal;
            }

            return string.Equals(entrypoint, "claude-vscode", StringComparison.Ordinal)
                ? ClientKind.ClaudeCodeVsCode
                : ClientKind.ClaudeCode;
        }

        // The parent could not be read. The entrypoint can be inherited, and then it names VS Code for a
        // terminal.
        return entrypoint switch
        {
            "cli" => ClientKind.ClaudeCodeTerminal,
            "sdk-cli" => ClientKind.ClaudeCodePrint,
            "claude-vscode" => ClientKind.ClaudeCodeVsCode,
            _ => ClientKind.ClaudeCode,
        };
    }

    /// <summary>What a kind of client needs once an update has ended its relay.</summary>
    public static RelayReconnect ReconnectOf(ClientKind kind) => kind switch
    {
        ClientKind.ClaudeCodeTerminal => RelayReconnect.McpReconnect,
        ClientKind.ClaudeCodeVsCode or ClientKind.ClaudeCodePrint => RelayReconnect.None,
        ClientKind.Codex => RelayReconnect.NewConversation,
        _ => RelayReconnect.Unknown,
    };

    /// <summary>Everything the relay reads about its client: what it needs after an update, where it keeps the conversation, and the window of a VS Code tab.</summary>
    /// <remarks>
    /// Call it after the handshake is answered, so that the client does not wait for it. It reads four variables of the client's
    /// environment, each by its name, and lists none.
    /// </remarks>
    /// <param name="clientName">What the client put in <c>clientInfo.name</c>, or <see langword="null"/>.</param>
    /// <param name="parent">The process that started the relay, or <see langword="null"/> when it could not be read.</param>
    /// <param name="variable">Reads one variable of the client's environment.</param>
    /// <returns>The reading.</returns>
    public static ClientReading Read(string? clientName, ParentReading? parent, Func<string, string?> variable) =>
        Read(clientName, parent, variable, ReadsTheParent);

    /// <summary>The same, with the choice of <see cref="ReadsTheParent"/> as a parameter, for the tests.</summary>
    internal static ClientReading Read(string? clientName, ParentReading? parent, Func<string, string?> variable, bool readsTheParent)
    {
        ArgumentNullException.ThrowIfNull(variable);

        var kind = KindOf(clientName, readsTheParent ? parent?.CommandLine : null, variable(EntrypointVariable), readsTheParent);

        // The extension host of a VS Code window starts the Claude Code of each tab, so the parent's parent
        // stands for the window.
        var window = kind is ClientKind.ClaudeCodeVsCode && parent?.Parent is { } host
            ? string.Create(CultureInfo.InvariantCulture, $"{host.ProcessId}-{host.CreatedFileTime}")
            : null;

        return new ClientReading(ReconnectOf(kind), ConversationOf(clientName, parent, variable), window);
    }

    /// <summary>Where a client keeps the conversation the relay serves, or <see langword="null"/> for a client whose records BrowserAI does not read.</summary>
    internal static ConversationFacts? ConversationOf(string? clientName, ParentReading? parent, Func<string, string?> variable)
    {
        ArgumentNullException.ThrowIfNull(variable);

        if (string.Equals(clientName, Codex, StringComparison.Ordinal))
        {
            // Codex does not hand CODEX_HOME to a server (codex-cli 0.161.0), so this is its default folder.
            return ProfileOf(variable) is { } profile
                ? new ConversationFacts(null, null, null, null, Path.Combine(profile, ".codex"))
                : null;
        }

        if (!string.Equals(clientName, ClaudeCode, StringComparison.Ordinal))
        {
            return null;
        }

        return new ConversationFacts(
            ConfigFolderOf(variable),
            parent?.CreatedFileTime,
            SessionIds.Valid(variable(SessionIdVariable)),
            SessionIdOnCommandLine(parent?.CommandLine),
            CodexHome: null);
    }

    /// <summary>The session a Claude Code command line names, or <see langword="null"/>.</summary>
    /// <remarks>None with <c>--fork-session</c>: the id is then the session it was forked from, and the fork has another.</remarks>
    internal static string? SessionIdOnCommandLine(string? commandLine)
    {
        if (commandLine is not { Length: > 0 })
        {
            return null;
        }

        var given = Split(commandLine).Skip(1).ToList();

        if (given.Exists(argument => IsTheFlag(argument, "--fork-session")))
        {
            return null;
        }

        for (var index = 0; index < given.Count; index++)
        {
            foreach (var option in SessionOptions)
            {
                var value = string.Equals(given[index], option, StringComparison.Ordinal) && index + 1 < given.Count
                    ? given[index + 1]
                    : given[index].StartsWith(option + "=", StringComparison.Ordinal)
                        ? given[index][(option.Length + 1)..]
                        : null;

                if (SessionIds.Valid(value) is { } id)
                {
                    return id;
                }
            }
        }

        return null;
    }

    /// <summary>Claude Code's configuration folder, or <see langword="null"/> when it cannot be told.</summary>
    private static string? ConfigFolderOf(Func<string, string?> variable)
    {
        if (variable(ConfigFolderVariable) is { Length: > 0 } configured)
        {
            try
            {
                return Path.GetFullPath(configured);
            }
            catch (Exception failure) when (failure is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }

        return ProfileOf(variable) is { } profile ? Path.Combine(profile, ".claude") : null;
    }

    /// <summary>The user's profile folder, from the client's environment, or else from Windows.</summary>
    private static string? ProfileOf(Func<string, string?> variable) =>
        variable(ProfileVariable) is { Length: > 0 } named ? named
        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } known ? known
        : null;

    /// <summary>Whether an argument is a flag, alone or with its value after an equals sign.</summary>
    private static bool IsTheFlag(string argument, string flag) =>
        string.Equals(argument, flag, StringComparison.Ordinal)
        || argument.StartsWith(flag + "=", StringComparison.Ordinal);

    /// <summary>Splits a command line into its arguments, the program first.</summary>
    /// <remarks>
    /// As Windows does: spaces and tabs separate, double quotes group, and backslashes only escape in front of a quote. Two
    /// double quotes in a row inside a quoted argument give nothing here, where Windows makes one quote of them.
    /// </remarks>
    internal static List<string> Split(string commandLine)
    {
        ArgumentNullException.ThrowIfNull(commandLine);

        var arguments = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var started = false;
        var index = 0;

        while (index < commandLine.Length)
        {
            var character = commandLine[index];

            if (character is '\\')
            {
                var slashes = 0;

                while (index < commandLine.Length && commandLine[index] is '\\')
                {
                    slashes++;
                    index++;
                }

                if (index < commandLine.Length && commandLine[index] is '"')
                {
                    _ = current.Append('\\', slashes / 2);

                    if (slashes % 2 is 1)
                    {
                        _ = current.Append('"');
                        index++;
                    }
                }
                else
                {
                    _ = current.Append('\\', slashes);
                }

                started = true;
                continue;
            }

            if (character is '"')
            {
                inQuotes = !inQuotes;
                started = true;
                index++;
                continue;
            }

            if (!inQuotes && character is ' ' or '\t')
            {
                if (started)
                {
                    arguments.Add(current.ToString());
                    _ = current.Clear();
                    started = false;
                }

                index++;
                continue;
            }

            _ = current.Append(character);
            started = true;
            index++;
        }

        if (started)
        {
            arguments.Add(current.ToString());
        }

        return arguments;
    }
}
