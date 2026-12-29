// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>How far following an entry goes. Opening a store leaves a <c>-shm</c> and a <c>-wal</c> file in the session's directory, so only callers that need the record do it.</summary>
internal enum SessionIndexDepth
{
    /// <summary>Open each session's store and carry its record.</summary>
    Record,

    /// <summary>Look at the lock and the files and open no store. The entries a sweep may remove are the same.</summary>
    Guard,

    /// <summary>Ask only whether the record file is there, for the page's list of session folders.</summary>
    Presence,
}
