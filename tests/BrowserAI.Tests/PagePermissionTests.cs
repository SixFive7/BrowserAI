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
/// What a page of a Chromium session may do without anybody being asked: the same as in that
/// Chromium started plainly, with reading the clipboard beside it, and nothing that would show
/// a prompt.
/// </summary>
/// <remarks>
/// <para>
/// <b>The maintainer's answer to 247, 2026-12-28, in his words verbatim:</b> <i>"247*"</i>, on
/// the option <i>"The seven work as in a normal Chromium; everything that would show a prompt
/// stays refused"</i>. A grant refuses every permission it does not name, so until that day a
/// session refused seven that a Chromium gives without asking: writing to the clipboard,
/// keeping the screen on, three motion sensors, finishing work in the background and payment
/// apps.
/// </para>
/// <para>
/// ⚠️ <b>The state is read and nothing is ever used.</b> A page that wrote to the clipboard
/// would replace what the person at this machine has on it.
/// </para>
/// </remarks>
internal sealed class PagePermissionTests
{
    /// <summary>
    /// The descriptors the page asks about: every name Chromium, Firefox or a specification
    /// has for a permission, and the forms of one that ask for more. A name this Chromium does
    /// not have is refused by both browsers, and it is in the list for the build that has it.
    /// </summary>
    private const string Descriptors =
        """
        [{name:'accelerometer'},{name:'ambient-light-sensor'},{name:'background-fetch'},{name:'background-sync'},{name:'bluetooth'},{name:'camera'},{name:'camera',panTiltZoom:true},{name:'captured-surface-control'},{name:'clipboard-read'},{name:'clipboard-write'},{name:'clipboard-write',allowWithoutGesture:true},{name:'display-capture'},{name:'fullscreen',allowWithoutGesture:true},{name:'geolocation'},{name:'gyroscope'},{name:'hand-tracking'},{name:'idle-detection'},{name:'keyboard-lock'},{name:'local-fonts'},{name:'local-network'},{name:'local-network-access'},{name:'loopback-network'},{name:'magnetometer'},{name:'microphone'},{name:'midi'},{name:'midi',sysex:true},{name:'nfc'},{name:'notifications'},{name:'payment-handler'},{name:'periodic-background-sync'},{name:'persistent-storage'},{name:'pointer-lock'},{name:'push',userVisibleOnly:true},{name:'screen-wake-lock'},{name:'smart-card'},{name:'speaker-selection'},{name:'storage-access'},{name:'system-wake-lock'},{name:'top-level-storage-access',requestedOrigin:location.origin},{name:'web-app-installation'},{name:'web-printing'},{name:'window-management'}]
        """;

    /// <summary>
    /// The three a plain Chromium allows without asking and Playwright has no name for, so a
    /// config cannot grant them and a session refuses them.
    /// </summary>
    private static readonly string[] WithoutANameInPlaywright = ["background-fetch", "keyboard-lock", "pointer-lock"];

    /// <summary>The page: it reads every state and hands them to the site as a header of one request.</summary>
    private const string Page =
        $$"""
        <!doctype html><title>permissions</title><script>
        (async () => {
          const read = {};
          for (const descriptor of {{Descriptors}}) {
            const { name, ...rest } = descriptor;
            read[[name, ...Object.keys(rest).filter((key) => rest[key] === true && key !== 'userVisibleOnly')].join('+')] =
              await Promise.race([navigator.permissions.query(descriptor).then((status) => status.state, (refused) => refused.name), new Promise((late) => setTimeout(() => late('no answer'), 5000))]);
          }
          await fetch('/read-by-' + location.pathname.slice(1), { headers: { 'x-permissions': JSON.stringify(read) } });
        })();
        </script>
        """;

    /// <summary>
    /// Against a <b>real</b> Chromium, through the published server: every permission a page
    /// asks about has the state it has in the same Chromium started plainly, but that a prompt
    /// is a refusal and reading the clipboard is allowed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The plain browser is started beside the session and not remembered</b>, so a
    /// Chromium that starts to allow, to ask for or to know one more permission turns this red
    /// with its name, which is the day somebody has to look at the list.
    /// </para>
    /// <para>
    /// <b>Four readings differ and are none of the seven.</b> A plain Chromium answers a page
    /// that asks for its own site's storage with <c>granted</c> and a session answers
    /// <c>prompt</c>: the permission is for a frame of another site, where a plain Chromium
    /// asks, so naming it would give such a frame more than a plain Chromium does. And
    /// <see cref="WithoutANameInPlaywright"/>, which this arm looks for in the bundle, so that
    /// a Playwright that learns one of the three turns it red.
    /// </para>
    /// <para>
    /// ⚠️ <b>The plain browser carries one switch</b>, <c>--disable-field-trial-config</c>,
    /// which every session has too: without it a Chrome for Testing loads no page at its first
    /// start in a new profile. It read the same 42 states with it and without it on 2026-12-28.
    /// </para>
    /// </remarks>
    /// <returns>The assertion task.</returns>
    [Test]
    public async Task APageOfAChromiumSessionMayDoWhatAPlainChromiumAllowsWithoutAsking()
    {
        await SuiteEnvironment.RequirePublishedSliceAsync();
        await SuiteEnvironment.RequireRepositoryPayloadAsync();
        await SuiteEnvironment.RequireProvisionedChromiumAsync();
        PublishedSlice.EnsureFresh();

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

        await CallOkAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = directory,
            ["purpose"] = "the session whose pages the suite asks what they may do",
            ["browser"] = ProvisionedBrowsers.Chromium,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        await CallOkAsync(client, "browser_navigate", new JsonObject
        {
            [SessionToolSurface.SessionParameter] = directory,
            [SessionToolSurface.WhyParameter] = "the suite opening the page that reads its permissions",
            ["url"] = site.Url("session"),
        });

        var session = await ReadAsync(site, "session", static () => Task.FromResult<string?>(null));

        await CallOkAsync(client, SessionToolSurface.Destroy, new JsonObject
        {
            ["directory"] = directory,
            [SessionToolSurface.WhyParameter] = "the suite done with the session",
        });

        var table = string.Join(Environment.NewLine, plain.Select(entry => $"{entry.Key} | plain {entry.Value} | session {session.GetValueOrDefault(entry.Key)}"));

        await (TestContext.Current?.OutputWriter.WriteLineAsync(table) ?? Task.CompletedTask);

        // The plain browser answered and allows something and would ask for something, or the
        // comparison below would hold nothing.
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

    /// <summary>What a session answers where a plain Chromium answers this.</summary>
    /// <param name="name">The permission.</param>
    /// <param name="plain">The plain browser's state.</param>
    /// <returns>The state that was decided on.</returns>
    private static string Decided(string name, string plain) => name switch
    {
        // One permission underneath: writing without a click is the one that reading has.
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
        var waited = Stopwatch.StartNew();

        while (true)
        {
            if (site.Requests.FirstOrDefault(entry => entry.Name == "read-by-" + page).Headers is { } headers)
            {
                return new(JsonSerializer.Deserialize<Dictionary<string, string>>(headers["x-permissions"])!, StringComparer.Ordinal);
            }

            if (await gone() is { } why)
            {
                throw new InvalidOperationException(why);
            }

            if (waited.Elapsed > TestDefaults.BrowserHang)
            {
                throw new TimeoutException($"the page '{page}' was asked for {site.Requests.Count(entry => entry.Name == page)} times and never said what it read");
            }

            await Task.Delay(25);
        }
    }

    /// <summary>Calls a tool and requires it to succeed.</summary>
    /// <param name="client">The published server.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>A task that ends with the answer.</returns>
    private static async Task CallOkAsync(RawStdioClient client, string tool, JsonObject arguments)
    {
        var result = await client.RoundTripAsync("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments });

        await Assert.That((bool?)result["isError"]).IsNotEqualTo(true).Because($"{tool}: {result.ToJsonString()}");
    }
}
