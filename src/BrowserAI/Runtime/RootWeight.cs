// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Runtime;

/// <summary>What the browsers root weighs during one wait, and when that last changed: the one measure of whether an install gets on.</summary>
/// <remarks>
/// Any change counts, a smaller number too: upstream removes the archive once it is unpacked. Each wait
/// compares the time since the last change with a cap of its own, and decides itself what to do then.
/// </remarks>
internal sealed class RootWeight
{
    private readonly Func<long, Task<long>> _weigh;
    private readonly WatchedTime _watched;

    private RootWeight(Func<long, Task<long>> weigh, WatchedTime watched, long bytes)
    {
        _weigh = weigh;
        _watched = watched;
        Bytes = bytes;
        LastChange = watched.Read();
    }

    /// <summary>What the root weighed at the last look.</summary>
    public long Bytes { get; private set; }

    /// <summary>When that last changed, in the time counted so far. The first look counts as a change.</summary>
    public TimeSpan LastChange { get; private set; }

    /// <summary>Takes the first look.</summary>
    /// <param name="weigh">Weighs the root. It is given the last weight, and answers that one when the root cannot be read.</param>
    /// <param name="watched">The time that counts.</param>
    public static async Task<RootWeight> StartAsync(Func<long, Task<long>> weigh, WatchedTime watched) =>
        new(weigh, watched, await weigh(0).ConfigureAwait(false));

    /// <summary>Weighs the root again, and answers the time counted so far.</summary>
    public async Task<TimeSpan> LookAsync()
    {
        var bytes = await _weigh(Bytes).ConfigureAwait(false);
        var now = _watched.Read();

        if (bytes != Bytes)
        {
            Bytes = bytes;
            LastChange = now;
        }

        return now;
    }
}
