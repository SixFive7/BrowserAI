// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Relay;

/// <summary>Why a relay stopped.</summary>
internal enum RelayEnding
{
    /// <summary>The client closed its end of the input, or its output could no longer be written.</summary>
    ClientWentAway,

    /// <summary>The token handed to the engine fired: the client's process ended.</summary>
    Cancelled,

    /// <summary>The background committed an update and told this relay to end, so that the installer can replace the file.</summary>
    ForAnUpdate,
}

/// <summary>How a relay ended.</summary>
/// <param name="Reason">Why it stopped.</param>
/// <param name="UpdateVersion">The version being installed, when the reason is <see cref="RelayEnding.ForAnUpdate"/> and the background named one.</param>
internal sealed record RelayEnd(RelayEnding Reason, string? UpdateVersion)
{
    /// <summary>Why the relay stopped, as a clause for its log line.</summary>
    public string InWords() => Reason switch
    {
        RelayEnding.ClientWentAway => "its client went away, closing its input or no longer reading its output",
        RelayEnding.Cancelled => "its client's process ended",
        RelayEnding.ForAnUpdate => UpdateVersion is { Length: > 0 } version
            ? $"the background ended it to install update {version}"
            : "the background ended it to install an update",
        _ => "for a reason this build does not name",
    };
}
