// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Sessions;

/// <summary>One bucket of a session's contents.</summary>
/// <param name="Name">The bucket, as it is printed.</param>
/// <param name="Chosen">
/// Whether a call or a page chose the folder's name. A session can have hundreds of those.
/// </param>
internal sealed record ArtifactKind(string Name, bool Chosen)
{
    public int Files { get; private set; }

    public long Bytes { get; private set; }

    public void Add(long bytes)
    {
        Files++;
        Bytes += bytes;
    }

    /// <summary>The bucket on one line: name, count and size.</summary>
    public override string ToString() =>
        $"{Name}: {Files.ToString(CultureInfo.InvariantCulture)} file(s), {Sizes.Describe(Bytes)}";
}
