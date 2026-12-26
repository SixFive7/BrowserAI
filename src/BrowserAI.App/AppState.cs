// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Updates;

namespace BrowserAI.App;

/// <summary>
/// Everything the configuration app knows, read and never inferred.
/// </summary>
/// <remarks>
/// <para>
/// <b>One type, two consumers</b>: the dialog renders it and <c>--report</c>
/// serialises it. That is deliberate -- a support artifact that described a
/// different state from the window would be worse than no artifact -- and it is
/// what makes the window's content assertable without a window.
/// </para>
/// <para>
/// ⚠️ <b>Reading is all it does.</b> It reads, and the page and the report show what it
/// read. <i>Corrected 2026-12-21 (previously "A first run shows state; it does not ask,
/// and it does not act. Every edit in this application is behind one explicit click."),
/// the maintainer's 229 of 2026-12-15</i>: every start of the background, the first run's
/// included, makes each app's entry follow BrowserAI's settings without a click
/// (<see cref="SettingsFollower"/>), and the page's switches change those settings.
/// </para>
/// </remarks>
internal sealed record AppState
{
    /// <summary>The product version, as the binary reports it.</summary>
    public required string Version { get; init; }

    /// <summary>Where this install lives, or <see langword="null"/> when this is not one.</summary>
    public required string? InstallRoot { get; init; }

    /// <summary>Where the browsers, sessions and log live.</summary>
    public required string DataRoot { get; init; }

    /// <summary>
    /// The server this install would register, or <see langword="null"/> when it
    /// refused to compose one.
    /// </summary>
    public required string? ServerCommand { get; init; }

    /// <summary>Why there is no server command, when there is not.</summary>
    public required string? ServerRefusal { get; init; }

    /// <summary>
    /// Every app RegisterAI knows, in its order, each with its own state and its own
    /// actions; empty when <see cref="Unanswered"/> is set.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>A list since 2026-09-24, and there is deliberately no single
    /// <c>UserScope</c> or <c>ClientPath</c> any more.</b>
    /// Those read as <i>the</i> client's and silently meant one app's;
    /// keeping them beside the list would be two answers to the same question,
    /// one of which is only ever right by accident. <i>Corrected 2026-12-26 (previously in the
    /// order of BrowserAI's own list of two)</i>: which apps there are, and their order, is
    /// RegisterAI's answer, so the record on disk, the report and the page read the same way.
    /// </remarks>
    public required IReadOnlyList<ClientState> Clients { get; init; }

    /// <summary>
    /// Why RegisterAI gave no answer about any app, as whole sentences, or <see langword="null"/>
    /// when it did.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Without an answer there is no list to show</b>, and an empty one never means that no
    /// app is there: <see cref="StatusSentence"/> says this, and so does the page, once.
    /// <i>Corrected 2026-12-26 (previously on each app's own state).</i>
    /// </remarks>
    public string? Unanswered { get; init; }

    /// <summary>
    /// BrowserAI's settings, which every start follows: which apps it keeps set up, and whether
    /// they may use its tools without asking; or <see langword="null"/> where they were not read.
    /// Added 2026-12-21.
    /// </summary>
    public RegistrationSettingsReading? Settings { get; init; }

    /// <summary>
    /// What the last update check in THIS session concluded, or
    /// <see langword="null"/> when nothing has been checked.
    /// </summary>
    /// <remarks>
    /// <b>This session and not the log.</b> A dialog that reported a check some
    /// other process made an hour ago would be reporting somebody else's answer
    /// as its own; the button is there for a person who wants to know now.
    /// </remarks>
    public string? LastUpdateCheck { get; init; }

    /// <summary>
    /// One sentence per app, in order, or why there is none.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Joined and never reduced -- 2026-09-24.</b> Two apps are two
    /// states, and any single sentence about both would have to drop one of them:
    /// a person whose one app is fine and whose other app's entry
    /// belongs to another install must be told the second thing, not reassured
    /// about the first. Each app's own sentence is
    /// <see cref="ClientState.StatusSentence"/>, which already names the app it
    /// is about, so the join needs no labels of its own.
    /// </remarks>
    /// <returns>The sentences, in <see cref="Clients"/> order.</returns>
    public string StatusSentence() =>
        Unanswered ?? string.Join(" ", Clients.Select(client => client.StatusSentence()));

    /// <summary>One app's state, by key.</summary>
    /// <param name="key">The app's <see cref="AiApp.Key"/>.</param>
    /// <returns>That app's state.</returns>
    /// <exception cref="InvalidOperationException">No such app was read.</exception>
    public ClientState For(string key) =>
        Clients.Single(client => string.Equals(client.Client.Key, key, StringComparison.Ordinal));

    /// <summary>Reads the whole state.</summary>
    /// <param name="tool">RegisterAI, which reads every app's entry.</param>
    /// <param name="dataRoot">
    /// The data root of the process asking, which it was handed as <c>--data-root</c>
    /// or took as the default. <i>A parameter since 2026-10-08 (previously read here
    /// from <c>BROWSERAI_ROOT</c>), step 5 of the one-binary build.</i>
    /// </param>
    /// <returns>What is true right now.</returns>
    public static async Task<AppState> ReadAsync(IRegisterAi tool, string dataRoot)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);

        var installRoot = InstallLocation.RootAppDir;
        var resolution = await RegistrationTarget.ResolveAsync(Environment.ProcessPath).ConfigureAwait(false);
        var target = resolution.Target;
        var readings = await RegistrationReader.ReadAsync(
            tool,
            installRoot ?? target?.InstallRoot,
            target?.Command).ConfigureAwait(false);

        return new AppState
        {
            Version = BuildVersion.Current,
            InstallRoot = installRoot,
            DataRoot = dataRoot,
            ServerCommand = target?.Command,
            ServerRefusal = resolution.Resolved ? null : resolution.Refusal,
            Clients = [.. readings.Clients.Select(reading => ClientState.From(reading, resolution.Resolved))],
            Unanswered = readings.Unanswered,
            Settings = await RegistrationSettingsFile.In(dataRoot).ReadAsync().ConfigureAwait(false),
        };
    }
}
