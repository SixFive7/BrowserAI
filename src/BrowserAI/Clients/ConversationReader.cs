// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Proxy;
using BrowserAI.Relay;
using BrowserAI.Runtime;
using BrowserAI.Updates;

namespace BrowserAI.Clients;

/// <summary>Where the background found which conversation a relay serves. The log says this and not the conversation.</summary>
internal enum ConversationSource
{
    /// <summary>Nowhere: the records named none, or BrowserAI does not read this client's records.</summary>
    None,

    /// <summary>Claude Code's file for its process, <c>&lt;config&gt;\sessions\&lt;pid&gt;.json</c>.</summary>
    ProcessFile,

    /// <summary><c>CLAUDE_CODE_SESSION_ID</c>, as the relay found it, which goes stale at <c>/clear</c>.</summary>
    Environment,

    /// <summary><c>--resume</c> or <c>--session-id</c> on the client's command line.</summary>
    CommandLine,

    /// <summary>The <c>threadId</c> of Codex's first tool call carrying one.</summary>
    CodexCall,
}

/// <summary>Where the background found what the conversation is called. The log says this and not the name.</summary>
internal enum NameSource
{
    /// <summary>Not named: BrowserAI does not read this client's records.</summary>
    None,

    /// <summary>The title the person gave it.</summary>
    CustomTitle,

    /// <summary>The title the model gave it.</summary>
    AiTitle,

    /// <summary>The last prompt Claude Code recorded.</summary>
    LastPrompt,

    /// <summary>A summary Claude Code wrote.</summary>
    Summary,

    /// <summary>The first real prompt.</summary>
    FirstPrompt,

    /// <summary>Codex's index of named threads.</summary>
    CodexIndex,

    /// <summary>The thread's first message, from Codex's state database.</summary>
    CodexState,

    /// <summary>The thread's first message, from the start of its rollout.</summary>
    CodexRollout,

    /// <summary>BrowserAI's words for a conversation with no record yet: <c>unnamed conversation in &lt;folder&gt;</c>.</summary>
    NoRecordYet,

    /// <summary>BrowserAI's words for a conversation it cannot tell: <c>Claude Code in &lt;folder&gt;</c> or <c>Codex in &lt;folder&gt;</c>.</summary>
    ClientAndFolder,

    /// <summary>The app's own name: one connection serves the whole app, and nothing it sends names a conversation.</summary>
    WholeApp,
}

/// <summary>Which conversation a relay serves, and what the person sees it called, as one read found them.</summary>
/// <param name="Conversation">Claude Code's session id or Codex's thread id, or <see langword="null"/>.</param>
/// <param name="Name">What the person sees it called, or <see langword="null"/> for a client whose records BrowserAI does not read.</param>
/// <param name="Source">Where the conversation was found.</param>
/// <param name="NameSource">Where its name was found.</param>
internal sealed record ConversationReading(string? Conversation, ConversationName? Name, ConversationSource Source, NameSource NameSource)
{
    /// <summary>The reading for a client whose records BrowserAI does not read.</summary>
    public static ConversationReading Unread { get; } = new(null, null, ConversationSource.None, NameSource.None);
}

/// <summary>What the reader keeps of one relay between two reads: where the session's record or the thread's rollout is, and never what it says.</summary>
/// <remarks>Finding the place can mean a search through many folders, and it does not move while the session is the same.</remarks>
internal sealed class ConversationMemo
{
    private readonly Lock _gate = new();
    private string? _sessionId;
    private string? _record;
    private (ConversationSource Source, NameSource Name)? _told;

    /// <summary>Where the record is, when this is the session last asked about; otherwise <see langword="null"/>.</summary>
    public string? RecordOf(string sessionId)
    {
        lock (_gate)
        {
            return string.Equals(_sessionId, sessionId, StringComparison.OrdinalIgnoreCase) ? _record : null;
        }
    }

    /// <summary>Remembers where a session's record is.</summary>
    public void Remember(string sessionId, string record)
    {
        lock (_gate)
        {
            _sessionId = sessionId;
            _record = record;
        }
    }

    /// <summary>Whether the sources differ from the ones last given here; <see langword="true"/> the first time.</summary>
    public bool Moved(ConversationSource source, NameSource name)
    {
        lock (_gate)
        {
            if (_told == (source, name))
            {
                return false;
            }

            _told = (source, name);
            return true;
        }
    }
}

/// <summary>
/// Which conversation a relay serves and what the person sees it called, read from the client's own records
/// when the dashboard or a toast is drawn.
/// </summary>
/// <remarks>
/// The files are another product's undocumented records, so nothing here throws and each read that fails means
/// the next source.
/// <list type="bullet">
/// <item>Claude Code's conversation: its file for the client's process; then <c>CLAUDE_CODE_SESSION_ID</c>, which
/// comes second because it still names the previous conversation after a <c>/clear</c>; then <c>--resume</c> or
/// <c>--session-id</c> on the command line. Its name is <see cref="ClaudeCodeTitle"/>'s.</item>
/// <item>Codex's: the thread of its first tool call, named by <see cref="CodexThreads"/> or by the thread's first
/// message. A Codex relay is <c>Codex in &lt;folder&gt;</c> before that call.</item>
/// </list>
/// </remarks>
/// <param name="access">How the files are reached.</param>
internal sealed class ConversationReader(ClientRecordAccess access)
{
    /// <summary>The product's reader, over the files themselves.</summary>
    public static ConversationReader Files { get; } = new(ClientRecordFile.Files);

    /// <summary>Reads which conversation a relay serves and what it is called, now.</summary>
    /// <param name="clientName">What the client put in <c>clientInfo.name</c>.</param>
    /// <param name="facts">Where its relay said the client keeps its records, or <see langword="null"/>.</param>
    /// <param name="clientPid">The client's pid, as the relay's greeting named it, or <see langword="null"/>.</param>
    /// <param name="threadId">The thread of Codex's first tool call carrying one, or <see langword="null"/>.</param>
    /// <param name="folder">The folder the client runs in, or <see langword="null"/>.</param>
    /// <param name="memo">What this reader kept of the relay since its last read.</param>
    /// <returns>The reading; <see cref="ConversationReading.Unread"/> for a client whose records BrowserAI does not read.</returns>
    public async Task<ConversationReading> ReadAsync(string? clientName, ConversationFacts? facts, int? clientPid, string? threadId, string? folder, ConversationMemo memo)
    {
        ArgumentNullException.ThrowIfNull(memo);

        try
        {
            return KnownClients.Matches(clientName, KnownClients.Codex) ? await CodexAsync(facts, threadId, folder, memo).ConfigureAwait(false)
                : KnownClients.Matches(clientName, KnownClients.ClaudeCode) ? await ClaudeCodeAsync(facts, clientPid, folder, memo).ConfigureAwait(false)
                : KnownClients.ServesTheWholeApp(clientName) ? new(null, ClientFolder.Unnamed(KnownClients.AppOf(clientName)!, folder: null), ConversationSource.None, NameSource.WholeApp)
                : ConversationReading.Unread;
        }
#pragma warning disable CA1031 // Another product's records: whatever reading them throws is a name not read, never a draw that fails.
        catch (Exception)
#pragma warning restore CA1031
        {
            return KnownClients.Matches(clientName, KnownClients.Codex) ? new(null, ClientFolder.Unnamed("Codex", folder), ConversationSource.None, NameSource.ClientAndFolder)
                : KnownClients.Matches(clientName, KnownClients.ClaudeCode) ? new(null, ClientFolder.Unnamed("Claude Code", folder), ConversationSource.None, NameSource.ClientAndFolder)
                : ConversationReading.Unread;
        }
    }

    private async Task<ConversationReading> CodexAsync(ConversationFacts? facts, string? threadId, string? folder, ConversationMemo memo)
    {
        if (SessionIds.Valid(threadId) is not { } thread)
        {
            return new(null, ClientFolder.Unnamed("Codex", folder), ConversationSource.None, NameSource.ClientAndFolder);
        }

        if (facts?.CodexHome is { Length: > 0 } home)
        {
            if (await CodexThreads.NameOfAsync(home, thread, access.ReadAll).ConfigureAwait(false) is { } name && ConversationName.Titled(name) is { } titled)
            {
                return new(thread, titled, ConversationSource.CodexCall, NameSource.CodexIndex);
            }

            // A thread the index does not name is called by its first message.
            if (await access.StateTitle(Path.Combine(home, CodexState.FileName), thread).ConfigureAwait(false) is { } title && AsFirstMessage(title) is { } stated)
            {
                return new(thread, stated, ConversationSource.CodexCall, NameSource.CodexState);
            }

            if (await FirstMessageOfAsync(home, thread, memo).ConfigureAwait(false) is { } message && AsFirstMessage(message) is { } rolled)
            {
                return new(thread, rolled, ConversationSource.CodexCall, NameSource.CodexRollout);
            }
        }

        return new(thread, ClientFolder.Unnamed("Codex", folder), ConversationSource.CodexCall, NameSource.ClientAndFolder);
    }

    /// <summary>A thread's first message from its rollout, which is looked for once and read at every draw.</summary>
    private async Task<string?> FirstMessageOfAsync(string home, string thread, ConversationMemo memo)
    {
        var rollout = memo.RecordOf(thread)
            ?? await FileSystemThread.RunAsync(() => CodexThreads.RolloutOf(home, thread, access.FilesUnder)).ConfigureAwait(false);

        if (rollout is null)
        {
            return null;
        }

        memo.Remember(thread, rollout);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (await access.ReadHead(rollout, CodexThreads.RolloutHead).ConfigureAwait(false) is not { } head)
            {
                return null;
            }

            var (message, torn) = CodexThreads.FirstMessage(head);

            if (message is not null || !torn)
            {
                return message;
            }
        }

        return null;
    }

    /// <summary>A first message as a title: on one line, and cut as a Claude Code first prompt is.</summary>
    private static ConversationName? AsFirstMessage(string text) =>
        ConversationName.Titled(text) is { } line ? line with { Text = ClaudeCodeTitle.CutPrompt(line.Text) } : null;

    private async Task<ConversationReading> ClaudeCodeAsync(ConversationFacts? facts, int? clientPid, string? folder, ConversationMemo memo)
    {
        if (facts?.ClaudeConfig is not { Length: > 0 } config)
        {
            return new(null, ClientFolder.Unnamed("Claude Code", folder), ConversationSource.None, NameSource.ClientAndFolder);
        }

        var projectFolder = folder;
        string? sessionId;
        ConversationSource source;

        if (clientPid is { } pid && facts.ClientStarted is { } started
            && await ClaudeCodeRecords.FromProcessFileAsync(config, pid, started, access.ReadAll).ConfigureAwait(false) is { } file)
        {
            (sessionId, source) = (file.SessionId, ConversationSource.ProcessFile);
            projectFolder = file.Folder ?? folder;
        }
        else if (SessionIds.Valid(facts.SessionId) is { } environment)
        {
            (sessionId, source) = (environment, ConversationSource.Environment);
        }
        else if (SessionIds.Valid(facts.CommandLineSessionId) is { } commandLine)
        {
            (sessionId, source) = (commandLine, ConversationSource.CommandLine);
        }
        else
        {
            return new(null, ClientFolder.Unnamed("Claude Code", folder), ConversationSource.None, NameSource.ClientAndFolder);
        }

        var record = memo.RecordOf(sessionId)
            ?? await FileSystemThread.RunAsync(() => ClaudeCodeRecords.RecordOf(config, sessionId, projectFolder, access.FoldersIn)).ConfigureAwait(false);

        if (record is not null)
        {
            memo.Remember(sessionId, record);
        }

        return record is not null
            && await TitleOfAsync(record).ConfigureAwait(false) is { } title
            && ConversationName.Titled(title.Title) is { } titled
                ? new(sessionId, titled, source, NameSourceOf(title.Source))
                : new(sessionId, ClientFolder.Unnamed(ClientFolder.UnnamedConversation, folder), source, NameSource.NoRecordYet);
    }

    /// <summary>What a session's record, and Claude Code's file for a rename beside it, name the session.</summary>
    private async Task<(string Title, TitleSource Source)?> TitleOfAsync(string record)
    {
        if (await access.ReadEnds(record, ClaudeCodeTitle.Window).ConfigureAwait(false) is not { } ends)
        {
            return null;
        }

        var renamed = ClaudeCodeTitle.AsksTheTitleFile(ends.Tail)
            ? await ClaudeCodeRecords.TitleFileOfAsync(record, access.ReadAll).ConfigureAwait(false)
            : null;

        return ClaudeCodeTitle.Of(ends.Head, ends.Tail, renamed);
    }

    private static NameSource NameSourceOf(TitleSource source) => source switch
    {
        TitleSource.CustomTitle => NameSource.CustomTitle,
        TitleSource.AiTitle => NameSource.AiTitle,
        TitleSource.LastPrompt => NameSource.LastPrompt,
        TitleSource.Summary => NameSource.Summary,
        _ => NameSource.FirstPrompt,
    };
}
