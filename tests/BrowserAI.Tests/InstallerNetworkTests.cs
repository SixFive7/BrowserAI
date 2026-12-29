// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Protocol;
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
internal sealed class InstallerNetworkTests
{
    private static readonly IReadOnlyDictionary<string, string> NothingSet = new Dictionary<string, string>();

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

        // Windows can have exceptions and a script, so it is asked about the address that is downloaded from.
        await Assert.That(asked.Single().Host).IsEqualTo("cdn.playwright.dev");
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
        await Assert.That(network.Explain("Error: Download failed: server returned code 407 body ''.")!).DoesNotContain("secret");
    }

    [Test]
    public async Task WithoutAProxyNothingIsHandedOverAndNothingIsExplained()
    {
        var network = await InstallerNetwork.ReadAsync(NothingSet, NullLogger.Instance, _ => null);

        await Assert.That(network.Variables.Select(entry => entry.Key)).IsEquivalentTo(["NODE_USE_SYSTEM_CA"]);
        await Assert.That(network.Explain("Error: Download failed: server returned code 407 body ''.")).IsNull();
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
        await RequireNoProxyInTheEnvironmentAsync();

        using var scratch = await ScratchDirectory.CreateAsync("installer-network");

        var payload = new PayloadLayout(Path.Combine(scratch.Path, "payload"));

        _ = Directory.CreateDirectory(Path.GetDirectoryName(payload.PlaywrightMcpCli)!);
        await PathAliases.JunctionAsync(Path.GetDirectoryName(payload.NodeExecutable)!, Path.GetDirectoryName(RepositoryPayload.Layout.NodeExecutable)!);

        await File.WriteAllTextAsync(
            payload.PlaywrightMcpCli,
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

        await BackgroundServerRig.WaitUntilAsync(() => run.HasExited, "the script in the installer's place never ended");
        await run.OutputEndedAsync();

        var said = run.Output;

        await Assert.That(run.ExitCode).IsEqualTo(1).Because(said[..Math.Min(said.Length, 2_000)]);
        await Assert.That(said.TrimEnd()).EndsWith("Error: the last line");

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
        await RequireNoProxyInTheEnvironmentAsync();

        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var scratch = await ScratchDirectory.CreateAsync("installer-proxy");
        await using var proxy = AskingProxy.Start();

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

    /// <summary>A proxy in the environment of the test run wins over the stand-in, and these two tests would prove nothing.</summary>
    private static async Task RequireNoProxyInTheEnvironmentAsync() =>
        await Assert.That(ChildEnvironment.Build().Keys.Where(name => name.EndsWith("_PROXY", StringComparison.OrdinalIgnoreCase)))
            .IsEmpty()
            .Because("a proxy in the environment wins over the one of Windows, so this run cannot show that Windows' one is used");

    /// <summary>A proxy on this PC that lets nothing through and asks everybody for a sign-in.</summary>
    private sealed class AskingProxy : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stopping = new();
        private readonly ConcurrentQueue<string> _asked = new();
        private readonly Task _serving;

        private AskingProxy(TcpListener listener)
        {
            _listener = listener;
            Address = new Uri($"http://{listener.LocalEndpoint}");
            _serving = ServeAsync();
        }

        public Uri Address { get; }

        /// <summary>The first line of every request.</summary>
        public IReadOnlyCollection<string> Asked => _asked;

        public static AskingProxy Start()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            return new AskingProxy(listener);
        }

        public async ValueTask DisposeAsync()
        {
            await _stopping.CancelAsync();

            try
            {
                await _serving.WaitAsync(TestDefaults.InProcessHang);
            }
            catch (Exception failure) when (failure is OperationCanceledException or SocketException)
            {
                // The stop is how the loop ends.
            }

            // After the loop, which would otherwise ask a listener that has stopped for the next client.
            _listener.Stop();
            _stopping.Dispose();
        }

        private async Task ServeAsync()
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync(_stopping.Token);

                try
                {
                    await AnswerAsync(client.GetStream());
                }
                catch (IOException)
                {
                    // The installer hung up first, which is its right.
                }
            }
        }

        private async Task AnswerAsync(NetworkStream stream)
        {
            var buffer = new byte[8_192];
            var request = new StringBuilder();

            while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer, _stopping.Token);

                if (read is 0)
                {
                    return;
                }

                _ = request.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }

            _asked.Enqueue(request.ToString().Split("\r\n")[0]);

            await stream.WriteAsync(
                "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"test\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(),
                _stopping.Token);
        }
    }
}
