// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Runtime;

/// <summary>The exact executables BrowserAI provisions, named after the payload's own <c>browsers.json</c>.</summary>
/// <remarks>
/// <see cref="Sessions.StraySweep"/> takes a process for one of BrowserAI's browsers only because its full image path is one of these.
/// Never write a revision here: it would match one browser and none of those before and after it, and the sweep would find nothing
/// and report success.
/// </remarks>
internal static class ProvisionedBrowsers
{
    /// <summary>The Chromium family, as upstream names it.</summary>
    public const string Chromium = "chromium";

    /// <summary>The Firefox family, as upstream names it.</summary>
    public const string Firefox = "firefox";

    /// <summary>The two families BrowserAI provisions, which are what a session can be opened with.</summary>
    public static IReadOnlyList<string> Families { get; } = [Chromium, Firefox];

    /// <summary>The reinstall target for the components both families share.</summary>
    /// <remarks>
    /// It is no family, and <c>browserai_init</c> must not offer it. It is needed because a family's reinstall deletes only that family's
    /// own directory, and Playwright takes a component with a completion marker for good without looking at it, so a damaged
    /// <c>ffmpeg</c> could not be repaired otherwise.
    /// </remarks>
    public const string Shared = "shared";

    /// <summary>The manifest entries <see cref="Shared"/> covers, in the order they are deleted and reported.</summary>
    public static IReadOnlyList<string> SharedComponents { get; } = [Recorder, LibraryCheck];

    /// <summary>The shared component that records a session's video, as upstream names it.</summary>
    public const string Recorder = "ffmpeg";

    /// <summary>The shared component that lists the libraries a program needs, as upstream names it.</summary>
    public const string LibraryCheck = "winldd";

    /// <summary>The shared component a family cannot be started without, or <see langword="null"/> for none.</summary>
    /// <remarks>
    /// Before a Firefox starts, the <c>playwright-core</c> of <c>@playwright/mcp</c> 0.0.88 checks its libraries with <c>winldd</c> and
    /// throws when that program is not there, unless the check was made less than thirty days ago. Chromium gets no such check.
    /// </remarks>
    public static string? NeededToStart(string family) =>
        string.Equals(family, Firefox, StringComparison.OrdinalIgnoreCase) ? LibraryCheck : null;

    /// <summary>The upstream tool that starts recording a video.</summary>
    public const string RecordingTool = "browser_start_video";

    /// <summary>The shared component one call needs beside a browser that can be started, or <see langword="null"/> for none.</summary>
    /// <remarks>
    /// In <c>@playwright/mcp</c> 0.0.88 the file name's extension picks a video's format, and without a name it is <c>.mp4</c> in Chromium
    /// and <c>.webm</c> in every other browser. Chromium writes an <c>.mp4</c> itself; every other video needs <c>ffmpeg</c>.
    /// </remarks>
    /// <param name="family">The session's browser.</param>
    /// <param name="tool">The tool that was called.</param>
    /// <param name="filename">Its <c>filename</c>, or <see langword="null"/>.</param>
    public static string? NeededBy(string family, string tool, string? filename) =>
        string.Equals(tool, RecordingTool, StringComparison.Ordinal)
        && (!string.Equals(family, Chromium, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(filename) && !filename.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)))
            ? Recorder
            : null;

    /// <summary>The one name handed to <c>install-browser</c> to rebuild every entry in <see cref="SharedComponents"/>.</summary>
    /// <remarks>
    /// One is enough: <c>install-browser ffmpeg</c> also downloads <c>winldd</c>, and skips whichever of the two is complete. Check
    /// both markers afterwards all the same.
    /// </remarks>
    public const string SharedInstallTarget = "ffmpeg";

    /// <summary>Everything <c>browserai_reinstall_browser</c> accepts: the two families, then the shared components.</summary>
    /// <remarks>
    /// Keep it apart from <see cref="Families"/>, which <c>browserai_init</c> reads, or a caller could
    /// ask for a session with a codec for a browser.
    /// </remarks>
    public static IReadOnlyList<string> ReinstallTargets { get; } = [.. Families, Shared];

    /// <summary>Whether a reinstall target names the shared components and not a family.</summary>
    public static bool IsShared(string? target) =>
        string.Equals(target, Shared, StringComparison.OrdinalIgnoreCase);

    /// <summary>Where a family's executable sits inside its revision directory, or <see langword="null"/> for a family this build does not provision.</summary>
    /// <remarks>Playwright's downloader decides this per family, and no manifest carries it.</remarks>
    public static string? ExecutableWithin(string family) => family switch
    {
        Chromium => Path.Combine("chrome-win64", "chrome.exe"),
        Firefox => Path.Combine("firefox", "firefox.exe"),
        _ => null,
    };

    /// <summary>Every family's executables, as <see cref="ExecutablesForAsync"/> gives them.</summary>
    /// <param name="browsersDirectory">The provisioned browsers root, absolute.</param>
    /// <param name="manifest">The resolved payload's manifest.</param>
    /// <returns>The absolute executable paths.</returns>
    public static async Task<IReadOnlyList<string>> ExecutablesAsync(string browsersDirectory, BrowsersManifest manifest)
    {
        var executables = new List<string>();

        foreach (var family in Families)
        {
            executables.AddRange(await ExecutablesForAsync(family, browsersDirectory, manifest).ConfigureAwait(false));
        }

        return executables;
    }

    /// <summary>
    /// One family's executables, absolute: this build's, and that of every other revision in the browsers root. None for a family this build
    /// does not provision.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The other revisions, because an update brings another browser: a stray that the version before it left behind runs from the revision
    /// that version used, and keeps its folder from being removed.
    /// </para>
    /// <para>
    /// This build's also when it is not installed: without it the sweep would be blind just while a browser is being replaced.
    /// </para>
    /// <para>
    /// Apart per family, because the sweep finds out differently which profile a browser is on: Chromium by a window's title, Firefox by its
    /// profile lock.
    /// </para>
    /// </remarks>
    public static async Task<IReadOnlyList<string>> ExecutablesForAsync(string family, string browsersDirectory, BrowsersManifest manifest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        ArgumentException.ThrowIfNullOrWhiteSpace(browsersDirectory);
        ArgumentNullException.ThrowIfNull(manifest);

        if (ExecutableWithin(family) is not { } within)
        {
            return [];
        }

        var entry = manifest.For(family);
        var present = await FileSystemThread.RunAsync(() => RevisionsIn(browsersDirectory, entry.DirectoryPrefix)).ConfigureAwait(false);

        return
        [
            .. present
                .Prepend(entry.DirectoryName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => Path.Combine(browsersDirectory, name, within)),
        ];
    }

    /// <summary>The names of the folders that hold a revision of one browser: its prefix and then a number.</summary>
    private static List<string> RevisionsIn(string browsersDirectory, string prefix)
    {
        try
        {
            return
            [
                .. FileSystemThread.Here.Directories(browsersDirectory)
                    .Select(Path.GetFileName)
                    .OfType<string>()
                    .Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out _)),
            ];
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Before the first download there is no such folder.
            return [];
        }
    }
}
