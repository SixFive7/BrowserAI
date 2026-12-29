// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>A call that is held back: what makes a later call the same one. The words that say why a call is made are no part of it, and neither is the purpose of an <c>init</c>.</summary>
/// <param name="Tool">The tool, <c>browserai_init</c> or <c>browserai_resume</c>.</param>
/// <param name="Session">The session's key.</param>
/// <param name="Browser">The browser an <c>init</c> asks for; a resume cannot choose one.</param>
/// <param name="Asked">The settings the call asks for.</param>
/// <param name="ActsOn">
/// What the caller was told of the thing it acts on: what an <c>init</c>'s folder holds and which sessions lie
/// in it or around it, or the settings a resume would change and where the session comes from. When that has
/// changed meanwhile, it is another call.
/// </param>
internal sealed record HeldBackCall(string Tool, string Session, string? Browser, SessionRunSettings Asked, string ActsOn)
{
    /// <summary>A resume that changes settings; no differences for a session whose last run is not known.</summary>
    /// <param name="session">The session's key.</param>
    /// <param name="asked">The settings the call asks for.</param>
    /// <param name="differences">What they change.</param>
    /// <param name="madeAt">Where its record says it was made, for a session this install does not know; <see langword="null"/> for any other.</param>
    /// <returns>The call.</returns>
    public static HeldBackCall OfAResume(string session, SessionRunSettings asked, IReadOnlyList<SettingDifference> differences, string? madeAt = null) =>
        new(
            SessionToolSurface.Resume,
            session,
            Browser: null,
            asked,
            string.Join('\n', differences.Select(static difference => $"{difference.Name} {difference.LastRun}").Prepend(madeAt ?? string.Empty)));

    /// <summary>An <c>init</c> in a folder that holds something, beside another session, or with a longer idle time than the default.</summary>
    /// <remarks>Sessions in the folder stand for its contents: the browser of one that is open writes files all the time, and a count of them would make every repeat another call.</remarks>
    public static HeldBackCall OfAnInit(string session, string browser, SessionRunSettings asked, FolderContents holds, NestedSessions others)
    {
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(others);

        var contents = others.Inside.Count > 0 ? string.Join('\n', others.Inside) : holds.IsEmpty ? string.Empty : holds.Describe();

        return new(SessionToolSurface.Init, session, browser, asked, others.Around is { } around ? $"{contents}\n{around}" : contents);
    }
}
