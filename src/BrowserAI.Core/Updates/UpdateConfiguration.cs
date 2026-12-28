// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr


namespace BrowserAI.Updates;

/// <summary>
/// Where this build looks for updates, and the one environment variable that
/// moves it.
/// </summary>
/// <remarks>
/// <para>
/// <b><see cref="ProductionBaseUrl"/> is the public GitHub repository's newest release.</b>
/// An address that answers 404 would have every build check it and report *"no update
/// available"*, which is
/// [precisely the failure that bricked a shipped fleet](../../../internals/kb/packaging/velopack.md#1-the-channel-must-not-go-in-the-feed-url),
/// so the suite asks the real address on every run,
/// <c>UpdateTests.TheProductionFeedUrlResolvesOverHttpAndReturnsAManifest</c>: a local HTTP
/// server would compose the paths the same way and prove nothing about it. <i>Corrected
/// 2026-12-28 (previously that the address was deliberately unset, that nothing had been
/// published and that this one assertion of the release gate was deferred, as it was until
/// 2026-08-17).</i>
/// </para>
/// </remarks>
internal static class UpdateConfiguration
{
    /// <summary>
    /// The production feed's base URL: the repository's release feed root, without the
    /// channel, which <see cref="UpdateFeed.Create"/> refuses in it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Set 2026-08-17, on the maintainer's instruction to cut v1.0.0.</b> It
    /// is GitHub's <c>releases/latest/download/</c> alias and not a
    /// tag-specific path, and that choice is the whole point: the alias
    /// redirects to the newest <b>non-prerelease</b> release, so it never needs
    /// rewriting per version and a build can never be pointed at the feed of the
    /// version it already is.
    /// </para>
    /// <para>
    /// <b>The channel is NOT in this URL, and must never be.</b> It is the worst
    /// of the Velopack hazards
    /// ([kb](../../../internals/kb/packaging/velopack.md#1-the-channel-must-not-go-in-the-feed-url))
    /// because it is
    /// unrecoverable in the field: a client that cannot reach its feed cannot be
    /// given a repaired version either. The channel goes in
    /// <c>UpdateOptions.ExplicitChannel</c>, which is asserted by a test that
    /// fails if the line is removed.
    /// </para>
    /// </remarks>
    public const string? ProductionBaseUrl = "https://github.com/SixFive7/BrowserAI/releases/latest/download/";

    /// <summary>
    /// Points this build at a different feed: an absolute directory or an
    /// http(s) URL.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It exists for the update lane, which cannot be tested any other way.</b>
    /// Proving that a package applies, and that the browsers beside
    /// <c>current\</c> survive it, needs a real install pointed
    /// at a real feed -- and until the production one exists, the only feed there
    /// is is a directory on this machine.
    /// </para>
    /// <para>
    /// <b>Never silent.</b> A BrowserAI updating itself from somewhere nobody
    /// expected is exactly the shape of failure this project exists to
    /// eliminate, so an override is logged at Warning, with the composed
    /// manifest URL and not the base.
    /// </para>
    /// </remarks>
    public const string FeedVariable = "BROWSERAI_UPDATE_FEED";

    // Resolve WENT 2026-10-08 with step 5 of the one-binary build. It read
    // BROWSERAI_UPDATE_FEED in a running BrowserAI, and nothing called it once
    // UpdateService was deleted: the background takes its source as
    // --update-source (UpdateSource), which the hooks write from the installer's
    // environment, and UpdateConfigurationLog went with it, ids 1 to 3 and all.
}
