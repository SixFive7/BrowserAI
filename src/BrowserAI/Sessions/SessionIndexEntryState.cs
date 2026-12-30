// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>What following one entry found.</summary>
internal enum SessionIndexEntryState
{
    /// <summary>The directory holds a <c>browserai.data</c>. Only a walk at <see cref="SessionIndexDepth.Record"/> has read it.</summary>
    Session,

    /// <summary>The directory holds a record that cannot be used, or Windows does not let this process look at the directory. Kept, because nothing else leads anyone to it.</summary>
    LockUnreadable,

    /// <summary>The directory exists and has no <c>browserai.data</c>, so it is not ours. It can be a personal browser profile.</summary>
    NotASession,

    /// <summary>The directory has no <c>browserai.data</c> yet, and another BrowserAI is taking it right now. Kept.</summary>
    RecordInFlight,

    /// <summary>The directory is gone, on a volume that is present.</summary>
    DirectoryMissing,

    /// <summary>The volume is not mounted, so whether the session still exists is unknown. Kept.</summary>
    VolumeMissing,

    /// <summary>The entry does not name a path that can be followed at all.</summary>
    Unusable,

    /// <summary>The entry file could not be read. Kept, because unreadable now is not wrong.</summary>
    EntryUnreadable,
}
