// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

/// <summary>
/// What a session directory <b>holds</b>, read off the filesystem and not
/// off the record.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is the half of <c>browserai_catch_up</c> that the log cannot
/// answer, and the two routinely disagree.</b> The log says what BrowserAI
/// <i>did</i>: which tools were called, in what order, and what the caller said
/// each was for. This says what is <i>true now</i> -- and the load-bearing
/// example is credentials. **Cookies arrive from navigation, not from tools**, so
/// a session whose log shows no <c>browser_cookie_*</c> call at all can hold a
/// live signed-in profile, and a log-only answer would say <i>"no credential
/// tools were used"</i> about a directory full of them.
/// </para>
/// <para>
/// <b>Nothing here opens a file.</b> The cookie question is answered by the
/// <i>existence</i> of the store, not by reading it: opening a Chromium cookie
/// database to count rows would mean holding a file a running browser has open,
/// and the answer a caller acts on -- <i>this directory may hold credentials</i>
/// -- does not need the count.
/// </para>
/// <para>
/// ⚠️ <b>One kind of file is opened since 2026-10-04, and the paragraph above is
/// amended by addition and not rewritten:</b> a <c>.json</c> under
/// <c>output\</c>, read to tell a saved login from any other JSON, because
/// <c>browser_storage_state</c> takes any name. No browser holds one open, and
/// the cookie store is still answered by its existence alone. See
/// <c>IsSavedLogin</c>.
/// </para>
/// <para>
/// <b>Every failure is reported as an unknown and not as a zero.</b> A tree
/// that could not be walked is not an empty tree, and a caller about to call
/// <c>browserai_destroy</c> on the strength of <i>"nothing here"</i> is exactly
/// who must not be told that.
/// </para>
/// <para>
/// ⚠️ <b>Every file that can hold something sensitive is sorted into a kind
/// since 2026-10-04</b>, the maintainer's words verbatim: <i>"1 a / 2 b / 3 a / 4 a
/// - is there not also sessions.md or other logs? Name everythign sensitive."</i>
/// Until then four kinds were named, the HTTP Archive, the saved login, the trace
/// and the transcript. Every kind is read from where the file is and what it is
/// called, and the saved login alone from its contents; see
/// <see cref="SensitiveKind"/> for what each holds and how it was found.
/// </para>
/// </remarks>
internal static partial class SessionInventory
{
    /// <summary>
    /// The extension of a HTTP Archive, which is a plaintext credential file.
    /// </summary>
    /// <remarks>
    /// A HAR records every request and response the browser made, headers
    /// included -- so a session that holds one holds every bearer token and
    /// session cookie that crossed the wire in clear text. It is matched by
    /// EXTENSION and not by location, because a caller may point
    /// <c>browser_network_requests</c> anywhere inside <c>output\</c> and the
    /// launch-time capture lands at that directory's root.
    /// </remarks>
    public const string HarExtension = ".har";

    /// <summary>Walks one session directory and reports what is in it.</summary>
    /// <param name="session">The canonicalised session directory.</param>
    /// <returns>What the directory holds.</returns>
    public static async Task<SessionContents> OfAsync(SessionPath session)
    {
        ArgumentNullException.ThrowIfNull(session);

        try
        {
            var root = new DirectoryInfo(session.FullPath);

            if (!root.Exists)
            {
                return SessionContents.Unreadable($"'{session.FullPath}' does not exist.");
            }

            // The walk on the file-system thread (80 b).
            var files = (await FileSystemThread.RunAsync(() => FileSystemThread.Here.FilesWithSizes(session.FullPath, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
            })).ConfigureAwait(false)).ToList();

            var kinds = new Dictionary<string, ArtifactKind>(StringComparer.OrdinalIgnoreCase);
            var sensitive = new Dictionary<SensitiveKind, List<SessionFile>>();
            var output = Path.Combine(session.FullPath, SessionLayout.OutputFolderName);
            var profile = Path.Combine(session.FullPath, SessionLayout.ProfileFolderName);
            var temporary = Path.Combine(session.FullPath, SessionLayout.TemporaryFolderName);
            long bytes = 0;
            long profileBytes = 0;
            var profileFiles = 0;
            long temporaryBytes = 0;
            var temporaryFiles = 0;
            var touched = DateTimeOffset.MinValue;

            // A trace is the folder that holds it with everything in it, because that folder
            // is what has to go, so the folders are known before any file is sorted.
            //
            // ⚠️ But never output\ itself, since 2026-12-28 (previously output\ as well): a
            // trace somebody saved there would take every other file of the session with it,
            // and a saved login beside it would go unsaid.
            var traceFiles = files.Where(file => IsUnder(output, file) && IsTraceFile(file)).ToList();
            var traceFolders = traceFiles
                .Select(file => file.DirectoryName!)
                .Where(folder => !string.Equals(folder, output, StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            long traceBytes = 0;

            foreach (var file in files)
            {
                bytes += file.Length;

                var written = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);

                // ⚠️ 86 a, the maintainer's words of 2026-10-12 verbatim: "86 a". BrowserAI's
                // own record files at the root are left out of the last write: a read of the
                // record builds its index again, so its time moves with every caller that
                // reads it, this one included, while a browser writes everywhere else.
                if (written > touched && !IsOwnRecordFile(session.FullPath, file))
                {
                    touched = written;
                }

                var (kind, chosen) = KindOf(session.FullPath, file);

                if (!kinds.TryGetValue(kind, out var tally))
                {
                    tally = new ArtifactKind(kind, chosen);
                    kinds[kind] = tally;
                }

                tally.Add(file.Length);

                if (IsUnder(profile, file))
                {
                    profileBytes += file.Length;
                    profileFiles++;
                    continue;
                }

                // The browser's temporary folder is named whole, as the profile is:
                // its files are the browser's, under names nobody chose.
                if (IsUnder(temporary, file))
                {
                    temporaryBytes += file.Length;
                    temporaryFiles++;
                    continue;
                }

                if (traceFolders.Any(folder => IsUnder(folder, file)) || (IsUnder(output, file) && IsTraceFile(file)))
                {
                    traceBytes += file.Length;
                    continue;
                }

                if (await SensitiveKindOfAsync(session.FullPath, output, file).ConfigureAwait(false) is { } sensitiveKind)
                {
                    if (!sensitive.TryGetValue(sensitiveKind, out var ofKind))
                    {
                        ofKind = [];
                        sensitive[sensitiveKind] = ofKind;
                    }

                    ofKind.Add(new SessionFile(Path.GetRelativePath(session.FullPath, file.FullName), file.Length));
                }
            }

            if (temporaryFiles is not 0)
            {
                sensitive[SensitiveKind.Temporary] = [new SessionFile(SessionLayout.TemporaryFolderName, temporaryBytes)];
            }

            if (traceFiles.Count is not 0)
            {
                // One action log is one trace; a network log alone is what is left of one.
                var actions = traceFiles.Where(IsActionLog).ToList();

                sensitive[SensitiveKind.Trace] =
                    [.. (actions.Count is 0 ? traceFiles : actions).Select(file => new SessionFile(Path.GetRelativePath(session.FullPath, file.FullName), file.Length))];
            }

            return new SessionContents
            {
                Bytes = bytes,
                Files = files.Count,
                LastWritten = touched == DateTimeOffset.MinValue ? null : touched,
                Kinds =
                [
                    .. kinds.Values
                        .OrderByDescending(kind => kind.Bytes)
                        .ThenByDescending(kind => kind.Files)
                        .ThenBy(kind => kind.Name, StringComparer.OrdinalIgnoreCase),
                ],
                Sensitive =
                [
                    .. sensitive
                        .OrderBy(group => group.Key)
                        .Select(group => new SensitiveFiles(
                            group.Key,
                            [.. group.Value.OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)],
                            group.Key is SensitiveKind.Trace ? traceBytes : group.Value.Sum(file => file.Bytes))),
                ],
                Profile = profileFiles is 0 ? null : new SessionFile(SessionLayout.ProfileFolderName, profileBytes),
                CookieStore = await FileSystemThread.RunAsync(() => CookieStoreIn(session)).ConfigureAwait(false),
            };
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return SessionContents.Unreadable(failure.Message);
        }
    }

    /// <summary>
    /// Which kind of sensitive file one file is, or <see langword="null"/> when it is
    /// none: the profile and a trace are sorted before this is asked.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Where it is first, then what it is called.</b> A file in <c>downloads\</c>
    /// is a download and a file at the session's root is BrowserAI's own; under
    /// <c>output\</c> a transcript is told by its folder, an HTTP Archive by its
    /// extension and a saved login by its contents. Upstream names a file it writes
    /// without being told one <c>&lt;prefix&gt;-&lt;moment&gt;.&lt;extension&gt;</c>,
    /// read in <c>@playwright/mcp</c> 0.0.83 (<c>Context.outputFile</c>), and the
    /// network tools' prefixes, <c>request</c> and <c>response</c>, are what tell their
    /// captures from any other text. Everything else is sorted by its extension, and
    /// what no rule claims is a file saved under a name a call or a page chose.
    /// </para>
    /// <para>
    /// <b>A file a call named is sorted by its extension alone</b>, because the name
    /// was the caller's: a screenshot saved as <c>login.png</c> is an image, and a
    /// network capture saved as <c>request.txt</c> is a file saved by name. Both are
    /// still named, with what such a file can hold.
    /// </para>
    /// <para>
    /// ⚠️ <b>Added 2026-12-21 by addition:</b> a video is <c>.mp4</c> as well as
    /// <c>.webm</c>. <c>@playwright/mcp</c> 0.0.88 records a Chromium video as
    /// <c>.mp4</c> and a Firefox one as <c>.webm</c>, read in
    /// <c>browser_start_video</c> in the <c>playwright-core</c> it pins
    /// (<c>isChromium &amp;&amp; !context.config.extension ? "mp4" : "webm"</c>), and until
    /// that day a Chromium video was named as a file saved under a name a call chose.
    /// </para>
    /// </remarks>
    /// <param name="root">The session directory.</param>
    /// <param name="output">Its output folder.</param>
    /// <param name="file">One file in it, outside the profile and any trace.</param>
    /// <returns>The kind, or <see langword="null"/>.</returns>
    private static async Task<SensitiveKind?> SensitiveKindOfAsync(string root, string output, FileInfo file)
    {
        var relative = Path.GetRelativePath(root, file.FullName);
        var separator = relative.IndexOf(Path.DirectorySeparatorChar, StringComparison.Ordinal);

        if (separator < 0)
        {
            return file.Name.StartsWith(SessionLayout.DataFileName, StringComparison.OrdinalIgnoreCase) ? SensitiveKind.Record : null;
        }

        if (string.Equals(relative[..separator], SessionLayout.DownloadsFolderName, StringComparison.OrdinalIgnoreCase))
        {
            return SensitiveKind.Download;
        }

        if (!IsUnder(output, file))
        {
            return null;
        }

        if (string.Equals(file.Extension, HarExtension, StringComparison.OrdinalIgnoreCase))
        {
            return SensitiveKind.HttpArchive;
        }

        if (IsTranscript(output, file))
        {
            return SensitiveKind.Transcript;
        }

        if (await IsSavedLoginAsync(file).ConfigureAwait(false))
        {
            return SensitiveKind.SavedLogin;
        }

        if (UpstreamsOwnName().Match(file.Name) is { Success: true } named
            && named.Groups["prefix"].Value is "request" or "response" or "network")
        {
            return SensitiveKind.NetworkCapture;
        }

        return file.Extension.ToUpperInvariant() switch
        {
            ".LOG" => SensitiveKind.Log,
            ".YML" or ".YAML" => SensitiveKind.PageSnapshot,
            ".PNG" or ".JPG" or ".JPEG" or ".WEBP" => SensitiveKind.Image,
            ".PDF" => SensitiveKind.Pdf,
            ".WEBM" or ".MP4" => SensitiveKind.Video,
            _ => SensitiveKind.OtherOutput,
        };
    }

    /// <summary>
    /// The name upstream gives a file it writes without being told one.
    /// </summary>
    /// <remarks>
    /// <c>`${prefix}-${date.toISOString().replace(/[:.]/g, "-")}.${ext}`</c>, read in
    /// <c>@playwright/mcp</c> 0.0.83, which is what
    /// <c>page-2026-10-04T00-10-57-997Z.yml</c> and
    /// <c>console-2026-10-04T00-10-57-901Z.log</c> are.
    /// </remarks>
    /// <returns>The pattern.</returns>
    [GeneratedRegex(@"^(?<prefix>[a-z]+(?:-[a-z]+)*)-\d{4}-\d{2}-\d{2}T\d{2}-\d{2}-\d{2}-\d{3}Z\.[A-Za-z0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex UpstreamsOwnName();

    /// <summary>
    /// The largest JSON file read to tell a saved login from any other JSON.
    /// </summary>
    /// <remarks>
    /// A saved login measured 278 bytes for one origin and one cookie on
    /// 2026-10-03, and again on 2026-10-04; the bound is far above any real one
    /// and exists so that a directory holding a large unrelated JSON does not
    /// cost this answer a read of all of it. A saved login above it is not named,
    /// and that is the one file this walk can miss.
    /// </remarks>
    private const long SavedLoginReadLimit = 32L * 1024 * 1024;

    /// <summary>
    /// Whether a file is part of a Playwright trace: the action log, or the
    /// network log beside it.
    /// </summary>
    /// <remarks>
    /// <c>browser_start_tracing</c> writes <c>trace-&lt;milliseconds&gt;.trace</c>
    /// and <c>.network</c> into <c>output\traces</c>, with the resources and the
    /// screencast in folders beside them -- read in <c>@playwright/mcp</c> 0.0.83 and
    /// seen on disk 2026-10-03 and 2026-10-04. The trace is spoken of with the folder
    /// that holds them, because that folder is what has to go.
    /// </remarks>
    /// <param name="file">One file.</param>
    /// <returns>Whether it belongs to a trace.</returns>
    private static bool IsTraceFile(FileInfo file) =>
        IsActionLog(file)
        || string.Equals(file.Extension, ".network", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a file is a trace's action log, which every trace has one of.</summary>
    /// <param name="file">One file.</param>
    /// <returns>Whether it is.</returns>
    private static bool IsActionLog(FileInfo file) => string.Equals(file.Extension, ".trace", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a file is a transcript: <c>session.md</c> in a
    /// <c>session-&lt;milliseconds&gt;</c> folder directly under <c>output\</c>.
    /// </summary>
    /// <remarks>
    /// That is where upstream's <c>saveSession</c> writes it, read in
    /// <c>@playwright/mcp</c> 0.0.83 (<c>session-${Date.now()}</c>) and measured
    /// 2026-10-03 as <c>output\session-1791069599122\session.md</c>. A
    /// <c>session.md</c> anywhere else is somebody else's file.
    /// </remarks>
    /// <param name="output">The session's output folder.</param>
    /// <param name="file">One file.</param>
    /// <returns>Whether it is a transcript.</returns>
    private static bool IsTranscript(string output, FileInfo file) =>
        string.Equals(file.Name, "session.md", StringComparison.OrdinalIgnoreCase)
        && file.Directory is { } folder
        && IsATranscriptsFolder(folder.Name)
        && string.Equals(folder.Parent?.FullName, output, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a folder is named as upstream names the one it writes a transcript into.</summary>
    /// <param name="name">The folder's own name.</param>
    /// <returns>Whether it is <c>session-</c> and a number.</returns>
    private static bool IsATranscriptsFolder(string name) =>
        name.StartsWith("session-", StringComparison.OrdinalIgnoreCase)
        && name.Length > "session-".Length
        && name["session-".Length..].All(char.IsAsciiDigit);

    /// <summary>Whether a file is inside a folder, at any depth.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="file">One file.</param>
    /// <returns>Whether the file's path begins with the folder's.</returns>
    private static bool IsUnder(string folder, FileInfo file) =>
        file.FullName.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a file is one of BrowserAI's own record files at the session's root: the
    /// guard, the record and the files SQLite keeps beside it (86 a, 2026-10-12).
    /// </summary>
    /// <param name="root">The session directory.</param>
    /// <param name="file">One file.</param>
    /// <returns>Whether it is at the root and named as one of <see cref="SessionLayout.IsOwnRecordFile"/>'s.</returns>
    private static bool IsOwnRecordFile(string root, FileInfo file) =>
        string.Equals(file.DirectoryName, root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
        && SessionLayout.IsOwnRecordFile(file.Name);

    /// <summary>
    /// Whether a JSON file is a saved login: Playwright's storage state, an object
    /// with a <c>cookies</c> array and an <c>origins</c> array.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>The one file this walk opens, since 2026-10-04, and the remarks on
    /// this type are amended for it by addition.</b> Q365.4 a, the maintainer's
    /// words of 2026-10-03 verbatim: <i>"Now about Q365.4. Let's mention all
    /// files."</i> <c>browser_storage_state</c> writes whatever <c>filename</c> it
    /// is given, so a saved login cannot be told by its name; it is told by its
    /// shape, which is what a reader acting on it needs. A file that cannot be
    /// read or parsed is not one, and a file a browser is writing is not this kind
    /// of file: upstream writes the whole state in one call.
    /// </para>
    /// <para>
    /// ⚠️ <b>The read shares the file's deletion since 2026-12-28</b> (previously
    /// <c>File.ReadAllBytesAsync</c>, which shares reading alone): this runs without the
    /// session's lock, so a destroy can be deleting the file at the same moment, and Windows
    /// refuses to delete a file that somebody reads without sharing that.
    /// </para>
    /// </remarks>
    /// <param name="file">A file under the output folder.</param>
    /// <returns>Whether it holds a storage state.</returns>
    private static async Task<bool> IsSavedLoginAsync(FileInfo file)
    {
        if (!string.Equals(file.Extension, ".json", StringComparison.OrdinalIgnoreCase) || file.Length > SavedLoginReadLimit)
        {
            return false;
        }

        try
        {
            var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);

            await using (stream.ConfigureAwait(false))
            {
                using var document = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);

                return document.RootElement.ValueKind is JsonValueKind.Object
                    && document.RootElement.TryGetProperty("cookies", out var cookies)
                    && cookies.ValueKind is JsonValueKind.Array
                    && document.RootElement.TryGetProperty("origins", out var origins)
                    && origins.ValueKind is JsonValueKind.Array;
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Which bucket one file belongs to: an artifact folder, the profile, the
    /// downloads, or the session's own files.
    /// </summary>
    /// <remarks>
    /// <b>Keyed on the folder, which since 2026-08-26 is the only thing there is
    /// to key on.</b> <i>Corrected that day (previously "rather than on the
    /// filename's generator prefix. The prefix is what <c>ArtifactRouting</c>
    /// uses to decide where a file goes").</i> Nothing decides where a file goes
    /// any more, so there is no competing answer: the folders under
    /// <c>output\</c> are upstream's own (<c>traces\</c>,
    /// <c>session-&lt;stamp&gt;\</c>) and everything else is loose beside them,
    /// which is what <c>output (unfiled)</c> counts. ⚠️ <i>Added 2026-12-28 by addition</i>:
    /// the transcripts' folders are one bucket, <c>output\session-*</c>, because upstream
    /// makes one for every start of a session's browser server, and a session with hundreds
    /// of them got a line for each.
    /// </remarks>
    /// <param name="root">The session directory.</param>
    /// <param name="file">One file inside it.</param>
    /// <returns>
    /// The bucket's name, as it is printed, and whether that name was a call's or a page's
    /// choice, so that there can be any number of such buckets.
    /// </returns>
    private static (string Name, bool Chosen) KindOf(string root, FileInfo file)
    {
        var relative = Path.GetRelativePath(root, file.FullName);
        var separator = relative.IndexOf(Path.DirectorySeparatorChar, StringComparison.Ordinal);

        if (separator < 0)
        {
            return ("session files", false);
        }

        var top = relative[..separator];

        if (!string.Equals(top, SessionLayout.OutputFolderName, StringComparison.OrdinalIgnoreCase))
        {
            return (top, !BrowserAisFolders.Contains(top));
        }

        var rest = relative[(separator + 1)..];
        var nested = rest.IndexOf(Path.DirectorySeparatorChar, StringComparison.Ordinal);

        if (nested < 0)
        {
            return ($"{SessionLayout.OutputFolderName} (unfiled)", false);
        }

        var folder = rest[..nested];

        return IsATranscriptsFolder(folder)
            ? ($"{SessionLayout.OutputFolderName}\\session-*", false)
            : ($"{SessionLayout.OutputFolderName}\\{folder}", true);
    }

    /// <summary>The folders BrowserAI itself makes in a session, <c>output\</c> apart.</summary>
    private static FrozenSet<string> BrowserAisFolders { get; } = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        SessionLayout.ProfileFolderName,
        SessionLayout.DownloadsFolderName,
        SessionLayout.TemporaryFolderName);

    /// <summary>
    /// Whether the profile holds a cookie store, and which browser's.
    /// </summary>
    /// <remarks>
    /// <b>Both families, by their own file names.</b> Chromium keeps
    /// <c>Network\Cookies</c> under the profile's default directory -- and kept it
    /// at the profile root in older revisions, which is why both are looked for;
    /// Firefox keeps <c>cookies.sqlite</c>. A search and not a fixed path,
    /// because the profile's inner directory name is the browser's business and
    /// not ours.
    /// </remarks>
    /// <param name="session">The session directory.</param>
    /// <returns>The store's path relative to the session, or <see langword="null"/>.</returns>
    private static string? CookieStoreIn(SessionPath session)
    {
        var profile = Path.Combine(session.FullPath, SessionLayout.ProfileFolderName);

        if (!Directory.Exists(profile))
        {
            return null;
        }

        foreach (var name in new[] { "Cookies", "cookies.sqlite" })
        {
            try
            {
                var found = FileSystemThread.Here.FirstFile(profile, name, new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                });

                if (found is not null)
                {
                    return Path.GetRelativePath(session.FullPath, found);
                }
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }
}

/// <summary>What one session directory holds, right now.</summary>
internal sealed record SessionContents
{
    /// <summary>Every byte under the session directory.</summary>
    public long Bytes { get; init; }

    /// <summary>How many files there are.</summary>
    public int Files { get; init; }

    /// <summary>
    /// When anything under the directory was last written, or
    /// <see langword="null"/> when there is nothing.
    /// </summary>
    /// <remarks>
    /// <b>Distinct from the record's <c>lastUsed</c>, and the difference is
    /// printed.</b> The record moves when BrowserAI writes it; this moves
    /// when a <i>browser</i> writes into the profile, which happens continuously
    /// while a page is open and not at all afterwards.
    /// </remarks>
    public DateTimeOffset? LastWritten { get; init; }

    /// <summary>What is there, by bucket, largest first.</summary>
    public IReadOnlyList<ArtifactKind> Kinds { get; init; } = [];

    /// <summary>
    /// Every file that can hold something sensitive, one group per kind, in the
    /// order <see cref="SensitiveKind"/> declares them.
    /// </summary>
    /// <remarks>
    /// <i>Since 2026-10-04 (previously four lists: <c>Archives</c>,
    /// <c>SavedLogins</c>, <c>Traces</c> and <c>Transcripts</c>).</i> A trace is its action
    /// log, with the size of everything in the folder that holds it. <i>Corrected 2026-12-28
    /// (previously "is its folder"), so that the traces of a session can be counted.</i>
    /// </remarks>
    public IReadOnlyList<SensitiveFiles> Sensitive { get; init; } = [];

    /// <summary>
    /// The browser profile, with the size of everything in it, or
    /// <see langword="null"/> when it holds nothing yet.
    /// </summary>
    public SessionFile? Profile { get; init; }

    /// <summary>Where the profile's cookie store is, or <see langword="null"/>.</summary>
    public string? CookieStore { get; init; }

    /// <summary>Why the directory could not be read, or <see langword="null"/>.</summary>
    public string? Failure { get; init; }

    /// <summary>Builds the answer for a directory that could not be walked.</summary>
    /// <param name="why">What went wrong.</param>
    /// <returns>The contents, which report nothing and not zero.</returns>
    public static SessionContents Unreadable(string why) => new() { Failure = why };
}

/// <summary>
/// The kinds of file in a session that can hold something sensitive, in the
/// order <c>browserai_catch_up</c> names them.
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ <b>Every kind BrowserAI and <c>@playwright/mcp</c> 0.0.83 write into a
/// session, read in the code and checked against two sample runs on 2026-10-04</b>,
/// headless Chromium 1247 and Firefox 1553 against a local page with sample values
/// (<c>internals/kb/playwright/tools-and-artifacts.md</c>). The browser profile is not a
/// kind here: it is one folder and is named whole, beside its cookie store.
/// </para>
/// <para>
/// ⚠️ <b>Added 2026-10-10 by addition, 4.1 a:</b> the browser's temporary folder
/// is a kind, <see cref="Temporary"/>, named whole the way a trace is, because the
/// session child's <c>TEMP</c> is inside the session since that day.
/// </para>
/// </remarks>
internal enum SensitiveKind
{
    /// <summary>An HTTP Archive, <c>captureNetwork</c>'s or one a call saved.</summary>
    HttpArchive,

    /// <summary>A saved login, <c>browser_storage_state</c>'s, told by its contents.</summary>
    SavedLogin,

    /// <summary>A Playwright trace, counted by its action log.</summary>
    Trace,

    /// <summary>A transcript, the <c>session.md</c> of a <c>session-&lt;milliseconds&gt;</c> folder.</summary>
    Transcript,

    /// <summary>A request or a response the network tools saved under upstream's own name.</summary>
    NetworkCapture,

    /// <summary>A log the browser tools wrote: the console's, or a list of requests.</summary>
    Log,

    /// <summary>A page snapshot.</summary>
    PageSnapshot,

    /// <summary>An image: a screenshot, or a picture a page served.</summary>
    Image,

    /// <summary>A PDF: a page saved as one, or one a page served.</summary>
    Pdf,

    /// <summary>A video the browser recorded, <c>.webm</c> or, Chromium's since <c>@playwright/mcp</c> 0.0.88, <c>.mp4</c>.</summary>
    Video,

    /// <summary>Any other file under <c>output\</c>, saved under a name a call or a page chose.</summary>
    OtherOutput,

    /// <summary>A file in the session's <c>downloads\</c> folder.</summary>
    Download,

    /// <summary>
    /// The browser's temporary folder, <c>temp\</c>, named whole with the size of
    /// everything in it.
    /// </summary>
    /// <remarks>
    /// <b>4.1 a, 2026-10-10</b>: the session child's <c>TEMP</c> moved into the
    /// session that day. In the folder a session's child had before, the privacy
    /// census of 2026-10-08 found three Chromium temporary files, one of them a
    /// 160 by 160 PNG a page served.
    /// </remarks>
    Temporary,

    /// <summary>BrowserAI's own record of the session, <c>browserai.data</c> and its journal.</summary>
    Record,
}

/// <summary>Every file of one sensitive kind.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Files">The files, by their path in the session, each with its size.</param>
/// <param name="Bytes">How many bytes they come to, with everything that belongs to them.</param>
internal sealed record SensitiveFiles(SensitiveKind Kind, IReadOnlyList<SessionFile> Files, long Bytes);

/// <summary>One bucket of a session's contents.</summary>
/// <param name="Name">The bucket, as it is printed.</param>
/// <param name="Chosen">
/// Whether a call or a page chose the folder's name. Those are the buckets a session can have
/// hundreds of; the others are BrowserAI's own and there are six.
/// </param>
internal sealed record ArtifactKind(string Name, bool Chosen)
{
    /// <summary>How many files are in it.</summary>
    public int Files { get; private set; }

    /// <summary>How many bytes they come to.</summary>
    public long Bytes { get; private set; }

    /// <summary>Counts one file.</summary>
    /// <param name="bytes">Its size.</param>
    public void Add(long bytes)
    {
        Files++;
        Bytes += bytes;
    }

    /// <summary>The bucket as one line.</summary>
    /// <returns>Name, count and size.</returns>
    public override string ToString() =>
        $"{Name}: {Files.ToString(CultureInfo.InvariantCulture)} file(s), {Sizes.Describe(Bytes)}";
}

/// <summary>
/// A byte count in a unit that does not read as "empty" for a small one.
/// </summary>
/// <remarks>
/// <b>A third spelling of a size, and it earns its place.</b> ⚠️ *Corrected
/// 2026-08-29 (previously "A fourth spelling ... The three that exist ... are
/// fixed-unit: <c>browserai_list</c> and the artifact roll-up print MiB to one
/// place").* The per-root roll-up is deleted, so the enumeration is one shorter
/// and this is the third and not the fourth. The two that
/// exist are fixed-unit: <c>browserai_list</c> prints
/// MiB to one place, and the provisioner prints decimal MB because that is the
/// unit a CDN's <c>content-length</c> is quoted in. Fixed MiB is exactly wrong
/// for this answer -- a bucket holding three screenshots prints <c>0.0 MiB</c>,
/// which a caller about to destroy a session reads as <i>nothing here</i>. The
/// two established figures are deliberately left alone and not migrated:
/// they are published numbers with tests over them, and changing what they say
/// is a separate decision from adding a place that needed something else.
/// </remarks>
internal static class Sizes
{
    /// <summary>Formats one byte count.</summary>
    /// <param name="bytes">The count.</param>
    /// <returns>Bytes, KiB or MiB, whichever does not round to zero.</returns>
    public static string Describe(long bytes) =>
        bytes switch
        {
            < 1024 => $"{bytes.ToString("N0", CultureInfo.InvariantCulture)} B",
            < 1024 * 1024 => $"{(bytes / 1024d).ToString("F1", CultureInfo.InvariantCulture)} KiB",
            _ => $"{(bytes / (1024d * 1024d)).ToString("F1", CultureInfo.InvariantCulture)} MiB",
        };
}

/// <summary>One named file inside a session.</summary>
/// <param name="RelativePath">Its path relative to the session directory.</param>
/// <param name="Bytes">Its size.</param>
internal sealed record SessionFile(string RelativePath, long Bytes);
