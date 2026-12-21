// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Runtime;

/// <summary>
/// Removes the descriptors older BrowserAI versions left in Playwright's server
/// registry for browsers that have gone.
/// </summary>
/// <remarks>
/// <para>
/// <b>What it removes, and why nothing else will.</b> Up to <c>@playwright/mcp</c>
/// 0.0.85, the payload of BrowserAI 2.0.0, every browser a session opened was bound,
/// and binding writes one JSON descriptor into <c>%LOCALAPPDATA%\ms-playwright\b</c>.
/// <c>playwright-core</c> deletes it at the close only for a browser whose profile is
/// not persistent, and every browser BrowserAI opens has a persistent one, so BrowserAI
/// started upstream's own reaper after every close to collect them.
/// <c>@playwright/mcp</c> 0.0.88 binds a browser only when its configuration asks for
/// it, and BrowserAI's does not: measured 2026-12-21 by <c>PlaywrightRegistryTests</c>
/// in Chromium and in Firefox, which found one descriptor naming the session's profile
/// with the 0.0.85 payload and none with the 0.0.88 one. So the reaper went, and the
/// files an older version wrote stay until something removes them.
/// </para>
/// <para>
/// <b>A file goes only when it is BrowserAI's and its browser has gone.</b> It is
/// BrowserAI's when its <c>title</c> is <see cref="ClientName"/>, the name BrowserAI
/// gives itself to its child, which upstream gives the browser, and its
/// <c>playwrightLib</c> ends in <see cref="PayloadLibrarySuffix"/>, where every BrowserAI
/// keeps its <c>playwright-core</c>: both are what every tagged version from v0.1.0 to
/// v2.0.0 wrote, read at those tags on 2026-12-21. Its browser has gone when its
/// <c>endpoint</c> is a named pipe that a listing of <c>\\.\pipe\</c>, taken after the
/// registry's own, does not hold: upstream starts the pipe's server before it writes
/// the descriptor, so a pipe a listed descriptor names and the later listing does not
/// was closed. The listing opens no pipe, so it attaches to no browser, which is what
/// connecting to each one to ask would do. Everything else stays: another program's
/// descriptor, a WebSocket endpoint, a file that is not a descriptor, and the
/// descriptor of a browser that is still up, which a later start removes once it has
/// gone.
/// </para>
/// <para>
/// <b>At the end of every stray sweep pass that had the gate</b>, so one background at a
/// time reads the directory, and a later start finds nothing to remove unless an older
/// version is still binding browsers on the machine. The listings and the deletes are
/// the file-system thread's. Nothing here throws: a file that could not be removed is a
/// record, and the next start tries it again.
/// </para>
/// </remarks>
/// <param name="directory">The registry directory: <see cref="DefaultDirectory"/> in the product, scratch in the suite.</param>
/// <param name="logger">
/// The <b>process</b> log and never a session's own, because the registry is
/// machine-wide, the same reason the stray sweep records there.
/// </param>
internal sealed class ServerRegistryResidue(string directory, ILogger logger)
{
    /// <summary>
    /// The title upstream gave a BrowserAI session's browser: the client name BrowserAI
    /// sends its child at <c>initialize</c>.
    /// </summary>
    /// <remarks>
    /// <b>A literal of its own and not a reference to the name the child is sent
    /// today</b>, because what it has to match is what older versions wrote, and a rename
    /// of today's name would not change one byte of their files. Upstream spells a second
    /// client of the same server <c>BrowserAI (2)</c>, which
    /// <see cref="IsBrowserAIs"/> also takes.
    /// </remarks>
    public const string ClientName = "BrowserAI";

    /// <summary>
    /// The end of the <c>playwrightLib</c> path of every BrowserAI payload: the
    /// <c>playwright-core</c> under <c>payload\mcp\node_modules</c> beside its executable.
    /// </summary>
    public static readonly string PayloadLibrarySuffix =
        Path.Combine(@"\payload", "mcp", "node_modules", "playwright-core");

    /// <summary>
    /// The directory <c>playwright-core</c> keeps its registry in on Windows:
    /// <c>ms-playwright\b</c> under the user's local application data.
    /// </summary>
    public static string DefaultDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "ms-playwright",
        "b");

    /// <summary>Where Windows lists the named pipes that exist.</summary>
    private const string PipeDirectory = @"\\.\pipe\";

    /// <summary>Removes every descriptor an older BrowserAI left for a browser that has gone.</summary>
    /// <returns>How many files the directory held, how many were removed, and how many could not be.</returns>
    public async Task<ServerRegistryResidueResult> RemoveAsync()
    {
        IReadOnlyList<string> files;

        try
        {
            files = await FileSystemThread.RunAsync(() => FilesIn(directory)).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ResidueLog.CouldNotList(logger, directory, failure);
            return default;
        }

        // Read before the pipes are listed, so that a pipe a descriptor names was
        // listening before the listing below was taken.
        var candidates = new List<(string File, string Pipe)>();

        foreach (var file in files)
        {
            if (await PipeOfAsync(file).ConfigureAwait(false) is { } pipe)
            {
                candidates.Add((file, pipe));
            }
        }

        var removed = 0;
        var failed = 0;

        if (candidates.Count is not 0)
        {
            HashSet<string> pipes;

            try
            {
                pipes = new HashSet<string>(
                    await FileSystemThread.RunAsync(() => FileSystemThread.Here.Files(PipeDirectory)).ConfigureAwait(false),
                    StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                ResidueLog.CouldNotList(logger, PipeDirectory, failure);
                return new ServerRegistryResidueResult(files.Count, 0, 0);
            }

            foreach (var (file, pipe) in candidates)
            {
                if (pipes.Contains(pipe))
                {
                    continue;
                }

                try
                {
                    await FileSystemThread.DeleteFileAsync(file).ConfigureAwait(false);
                    removed++;
                }
                catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    ResidueLog.CouldNotRemove(logger, file, failure);
                }
            }
        }

        ResidueLog.Removed(logger, removed, files.Count, directory);
        return new ServerRegistryResidueResult(files.Count, removed, failed);
    }

    /// <summary>The files directly in the registry directory, none when it does not exist.</summary>
    /// <param name="registry">The registry directory.</param>
    /// <returns>Their paths.</returns>
    private static IReadOnlyList<string> FilesIn(string registry)
    {
        try
        {
            return FileSystemThread.Here.Files(registry);
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    /// <summary>
    /// The pipe a BrowserAI descriptor names, or <see langword="null"/> for a file that is
    /// not one, or that is gone or unreadable.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <returns>The full pipe name, or <see langword="null"/>.</returns>
    private static async Task<string?> PipeOfAsync(string file)
    {
        string text;

        try
        {
            text = await File.ReadAllTextAsync(file).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return PipeOf(text);
    }

    /// <summary>
    /// The pipe a descriptor's text names, when the text is a BrowserAI descriptor whose
    /// endpoint is a named pipe; <see langword="null"/> for anything else.
    /// </summary>
    /// <param name="text">The file's text.</param>
    /// <returns>The full pipe name, or <see langword="null"/>.</returns>
    internal static string? PipeOf(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;

            if (root.ValueKind is not JsonValueKind.Object || !IsBrowserAIs(StringOf(root, "title"), StringOf(root, "playwrightLib")))
            {
                return null;
            }

            return StringOf(root, "endpoint") is { } endpoint && endpoint.StartsWith(PipeDirectory, StringComparison.OrdinalIgnoreCase)
                ? endpoint
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? StringOf(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;

    /// <summary>Whether a descriptor's title and library are a BrowserAI session's.</summary>
    /// <param name="title">The descriptor's <c>title</c>, or <see langword="null"/>.</param>
    /// <param name="library">The descriptor's <c>playwrightLib</c>, or <see langword="null"/>.</param>
    /// <returns>Whether both are what a BrowserAI wrote.</returns>
    internal static bool IsBrowserAIs(string? title, string? library)
    {
        if (title is null || library is null)
        {
            return false;
        }

        var named = string.Equals(title, ClientName, StringComparison.Ordinal)
            || title.StartsWith(ClientName + " (", StringComparison.Ordinal);

        return named
            && Path.TrimEndingDirectorySeparator(library.Replace('/', '\\')).EndsWith(PayloadLibrarySuffix, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>What one removal found and did.</summary>
/// <param name="Listed">How many files the registry directory held.</param>
/// <param name="Removed">How many of them were removed.</param>
/// <param name="Failed">How many were a BrowserAI descriptor of a browser that had gone and could not be removed.</param>
internal readonly record struct ServerRegistryResidueResult(int Listed, int Removed, int Failed);

/// <summary>Source-generated log messages for the removal of the registry's residue.</summary>
/// <remarks>
/// <b>Event ids start at 110</b>, a range of their own. 90 to 92 were the registry
/// reaper's until 2026-12-21 and stay unused, because the machine-wide file keeps what
/// older versions wrote under them, and 100 is the input watch's.
/// </remarks>
internal static partial class ResidueLog
{
    [LoggerMessage(
        EventId = 110,
        Level = LogLevel.Information,
        Message = "Removed {Removed} of the {Listed} file(s) in Playwright's server registry '{Directory}': each was a descriptor an older BrowserAI left for a browser that has gone.")]
    public static partial void Removed(ILogger logger, int removed, int listed, string directory);

    [LoggerMessage(
        EventId = 111,
        Level = LogLevel.Warning,
        Message = "Could not remove '{File}' from Playwright's server registry. The next start of the background tries again.")]
    public static partial void CouldNotRemove(ILogger logger, string file, Exception failure);

    [LoggerMessage(
        EventId = 112,
        Level = LogLevel.Warning,
        Message = "Could not list '{Directory}', so nothing was removed from Playwright's server registry at this start.")]
    public static partial void CouldNotList(ILogger logger, string directory, Exception failure);
}
