// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>
/// A session's record cannot be read, whether the store, the lock file or the format is at fault. Nothing
/// was changed, and the message names the recovery.
/// </summary>
internal sealed class SessionRecordException : Exception
{
    /// <inheritdoc />
    public SessionRecordException()
    {
    }

    /// <inheritdoc />
    public SessionRecordException(string message)
        : base(message)
    {
    }

    /// <inheritdoc />
    public SessionRecordException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
