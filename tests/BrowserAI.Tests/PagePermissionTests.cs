// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What a page of a Chromium session may do without asking anybody: what the same Chromium
/// allows when started plainly, and reading the clipboard. What would show a prompt is refused.
/// </summary>
/// <remarks>
/// The states are only read and nothing is used: a page that wrote to the clipboard would
/// replace what the person at this PC has on it.
/// </remarks>
internal sealed class PagePermissionTests
{
    /// <summary>
    /// Every name Chromium, Firefox or a specification has for a permission, and the forms that ask
    /// for more. A name this Chromium does not know is refused in both browsers, so it does no harm.
    /// </summary>
    private const string Descriptors =
        """
        [{name:'accelerometer'},{name:'ambient-light-sensor'},{name:'background-fetch'},{name:'background-sync'},{name:'bluetooth'},{name:'camera'},{name:'camera',panTiltZoom:true},{name:'captured-surface-control'},{name:'clipboard-read'},{name:'clipboard-write'},{name:'clipboard-write',allowWithoutGesture:true},{name:'display-capture'},{name:'fullscreen',allowWithoutGesture:true},{name:'geolocation'},{name:'gyroscope'},{name:'hand-tracking'},{name:'idle-detection'},{name:'keyboard-lock'},{name:'local-fonts'},{name:'local-network'},{name:'local-network-access'},{name:'loopback-network'},{name:'magnetometer'},{name:'microphone'},{name:'midi'},{name:'midi',sysex:true},{name:'nfc'},{name:'notifications'},{name:'payment-handler'},{name:'periodic-background-sync'},{name:'persistent-storage'},{name:'pointer-lock'},{name:'push',userVisibleOnly:true},{name:'screen-wake-lock'},{name:'smart-card'},{name:'speaker-selection'},{name:'storage-access'},{name:'system-wake-lock'},{name:'top-level-storage-access',requestedOrigin:location.origin},{name:'web-app-installation'},{name:'web-printing'},{name:'window-management'}]
        """;

    /// <summary>
    /// What a plain Chromium allows without asking and Playwright has no name for, so a config cannot
    /// grant it and a session refuses it.
    /// </summary>
    private static readonly string[] WithoutANameInPlaywright = ["background-fetch", "keyboard-lock", "pointer-lock"];

    /// <summary>What stands in the place of a state for a question that the browser did not answer.</summary>
    private const string NoAnswer = "no answer";

    /// <summary>The page: it reads every state and hands them to the site as a header of one request.</summary>
    /// <remarks>
    /// All questions are put at once, and each has the time in which a hang is told from a slow start of the browser. One
    /// without an answer goes into the table as such, where it would keep the whole table from being sent.
    /// </remarks>
    private static readonly string Page =
        $$"""
        <!doctype html><title>permissions</title><script>
        (async () => {
          const read = await Promise.all({{Descriptors}}.map(async (descriptor) => {
            const { name, ...rest } = descriptor;
            return [
              [name, ...Object.keys(rest).filter((key) => rest[key] === true && key !== 'userVisibleOnly')].join('+'),
              await Promise.race([
                navigator.permissions.query(descriptor).then((status) => status.state, (refused) => refused.name),
                new Promise((late) => setTimeout(() => late('{{NoAnswer}}'), {{(int)TestDefaults.InProcessHang.TotalMilliseconds}})),
              ]),
            ];
          }));
          await fetch('/read-by-' + location.pathname.slice(1), { headers: { 'x-permissions': JSON.stringify(Object.fromEntries(read)) } });
        })();
        </script>
        """;

    /// <summary>
    /// In a real session every permission has the state it has in the same Chromium started plainly,
    /// but a prompt becomes a refusal and reading the clipboard is allowed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The plain browser runs beside the session, so a Chromium that starts to allow, ask for or know
    /// one more permission fails this with its name. A Playwright that learns a name of
    /// <see cref="WithoutANameInPlaywright"/> fails it too.
    /// </para>
    /// <para>
    /// The plain browser gets <c>--disable-field-trial-config</c>, which every session has: without it
    /// a Chrome for Testing loads no page at its first start in a new profile.
    /// </para>
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task APageOfAChromiumSessionMayDoWhatAPlainChromiumAllowsWithoutAsking()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireRepositoryPayloadAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var site = LoopbackSite.Start(new Dictionary<string, string>(StringComparer.Ordinal) { ["plain"] = Page, ["session"] = Page });
        using var scratch = await ScratchDirectory.CreateAsync("page-permissions");
        using var scope = new JobObjectScope();

        var plainly = await scope.LaunchAsync(
            BrowserAiPaths.ExpectedChromiumExecutable,
            scratch.Path,
            "--headless=new",
            $"--user-data-dir={Path.Combine(scratch.Path, "plain")}",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-component-update",
            "--disable-field-trial-config",
            site.Url("plain"));

        var plain = await ReadAsync(site, "plain", async () => plainly.HasExited ? $"the plain Chromium ended: {await scope.SaidByAsync(plainly.Id)}" : null);

        await using var client = await RawStdioClient.StartAsync(PublishedSlice.Executable, [Program.McpArgument], scratch.Path, PublishedSlice.InheritedEnvironment());

        _ = await client.InitializeAsync(SliceRun.OfferedProtocolVersion);

        var directory = Path.Combine(scratch.Path, "session");

        _ = await CallOkAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose pages the suite asks what they may do",
            ["browser"] = ProvisionedBrowsers.Chromium,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        _ = await CallOkAsync(client, "browser_navigate", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite opening the page that reads its permissions",
            ["url"] = site.Url("session"),
        });

        var session = await ReadAsync(site, "session", static () => Task.FromResult<string?>(null));

        _ = await CallOkAsync(client, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = directory,
            [SessionToolSurface.WhyParameter] = "the suite done with the session",
        });

        var table = string.Join(Environment.NewLine, plain.Select(entry => $"{entry.Key} | plain {entry.Value} | session {session.GetValueOrDefault(entry.Key)}"));

        await (TestContext.Current?.OutputWriter.WriteLineAsync(table) ?? Task.CompletedTask);

        // Two that are missing would be equal below.
        foreach (var (who, states) in new[] { ("the plain browser", plain), ("the session", session) })
        {
            await Assert.That(states.Where(static entry => entry.Value is NoAnswer).Select(static entry => entry.Key)).IsEmpty().Because($"{who} did not answer them. {table}");
        }

        // The plain browser has to allow something and ask for something, or the comparison below
        // proves nothing.
        await Assert.That(plain.Values).Contains("granted").And.Contains("prompt").Because(table);
        await Assert.That(session.Keys).IsEquivalentTo(plain.Keys);

        await Assert.That(plain.Where(entry => session[entry.Key] != Decided(entry.Key, entry.Value)).Select(entry => $"{entry.Key}: plain {entry.Value}, session {session[entry.Key]}"))
            .IsEmpty().Because(table);

        var bundle = await File.ReadAllTextAsync(Path.Combine(RepositoryPayload.Layout.Root, "mcp", "node_modules", "playwright-core", "lib", "coreBundle.js"));

        // The control: the names the config carries are found the same way.
        await Assert.That(BrowserConfiguration.Permissions.Where(name => !bundle.Contains($"[\"{name}\", ", StringComparison.Ordinal))).IsEmpty();
        await Assert.That(WithoutANameInPlaywright.Where(name => bundle.Contains($"[\"{name}\", ", StringComparison.Ordinal))).IsEmpty()
            .Because("a permission Playwright has a name for can be granted like the seven");
    }

    /// <summary>What a session has to answer where a plain Chromium answers <paramref name="plain"/>.</summary>
    private static string Decided(string name, string plain) => name switch
    {
        // Writing without a click is, in Chromium, the same permission as reading. Storage access is for
        // a frame of another site, where a plain Chromium asks: granting it would give such a frame more
        // than a plain Chromium does.
        "clipboard-read" or "clipboard-write+allowWithoutGesture" => "granted",
        "storage-access" => "prompt",
        _ => plain is "prompt" || WithoutANameInPlaywright.Contains(name) ? "denied" : plain,
    };

    /// <summary>Waits until one of the two pages has handed over what it read.</summary>
    /// <param name="site">The site.</param>
    /// <param name="page">The page's name.</param>
    /// <param name="gone">Says why it will never come, or answers <see langword="null"/>.</param>
    /// <returns>The states, by permission.</returns>
    private static async Task<SortedDictionary<string, string>> ReadAsync(LoopbackSite site, string page, Func<Task<string?>> gone)
    {
        var what = $"what the page '{page}' reads";
        var waited = Stopwatch.StartNew();

        while (true)
        {
            if (site.Requests.FirstOrDefault(entry => entry.Name == "read-by-" + page).Headers is { } headers)
            {
                Patience.WaitedFor(what, waited.Elapsed);
                return new(JsonSerializer.Deserialize<Dictionary<string, string>>(headers["x-permissions"])!, StringComparer.Ordinal);
            }

            if (await gone() is { } why)
            {
                throw new InvalidOperationException(why);
            }

            if (waited.Elapsed > TestDefaults.BrowserHang)
            {
                throw new TimeoutException($"the page '{page}' was asked for {site.Requests.Count(entry => entry.Name == page)} times and never said what it read -- {Patience.RanOut(what, waited.Elapsed, TestDefaults.BrowserHang)}");
            }

            await Task.Delay(25);
        }
    }
}
