// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Security.Cryptography;
using System.Text;

namespace BrowserAI.App.Page;

/// <summary>
/// The name the page has for a session, its folder or a trace. The page sends back such names and never a path, so
/// an action can only name something that BrowserAI read itself.
/// </summary>
internal static class OpaqueId
{
    /// <summary>An opaque, stable name for a path; the same for every spelling of its case.</summary>
    public static string Of(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..16];
}
