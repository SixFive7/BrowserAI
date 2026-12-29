// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Interop;

/// <summary>
/// One pass over the machine's process list, and the candidates it found. It owns their handles.
/// </summary>
internal sealed class StrayScan(
    IReadOnlyList<HeldProcess> candidates,
    int enumerated,
    int opened,
    ImageSpellings spellings) : IDisposable
{
    /// <summary>Every process that runs one of BrowserAI's executables, each opened with the right to end it.</summary>
    /// <remarks>
    /// A candidate is not yet a stray. The sweep ends it only when it can itself take the lock on the
    /// <c>browserai.lock</c> of the session directory the process belongs to.
    /// </remarks>
    public IReadOnlyList<HeldProcess> Candidates { get; } = candidates;

    /// <summary>How many pids the machine reported.</summary>
    public int Enumerated { get; } = enumerated;

    /// <summary>How many of them could be opened. The rest are protected or belong to SYSTEM.</summary>
    public int Opened { get; } = opened;

    /// <summary>How many executables this pass counted as BrowserAI's.</summary>
    public int ImagesWatched => spellings.Watched;

    /// <summary>
    /// How many of them Windows spells differently. No fault: it says that the path runs through a
    /// link.
    /// </summary>
    public int ImagesAliased => spellings.Aliased;

    /// <summary>
    /// Every executable whose spelling could not be established, one sentence each. A pass that lists
    /// any may have missed a process, so its empty result does not mean that none runs.
    /// </summary>
    public IReadOnlyList<string> ImagesUnresolved => spellings.Unresolved;

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var candidate in Candidates)
        {
            candidate.Dispose();
        }
    }
}
