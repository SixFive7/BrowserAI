// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Interop;

/// <summary>One path BrowserAI composed, and what Windows calls it.</summary>
/// <param name="Composed">The path as <c>Path.Combine</c> made it.</param>
/// <param name="Reported">
/// The same object in the spelling Windows reports, or <see langword="null"/> when that could not
/// be established.
/// </param>
/// <param name="Why">Why it could not be established, when it could not.</param>
internal sealed record PathSpelling(string Composed, string? Reported, string? Why)
{
    /// <summary>Whether Windows spells this path differently.</summary>
    public bool IsAliased =>
        Reported is not null && !string.Equals(Composed, Reported, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Every spelling of a set of BrowserAI's own paths that Windows could report, and why where one
/// could not be established.
/// </summary>
/// <remarks>
/// <para>
/// BrowserAI composes its paths without resolving a link, and Windows reports a process's image
/// with every link resolved. With a junction, a <c>subst</c> drive or an 8.3 name above the root
/// the two differ for every process, and an exact comparison never matches.
/// </para>
/// <para>
/// Only paths BrowserAI composed are resolved here, never one a foreign process reported: such a
/// path could lie on a share that takes 22 s to answer.
/// </para>
/// <para>
/// For an executable only its folder is resolved, and the file name goes back on. Opening a file
/// that is running is refused in a way that ends the walk of
/// <see cref="VolumeIdentity.DeepestExistingFinalName"/> without an answer. So an executable that is
/// itself a link is not matched.
/// </para>
/// </remarks>
internal sealed class ImageSpellings
{
    /// <summary>
    /// How many levels the walk climbs to find a directory that exists. Each level costs one directory
    /// open.
    /// </summary>
    public const int AncestorWalkLimit = 64;

    private ImageSpellings(IReadOnlyList<PathSpelling> each)
    {
        Each = each;
        Matched = new HashSet<string>(
            each.SelectMany(spelling => spelling.Reported is null
                ? (IEnumerable<string>)[spelling.Composed]
                : [spelling.Composed, spelling.Reported]),
            StringComparer.OrdinalIgnoreCase);

        Unresolved = [.. each
            .Where(spelling => spelling.Why is not null)
            .Select(spelling => $"'{spelling.Composed}' could not be matched against what Windows reports, because {spelling.Why} Anything running out of it is invisible to this pass.")];
    }

    /// <summary>One entry per path asked about, in the order they were given.</summary>
    public IReadOnlyList<PathSpelling> Each { get; }

    /// <summary>
    /// Every spelling a match may be made against: each composed path, and Windows' own name for it
    /// where that differs.
    /// </summary>
    public IReadOnlySet<string> Matched { get; }

    /// <summary>How many paths were asked about.</summary>
    public int Watched => Each.Count;

    /// <summary>How many of them Windows spells differently.</summary>
    public int Aliased => Each.Count(spelling => spelling.IsAliased);

    /// <summary>Every path whose spelling could not be established, one sentence each.</summary>
    public IReadOnlyList<string> Unresolved { get; }

    /// <summary>Resolves a set of executable paths, each through its folder.</summary>
    public static ImageSpellings Of(IReadOnlyCollection<string> imagePaths)
    {
        ArgumentNullException.ThrowIfNull(imagePaths);

        return new ImageSpellings([.. imagePaths.Select(ResolveImage)]);
    }

    /// <summary>
    /// Resolves one directory. Its last part is resolved too, because the folder itself may be the
    /// junction.
    /// </summary>
    public static ImageSpellings OfDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var (spelling, why) = VolumeIdentity.DosSpellingOf(directory, AncestorWalkLimit);

        return new ImageSpellings([new PathSpelling(directory, spelling, why)]);
    }

    private static PathSpelling ResolveImage(string path)
    {
        if (Path.GetDirectoryName(path) is not { Length: > 0 } directory)
        {
            // No folder above it, so the path is asked about whole.
            var (whole, wholeWhy) = VolumeIdentity.DosSpellingOf(path, AncestorWalkLimit);
            return new PathSpelling(path, whole, wholeWhy);
        }

        var (spelling, why) = VolumeIdentity.DosSpellingOf(directory, AncestorWalkLimit);

        return spelling is null
            ? new PathSpelling(path, null, why)
            : new PathSpelling(path, Path.Combine(spelling, Path.GetFileName(path)), null);
    }
}
