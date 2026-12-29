// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>What a pass concluded for one app.</summary>
internal enum RegistrationStatus
{
    /// <summary>The entry was written.</summary>
    Registered,

    /// <summary>An entry was already there and was left as it is.</summary>
    AlreadyRegistered,

    /// <summary>
    /// An entry of ours was kept, and its settings, such as the approval of the tools, were written.
    /// </summary>
    Updated,

    /// <summary>The entry was removed.</summary>
    Unregistered,

    /// <summary>There was no entry to remove, which is no failure.</summary>
    NothingToUnregister,

    /// <summary>The app is not on this PC, which is no failure.</summary>
    ClientNotFound,

    /// <summary>The entry is another program's or could not be read, so nothing was changed.</summary>
    Refused,

    /// <summary>The app was there, and the change was not made.</summary>
    Failed,
}

/// <summary>What a pass did for one app, as the record on disk keeps it.</summary>
/// <param name="Status">The conclusion.</param>
/// <param name="Detail">
/// BrowserAI's whole account for the log and the record, with what RegisterAI and the app said.
/// </param>
/// <param name="ClientPath">The app's executable, when one was found.</param>
/// <param name="Command">The command the entry names, or would have named.</param>
/// <param name="ToolApproval">
/// What the entry says about the approval of the tools afterwards, as
/// <see cref="ToolEntry.ToolApproval"/>.
/// </param>
/// <param name="Advice">What RegisterAI advised.</param>
/// <param name="Error">
/// Why the app is not as asked, in RegisterAI's words. It can stand beside a change that was made,
/// when the approval was not. An app that was not found has none.
/// </param>
/// <param name="Manual">
/// RegisterAI's line that makes a failed change by hand, or <see langword="null"/> when there is
/// none that does only what was asked.
/// </param>
internal sealed record RegistrationReport(
    RegistrationStatus Status,
    string Detail,
    string? ClientPath,
    string? Command,
    string? ToolApproval = null,
    IReadOnlyList<ToolAdvice>? Advice = null,
    string? Error = null,
    string? Manual = null)
{
    /// <summary>Whether the app is as asked. An app that is not on this PC is.</summary>
    public bool IsWhatWasAskedFor => Status is not (RegistrationStatus.Failed or RegistrationStatus.Refused) && Error is null;

    /// <summary>
    /// The advice for a person to read as it is: without what <see cref="Error"/> says already, and
    /// without the advice about when a change is seen, which the page says in its own words.
    /// </summary>
    public IEnumerable<ToolAdvice> AdviceToShow =>
        AdviceBesideTheError.Where(static item => item.Code is not AdviceCodes.RestartSession && item.Text.Length > 0);

    /// <summary>
    /// The advice that <see cref="Error"/> does not hold already: a setting that failed is in both, in
    /// the same words.
    /// </summary>
    public IEnumerable<ToolAdvice> AdviceBesideTheError =>
        (Advice ?? []).Where(item => item.Text.Length is 0 || Error?.Contains(item.Text, StringComparison.Ordinal) is not true);

    /// <summary>
    /// Whether the app sees the change only in a conversation started after it, as RegisterAI says.
    /// </summary>
    public bool NeedsANewConversation => Advice?.Any(static item => item.Code is AdviceCodes.RestartSession) is true;
}
