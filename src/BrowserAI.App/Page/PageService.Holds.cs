// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Updates;

namespace BrowserAI.App.Page;

/// <summary>What holds a downloaded update, as the page shows it.</summary>
internal sealed partial class PageService
{
    /// <summary>
    /// What holds the update, with every conversation named, as it was last read; <see langword="null"/>
    /// where the read failed or before the first.
    /// </summary>
    private UpdateHoldSnapshot? _holds;

    /// <summary>How many reads of what holds the update have begun, and which of them <see cref="_holds"/> is from.</summary>
    private long _holdsReads;

    private long _holdsKept;

    /// <summary>A read of the holds' names that took longer than the page waits, and has not ended yet.</summary>
    private Task? _lateHolds;

    /// <summary>
    /// The relays as the last read of their names gave them, however late that was. Where every such read takes
    /// longer than the page waits, this is where its names come from.
    /// </summary>
    private IReadOnlyList<HoldingRelay> _namedRelays = [];

    /// <summary>What holds a downloaded update, and the person's install-now: the background's update core.</summary>
    internal required IUpdateHolds Holds { get; init; }

    /// <summary>
    /// Reads what holds the update and keeps it, unless a read that began later is kept already. The order
    /// in which they end will not do: the watch compares with what it saw last itself, so an older read
    /// that ended late would stay on the page until the next change.
    /// </summary>
    private async Task RefreshHoldsAsync()
    {
        long began;

        lock (_gate)
        {
            began = ++_holdsReads;
        }

        var read = await ReadHoldsAsync().ConfigureAwait(false);

        lock (_gate)
        {
            if (began > _holdsKept)
            {
                _holdsKept = began;
                _holds = read;
            }
        }
    }

    private UpdateHoldSnapshot? LastHolds()
    {
        lock (_gate)
        {
            return _holds;
        }
    }

    /// <summary>Reads what holds the update, or <see langword="null"/> where the read failed.</summary>
    /// <remarks>
    /// The conversations are named only while an update waits, because a name is read from the app's own
    /// records, and without an update the page shows no holder. The names are waited for no longer than
    /// <see cref="ProcessBounds.PageReadPatience"/>; until they are in, the page uses the names of the read before,
    /// or BrowserAI's own words, and no second read starts beside a late one.
    /// </remarks>
    private async Task<UpdateHoldSnapshot?> ReadHoldsAsync()
    {
        try
        {
            var unnamed = Holds.ReadCountdown();

            if (unnamed.State is UpdateHoldState.None)
            {
                return unnamed;
            }

            if (Volatile.Read(ref _lateHolds) is { IsCompleted: false })
            {
                return WithTheLastNames(unnamed);
            }

            var named = readNamesAsync();

            if (await InPatienceAsync(named).ConfigureAwait(false))
            {
                return await named.ConfigureAwait(false);
            }

            Volatile.Write(ref _lateHolds, named);
            return WithTheLastNames(unnamed);
        }
#pragma warning disable CA1031 // A read that failed is a page that says so, never a background that stops.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageServiceLog.HoldsUnread(_logger, failure);
            return null;
        }

        async Task<UpdateHoldSnapshot> readNamesAsync()
        {
            var read = await Holds.ReadAsync().ConfigureAwait(false);

            Volatile.Write(ref _namedRelays, read.Relays);
            return read;
        }
    }

    /// <summary>
    /// What holds the update now, with what the last read of the names said of each relay that is still connected.
    /// </summary>
    private UpdateHoldSnapshot WithTheLastNames(UpdateHoldSnapshot unnamed)
    {
        var last = Volatile.Read(ref _namedRelays);

        return unnamed with
        {
            Relays =
            [
                .. unnamed.Relays.Select(relay => last.FirstOrDefault(named => named.Id is not null && string.Equals(named.Id, relay.Id, StringComparison.Ordinal)) is { } named
                    ? relay with { Conversation = named.Conversation, Label = named.Label, Window = named.Window }
                    : relay),
            ],
        };
    }

    /// <summary>Where the updates come from and when BrowserAI last checked, or nothing reported where the read failed.</summary>
    private UpdateWatch ReadWatch()
    {
        try
        {
            return Holds.Watch();
        }
#pragma warning disable CA1031 // A read that failed is a page that says nothing of it, never a background that stops.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageServiceLog.WatchUnread(_logger, failure);
            return UpdateWatch.Unreported;
        }
    }
}
