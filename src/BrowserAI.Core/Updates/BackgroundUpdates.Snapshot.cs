// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Proxy;

namespace BrowserAI.Updates;

/// <summary>What the page and the toasts are told: what holds the update, and where updates come from.</summary>
internal sealed partial class BackgroundUpdates
{
    /// <inheritdoc />
    /// <remarks>
    /// The page and the toast draw this one, so it reads the conversations' names from the clients' own
    /// files. The core's passes and the toast's countdown read no file. Every connected relay is
    /// listed, holding or not, with what its client needs once the update ends it.
    /// </remarks>
    public async Task<UpdateHoldSnapshot> ReadAsync() => Snapshot(await _relays.ConnectedWithNamesAsync().ConfigureAwait(false));

    /// <inheritdoc />
    /// <remarks>From memory. The order of the reasons is <see cref="MayCheck"/>'s.</remarks>
    public UpdateWatch Watch()
    {
        var source = _source.Source;
        var (kind, location) = source switch
        {
            null => (UpdateSourceKind.None, (string?)null),
            { IsNamed: false } => (UpdateSourceKind.GitHubReleases, null),
            { IsFolder: true } => (UpdateSourceKind.Folder, source.Feed.BaseUrl),
            _ => (UpdateSourceKind.Url, source.Feed.BaseUrl),
        };
        var checks = !_install.IsInstalled ? UpdateChecks.NotInstalled
            : source is null ? UpdateChecks.SourceRefused
            : BuildVersion.HasPreReleaseSuffix(_install.Version) && !source.IsFolder ? UpdateChecks.PreReleaseUrl
            : UpdateChecks.Checking;

        DateTimeOffset? last;

        lock (_gate)
        {
            last = _lastCheck;
        }

        return new UpdateWatch(checks, kind, location, source is null ? _source.Refusal : null, checks is UpdateChecks.Checking ? last : null);
    }

    /// <inheritdoc />
    public UpdateHoldSnapshot ReadCountdown() => Snapshot(_relays.Conversations());

    /// <summary>What holds the update now, with the relays as they were read, named or not.</summary>
    private UpdateHoldSnapshot Snapshot(IReadOnlyList<RelayState> connected)
    {
        var now = _clock.GetUtcNow();
        Phase phase;
        string? version;
        DateTimeOffset? notBefore;
        UpdateObstacle? inTheWay;
        FailedUpdateTry? failed;

        lock (_gate)
        {
            phase = _phase;
            notBefore = phase is Phase.Installing ? null : WaitAfterTheLastTry(now);
            inTheWay = phase is Phase.Installing ? null : ObstacleAt(now);
            failed = LastFailure(now);
            version = _held?.Version;
        }

        if (version is null || phase is Phase.Idle)
        {
            return UpdateHoldSnapshot.Nothing(now) with { LastFailure = failed };
        }

        var hidden = new List<HoldingSession>();
        var visible = new List<HoldingSession>();
        var withNoBrowser = new List<HoldingSession>();

        foreach (var session in _sessions.Countdowns())
        {
            // With no browser up nothing closes once the countdown has run out, and the session holds nothing
            // from then on (Holding.Of), so it is not listed.
            if (session.BrowserIsOpen || session.ClosesAt is not { } closes || closes > now)
            {
                (!session.BrowserIsOpen ? withNoBrowser : session.Visible ? visible : hidden).Add(new HoldingSession(session.Directory, session.Purpose, session.ClosesAt));
            }
        }

        var relays = new List<HoldingRelay>();

        foreach (var relay in connected)
        {
            relays.Add(new HoldingRelay(ClientOf(relay), relay.ProjectFolder, relay.IdleAt, relay.CallInFlight, relay.Reconnect is RelayReconnect.Unknown ? ReconnectOf(relay.ClientName) : relay.Reconnect, relay.Conversation, relay.Label, relay.Window)
            {
                Id = relay.Id,
                ClientName = relay.ClientName,
                ClientVersion = relay.ClientVersion,
            });
        }

        return new UpdateHoldSnapshot(
            now,
            phase is Phase.Installing ? UpdateHoldState.Installing : UpdateHoldState.Held,
            version,
            hidden,
            visible,
            relays)
        {
            SessionsWithNoBrowser = withNoBrowser,
            ACallRuns = _sessions.RunningCalls > 0,
            NotBefore = notBefore,
            InTheWay = inTheWay,
            LastFailure = failed,
        };
    }

    /// <summary>What the page shows for a relay's client, in the wording every page uses.</summary>
    internal static string ClientOf(RelayState relay) => ClientNames.Of(relay.ClientName, relay.ClientVersion);

    /// <summary>What a client needs once an update has ended its relay, as far as its name tells.</summary>
    internal static RelayReconnect ReconnectOf(string? clientName) =>
        KnownClients.Matches(clientName, KnownClients.Codex) ? RelayReconnect.NewConversation : RelayReconnect.Unknown;
}
