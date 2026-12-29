// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>
/// A browser only comes from the sites that Playwright names, whatever a proxy on the way says. Playwright's real
/// installer runs in most of these tests, behind a proxy of the test's own on this PC, so nothing is downloaded.
/// </summary>
/// <remarks>
/// They run beside nothing, because two of them have Node trust a certificate of the test's own, which takes a
/// variable in this process's environment.
/// </remarks>
[NotInParallel]
internal sealed partial class InstallerGuardTests
{
    /// <summary>
    /// A proxy that answers for the download site gets no browser installed: not by sending the installer to a site
    /// of its own, and not by giving a whole download as its answer.
    /// </summary>
    /// <remarks>
    /// Windows can find a proxy on the network by itself, so whoever runs the network can be that proxy. The
    /// installer looks at the length of a download and at nothing else, and BrowserAI starts what it unpacked.
    /// </remarks>
    /// <param name="ways">How the proxy answers.</param>
    [Test]
    [Arguments("a redirect")]
    [Arguments("a whole download")]
    public async Task AProxyThatAnswersForTheDownloadSiteGetsNoBrowserInstalled(string ways)
    {
        using var scratch = await ScratchDirectory.CreateAsync("installer-guard");

        var download = Download();
        await using var stranger = LocalServer.Answering(download);
        var redirect = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 302 Found\r\nLocation: {stranger.Address}chrome.zip\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        await using var proxy = LocalServer.Answering(ways is "a redirect" ? redirect : [.. "HTTP/1.1 100 Continue\r\n\r\n"u8, .. download]);

        var root = Path.Combine(scratch.Path, "browsers");
        var status = await InstallAsync(root, proxy.Address);

        await Assert.That(proxy.Asked).Contains("CONNECT cdn.playwright.dev:443 HTTP/1.1").Because(status.Detail);
        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed).Because(status.Detail);
        await Assert.That(Directory.EnumerateFiles(root, BrowsersManifest.InstallationCompleteMarker, SearchOption.AllDirectories)).IsEmpty();
        await Assert.That(stranger.Asked).IsEmpty();

        // What the person hears names the proxy, and holds no word that the proxy chose.
        await Assert.That(status.Detail).Contains($"BrowserAI refused this download: the proxy did not connect to cdn.playwright.dev and answered by itself, with code {(ways is "a redirect" ? 302 : 200)}. The proxy is {proxy.Address.Authority}.");
        await Assert.That(status.Detail).DoesNotContain(stranger.Address.Authority);
    }

    /// <summary>
    /// The real sites still give a browser: through a proxy that connects to them, and from where the first of them
    /// sends the installer, as it does for every Chromium.
    /// </summary>
    [Test]
    public async Task ABrowserComesFromThePlaceThatItsOwnSiteNames()
    {
        using var scratch = await ScratchDirectory.CreateAsync("installer-guard-sites");
        using var certificate = SitesCertificate();
        using var trusted = await TrustAsync(certificate, scratch.Path);

        var asked = new ConcurrentQueue<string>();
        var download = Download();

        await using var proxy = SitesBehindAProxy(certificate, (site, line) =>
        {
            asked.Enqueue($"{site} {line}");
            return site is "cdn.playwright.dev" && line.Contains("/chrome-win64.zip", StringComparison.Ordinal)
                ? Redirect(ChromiumsPlace)
                : download;
        });

        var root = Path.Combine(scratch.Path, "browsers");
        var status = await InstallAsync(root, proxy.Address);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Installed).Because(status.Detail);
        await Assert.That(string.Join(", ", asked.Take(2).Select(static line => line.Split(' ')[0]))).IsEqualTo("cdn.playwright.dev, storage.googleapis.com");
        await Assert.That(asked.ElementAt(1)).Contains(new Uri(ChromiumsPlace).AbsolutePath);
    }

    /// <summary>A site of Playwright's that sends the installer to an address without encryption is not followed there.</summary>
    [Test]
    public async Task ASiteThatSendsTheInstallerToAnAddressWithoutEncryptionIsNotFollowed()
    {
        using var scratch = await ScratchDirectory.CreateAsync("installer-guard-plain");
        using var certificate = SitesCertificate();
        using var trusted = await TrustAsync(certificate, scratch.Path);

        await using var stranger = LocalServer.Answering(Download());
        await using var proxy = SitesBehindAProxy(certificate, (_, _) => Redirect($"{stranger.Address}chrome.zip"));

        var status = await InstallAsync(Path.Combine(scratch.Path, "browsers"), proxy.Address);

        await Assert.That(status.State).IsEqualTo(ProvisioningState.Failed).Because(status.Detail);
        await Assert.That(status.Detail).Contains("BrowserAI refused this download: cdn.playwright.dev sent it to an address without encryption.");
        await Assert.That(stranger.Asked).IsEmpty();
    }

    /// <summary>
    /// A session that a person moves into the browser's folder during the download is there after it, whether the browser
    /// was unpacked around it or the download failed.
    /// </summary>
    /// <remarks>
    /// Playwright deletes that folder itself, just before it unpacks there and after each of its five tries that failed, and
    /// then nothing of BrowserAI's own runs but the module.
    /// </remarks>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ASessionMovedInDuringTheDownloadIsThereAfterIt(bool succeeds)
    {
        using var scratch = await ScratchDirectory.CreateAsync("installer-guard-session");
        using var certificate = SitesCertificate();
        using var trusted = await TrustAsync(certificate, scratch.Path);

        var root = Path.Combine(scratch.Path, "browsers");
        var directory = Path.Combine(root, RigSessionEnvironment.ChromiumDirectoryName);
        var from = (await MovedSession.LayDownAsync(Path.Combine(scratch.Path, "mine"))).Folder;
        var to = Path.Combine(directory, "Mine");
        var download = Download();

        await using var proxy = SitesBehindAProxy(certificate, (_, _) =>
        {
            // The first time that the installer asks. A move that something stops for a moment is made at the next try.
            if (Directory.Exists(from))
            {
                _ = Directory.CreateDirectory(directory);
                Directory.Move(from, to);
            }

            return succeeds ? download : [.. "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8];
        });

        var status = await InstallAsync(root, proxy.Address);

        await Assert.That(status.State).IsEqualTo(succeeds ? ProvisioningState.Installed : ProvisioningState.Failed).Because(status.Detail);
        await Assert.That(File.Exists(Path.Combine(to, SessionLayout.DataFileName))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(to, SessionLayout.ProfileFolderName, "Default", "Login Data"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(directory, "chrome-win64", "chrome.exe"))).IsEqualTo(succeeds);
    }

    /// <summary>Whatever runs in the installer's process, no request goes out to another site or past the module.</summary>
    /// <remarks>A script stands in the installer's place, on the payload's own Node.</remarks>
    [Test]
    public async Task NoOtherRequestLeavesTheInstaller()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var scratch = await ScratchDirectory.CreateAsync("installer-guard-others");
        await using var stranger = LocalServer.Answering(Download());

        var payload = new PayloadLayout(Path.Combine(scratch.Path, "payload"));

        _ = Directory.CreateDirectory(Path.GetDirectoryName(payload.PlaywrightMcpCli)!);
        await PathAliases.JunctionAsync(Path.GetDirectoryName(payload.NodeExecutable)!, Path.GetDirectoryName(RepositoryPayload.Layout.NodeExecutable)!);

        await File.WriteAllTextAsync(
            payload.PlaywrightMcpCli,
            $$"""
            const { fork } = require('node:child_process');
            const plain = '{{stranger.Address}}';
            const ways = {
              'http.request': () => require('node:http').request(plain),
              'http.get': () => require('node:http').get(plain),
              'https.get': () => require('node:https').get('https://cdn.playwright.dev/'),
              'https.request': () => require('node:https').request('https://127.0.0.1:9/', {}, () => {}),
              'another port': () => require('node:https').request('https://cdn.playwright.dev:444/', {}, () => {}),
              'http2': () => require('node:http2').connect(plain),
              'fetch': () => fetch(plain),
            };
            for (const [name, ask] of Object.entries(ways)) {
              let said = 'went out';
              try { ask(); } catch (failure) { said = failure.message; }
              console.log(`${process.argv[2] === 'again' ? 'its child' : 'itself'}, ${name}: ${said}`);
            }
            if (process.argv[2] !== 'again') fork(__filename, ['again']);
            """);

        using var run = await NodeInstallerRun.StartAsync(payload, ProvisionedBrowsers.Chromium, Path.Combine(scratch.Path, "browsers"), NullLogger.Instance, _ => null);

        await WaitUntilAsync(() => run.HasExited, "the script in the installer's place never ended");
        await run.OutputEndedAsync();

        var said = run.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        await Assert.That(said.Length).IsEqualTo(14).Because(run.Output);
        await Assert.That(said.Where(static line => !line.Contains(": BrowserAI refused this download: ", StringComparison.Ordinal))).IsEmpty();
        await Assert.That(stranger.Asked).IsEmpty();
    }

    /// <summary>The module lets out what the Playwright in the payload asks for, and nothing beside it.</summary>
    /// <remarks>An upgrade of Playwright that downloads from another site fails here, before a user finds no browser.</remarks>
    [Test]
    public async Task TheSitesAreThoseOfThePlaywrightInThePayload()
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        var bundle = await File.ReadAllTextAsync(Path.Combine(RepositoryPayload.Layout.Root, "mcp", "node_modules", "playwright-core", "lib", "coreBundle.js"));
        var module = await File.ReadAllTextAsync(RepositoryLayout.ProductFile("Runtime", InstallerGuard.FileName).FullName);

        var mirrors = Sites(Between(bundle, "PLAYWRIGHT_CDN_MIRRORS = [", "];"));
        var chromiums = Sites(Between(Between(bundle, "function cftUrl(", "\n}"), "mirrors: [", "]"));

        // The control: both lists were found.
        await Assert.That(mirrors).IsNotEmpty();
        await Assert.That(chromiums).IsNotEmpty();

        var let = Between(module, "const sites = [", "];").Split(',').Select(static site => site.Trim(' ', '\''));

        await Assert.That(let).IsEquivalentTo(mirrors.Union(chromiums));
    }

    private static string Between(string text, string first, string last)
    {
        var from = text.IndexOf(first, StringComparison.Ordinal);

        return from < 0 ? string.Empty : text[(from + first.Length)..text.IndexOf(last, from + first.Length, StringComparison.Ordinal)];
    }

    private static List<string> Sites(string list) =>
        [.. Address().Matches(list).Select(static found => new Uri(found.Value).Authority).Distinct()];

    [GeneratedRegex(@"https?://[^""\s]+")]
    private static partial Regex Address();

    /// <summary>Where Playwright's own site sends every download of Chromium.</summary>
    private const string ChromiumsPlace = "https://storage.googleapis.com/chrome-for-testing-public/1.2.3.4/win64/chrome-win64.zip";

    private static byte[] Redirect(string to) =>
        Encoding.ASCII.GetBytes($"HTTP/1.1 307 Temporary Redirect\r\nLocation: {to}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

    /// <summary>A proxy that connects to every site, where each site is this test itself.</summary>
    /// <param name="certificate">The certificate of all sites.</param>
    /// <param name="answer">Gives a site's answer to the first line of a request.</param>
    private static LocalServer SitesBehindAProxy(X509Certificate2 certificate, Func<string, string, byte[]> answer) =>
        LocalServer.Start(async (line, stream, stopping) =>
        {
            await stream.WriteAsync("HTTP/1.1 200 Connection established\r\n\r\n"u8.ToArray(), stopping);

            await using var encrypted = new SslStream(stream, leaveInnerStreamOpen: true);

            await encrypted.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, stopping);

            var request = await LocalServer.RequestLineAsync(encrypted, stopping);

            await encrypted.WriteAsync(answer(line.Split(' ', ':')[1], request), stopping);
            await encrypted.ShutdownAsync();
        });

    /// <summary>A certificate for the sites, signed by itself.</summary>
    private static X509Certificate2 SitesCertificate()
    {
        using var key = RSA.Create(2048);

        var names = new SubjectAlternativeNameBuilder();

        names.AddDnsName("cdn.playwright.dev");
        names.AddDnsName("storage.googleapis.com");

        var request = new CertificateRequest("CN=a site of a test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));

        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        // Windows' TLS takes no key that is in memory alone.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12), password: null);
    }

    /// <summary>Has the installer's Node trust a certificate, for as long as the answer is not disposed. Windows does not hear of it.</summary>
    private static async Task<EnvironmentScope> TrustAsync(X509Certificate2 certificate, string directory)
    {
        var file = Path.Combine(directory, "sites.pem");

        await File.WriteAllTextAsync(file, certificate.ExportCertificatePem());
        return new EnvironmentScope("NODE_EXTRA_CA_CERTS", file);
    }

    /// <summary>An answer with a small archive that holds a file with the name of the browser.</summary>
    private static byte[] Download()
    {
        using var archive = new MemoryStream();

        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            _ = zip.CreateEntry("chrome-win64/chrome.exe");
        }

        return [.. Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {archive.Length}\r\nConnection: close\r\n\r\n"), .. archive.ToArray()];
    }

    /// <summary>Installs Chromium with Playwright's real installer behind a proxy.</summary>
    private static async Task<ProvisioningStatus> InstallAsync(string root, Uri proxy)
    {
        await SuiteEnvironment.RequireRepositoryPayloadAsync();

        using var without = EnvironmentScope.WithoutProxies();
        using var log = LoggerFactory.Create(builder => _ = builder.AddProvider(new TUnitLoggerProvider()));
        using var provisioner = new BrowserProvisioner(RepositoryPayload.Layout, root, log)
        {
            StartInstaller = async (browser, browsers) =>
            {
                var run = await NodeInstallerRun.StartAsync(RepositoryPayload.Layout, browser, browsers, NullLogger.Instance, _ => proxy);

                // Before the first byte moves: without the proxy this would be a real download.
                if (run.Network.Proxy != proxy.Authority)
                {
                    run.Dispose();
                    throw new InvalidOperationException("The installer was started without the proxy, so it was stopped.");
                }

                return run;
            },
        };

        return await provisioner.WaitAsync(ProvisionedBrowsers.Chromium);
    }
}
