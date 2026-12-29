// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Page;

/// <summary>What holds a downloaded update, as the page shows it, and where the updates come from.</summary>
/// <param name="source">The background's update core.</param>
/// <param name="patience">How long a page waits for the conversations' names.</param>
/// <param name="logger">The page's log.</param>
internal sealed class ShownHolds(IUpdateHolds source, PagePatience patience, ILogger logger)
{
    private readonly Lock _gate = new();

    /// <summary>How many reads of what holds the update have begun, and which of them <see cref="Last"/> is from.</summary>
    private long _reads;

    private long _kept;

    /// <summary>A read of the holds' names that took longer than the page waits, and has not ended yet.</summary>
    private Task? _late;

    /// <summary>
    /// The relays as the last read of their names gave them, however late that was. Where every such read takes
    /// longer than the page waits, this is where its names come from.
    /// </summary>
    private IReadOnlyList<HoldingRelay> _namedRelays = [];

    /// <summary>Which read <see cref="_namedRelays"/> is from. It is not <see cref="_kept"/>, because a read can be kept without its names.</summary>
    private long _namedBy;

    /// <summary>
    /// What holds the update, with every conversation named, as it was last read; <see langword="null"/>
    /// where the read failed or before the first.
    /// </summary>
    public UpdateHoldSnapshot? Last
    {
        get
        {
            lock (_gate)
            {
                return field;
            }
        }

        private set;
    }

    /// <summary>
    /// Reads what holds the update and keeps it, unless a read that began later is kept already. The order
    /// in which they end will not do: the watch compares with what it saw last itself, so an older read
    /// that ended late would stay on the page until the next change.
    /// </summary>
    public async Task RefreshAsync()
    {
        long began;

        lock (_gate)
        {
            began = ++_reads;
        }

        var read = await ReadAsync(began).ConfigureAwait(false);

        lock (_gate)
        {
            if (began > _kept)
            {
                _kept = began;
                Last = read;
            }
        }
    }

    /// <summary>Where the updates come from and when BrowserAI last checked, or nothing reported where the read failed.</summary>
    public UpdateWatch Watch()
    {
        try
        {
            return source.Watch();
        }
#pragma warning disable CA1031 // A read that failed is a page that says nothing of it, never a background that stops.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageServiceLog.WatchUnread(logger, failure);
            return UpdateWatch.Unreported;
        }
    }

    /// <summary>Reads what holds the update, or <see langword="null"/> where the read failed.</summary>
    /// <remarks>
    /// The conversations are named only while an update waits, because a name is read from the app's own
    /// records, and without an update the page shows no holder. The names are waited for no longer than
    /// <see cref="ProcessBounds.PageReadPatience"/>; until they are in, the page uses the names of the read before,
    /// or BrowserAI's own words, and no second read starts beside a late one.
    /// </remarks>
    /// <param name="began">Which read this is, in the order they began.</param>
    private async Task<UpdateHoldSnapshot?> ReadAsync(long began)
    {
        try
        {
            var unnamed = source.ReadCountdown();

            if (unnamed.State is UpdateHoldState.None)
            {
                return unnamed;
            }

            if (Volatile.Read(ref _late) is { IsCompleted: false })
            {
                return WithTheLastNames(unnamed);
            }

            var named = readNamesAsync();

            if (await patience.EndsInTimeAsync(named).ConfigureAwait(false))
            {
                return await named.ConfigureAwait(false);
            }

            Volatile.Write(ref _late, named);
            return WithTheLastNames(unnamed);
        }
#pragma warning disable CA1031 // A read that failed is a page that says so, never a background that stops.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            PageServiceLog.HoldsUnread(logger, failure);
            return null;
        }

        async Task<UpdateHoldSnapshot> readNamesAsync()
        {
            var read = await source.ReadAsync().ConfigureAwait(false);

            lock (_gate)
            {
                // Two reads can run at once, and the one that began first can end last, with a name from before.
                if (began > _namedBy)
                {
                    _namedBy = began;
                    _namedRelays = read.Relays;
                }
            }

            return read;
        }
    }

    /// <summary>
    /// What holds the update now, with what the last read of the names said of each relay that is still connected.
    /// </summary>
    private UpdateHoldSnapshot WithTheLastNames(UpdateHoldSnapshot unnamed)
    {
        IReadOnlyList<HoldingRelay> last;

        lock (_gate)
        {
            last = _namedRelays;
        }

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
}
