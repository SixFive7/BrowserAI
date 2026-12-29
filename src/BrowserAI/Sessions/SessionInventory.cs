// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BrowserAI.Runtime;

namespace BrowserAI.Sessions;

/// <summary>What a session's folder holds, read from the disk and not from the record.</summary>
/// <remarks>
/// <para>
/// The record says what BrowserAI did and this says what is there. The two differ: cookies arrive
/// by navigation, so a session whose log shows no cookie tool can hold a signed-in profile.
/// </para>
/// <para>
/// Only a <c>.json</c> under <c>output\</c> is opened, to tell a saved login from other JSON. The
/// cookie store is reported by its existence, because a running browser holds it open. What could
/// not be read is said to be unknown, and never reported as nothing, because a caller may destroy
/// the session on the strength of this.
/// </para>
/// </remarks>
internal static partial class SessionInventory
{
    /// <summary>
    /// The extension of an HTTP Archive. It holds every request with its headers, so every token
    /// and cookie in plain text.
    /// </summary>
    public const string HarExtension = ".har";

    /// <summary>Walks one session's folder and reports what is in it.</summary>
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

            // A trace is told as the folder that holds it, because that folder is what has to go.
            // Never output\ itself, or a trace saved there would swallow every other file, a saved
            // login too.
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

                // BrowserAI's own record files do not count as a last write: reading the record
                // builds its index again, so every reader would move the time.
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

                // The temporary folder is named whole, as the profile is: its files carry names
                // nobody chose.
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
                // One action log is one trace. A network log alone is what is left of one.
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

    /// <summary>Which kind of sensitive file one file is, or <c>null</c> for none.</summary>
    /// <remarks>
    /// By place first, then by name. A capture of the network tools is told by the name upstream
    /// gives a file that the call did not name, <c>request-...</c> or <c>response-...</c>; a file
    /// that a call named is sorted by its extension alone. <c>@playwright/mcp</c> 0.0.88 records
    /// video as <c>.mp4</c> in Chromium and as <c>.webm</c> in Firefox.
    /// </remarks>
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
    /// The name upstream gives a file it writes without being told one, for example
    /// <c>page-2026-10-04T00-10-57-997Z.yml</c> (<c>Context.outputFile</c> in
    /// <c>@playwright/mcp</c> 0.0.83).
    /// </summary>
    [GeneratedRegex(@"^(?<prefix>[a-z]+(?:-[a-z]+)*)-\d{4}-\d{2}-\d{2}T\d{2}-\d{2}-\d{2}-\d{3}Z\.[A-Za-z0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex UpstreamsOwnName();

    /// <summary>
    /// The largest JSON file read to look for a saved login, so that a big unrelated file is not
    /// read whole. A real one is far smaller.
    /// </summary>
    private const long SavedLoginReadLimit = 32L * 1024 * 1024;

    /// <summary>
    /// Whether a file is part of a Playwright trace: the action log, or the network log beside it.
    /// </summary>
    private static bool IsTraceFile(FileInfo file) =>
        IsActionLog(file)
        || string.Equals(file.Extension, ".network", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a file is a trace's action log. Every trace has one.</summary>
    private static bool IsActionLog(FileInfo file) => string.Equals(file.Extension, ".trace", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a file is a transcript: <c>session.md</c> in a <c>session-&lt;milliseconds&gt;</c>
    /// folder directly under <c>output\</c>, where upstream writes it (<c>@playwright/mcp</c>
    /// 0.0.83).
    /// </summary>
    private static bool IsTranscript(string output, FileInfo file) =>
        string.Equals(file.Name, "session.md", StringComparison.OrdinalIgnoreCase)
        && file.Directory is { } folder
        && IsATranscriptsFolder(folder.Name)
        && string.Equals(folder.Parent?.FullName, output, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a folder is named as upstream names the one for a transcript: <c>session-</c> and a
    /// number.
    /// </summary>
    private static bool IsATranscriptsFolder(string name) =>
        name.StartsWith("session-", StringComparison.OrdinalIgnoreCase)
        && name.Length > "session-".Length
        && name["session-".Length..].All(char.IsAsciiDigit);

    /// <summary>Whether a file is inside a folder, at any depth.</summary>
    private static bool IsUnder(string folder, FileInfo file) =>
        file.FullName.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a file is one of BrowserAI's own record files at the session's root.
    /// </summary>
    private static bool IsOwnRecordFile(string root, FileInfo file) =>
        string.Equals(file.DirectoryName, root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
        && SessionLayout.IsOwnRecordFile(file.Name);

    /// <summary>
    /// Whether a JSON file is a saved login: an object with a <c>cookies</c> and an <c>origins</c>
    /// array. <c>browser_storage_state</c> takes any name, so the name says nothing.
    /// </summary>
    /// <remarks>
    /// The read shares the file's deletion. This runs without the session's lock, and Windows
    /// refuses a destroy the deletion of a file that is read without that share.
    /// </remarks>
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
    /// Which bucket a file is counted in, and whether a call or a page chose the bucket's name.
    /// </summary>
    /// <remarks>
    /// All transcripts share one bucket, because upstream makes a folder for every start of a
    /// browser server and a session can have hundreds.
    /// </remarks>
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

    /// <summary>Where the profile's cookie store is, or <c>null</c>.</summary>
    /// <remarks>
    /// Searched by file name, <c>Cookies</c> for Chromium and <c>cookies.sqlite</c> for Firefox,
    /// because where it lies inside the profile is the browser's own choice.
    /// </remarks>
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

/// <summary>What one session's folder holds right now.</summary>
internal sealed record SessionContents
{
    public long Bytes { get; init; }

    public int Files { get; init; }

    /// <summary>
    /// When something under the folder was last written, or <c>null</c> when there is nothing. A
    /// browser moves this while a page is open; the record's <c>lastUsed</c> moves only when
    /// BrowserAI writes it.
    /// </summary>
    public DateTimeOffset? LastWritten { get; init; }

    /// <summary>What is there, by bucket, largest first.</summary>
    public IReadOnlyList<ArtifactKind> Kinds { get; init; } = [];

    /// <summary>
    /// Every file that can hold something sensitive, one group per kind, in the order of
    /// <see cref="SensitiveKind"/>. A trace is its action log, with the size of the whole folder.
    /// </summary>
    public IReadOnlyList<SensitiveFiles> Sensitive { get; init; } = [];

    /// <summary>
    /// The browser profile with its whole size, or <c>null</c> when it holds nothing yet.
    /// </summary>
    public SessionFile? Profile { get; init; }

    /// <summary>Where the profile's cookie store is, or <c>null</c>.</summary>
    public string? CookieStore { get; init; }

    /// <summary>Why the folder could not be read, or <c>null</c>.</summary>
    public string? Failure { get; init; }

    /// <summary>
    /// The answer for a folder that could not be walked, which must not read as an empty one.
    /// </summary>
    public static SessionContents Unreadable(string why) => new() { Failure = why };
}

/// <summary>
/// The kinds of file in a session that can hold something sensitive, in the order
/// <c>browserai_catch_up</c> names them.
/// </summary>
/// <remarks>
/// Every kind that BrowserAI and Playwright's server write; <c>internals/kb/playwright.md</c> lists
/// them with the version that was checked. The browser profile is named whole and is no kind here.
/// </remarks>
internal enum SensitiveKind
{
    /// <summary>An HTTP Archive, from <c>captureNetwork</c> or saved by a call.</summary>
    HttpArchive,

    /// <summary>A saved login, from <c>browser_storage_state</c>, told by its contents.</summary>
    SavedLogin,

    /// <summary>A Playwright trace, counted by its action log.</summary>
    Trace,

    /// <summary>A transcript of a session.</summary>
    Transcript,

    /// <summary>
    /// A request or a response that the network tools saved under upstream's own name.
    /// </summary>
    NetworkCapture,

    /// <summary>The console's log, or a list of requests.</summary>
    Log,

    PageSnapshot,

    /// <summary>A screenshot, or a picture a page served.</summary>
    Image,

    /// <summary>A page saved as PDF, or one a page served.</summary>
    Pdf,

    Video,

    /// <summary>
    /// Any other file under <c>output\</c>, under a name that a call or a page chose.
    /// </summary>
    OtherOutput,

    /// <summary>A file in the <c>downloads\</c> folder.</summary>
    Download,

    /// <summary>
    /// The browser's temporary folder, named whole. Chromium leaves pictures there that a page
    /// served.
    /// </summary>
    Temporary,

    /// <summary>
    /// BrowserAI's own record of the session, <c>browserai.data</c> and its journal.
    /// </summary>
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
/// Whether a call or a page chose the folder's name. A session can have hundreds of those.
/// </param>
internal sealed record ArtifactKind(string Name, bool Chosen)
{
    public int Files { get; private set; }

    public long Bytes { get; private set; }

    public void Add(long bytes)
    {
        Files++;
        Bytes += bytes;
    }

    /// <summary>The bucket on one line: name, count and size.</summary>
    public override string ToString() =>
        $"{Name}: {Files.ToString(CultureInfo.InvariantCulture)} file(s), {Sizes.Describe(Bytes)}";
}

/// <summary>
/// A byte count in a unit that does not round a small one to zero. A caller about to destroy a
/// session would read <c>0.0 MiB</c> as nothing there.
/// </summary>
internal static class Sizes
{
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
