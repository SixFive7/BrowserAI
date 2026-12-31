// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Registration;

/// <summary>
/// One AI app as RegisterAI names it. It always comes out of an answer of RegisterAI's: BrowserAI
/// keeps no list of apps, so that a newer RegisterAI can add one without a change here.
/// </summary>
/// <param name="Key">
/// RegisterAI's <c>harness</c>: the key in the settings file and in the record, and what
/// <c>--harness</c> and <c>--except-harness</c> take.
/// </param>
/// <param name="DisplayName">RegisterAI's <c>harnessName</c>, the name a person reads.</param>
internal sealed record AiApp(string Key, string DisplayName);

/// <summary>One entry as RegisterAI reports it.</summary>
/// <param name="State">absent, ours, ours-stale, foreign, unreadable or unknown.</param>
/// <param name="Command">The command the entry names.</param>
/// <param name="ResolvesTo">The file that command resolves to.</param>
/// <param name="ToolApproval">
/// Whether the app runs the server's tools without asking: <c>approve</c>; <c>none</c> when its
/// settings say nothing; <c>ask</c> or <c>deny</c> when a rule of the person's says so; or another
/// word of the app's. <see langword="null"/> where there is no entry of ours and where the settings
/// could not be read.
/// </param>
/// <param name="Enabled">
/// Whether the app has the entry switched on, or <see langword="null"/> where there is none and
/// where the app does not say.
/// </param>
internal sealed record ToolEntry(string State, string? Command, string? ResolvesTo, string? ToolApproval = null, bool? Enabled = null);

/// <summary>A condition RegisterAI tells the caller about.</summary>
/// <param name="Code">The published code.</param>
/// <param name="Text">RegisterAI's sentence, for a person.</param>
internal sealed record ToolAdvice(string Code, string Text);

/// <summary>
/// The advice codes BrowserAI acts on, in RegisterAI's own words. Any other advice is shown to a
/// person as its text.
/// </summary>
internal static class AdviceCodes
{
    /// <summary>
    /// What is open in the app does not see the change yet. The page says this one in its own words.
    /// </summary>
    public const string RestartSession = "restart-session";

    /// <summary>
    /// The approval of the tools does not read as asked. The page stops saying so once a later reading
    /// agrees with the setting.
    /// </summary>
    public const string SettingsNotSet = "settings-not-set";

    /// <summary>
    /// A rule outside the person's own settings wins over the approval, so the page must not call it a
    /// rule of the person's.
    /// </summary>
    public const string ApprovalOverridden = "approval-overridden";

    /// <summary>
    /// The entry is switched off in the app, and the text says how to switch it on, so the page does
    /// not say it as well.
    /// </summary>
    public const string EntryDisabled = "entry-disabled";

    /// <summary>Every code above.</summary>
    public static IReadOnlyList<string> All { get; } = [RestartSession, SettingsNotSet, ApprovalOverridden, EntryDisabled];
}

/// <summary>What RegisterAI found and did for one app.</summary>
/// <param name="App">The app.</param>
/// <param name="ClientPath">The app's executable, or <see langword="null"/> when none was found.</param>
/// <param name="Config">The file the entry lives in.</param>
/// <param name="Before">The entry before anything ran. For status, the answer.</param>
/// <param name="Action">What was done, or <see langword="null"/> for status.</param>
/// <param name="After">The entry afterwards.</param>
/// <param name="Said">What the app printed while writing.</param>
/// <param name="Advice">Conditions to tell a person about.</param>
/// <param name="Manual">
/// The line that makes the same change by hand, or <see langword="null"/> for an app that has none.
/// </param>
/// <param name="Error">Why the result is not what was asked for, or <see langword="null"/>.</param>
/// <param name="MayPass">
/// Whether the same call can succeed a little later, where there is an <paramref name="Error"/>: a command of
/// the app was cut off by RegisterAI's limit or never started, or a change failed although no command of the app
/// did. An app that itself answered no gives the same answer again.
/// </param>
internal sealed record ToolResult(
    AiApp App,
    string? ClientPath,
    string? Config,
    ToolEntry Before,
    string? Action,
    ToolEntry After,
    string? Said,
    IReadOnlyList<ToolAdvice> Advice,
    string? Manual,
    string? Error,
    bool MayPass = false);

/// <summary>The document one run wrote, as far as BrowserAI reads it.</summary>
/// <param name="ExitCode">The exit code it states.</param>
/// <param name="Error">Why the whole run failed, or <see langword="null"/>.</param>
/// <param name="Results">One per app, in RegisterAI's order.</param>
/// <param name="Version">The RegisterAI version that wrote it, or <see langword="null"/>.</param>
internal sealed record ToolDocument(int ExitCode, string? Error, IReadOnlyList<ToolResult> Results, string? Version = null);
