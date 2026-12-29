// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Updates;

/// <summary>
/// Where updates come from and on which channel. It refuses every combination that would answer 404
/// for good, because a client that cannot reach its feed cannot be given a repaired version either:
/// every install would need a manual reinstall.
/// </summary>
/// <remarks>
/// <para>
/// Velopack asks for <c>{BaseUrl}/releases.{channel}.json</c>. So the channel may not be the last
/// part of the URL. It may not be empty, because Velopack takes an empty one as it is and asks for
/// <c>releases..json</c>. And it has to be lower-case, because <c>vpk pack</c> writes it lower-case
/// and the client does not.
/// </para>
/// <para>
/// A 404 does not say which it is: an empty channel answers the same. So
/// <see cref="BackgroundUpdates"/> writes a warning at every failed check, the only sign that the
/// updates of an install have stopped. More in <c>internals/kb/packaging/velopack.md</c>.
/// </para>
/// </remarks>
internal sealed class UpdateFeed
{
    private UpdateFeed(string baseUrl, string channel)
    {
        BaseUrl = baseUrl;
        Channel = channel;
    }

    /// <summary>
    /// The one channel BrowserAI publishes on. Named although Velopack falls back to it on Windows: an
    /// install that came from another channel's installer would otherwise go on checking that one.
    /// </summary>
    public const string DefaultChannel = "win";

    /// <summary>The feed's base URL, with no channel anywhere in it.</summary>
    public string BaseUrl { get; }

    /// <summary>The channel, which reaches Velopack through <c>UpdateOptions.ExplicitChannel</c> and nothing else.</summary>
    public string Channel { get; }

    /// <summary>The manifest URL Velopack will compose. For the log, where a wrong address has to be visible.</summary>
    public string ManifestUrl => $"{BaseUrl}/releases.{Channel}.json";

    /// <summary>Builds a feed, or refuses to.</summary>
    /// <param name="baseUrl">The feed root. A trailing slash is trimmed.</param>
    /// <param name="channel">The channel, lower-case and non-empty.</param>
    /// <returns>The feed.</returns>
    /// <exception cref="ArgumentException">The URL or the channel is one that 404s.</exception>
    public static UpdateFeed Create(string baseUrl, string channel = DefaultChannel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);

        // Empty is not unset: Velopack would ask for `releases..json`.
        if (string.IsNullOrWhiteSpace(channel))
        {
            throw new ArgumentException(
                "The update channel is empty. Velopack treats an empty ExplicitChannel as a channel, not as 'unset', and composes 'releases..json', which 404s and is reported to the user as 'no update available'. Pass a channel, or take the default.",
                nameof(channel));
        }

        // The rule wants upper-case. Here lower-case is the only form that resolves on a case-sensitive
        // server, because `vpk pack` writes the file name that way.
#pragma warning disable CA1308
        var lowered = channel.ToLowerInvariant();
#pragma warning restore CA1308

        if (!string.Equals(channel, lowered, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The update channel '{channel}' is not lower-case. 'vpk pack' lower-cases the channel it writes into the manifest name while the client does not, so this resolves on a case-insensitive filesystem and 404s on a case-sensitive object store. Use '{lowered}'."),
                nameof(channel));
        }

        var trimmed = baseUrl.TrimEnd('/');
        var lastSegment = trimmed[(trimmed.LastIndexOf('/', StringComparison.Ordinal) + 1)..];

        if (string.Equals(lastSegment, channel, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The update feed URL '{baseUrl}' ends in the channel name '{channel}'. Velopack composes the request as '{{BaseUrl}}/releases.{{channel}}.json', so this would fetch '{trimmed}/releases.{channel}.json' under a directory that is itself the channel, which 404s and surfaces as 'no update available'. Put the channel in UpdateOptions.ExplicitChannel and nowhere else."),
                nameof(baseUrl));
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var parsed))
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"The update feed URL '{baseUrl}' is not an absolute URI."),
                nameof(baseUrl));
        }

        // A folder is read without composing a URL, so it works where the real feed could answer 404.
        if (!parsed.IsFile && parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"The update feed URL '{baseUrl}' is neither a local directory nor an http(s) URL."),
                nameof(baseUrl));
        }

        return new UpdateFeed(trimmed, channel);
    }

    /// <summary>Whether this feed is a local directory. One proves nothing about the feed's URL, because none is composed.</summary>
    public bool IsLocalDirectory => !BaseUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase);
}
