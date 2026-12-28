// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.Hosting;
using BrowserAI.Runtime;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The real paths the product resolves at runtime, and the browser revision it
/// expects to find under them.
/// </summary>
/// <remarks>
/// <para>
/// Resolved through the product's own <see cref="LocalAppDataPaths"/> and
/// not rebuilt from <c>%LOCALAPPDATA%</c> here, so the shape of the root and
/// every directory name beneath it come from the product and never from a
/// literal spelled in the suite.
/// </para>
/// <para>
/// ⚠️ <b>Corrected 2026-08-24 (previously "so a test asserting <i>the browser
/// is ours</i> is asserting against the directory the product would actually
/// have used").</b> That was false whenever <see cref="AppRootOverride"/> is
/// set, which is a case this suite creates on purpose:
/// <c>Program.Main</c> reads <see cref="AppRootOverride"/> and takes it over
/// the computed default (since step 5, 2026-10-08, it reads
/// <see cref="DataRootArgument"/> instead, and the case is the same), and
/// <see cref="PublishedSlice.InheritedEnvironment"/> copies the whole
/// environment -- that variable included -- into the published child. This type
/// constructs <see cref="LocalAppDataPaths"/> with <b>no</b> root argument, so
/// it always answers the per-user default under
/// <c>%LOCALAPPDATA%</c>. The two disagree exactly when the override is set,
/// and the members below are the default and not "what the product used".
/// </para>
/// <para>
/// ⚠️ <b>That correction narrowed on 2026-09-15, and what it narrowed to is
/// this: the override is now the ONLY way these can disagree.</b> Until
/// that date the product also took its root from
/// <c>VelopackLocator.Current.RootAppDir</c> when it was an installed process,
/// so this type answered the default while an installed BrowserAI answered
/// wherever <c>Setup.exe --installto</c> had put it -- a second way to disagree
/// that no test could see, because a test host is never an install. The data
/// root is a constant now (<see cref="IAppPaths"/>), the locator feeds it
/// nothing, and <c>new LocalAppDataPaths()</c> with no argument <i>is</i> what
/// an installed BrowserAI resolves. One disagreement is left, it is the one
/// below, and it is deliberate.
/// </para>
/// <para>
/// <b>Making it honour the override was considered and deliberately not
/// taken.</b> The override exists to hand a real BrowserAI an <i>empty</i>
/// browsers root without deleting the developer's own, and the assertions that
/// read these members are about the real provisioned tree that empty root is
/// standing in for. Reading the variable here would re-point them at the rig
/// the override was set up to create, which is the opposite of what they ask.
/// The comment is what changed; the resolution is not.
/// </para>
/// </remarks>
internal static class BrowserAiPaths
{
    private static readonly LocalAppDataPaths Paths = new();

    /// <summary>The browsers root, absolute.</summary>
    public static string BrowsersDirectory => Paths.BrowsersDirectory;

    /// <summary>
    /// The variable that moves an <b>installer's</b> data root, named from the
    /// product and not typed here.
    /// </summary>
    /// <remarks>
    /// <i>Narrowed 2026-10-08 by step 5 of the one-binary build (previously "The
    /// variable that moves a published binary's data root ... The only way to give a
    /// real BrowserAI an empty browsers root")</i>: no running BrowserAI reads it.
    /// The install hook reads it from the installer's environment and writes
    /// <c>--data-root</c> into the task and the registrations, so the real-installer
    /// arms still set it, in the installer's environment and nowhere else. A published
    /// binary is given its data root with <see cref="DataRootArgument"/>.
    /// </remarks>
    public static string AppRootOverride => Program.AppRootVariable;

    /// <summary>
    /// The argument that gives a published binary its <b>data</b> root, named from
    /// the product and not typed here.
    /// </summary>
    /// <remarks>
    /// The way to give a real BrowserAI an <b>empty</b> browsers root without
    /// deleting the developer's own, which would destroy 430 MiB and break every
    /// other browser test running beside it. A relay passes it on to the background
    /// the harness starts beside it (<see cref="PublishedBackground"/>).
    /// </remarks>
    public static string DataRootArgument => Program.DataRootArgument;

    /// <summary>
    /// Every path the product resolves under the default data root -- the same
    /// object <see cref="BrowsersDirectory"/> comes from.
    /// </summary>
    /// <remarks>
    /// <b>One route and not a <c>new LocalAppDataPaths()</c> at each call
    /// site</b>, so the day the override above is honoured it is honoured
    /// everywhere at once instead of in the places somebody remembered.
    /// </remarks>
    public static IAppPaths Real => Paths;

    /// <summary>
    /// The chromium revision the committed snapshot names, so nothing in the
    /// suite spells a directory with a literal.
    /// </summary>
    /// <remarks>
    /// ⚠️ <b>Declared before everything that uses it, and that ordering is
    /// load-bearing.</b> Static field initialisers run in declaration order, so
    /// with this below <see cref="ExpectedChromiumExecutable"/> the path composed
    /// there is <c>chromium-</c> with no revision at all -- which reads as a
    /// browser that resolved to the wrong place. Caught by the suite on
    /// 2026-08-16, not by review.
    /// </remarks>
    public static string ChromiumRevision { get; } = RevisionOf("chromium");

    /// <summary>The firefox revision the committed snapshot names.</summary>
    /// <remarks>
    /// ⚠️ <b>Corrected 2026-08-19 (previously "Firefox is not a browser BrowserAI
    /// creates sessions for -- that is still owed, and carried in TODO.md").</b>
    /// It is one now: <c>browserai_init</c> accepts <c>browser: "firefox"</c>,
    /// and <c>FirefoxSessionTests</c> drives one through the front door. The
    /// revision was already needed before that, because the
    /// [job-object containment contract](../../../internals/kb/windows/job-objects.md)
    /// is stated against <b>both</b> families, and the
    /// second one is the harder case: Firefox stacks a second permissive job of
    /// its own, and its background tasks are the only code in either browser that
    /// asks to break away.
    /// </remarks>
    public static string FirefoxRevision { get; } = RevisionOf("firefox");

    /// <summary>
    /// The revision directory a provisioned Chromium lives in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Named so that "nobody has provisioned it" is distinguishable from "it
    /// was provisioned and the executable is missing".</b> The second is a real
    /// defect and reads as a clean machine without it --
    /// <see cref="SuiteEnvironment.StateOfAsync"/> answers
    /// <see cref="CapabilityState.Partial"/> for that shape, which fails in
    /// every run instead of skipping. The distinction used to be drawn inside
    /// the one test that needed it, which is why it was lost when that test's
    /// degraded branch reported <i>passed</i>.
    /// </para>
    /// <para>
    /// ⚠️ <b>Above <see cref="ExpectedChromiumExecutable"/> on purpose</b>, for
    /// the reason stated on <see cref="ChromiumRevision"/>: an initialiser that
    /// reads a later one gets <see langword="null"/>, silently.
    /// </para>
    /// </remarks>
    public static string ChromiumDirectory { get; } = Path.Combine(
        Paths.BrowsersDirectory,
        $"chromium-{ChromiumRevision}");

    /// <summary>
    /// The exact Chromium executable the resolved payload's <c>browsers.json</c>
    /// asks for.
    /// </summary>
    /// <remarks>
    /// <b>The revision comes from the committed snapshot, never from a literal.</b>
    /// It moves with every upstream bump, and a hard-coded <c>chromium-1237</c>
    /// here would start passing against whatever happened to be on disk.
    /// The asymmetry the path carries: the outer directory uses an
    /// underscore before the revision and the inner one uses a dash.
    /// </remarks>
    public static string ExpectedChromiumExecutable { get; } = Path.Combine(
        ChromiumDirectory,
        "chrome-win64",
        "chrome.exe");

    /// <summary>
    /// The headless shell's directory, which must never be consulted: it is
    /// deliberately not provisioned.
    /// </summary>
    public static string HeadlessShellDirectory { get; } = Path.Combine(
        Paths.BrowsersDirectory,
        $"chromium_headless_shell-{ChromiumRevision}");

    /// <summary>Where a provisioned Firefox lands, and the executable inside it.</summary>
    public static string FirefoxDirectory { get; } = Path.Combine(
        Paths.BrowsersDirectory,
        $"firefox-{FirefoxRevision}");

    /// <summary>The Firefox executable inside that directory.</summary>
    /// <remarks>
    /// The layout differs from Chromium's: the inner directory is plain
    /// <c>firefox</c> and not a platform-suffixed one, which is also why
    /// upstream's <c>winldd</c> dependency validation actually runs for Firefox
    /// and is a permanent no-op for Chromium.
    /// </remarks>
    public static string FirefoxExecutable { get; } = Path.Combine(FirefoxDirectory, "firefox", "firefox.exe");

    /// <summary>
    /// Where each shared component's tree lands under a browsers root, in the
    /// product's own order.
    /// </summary>
    /// <remarks>
    /// <b>Spelled from the committed snapshot, exactly as every other directory
    /// here is</b>, so a revision bump moves it. Needed by a test whose installer
    /// double is constructed <i>before</i> the rig exists and therefore cannot
    /// ask the rig's provisioner for the same answer;
    /// <c>BrowserProvisioner.SharedComponentDirectoriesAsync</c> is the product's own
    /// route and is what the assertions read.
    /// </remarks>
    /// <param name="browsersRoot">The browsers root, absolute.</param>
    /// <returns>The absolute directories.</returns>
    public static IReadOnlyList<string> SharedComponentDirectoriesIn(string browsersRoot) =>
        [.. ProvisionedBrowsers.SharedComponents.Select(component => Path.Combine(browsersRoot, $"{component}-{RevisionOf(component)}"))];

    /// <summary>
    /// What the committed <c>browsers.json</c> snapshot says one component's
    /// revision is.
    /// </summary>
    /// <remarks>
    /// <b>Public from 2026-09-18, so that the suite has one reader of that
    /// snapshot and not two.</b> It was private while every caller was a
    /// path in this type; <c>ThirdPartyNoticeTests</c> asks the same question
    /// about a number in a document, and a second reader would be a second place
    /// the snapshot's shape is known. The file is regenerated from the resolved
    /// payload and diffed by <c>build/UpstreamSnapshots.targets</c> on every
    /// build, which is what makes it an answer about today and not about
    /// whenever it was committed. <b>Read from the copy the build compiled in since
    /// 2026-10-11</b>, through <see cref="RepositoryCopy"/>, because the revisions are
    /// read by static initialisers and a file read is asynchronous since that day
    /// (decision 63).
    /// </remarks>
    /// <param name="browser">The component, as upstream names it.</param>
    /// <returns>The revision, as a string, because that is how a directory spells it.</returns>
    /// <exception cref="InvalidOperationException">The snapshot names no such component.</exception>
    public static string RevisionOf(string browser) => FieldOf(browser, "revision");

    /// <summary>
    /// What the committed <c>browsers.json</c> snapshot says one component's
    /// browser version is.
    /// </summary>
    /// <remarks>
    /// <b>The revision and the browser version move independently, which is why
    /// both are readable and not just the one the directory name carries.</b>
    /// A revision bump at an unchanged browser version is a REBUILD of the same
    /// browser -- chromium 1244 to 1245 held 154.0.8037.0 across it, and firefox
    /// 1542 to 1544 held 155.0 -- while a browser version move is a new browser.
    /// A document that prints the pair cannot be held to that difference off the
    /// revision alone.
    /// </remarks>
    /// <param name="browser">The component, as upstream names it.</param>
    /// <returns>The browser version, as the snapshot spells it.</returns>
    /// <exception cref="InvalidOperationException">
    /// The snapshot names no such component, or names one that carries no
    /// browser version -- which <c>ffmpeg</c> and <c>winldd</c> genuinely do not.
    /// </exception>
    public static string BrowserVersionOf(string browser) => FieldOf(browser, "browserVersion");

    /// <summary>One field of one component, read out of the committed snapshot.</summary>
    /// <param name="browser">The component, as upstream names it.</param>
    /// <param name="field">The property to read.</param>
    /// <returns>The field's value.</returns>
    /// <exception cref="InvalidOperationException">The component or the field is absent.</exception>
    private static string FieldOf(string browser, string field)
    {
        using var snapshot = JsonDocument.Parse(RepositoryCopy.Bytes(RepositoryCopy.BrowsersSnapshot));

        foreach (var entry in snapshot.RootElement.GetProperty("browsers").EnumerateArray())
        {
            if (entry.GetProperty("name").GetString() == browser)
            {
                return entry.TryGetProperty(field, out var value) && value.GetString() is { } text
                    ? text
                    : throw new InvalidOperationException(
                        $"The committed browsers.json snapshot's '{browser}' entry carries no '{field}'.");
            }
        }

        throw new InvalidOperationException($"The committed browsers.json snapshot carries no '{browser}' entry.");
    }
}
