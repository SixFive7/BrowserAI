// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;
using BrowserAI.Hosting;
using BrowserAI.Runtime;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The real paths the product resolves by default, and the browser revisions it expects under them.
/// </summary>
/// <remarks>
/// <para>
/// They come from the product's own <see cref="LocalAppDataPaths"/>, so no folder name is spelled
/// in the suite.
/// </para>
/// <para>
/// These are the default paths, also when a test hands a published binary another data root through
/// <see cref="DataRootArgument"/>. That is on purpose: the override gives a real BrowserAI an empty
/// browsers root, and the tests that read these members ask about the real browsers it stands in
/// for.
/// </para>
/// </remarks>
internal static class BrowserAiPaths
{
    private static readonly LocalAppDataPaths Paths = new();

    public static string BrowsersDirectory => Paths.BrowsersDirectory;

    /// <summary>
    /// The variable that moves an installer's data root. Only the install hook reads it, from the
    /// installer's environment, and writes <c>--data-root</c> into the task and the registrations.
    /// A published binary gets its data root through <see cref="DataRootArgument"/>.
    /// </summary>
    public static string AppRootOverride => Program.AppRootVariable;

    /// <summary>The argument that gives a published binary its data root.</summary>
    /// <remarks>
    /// This is how a real BrowserAI gets an empty browsers root. Emptying the real one would delete
    /// the browsers that other tests are using. A relay passes the argument on to the background
    /// that the harness starts beside it (<see cref="PublishedBackground"/>).
    /// </remarks>
    public static string DataRootArgument => Program.DataRootArgument;

    /// <summary>
    /// Every path the product resolves under the default data root. Tests take the paths from here
    /// and make no <c>LocalAppDataPaths</c> of their own, so that one change here moves them all.
    /// </summary>
    public static IAppPaths Real => Paths;

    /// <summary>The Chromium revision the committed snapshot names.</summary>
    /// <remarks>
    /// It stands above everything that uses it, because static initialisers run in the order they
    /// are written. Below <see cref="ExpectedChromiumExecutable"/> it would still be null there,
    /// and the path would hold <c>chromium-</c> without a revision.
    /// </remarks>
    public static string ChromiumRevision { get; } = RevisionOf("chromium");

    public static string FirefoxRevision { get; } = RevisionOf("firefox");

    /// <summary>The revision folder a provisioned Chromium lives in.</summary>
    /// <remarks>
    /// It is separate from the executable's path so that "nobody has provisioned it" can be told
    /// from "it was provisioned and the executable is missing". The second is a defect, for which
    /// <see cref="SuiteEnvironment.StateOfAsync"/> answers <see cref="CapabilityState.Partial"/>.
    /// It stands above <see cref="ExpectedChromiumExecutable"/> for the reason given at
    /// <see cref="ChromiumRevision"/>.
    /// </remarks>
    public static string ChromiumDirectory { get; } = Path.Combine(
        Paths.BrowsersDirectory,
        $"chromium-{ChromiumRevision}");

    /// <summary>
    /// The exact Chromium executable that the payload's <c>browsers.json</c> asks for.
    /// </summary>
    public static string ExpectedChromiumExecutable { get; } = Path.Combine(
        ChromiumDirectory,
        "chrome-win64",
        "chrome.exe");

    /// <summary>
    /// The headless shell's folder. The product does not provision it, and nothing may use it.
    /// </summary>
    public static string HeadlessShellDirectory { get; } = Path.Combine(
        Paths.BrowsersDirectory,
        $"chromium_headless_shell-{ChromiumRevision}");

    /// <summary>The revision folder a provisioned Firefox lives in.</summary>
    public static string FirefoxDirectory { get; } = Path.Combine(
        Paths.BrowsersDirectory,
        $"firefox-{FirefoxRevision}");

    /// <summary>
    /// The Firefox executable. Its inner folder is plain <c>firefox</c>, where Chromium's has a
    /// platform suffix.
    /// </summary>
    public static string FirefoxExecutable { get; } = Path.Combine(FirefoxDirectory, "firefox", "firefox.exe");

    /// <summary>
    /// Where each shared component lands under a browsers root, in the product's own order.
    /// </summary>
    /// <remarks>
    /// This is for a test whose installer double is made before the rig exists. Any other test asks
    /// <c>BrowserProvisioner.SharedComponentDirectoriesAsync</c>, which is the product's own
    /// answer.
    /// </remarks>
    public static IReadOnlyList<string> SharedComponentDirectoriesIn(string browsersRoot) =>
        [.. ProvisionedBrowsers.SharedComponents.Select(component => Path.Combine(browsersRoot, $"{component}-{RevisionOf(component)}"))];

    /// <summary>
    /// The revision that the committed <c>browsers.json</c> snapshot gives one component, named as
    /// upstream names it.
    /// </summary>
    /// <remarks>
    /// This is the suite's one reader of the snapshot. The build makes the file again from the
    /// resolved payload and compares the two, so it is never out of date. It is read from the copy
    /// compiled into this assembly (<see cref="RepositoryCopy"/>), because static initialisers need
    /// it and a file read is asynchronous.
    /// </remarks>
    public static string RevisionOf(string browser) => FieldOf(browser, "revision");

    /// <summary>
    /// The browser version that the snapshot gives one component. It throws for <c>ffmpeg</c> and
    /// <c>winldd</c>, which have none.
    /// </summary>
    /// <remarks>
    /// The revision and the version move separately: a new revision with the same version is a
    /// rebuild of the same browser.
    /// </remarks>
    public static string BrowserVersionOf(string browser) => FieldOf(browser, "browserVersion");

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
