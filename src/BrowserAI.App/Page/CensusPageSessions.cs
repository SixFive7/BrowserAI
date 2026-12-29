// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BrowserAI.Coordination;
using BrowserAI.Proxy;
using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.App.Page;

/// <summary>
/// The sessions page's servers, composed from what each says about itself. The page sends back
/// opaque names and never a path, so an action can only name something that was read here.
/// </summary>
internal static class CensusPageSessions
{
    /// <summary>
    /// The page's servers: the session host first, then the others by their most recent call. A server
    /// that relays its app to the host holds no session and does not know its app's name, so both come
    /// from the host's description.
    /// </summary>
    internal static SessionsSnapshot Compose(
        DateTimeOffset now,
        IReadOnlyList<(string Marker, ServerDescription Description)> answered,
        IReadOnlyList<string> unanswered,
        IReadOnlyDictionary<string, IReadOnlyList<TraceEntry>>? traces = null)
    {
        ArgumentNullException.ThrowIfNull(answered);

        var hosted = answered
            .Where(server => string.Equals(server.Description.Role, ServerDescription.Roles.Host, StringComparison.Ordinal))
            .SelectMany(server => server.Description.Sessions)
            .ToList();

        var servers = answered
            .Select(server => string.Equals(server.Description.Role, ServerDescription.Roles.Relay, StringComparison.Ordinal)
                ? RelayEntry(server.Marker, server.Description, hosted, now, traces)
                : Entry(server.Marker, server.Description, now, traces))
            .OrderByDescending(server => server.IsHost)
            .ThenByDescending(server => server.Description.LastToolCall ?? DateTimeOffset.MinValue)
            .ToList();

        return new SessionsSnapshot(now, servers, unanswered);
    }

    internal static ServerEntry Entry(
        string marker,
        ServerDescription description,
        DateTimeOffset now,
        IReadOnlyDictionary<string, IReadOnlyList<TraceEntry>>? traces = null)
    {
        ArgumentNullException.ThrowIfNull(description);

        var client = description.Client?.Name;
        var kind = KnownClients.Matches(client, KnownClients.Codex) ? ClientKind.Codex
            : KnownClients.Matches(client, KnownClients.ClaudeCode) ? ClientKind.ClaudeCode
            : ClientKind.Other;

        var recent = description.CallsInFlight > 0
            || (description.LastToolCall is { } last && now - last < SessionTimes.BrowserIdlePeriod);

        return new ServerEntry(
            string.Create(CultureInfo.InvariantCulture, $"{description.ProcessId}-{description.CreatedFileTime}"),
            marker,
            description,
            kind,
            recent,
            [.. description.Sessions.Select(session => Session(session, traces))]);
    }

    /// <summary>What the page shows about a server that relays its app to the session host: the host's sessions that app drives.</summary>
    internal static ServerEntry RelayEntry(
        string marker,
        ServerDescription description,
        IReadOnlyList<HeldSession> hosted,
        DateTimeOffset now,
        IReadOnlyDictionary<string, IReadOnlyList<TraceEntry>>? traces = null)
    {
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(hosted);

        var driven = hosted.Where(session => session.DrivenThrough == description.ProcessId).ToList();
        var client = driven.Select(session => session.DrivenBy).FirstOrDefault(name => name is { Length: > 0 });
        var kind = KnownClients.Matches(client, KnownClients.Codex) ? ClientKind.Codex
            : KnownClients.Matches(client, KnownClients.ClaudeCode) ? ClientKind.ClaudeCode
            : ClientKind.Other;

        // A headless session's idle close lies ahead only within the idle period after its last call, so
        // this says that the app made a call within that period.
        var recent = driven.Any(session => session.IdleCloseAt is { } at && at > now);

        return new ServerEntry(
            string.Create(CultureInfo.InvariantCulture, $"{description.ProcessId}-{description.CreatedFileTime}"),
            marker,
            description,
            kind,
            recent,
            [.. driven.Select(session => Session(session, traces))],
            client);
    }

    private static SessionEntry Session(HeldSession session, IReadOnlyDictionary<string, IReadOnlyList<TraceEntry>>? traces) =>
        new(
            IdOf(session.Directory),
            session.Directory,
            session.Purpose,
            session.BrowserOpen,
            traces is not null && traces.TryGetValue(session.Directory, out var listed) ? listed : [],
            session.Headed,
            session.Kept,
            session.DrivenBy,
            session.DrivenThrough,
            session.IdleCloseAt,
            session.LastUsedAt,
            session.NeverCloses);

    /// <summary>An opaque, stable name for a path; the same for every spelling of its case.</summary>
    internal static string IdOf(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..16];

    /// <summary>
    /// The traces of all given sessions, listed as one item on the file-system thread: the page's watch
    /// asks once a second.
    /// </summary>
    internal static Task<IReadOnlyDictionary<string, IReadOnlyList<TraceEntry>>> TracesOfAsync(IReadOnlyList<string> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        return FileSystemThread.RunAsync<IReadOnlyDictionary<string, IReadOnlyList<TraceEntry>>>(() =>
        {
            var traces = new Dictionary<string, IReadOnlyList<TraceEntry>>(StringComparer.Ordinal);

            foreach (var session in sessions)
            {
                traces[session] = TracesIn(session);
            }

            return traces;
        });
    }

    /// <summary>
    /// The traces under a session's output folder, newest first. <c>browser_start_tracing</c> of
    /// playwright-core 1.64.0-alpha-1790635538000 writes them to
    /// <c>&lt;output&gt;\traces\trace-&lt;ms&gt;.trace</c>. A folder that cannot be read lists none, and the
    /// page still shows the session.
    /// </summary>
    internal static IReadOnlyList<TraceEntry> TracesIn(string session)
    {
        var traces = Path.Combine(session, SessionLayout.OutputFolderName, "traces");

        try
        {
            return Directory.Exists(traces)
                ? [.. FileSystemThread.Here.FilesWithSizes(traces, "*.trace")
                    .OrderByDescending(file => file.LastWriteTimeUtc)
                    .Select(file => new TraceEntry(IdOf(file.FullName), file.Name, file.FullName))]
                : [];
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
