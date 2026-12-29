// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Runtime;

/// <summary>
/// Removes the browser descriptors that older BrowserAI versions left in Playwright's server
/// registry, once their browsers have gone.
/// </summary>
/// <remarks>
/// <para>
/// Up to <c>@playwright/mcp</c> 0.0.85, every browser with a persistent profile got a JSON file in
/// <c>%LOCALAPPDATA%\ms-playwright\b</c> that nothing deleted. 0.0.88 writes one only when its
/// configuration asks for it, and BrowserAI's does not.
/// </para>
/// <para>
/// A file goes only when its title and library say that a BrowserAI wrote it, and its endpoint is a
/// named pipe that no longer exists. The pipes are listed and never opened, because opening one
/// would attach to somebody's browser.
/// </para>
/// </remarks>
internal sealed class ServerRegistryResidue(string directory, ILogger logger)
{
    /// <summary>The title that BrowserAI versions gave their browsers in the registry.</summary>
    /// <remarks>
    /// A literal of its own: it has to match what older versions wrote, also when BrowserAI's
    /// client name changes.
    /// </remarks>
    public const string ClientName = "BrowserAI";

    /// <summary>How the <c>playwrightLib</c> path of every BrowserAI payload ends.</summary>
    public static readonly string PayloadLibrarySuffix =
        Path.Combine(@"\payload", "mcp", "node_modules", "playwright-core");

    /// <summary>Where <c>playwright-core</c> keeps its registry on Windows.</summary>
    public static string DefaultDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "ms-playwright",
        "b");

    /// <summary>Where Windows lists the named pipes that exist.</summary>
    private const string PipeDirectory = @"\\.\pipe\";

    /// <summary>
    /// Removes every descriptor an older BrowserAI left for a browser that has gone. It never
    /// throws; the next start tries again what failed here.
    /// </summary>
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

        // The files are read before the pipes are listed. Playwright starts the pipe before it
        // writes the descriptor, so a pipe missing from the later listing has closed.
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
    /// The pipe a BrowserAI descriptor names, or <c>null</c> for any other file and for one that
    /// cannot be read.
    /// </summary>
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
    /// The pipe a descriptor's text names, or <c>null</c> when it is not BrowserAI's or its
    /// endpoint is no named pipe.
    /// </summary>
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

    /// <summary>
    /// Whether a title and a library path are a BrowserAI's. Playwright names a second client of
    /// the same server <c>BrowserAI (2)</c>.
    /// </summary>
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
/// <param name="Failed">How many should have gone and could not be removed.</param>
internal readonly record struct ServerRegistryResidueResult(int Listed, int Removed, int Failed);

/// <summary>Log messages for the removal of the registry's residue.</summary>
/// <remarks>
/// Event ids start at 110. 90 to 92 stay unused, because older versions wrote other events under
/// them into the same machine-wide log.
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
