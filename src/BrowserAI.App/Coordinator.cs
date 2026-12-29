// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Coordination;

namespace BrowserAI.App;

/// <summary>
/// The arguments a person's start opens one page with. A click on a toast becomes these
/// arguments, and the start goes on as if the person had made it.
/// </summary>
internal static class StartModes
{
    /// <summary>The arguments for one page; a name other than <c>update</c>, <c>changelog</c> or <c>sessions</c> is the status page.</summary>
    public static string[] ArgumentsFor(string page) => page switch
    {
        "update" => [CoordinatorProtocol.UpdateArgument],
        "changelog" => [CoordinatorProtocol.ChangelogArgument],
        "sessions" => [CoordinatorProtocol.SessionsArgument],
        _ => [],
    };
}
