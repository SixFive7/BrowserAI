// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Interop;

namespace BrowserAI.Sessions;

/// <summary>
/// The one path function: it resolves every alias it can without talking to the network, and
/// refuses everything else.
/// </summary>
/// <remarks>
/// <para>
/// Refused are the network, the device namespace, and names that Windows would silently rewrite.
/// </para>
/// <para>
/// The order of the steps matters. Everything that can refuse comes before the one call that opens
/// something, because a file-system call on a share that has stopped answering takes 22 seconds,
/// through a mapped drive letter too, and callers hold <see cref="LockScopes.PerDirectoryGate"/>
/// meanwhile.
/// </para>
/// <para>
/// It is a door and not a guard: a <c>subst</c>, a junction or a drive that changes while a session
/// is open is not seen. Case is no alias: two spellings that differ only in case are one session.
/// </para>
/// </remarks>
internal static class CanonicalPath
{
    /// <summary>
    /// How many levels up the final-name check looks for a directory that exists. Past this the
    /// path is served unverified.
    /// </summary>
    public const int AncestorWalkLimit = 64;

    /// <summary>
    /// How many <c>subst</c> hops one path may stand behind. A bound, because
    /// <c>DefineDosDevice</c> can build a cycle.
    /// </summary>
    public const int SubstitutionChainLimit = 8;

    /// <summary>
    /// The reserved DOS device names. The stem of a segment is what counts: <c>NUL.png</c> opens
    /// the device as <c>NUL</c> does.
    /// </summary>
    private static readonly string[] ReservedDeviceNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    /// <summary>
    /// The canonical spelling of a path, or the sentence that says why there is none. It never
    /// throws.
    /// </summary>
    /// <param name="value">The path, in any spelling.</param>
    /// <param name="origin">Whether a caller named it or BrowserAI stored it.</param>
    /// <param name="argument">
    /// The tool argument the path arrived in, for the refusal's words.
    /// </param>
    public static PathVerdict Of(string? value, PathOrigin origin, string argument)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return new PathVerdict { Refusal = SessionErrors.DirectoryNotAbsolute(argument, value ?? string.Empty) };
        }

        return origin is PathOrigin.Read ? Stored(value, argument) : Named(value, argument);
    }

    /// <summary>
    /// The case-folded prefix, ending in a separator, that decides whether a session lies beneath a
    /// root.
    /// </summary>
    /// <remarks>
    /// The one place that makes it. A volume root already ends in a separator, and a second one
    /// would give a prefix that nothing lies under.
    /// </remarks>
    public static string PrefixOf(string canonical)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(canonical);

        var folded = canonical.ToUpperInvariant();

        return folded.EndsWith(Path.DirectorySeparatorChar, StringComparison.Ordinal) ? folded : folded + Path.DirectorySeparatorChar;
    }

    /// <summary>A path a caller named: resolve it, or refuse it.</summary>
    private static PathVerdict Named(string value, string argument)
    {
        var spelling = value;

        for (var hop = 0; ; hop++)
        {
            // 1. Characters only. Every UNC and device spelling begins with two separators, and
            // nothing else does.
            if (VolumeIdentity.IsUncOrDeviceSpelling(spelling))
            {
                if (Prefixed(spelling) is not { } afterPrefix)
                {
                    return Refuse(SessionErrors.DirectoryOnANetworkPath(argument, value, "it is a UNC path"));
                }

                // \\?\UNC\host\share is refused here as a network path. Stripping the prefix would
                // only hand back something that earns the same refusal on the next turn.
                if (afterPrefix.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
                {
                    return Refuse(SessionErrors.DirectoryOnANetworkPath(
                        argument,
                        value,
                        $"it is the extended spelling of the UNC path '\\\\{afterPrefix[4..]}'"));
                }

                if (spelling[2] is '.')
                {
                    return Refuse(SessionErrors.DirectorySpelledInTheDeviceNamespace(argument, value, afterPrefix));
                }

                spelling = afterPrefix;
            }

            // 2. Rooted at a drive letter. A relative path, `C:foo` and `\foo` would otherwise be
            // resolved against a current directory that the caller never chose.
            if (!IsDriveRooted(spelling))
            {
                return Refuse(SessionErrors.DirectoryNotAbsolute(argument, value));
            }

            // 3. Before GetFullPath, which does not reject these names but rewrites them.
            if (UnkeepableName(spelling) is { } unkeepable)
            {
                return Refuse(SessionErrors.DirectoryUnusable(argument, value, unkeepable));
            }

            string full;

            // 4. This also expands an 8.3 spelling, which is the one case in which it touches the
            // file system.
            try
            {
                full = Trim(Path.GetFullPath(spelling));
            }
            catch (Exception failure) when (failure is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return Refuse(SessionErrors.DirectoryUnusable(argument, value, failure.Message));
            }

            // 5. Asks the object manager only, so an unreachable share cannot be reached from here.
            var volume = VolumeIdentity.Of(full);

            if (volume.Kind is VolumeKind.Network)
            {
                return Refuse(SessionErrors.DirectoryOnANetworkPath(
                    argument,
                    value,
                    $"drive '{full[..2]}' is a mapped network drive"));
            }

            if (volume is { Kind: VolumeKind.Substituted, SubstitutedFor: { } target })
            {
                if (hop >= SubstitutionChainLimit)
                {
                    return Refuse(SessionErrors.DirectoryUnusable(
                        argument,
                        value,
                        $"drive '{full[..2]}' stands in for a drive that stands in for another, more than {SubstitutionChainLimit.ToString(CultureInfo.InvariantCulture)} deep, so there is no directory at the end of it."));
                }

                // The whole sequence runs again on the target, because a `subst` can stand on a
                // mapped network drive.
                spelling = Path.Join(target, full.AsSpan(2));
                continue;
            }

            return FinalName(full, value, argument);
        }
    }

    /// <summary>The last step: what the file system itself calls this path.</summary>
    private static PathVerdict FinalName(string full, string value, string argument)
    {
        // It walks up only past names that do not exist yet. A part that does not exist cannot be a
        // junction, so the deepest existing ancestor settles the whole path.
        var (final, candidate) = VolumeIdentity.DeepestExistingFinalName(full, AncestorWalkLimit);

        if (final is null)
        {
            // Served unverified. A refusal would hit ordinary directories whose parent this process
            // may not open.
            return new PathVerdict
            {
                Canonical = full,
                Unestablished = $"the filesystem would not say what it calls '{candidate}', so '{value}' is being taken as spelled",
            };
        }

        var resolved = final.StartsWith(VolumeIdentity.ExtendedLengthPrefix, StringComparison.Ordinal)
            ? final[VolumeIdentity.ExtendedLengthPrefix.Length..]
            : final;

        // The letter leads to a share after all, whatever the object manager said. The file system
        // is the better authority.
        if (resolved.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
        {
            return Refuse(SessionErrors.DirectoryOnANetworkPath(
                argument,
                value,
                $"drive '{full[..2]}' resolves to the network path '\\\\{resolved[4..]}'"));
        }

        // The part that does not exist yet goes back on.
        return new PathVerdict { Canonical = Trim(VolumeIdentity.Rejoined(resolved, full, candidate)) };
    }

    /// <summary>A path that BrowserAI stored or somebody else published: checks only.</summary>
    /// <remarks>
    /// No step touches the file system or the object manager, so none may rewrite the path with
    /// <c>Path.GetFullPath</c>. A stored path that fails a check was not written by this build.
    /// Only a trailing separator is trimmed, because models append one to a path they were given. A
    /// <c>~</c> is allowed: a directory may carry one in its real name.
    /// </remarks>
    private static PathVerdict Stored(string value, string argument)
    {
        var trimmed = Trim(value);

        if (VolumeIdentity.IsUncOrDeviceSpelling(trimmed))
        {
            return NotRecorded(value, "it is a UNC or device spelling, and BrowserAI records neither");
        }

        if (!IsDriveRooted(trimmed))
        {
            return NotRecorded(value, "it is not a rooted local drive-letter path");
        }

        if (trimmed.Contains('/', StringComparison.Ordinal))
        {
            return NotRecorded(value, "it is spelled with forward slashes");
        }

        foreach (var segment in Segments(trimmed))
        {
            if (segment is "." or "..")
            {
                return NotRecorded(value, $"it carries a '{segment}' segment, which BrowserAI collapses before it records anything");
            }
        }

        return UnkeepableName(trimmed) is { } unkeepable
            ? NotRecorded(value, unkeepable)
            : new PathVerdict { Canonical = trimmed };
    }

    /// <summary>
    /// Why Windows would not keep one of the names as given, as a clause, or <c>null</c>.
    /// </summary>
    /// <remarks>
    /// <c>Path.GetFullPath</c> turns <c>C:\work\sess.</c> into <c>C:\work\sess</c> and
    /// <c>C:\work\NUL</c> into the device <c>\\.\NUL</c>. Every quoted segment is escaped, because
    /// the clause reaches a model.
    /// </remarks>
    private static string? UnkeepableName(string spelling)
    {
        foreach (var segment in Segments(spelling))
        {
            // `.` and `..` are navigation and not names.
            if (segment is "." or "..")
            {
                continue;
            }

            var shown = RecordText.Escape(segment);

            if (segment[^1] is '.' or ' ')
            {
                return $"'{shown}' ends with a {(segment[^1] is ' ' ? "space" : "dot")}, which Windows silently strips -- "
                    + $"so the directory would be '{RecordText.Escape(segment.TrimEnd(' ', '.'))}', not the name you asked for.";
            }

            if (segment.IndexOf(':', StringComparison.Ordinal) is var stream and >= 0)
            {
                return $"'{shown}' names an alternate data stream, not a directory: everything after the ':' is a stream inside '{RecordText.Escape(segment[..stream])}'.";
            }

            var stem = segment.IndexOf('.', StringComparison.Ordinal) is var dot and > 0 ? segment[..dot] : segment;

            if (Array.Exists(ReservedDeviceNames, name => string.Equals(name, stem, StringComparison.OrdinalIgnoreCase)))
            {
                return $"'{shown}' is the reserved device name '{stem.ToUpperInvariant()}', which opens a device, not a directory whatever follows it.";
            }

            foreach (var character in segment)
            {
                if (character < ' ')
                {
                    return $"'{shown}' contains the control character U+{((int)character).ToString("X4", CultureInfo.InvariantCulture)}, which cannot appear in a Windows file name.";
                }

                if (character is '<' or '>' or '"' or '|' or '?' or '*')
                {
                    return $"'{shown}' contains '{character}', which cannot appear in a Windows file name.";
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The clause a stored path is refused with. No caller reads it as an answer: it becomes an
    /// index entry's problem, or a stray sweep's reason to spare a process.
    /// </summary>
    private static PathVerdict NotRecorded(string value, string why) =>
        new() { Refusal = $"'{value}' is not the spelling BrowserAI records: {why}" };

    /// <summary>Every named segment of a drive-rooted path, without separators.</summary>
    private static string[] Segments(string spelling) =>
        spelling.Length <= 2
            ? []
            : spelling[2..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);

    private static bool IsDriveRooted(string spelling) =>
        spelling is { Length: >= 3 }
        && char.IsAsciiLetter(spelling[0])
        && spelling[1] is ':'
        && spelling[2] is '\\' or '/';

    /// <summary>
    /// What follows a <c>\\?\</c> or <c>\\.\</c> prefix, or <c>null</c> when there is none.
    /// </summary>
    private static string? Prefixed(string spelling) =>
        spelling.Length > 4 && spelling[1] is '\\' && spelling[2] is '?' or '.' && spelling[3] is '\\'
            ? spelling[4..]
            : null;

    /// <summary>
    /// Trailing separators off, except the one of a volume root: <c>C:</c> without it means the
    /// current directory on C.
    /// </summary>
    private static string Trim(string full)
    {
        var trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return trimmed.Length is 2 && trimmed[1] is ':' ? trimmed + Path.DirectorySeparatorChar : trimmed;
    }

    private static PathVerdict Refuse(string refusal) => new() { Refusal = refusal };
}

/// <summary>Where a path came from, which decides what may be spent on it.</summary>
internal enum PathOrigin
{
    /// <summary>
    /// A caller named it in a tool argument. It becomes a directory and a lock, so it gets the full
    /// check.
    /// </summary>
    Named,

    /// <summary>
    /// BrowserAI stored it, or somebody else published it. It gets the free checks only.
    /// </summary>
    Read,
}

/// <summary>
/// What <see cref="CanonicalPath.Of"/> made of a path: refused, canonical, or canonical with a
/// reason why it could not be verified.
/// </summary>
internal sealed record PathVerdict
{
    /// <summary>The file system's own spelling. Set unless <see cref="Refusal"/> is.</summary>
    public string? Canonical { get; init; }

    /// <summary>Why the path was refused, or <c>null</c>.</summary>
    /// <remarks>
    /// A whole <see cref="SessionErrors"/> sentence for a path a caller named, and only a clause
    /// for a stored one.
    /// </remarks>
    public string? Refusal { get; init; }

    /// <summary>
    /// Why the spelling could not be verified, or <c>null</c>. Set only beside a
    /// <see cref="Canonical"/>.
    /// </summary>
    public string? Unestablished { get; init; }
}
