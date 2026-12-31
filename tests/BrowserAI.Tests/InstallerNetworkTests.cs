// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Runtime;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// The browser installer reaches the internet through the proxy and with the certificates that Windows is
/// set to.
/// </summary>
/// <remarks>
/// Windows' own settings are never changed for a test: a stand-in answers which proxy they name. No test
/// here downloads a browser: the installer is a script of the test's own, or meets a proxy on this PC that
/// lets nothing through.
/// </remarks>
[NotInParallel]
internal sealed class InstallerNetworkTests
{
    private static readonly IReadOnlyDictionary<string, string> NothingSet = new Dictionary<string, string>();

    /// <summary>What <c>installer-guard.cjs</c> has the installer say when a proxy asks for a sign-in.</summary>
    private const string SignInWanted = "Error: BrowserAI refused this download: the proxy did not connect to cdn.playwright.dev and answered by itself, with code 407.";

    /// <summary>Playwright puts <c>https://</c> before a proxy without a scheme, so the scheme goes along.</summary>
    [Test]
    public async Task WindowsProxyIsHandedOverWithItsScheme()
    {
        var asked = new List<Uri>();

        var network = await InstallerNetwork.ReadAsync(NothingSet, NullLogger.Instance, address =>
        {
            asked.Add(address);
            return new Uri("http://proxy.example:8080");
        });

        await Assert.That(network.Variables).Contains(new KeyValuePair<string, string>("HTTPS_PROXY", "http://proxy.example:8080/"));
        await Assert.That(network.Variables).Contains(new KeyValuePair<string, string>("NODE_USE_SYSTEM_CA", "1"));
        await Assert.That(network.Proxy).IsEqualTo("proxy.example:8080");

        // Windows can have exceptions and a script, so it is asked about every site that a download comes from.
        await Assert.That(string.Join(" ", asked)).IsEqualTo("https://cdn.playwright.dev/ https://storage.googleapis.com/ https://playwright.download.prss.microsoft.com/");
    }

    /// <summary>
    /// Each site of a download is reached the way Windows has for it, also the one where the first sends every Chromium.
    /// What a person set as an exception stays one. Playwright's own code says which way it takes, from the environment
    /// that its installer gets.
    /// </summary>
    /// <remarks>
    /// The sites stand in the order of <see cref="InstallerNetwork.DownloadSites"/>: <c>one</c> and <c>two</c> are proxies,
    /// <c>-</c> is no proxy, and <c>?</c> is a question that Windows does not answer.
    /// </remarks>
    /// <param name="windows">What Windows says of each site.</param>
    /// <param name="exceptions">The person's own <c>NO_PROXY</c>, or <see langword="null"/>.</param>
    /// <param name="taken">The way that Playwright takes to each site.</param>
    [Test]
    [Arguments("one one one", null, "one one one")]
    [Arguments("one - one", null, "one - one")]
    [Arguments("one - one", "localhost playwright.download.prss.microsoft.com", "one - -")]
    [Arguments("one - one", "*", "- - -")]
    [Arguments("- one -", null, "- one -")]
    [Arguments("one - -", "localhost,.example", "one - -")]
    [Arguments("- - -", "localhost", "- - -")]
    [Arguments("one two -", null, "one one -")]
    [Arguments("one ? -", null, "one one one")]
    public async Task EverySiteIsReachedTheWayWindowsHasForIt(string windows, string? exceptions, string taken)
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var without = EnvironmentScope.WithoutProxies();
        using var ofThePerson = new EnvironmentScope("NO_PROXY", exceptions);
        using var scratch = await ScratchDirectory.CreateAsync("installer-ways");

        var utilities = RepositoryPayload.Layout.PlaywrightFiles.Single(static file => file.EndsWith("utilsBundle.js", StringComparison.Ordinal));
        var payload = await ScriptedPayload.CreateAsync(
            Path.Combine(scratch.Path, "payload"),
            $$"""
            // In double quotes, because the path of a checkout can have an apostrophe.
            const { getProxyForUrl } = require("{{utilities.Replace('\\', '/')}}");
            const sites = ['{{string.Join("', '", InstallerNetwork.DownloadSites)}}'];
            console.log('ways: ' + sites.map(site => getProxyForUrl(`https://${site}/a.zip`) || '-').join(' '));
            """);

        var says = InstallerNetwork.DownloadSites.Zip(windows.Split(' ')).ToDictionary(static way => way.First, static way => way.Second);

        using var run = await NodeInstallerRun.StartAsync(
            payload,
            ProvisionedBrowsers.Chromium,
            Path.Combine(scratch.Path, "browsers"),
            NullLogger.Instance,
            address => says[address.Host] switch
            {
                "-" => null,
                "?" => throw new InvalidOperationException("no answer"),
                var name => new Uri($"http://{name}.example:8080"),
            });

        await InstallerOutput.ReadToTheEndAsync(run);

        var ways = string.Join(" ", taken.Split(' ').Select(static way => way is "-" ? way : $"http://{way}.example:8080/"));

        await Assert.That(run.Output.Trim()).IsEqualTo($"ways: {ways}");
    }

    [Test]
    [Arguments("HTTPS_PROXY")]
    [Arguments("ALL_PROXY")]
    public async Task AProxyInTheEnvironmentWinsAndWindowsIsNotAsked(string variable)
    {
        var environment = new Dictionary<string, string> { [variable] = "http://name:secret@given.example:3128" };

        var network = await InstallerNetwork.ReadAsync(environment, NullLogger.Instance, _ => throw new InvalidOperationException("Windows was asked."));

        await Assert.That(network.Variables.Select(entry => entry.Key)).IsEquivalentTo(["NODE_USE_SYSTEM_CA"]);

        // The name and the password stay out of everything that is said or logged.
        await Assert.That(network.Proxy).IsEqualTo("given.example:3128");
        await Assert.That(network.Explain(SignInWanted)!).DoesNotContain("secret");
    }

    [Test]
    public async Task WithoutAProxyNothingIsHandedOverAndNothingIsExplained()
    {
        var network = await InstallerNetwork.ReadAsync(NothingSet, NullLogger.Instance, _ => null);

        await Assert.That(network.Variables.Select(entry => entry.Key)).IsEquivalentTo(["NODE_USE_SYSTEM_CA"]);
        await Assert.That(network.Explain("Error: getaddrinfo ENOTFOUND cdn.playwright.dev")).IsNull();
    }

    /// <summary>Playwright's download knows no SOCKS, so the proxy is not handed over, and a failure says why.</summary>
    [Test]
    public async Task ASocksProxyIsNamedInTheFailureAndNotHandedOver()
    {
        using var logs = new CapturingLoggerProvider();

        var network = await InstallerNetwork.ReadAsync(NothingSet, logs.CreateLogger("test"), _ => new Uri("socks5://proxy.example:1080"));

        await Assert.That(network.Variables.Select(entry => entry.Key)).IsEquivalentTo(["NODE_USE_SYSTEM_CA"]);
        await Assert.That(network.Explain("Error: getaddrinfo ENOTFOUND cdn.playwright.dev")!).Contains("socks5://proxy.example:1080");
        await Assert.That(network.Explain("Error: getaddrinfo ENOTFOUND cdn.playwright.dev")!).Contains("HTTPS_PROXY");
        await Assert.That(logs.Logged("socks5://proxy.example:1080")).IsTrue();
    }

    /// <summary>A Windows that cannot say which proxy it uses stops no download.</summary>
    [Test]
    public async Task AQuestionThatFailsLeavesTheInstallerWithoutAProxy()
    {
        using var logs = new CapturingLoggerProvider();

        var network = await InstallerNetwork.ReadAsync(NothingSet, logs.CreateLogger("test"), _ => throw new InvalidOperationException("no answer"));

        await Assert.That(network.Proxy).IsNull();
        await Assert.That(logs.Logged("Windows did not say which proxy it is set to")).IsTrue();
    }

    /// <summary>
    /// The installer's process gets the proxy, trusts every certificate Windows trusts, and its last line is
    /// read although the process has gone.
    /// </summary>
    /// <remarks>
    /// The payload's own Node runs a script in the place of Playwright's, so nothing is downloaded. The
    /// script writes much more than a pipe holds, so that its end is still to be read when it exits.
    /// </remarks>
    [Test]
    public async Task TheInstallersProcessTrustsWindowsCertificatesAndGetsItsProxy()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        // As on a PC whose own proxies are set, which this one may not be.
        using var ofThePerson = new EnvironmentScope(new Dictionary<string, string?> { ["HTTPS_PROXY"] = "http://127.0.0.1:1", ["NO_PROXY"] = "localhost" });
        using var without = EnvironmentScope.WithoutProxies();

        using var scratch = await ScratchDirectory.CreateAsync("installer-network");

        var payload = await ScriptedPayload.CreateAsync(
            Path.Combine(scratch.Path, "payload"),
            """
            const tls = require('node:tls');
            const trusted = new Set(tls.getCACertificates('default'));
            const windows = tls.getCACertificates('system');
            console.log(JSON.stringify({
              proxy: process.env.HTTPS_PROXY ?? null,
              windows: windows.length,
              refused: windows.filter(certificate => !trusted.has(certificate)).length,
            }));
            for (let line = 0; line < 20000; line++) console.error('a line of a long stack ' + line);
            console.error('Error: the last line');
            process.exitCode = 1;
            """);

        using var run = await NodeInstallerRun.StartAsync(
            payload,
            ProvisionedBrowsers.Chromium,
            Path.Combine(scratch.Path, "browsers"),
            NullLogger.Instance,
            _ => new Uri("http://127.0.0.1:9"));

        await InstallerOutput.ReadToTheEndAsync(run);

        var said = run.Output;

        await Assert.That(run.ExitCode).IsEqualTo(1).Because(said[..Math.Min(said.Length, 2_000)]);

        // The two outputs are read side by side, so the line on the one can come behind the last line on the other.
        await Assert.That(said.Split('\n', StringSplitOptions.RemoveEmptyEntries).Last(line => !line.StartsWith('{', StringComparison.Ordinal)).TrimEnd()).IsEqualTo("Error: the last line");

        var read = JsonNode.Parse(said.Split('\n').First(line => line.StartsWith('{', StringComparison.Ordinal)))!;

        await Assert.That((string?)read["proxy"]).IsEqualTo("http://127.0.0.1:9/");

        // The control: this Windows has certificates to trust.
        await Assert.That((int)read["windows"]!).IsGreaterThan(0);
        await Assert.That((int)read["refused"]!).IsEqualTo(0);
    }

    /// <summary>
    /// Playwright's real installer goes to the proxy Windows names, and when that asks for a sign-in the
    /// failure says what to do.
    /// </summary>
    [Test]
    public async Task ARealInstallerGoesThroughTheProxyAndASignInThatFailsIsExplained()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var without = EnvironmentScope.WithoutProxies();
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("installer-proxy");
        await using var proxy = LocalServer.Answering(
            "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"test\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());

        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, Path.Combine(scratch.Path, "browsers"), log)
        {
            StartInstaller = async (browser, root) =>
            {
                var run = await NodeInstallerRun.StartAsync(RepositoryPayload.Layout, browser, root, NullLogger.Instance, _ => proxy.Address);

                // Before the first byte moves: without the proxy this would be a real download.
                if (run.Network.Proxy != proxy.Address.Authority)
                {
                    run.Dispose();
                    throw new InvalidOperationException("The installer was started without the proxy, so it was stopped.");
                }

                return run;
            },
        };

        var status = await provisioner.WaitAsync(ProvisionedBrowsers.Chromium);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed);
        await Assert.That(proxy.Asked).Contains("CONNECT cdn.playwright.dev:443 HTTP/1.1").Because(status.Detail);
        await Assert.That(status.Detail).Contains($"The proxy {proxy.Address.Authority} asks for a sign-in").Because(status.Detail);
        await Assert.That(status.Detail).Contains($"HTTPS_PROXY of your Windows account to http://name:password@{proxy.Address.Authority}");
    }
}
