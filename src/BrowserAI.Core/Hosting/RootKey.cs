// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;

namespace BrowserAI.Hosting;

/// <summary>
/// A root's key: the 32 hex characters at the end of every name that belongs to one root, such as
/// the logon task's and the background's pipe's.
/// </summary>
/// <remarks>
/// All of them take it from here, because two derivations could name different roots while each
/// reported success. It is taken from the session lock's mutex name, which already gives one answer
/// for every spelling, case and alias of a path.
/// </remarks>
internal static class RootKey
{
    /// <summary>The upper-case hex key of one root, an install root or a data root.</summary>
    public static string For(string root) =>
        SessionPath.For(root).MutexName[LockScopes.PerDirectoryPrefix.Length..];

    /// <summary>
    /// Whether two spellings name one root. <see langword="false"/> when no key can be made of one of
    /// them.
    /// </summary>
    public static bool Same(string first, string second)
    {
        try
        {
            return string.Equals(For(first), For(second), StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
