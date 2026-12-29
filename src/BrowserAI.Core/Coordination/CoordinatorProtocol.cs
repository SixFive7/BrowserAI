// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Coordination;

/// <summary>
/// The arguments that make a person's start open a page, and how long such a start waits for the
/// background to hand out a tab.
/// </summary>
internal static class CoordinatorProtocol
{
    /// <summary>
    /// How long a folder link's start waits for its answer, and how long a person's start waits for a
    /// tab before it tells the person so.
    /// </summary>
    /// <remarks>
    /// Long enough for the background to start the page's web server before it answers. A person's
    /// start that runs out of it does not take the background for hung, because a busy machine looks
    /// the same from here.
    /// </remarks>
    public static TimeSpan HandOutBound { get; } = ProcessBounds.HandOutBound;

    /// <summary>Makes a start open the sessions page.</summary>
    public const string SessionsArgument = "--sessions";

    /// <summary>Makes a start open the update page.</summary>
    public const string UpdateArgument = "--update";

    /// <summary>Makes a start open the changelog page.</summary>
    public const string ChangelogArgument = "--changelog";
}
