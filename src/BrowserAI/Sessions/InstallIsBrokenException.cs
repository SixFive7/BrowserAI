// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>A session's browser server lists other tools than this binary was built with, so the install is broken. The message is the refusal the caller gets.</summary>
internal sealed class InstallIsBrokenException : Exception
{
    /// <summary>The first difference, as <see cref="UpstreamToolList.FirstDifference"/> words it, or <see langword="null"/> when none was named.</summary>
    public string? Difference { get; init; }

    /// <summary>Creates one carrying the refusal.</summary>
    public InstallIsBrokenException(string message)
        : base(message)
    {
    }

    /// <summary>Creates one with a generic message.</summary>
    public InstallIsBrokenException()
        : base("A session's browser server lists tools that differ from the list this BrowserAI was built with.")
    {
    }

    /// <summary>Creates one carrying the refusal and its cause.</summary>
    public InstallIsBrokenException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
