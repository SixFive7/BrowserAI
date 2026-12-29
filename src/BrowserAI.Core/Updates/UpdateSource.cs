// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;

namespace BrowserAI.Updates;

/// <summary>
/// Where the background takes its updates from: the folder or the URL that the install's hooks wrote
/// into its arguments, or the production feed when they named none. The shipping install takes the
/// production feed whatever its arguments name (<see cref="StandardLocation.UpdateSourceFor"/>).
/// </summary>
/// <remarks>
/// <para>
/// Fixed at install time as an argument, because a process that the Task Scheduler starts never sees
/// the installer's environment.
/// </para>
/// <para>
/// Velopack 1.2.161 takes any string that is no http or https URL for a folder. So a relative path
/// is refused, because the task does not start in the folder the hook ran in, and so is a
/// <c>file:</c> URI, which Velopack would read as a folder with that whole name.
/// </para>
/// </remarks>
internal sealed class UpdateSource
{
    /// <summary>The argument that names the source, followed by the folder or the URL.</summary>
    public const string Argument = "--update-source";

    private UpdateSource(UpdateFeed feed, bool isNamed)
    {
        Feed = feed;
        IsNamed = isNamed;
    }

    /// <summary>The production feed: what an install takes when no argument names a source.</summary>
    public static UpdateSource Production { get; } = new(UpdateFeed.Create(UpdateConfiguration.ProductionBaseUrl!), isNamed: false);

    /// <summary>The feed Velopack is pointed at.</summary>
    public UpdateFeed Feed { get; }

    /// <summary>Whether the source is a folder. A pre-release build checks a folder and never a URL.</summary>
    public bool IsFolder => Feed.IsLocalDirectory;

    /// <summary>Whether an argument named the source; <see langword="false"/> for the production feed.</summary>
    public bool IsNamed { get; }

    /// <summary>
    /// Reads the source out of the background's arguments. A refused argument never falls back to the
    /// production feed: an install that named a folder and spelled it wrong would then update from
    /// GitHub.
    /// </summary>
    /// <param name="packId">
    /// The pack id the install came from, or <see langword="null"/> for a build that is not installed.
    /// </param>
    /// <param name="arguments">The background's arguments.</param>
    public static UpdateSourceReading Read(string? packId, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        if (StandardLocation.IsShipping(packId))
        {
            return new UpdateSourceReading(Production, null);
        }

        var at = -1;

        for (var index = 0; index < arguments.Count; index++)
        {
            if (!string.Equals(arguments[index], Argument, StringComparison.Ordinal))
            {
                continue;
            }

            if (at >= 0)
            {
                return Refused($"{Argument} is given twice, so which source the install meant cannot be told.");
            }

            at = index;
        }

        if (at < 0)
        {
            return new UpdateSourceReading(Production, null);
        }

        if (at + 1 >= arguments.Count || arguments[at + 1].StartsWith("--", StringComparison.Ordinal))
        {
            return Refused($"{Argument} has no folder or URL after it.");
        }

        return FromValue(arguments[at + 1]);
    }

    private static UpdateSourceReading FromValue(string value)
    {
        var isUrl = Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

        var isFolder = !isUrl
            && !value.Contains("://", StringComparison.Ordinal)
            && Path.IsPathFullyQualified(value);

        if (!isUrl && !isFolder)
        {
            return Refused($"'{value}' is neither an absolute http or https URL nor a fully qualified folder path.");
        }

        try
        {
            var location = isUrl ? value : Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));

            return new UpdateSourceReading(new UpdateSource(UpdateFeed.Create(location), isNamed: true), null);
        }
        catch (ArgumentException refused)
        {
            return Refused(refused.Message);
        }
    }

    private static UpdateSourceReading Refused(string why) => new(null, why);
}

/// <summary>What the background's arguments say about its update source.</summary>
/// <param name="Source">The source, or <see langword="null"/> when the argument was refused.</param>
/// <param name="Refusal">Why the argument was refused, or <see langword="null"/>.</param>
internal sealed record UpdateSourceReading(UpdateSource? Source, string? Refusal);
