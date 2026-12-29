// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.App.Page;

/// <summary>The traces that sessions hold, listed from their output folders.</summary>
internal static class SessionTraces
{
    /// <summary>
    /// The traces of all given sessions, listed as one item on the file-system thread: the page's watch
    /// asks once a second.
    /// </summary>
    public static Task<IReadOnlyDictionary<string, IReadOnlyList<TraceEntry>>> OfAsync(IReadOnlyList<string> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        return FileSystemThread.RunAsync<IReadOnlyDictionary<string, IReadOnlyList<TraceEntry>>>(() =>
        {
            var traces = new Dictionary<string, IReadOnlyList<TraceEntry>>(StringComparer.Ordinal);

            foreach (var session in sessions)
            {
                traces[session] = In(session);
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
    public static IReadOnlyList<TraceEntry> In(string session)
    {
        var traces = Path.Combine(session, SessionLayout.OutputFolderName, "traces");

        try
        {
            return Directory.Exists(traces)
                ? [.. FileSystemThread.Here.FilesWithSizes(traces, "*.trace")
                    .OrderByDescending(file => file.LastWriteTimeUtc)
                    .Select(file => new TraceEntry(OpaqueId.Of(file.FullName), file.Name, file.FullName))]
                : [];
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
