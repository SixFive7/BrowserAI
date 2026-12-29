// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr


namespace BrowserAI.Updates;

/// <summary>
/// Where this build looks for updates, and the one environment variable that moves it. A wrong
/// address looks like <i>no update available</i>, so <c>UpdateTests</c> asks the real one on every
/// run.
/// </summary>
internal static class UpdateConfiguration
{
    /// <summary>
    /// The production feed's base URL. GitHub's <c>releases/latest/download/</c> redirects to the
    /// newest release that is no pre-release, so it never changes with a version. The channel must
    /// never be in it (<see cref="UpdateFeed"/>).
    /// </summary>
    public const string? ProductionBaseUrl = "https://github.com/SixFive7/BrowserAI/releases/latest/download/";

    /// <summary>
    /// The installer's variable that points an install at another feed, an absolute directory or an
    /// http(s) URL. The hooks read it and write it into the task as <c>--update-source</c>
    /// (<see cref="UpdateSource"/>); a running BrowserAI does not read it.
    /// </summary>
    public const string FeedVariable = "BROWSERAI_UPDATE_FEED";

}
