// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>Where a path came from, which decides what may be spent on it.</summary>
internal enum PathOrigin
{
    /// <summary>
    /// A caller named it in a tool argument. It becomes a directory and a lock, so it gets the full
    /// check.
    /// </summary>
    Named,

    /// <summary>
    /// BrowserAI stored it, or somebody else published it. It gets the free checks only.
    /// </summary>
    Read,
}
