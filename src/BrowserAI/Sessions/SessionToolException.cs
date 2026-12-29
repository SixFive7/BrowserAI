// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>
/// One of BrowserAI's own tools refusing what it was asked, with what to do about it in its
/// message.
/// </summary>
internal sealed class SessionToolException : Exception
{
    /// <summary>Creates the exception with no message.</summary>
    public SessionToolException()
    {
    }

    /// <summary>Creates the exception with what is wrong and how to recover.</summary>
    public SessionToolException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Creates the exception with what is wrong, how to recover, and what went wrong underneath.
    /// </summary>
    public SessionToolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
