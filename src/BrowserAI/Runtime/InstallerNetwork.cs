// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Runtime;

/// <summary>How the browser installer reaches the internet: with Windows' certificates, and through Windows' proxy.</summary>
/// <remarks>
/// <para>
/// The installer looks at neither by itself. Playwright 1.67 takes a proxy from the environment only, and
/// Node 26 trusts only the certificates it brings, unless <see cref="SystemCertificatesVariable"/> is set.
/// A PC behind a company proxy usually has both in Windows and nowhere else.
/// </para>
/// <para>
/// The browsers need nothing of this. Chromium uses Windows' proxy and certificates, and so does
/// Playwright's Firefox: <c>playwright.cfg</c> of Firefox 162 switches
/// <c>security.enterprise_roots.enabled</c> on and leaves the proxy at Firefox's default, the system's.
/// </para>
/// </remarks>
internal sealed record InstallerNetwork
{
    /// <summary>Makes Node trust the certificates of Windows beside its own.</summary>
    public const string SystemCertificatesVariable = "NODE_USE_SYSTEM_CA";

    /// <summary>The variable Playwright's download takes its proxy from, and the one a person sets for a proxy with a password.</summary>
    public const string ProxyVariable = "HTTPS_PROXY";

    /// <summary>The variable it falls back to.</summary>
    private const string ProxyForAllVariable = "ALL_PROXY";

    /// <summary>What <see cref="InstallerGuard"/> says when a proxy wants to know who is asking.</summary>
    private const string SignInWanted = "answered by itself, with code 407";

    /// <summary>The first of Playwright's mirrors. Windows can have another proxy per address, so it is asked about this one.</summary>
    public static Uri DownloadSite { get; } = new("https://cdn.playwright.dev/");

    /// <summary>An installer that goes out without a proxy.</summary>
    public static InstallerNetwork Direct { get; } = new();

    /// <summary>What the installer's environment gets for this.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Variables { get; private init; } = [new(SystemCertificatesVariable, "1")];

    /// <summary>The proxy the installer uses, as a host and a port and never with a password, or <see langword="null"/> without one.</summary>
    public string? Proxy { get; private init; }

    /// <summary>The proxy Windows is set to when the installer cannot use that kind, otherwise <see langword="null"/>.</summary>
    public string? OfNoUse { get; private init; }

    /// <summary>Finds the way out for one install.</summary>
    /// <remarks>
    /// A proxy in the environment wins, because somebody chose it for programs like this one. Windows is
    /// asked on a thread of its own: with a proxy script it may have to fetch and run that first.
    /// </remarks>
    /// <param name="environment">The environment the installer gets without this.</param>
    /// <param name="logger">Told what was found.</param>
    /// <param name="windowsProxyFor">Windows' proxy for an address, by default what Windows is set to.</param>
    /// <returns>The way out.</returns>
    public static async Task<InstallerNetwork> ReadAsync(
        IReadOnlyDictionary<string, string> environment,
        ILogger logger,
        Func<Uri, Uri?>? windowsProxyFor = null)
    {
        ArgumentNullException.ThrowIfNull(environment);

        if (GivenIn(environment) is { } given)
        {
            return new InstallerNetwork { Proxy = Named(given) };
        }

        Uri? proxy;

        try
        {
            using var asking = new DedicatedThread("BrowserAI Windows proxy");

            proxy = await asking.RunAsync(() => (windowsProxyFor ?? WindowsProxyFor)(DownloadSite))
                .WaitAsync(SessionTimes.WindowsProxyAnswer).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Without an answer the installer goes out as it did before anybody asked.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            ProvisioningLog.WindowsProxyIsUnknown(logger, failure);
            return Direct;
        }

        var network = Through(proxy);

        if (network.Proxy is { } used)
        {
            ProvisioningLog.ThroughWindowsProxy(logger, used);
        }
        else if (network.OfNoUse is { } unused)
        {
            ProvisioningLog.WindowsProxyIsOfNoUse(logger, unused);
        }

        return network;
    }

    /// <summary>The way out through the proxy Windows named, or without one.</summary>
    /// <remarks>
    /// The proxy goes along with its scheme. Playwright puts the address's own scheme before a value without
    /// one, and would then speak TLS to a proxy that speaks plain HTTP.
    /// </remarks>
    internal static InstallerNetwork Through(Uri? proxy) =>
        proxy switch
        {
            null => Direct,
            _ when proxy.Scheme == Uri.UriSchemeHttp || proxy.Scheme == Uri.UriSchemeHttps => new InstallerNetwork
            {
                Variables = [.. Direct.Variables, new(ProxyVariable, proxy.AbsoluteUri)],
                Proxy = proxy.Authority,
            },
            _ => new InstallerNetwork { OfNoUse = $"{proxy.Scheme}://{proxy.Authority}" },
        };

    /// <summary>What a failed install adds when the way out is the reason, or <see langword="null"/>.</summary>
    /// <param name="output">Everything the installer wrote.</param>
    public string? Explain(string output)
    {
        ArgumentNullException.ThrowIfNull(output);

        return OfNoUse is { } unused
            ? $"Windows is set to the proxy {unused}, and the installer can use only an HTTP proxy. If your network has one, set the environment variable {ProxyVariable} of your Windows account to it, as http://host:port, and sign out of Windows and in again."
            : Proxy is { } proxy && output.Contains(SignInWanted, StringComparison.Ordinal)
                ? $"The proxy {proxy} asks for a sign-in, and the installer cannot use the one of Windows. If the proxy takes a name and a password, set the environment variable {ProxyVariable} of your Windows account to http://name:password@{proxy}, and sign out of Windows and in again."
                : InstallerGuard.RefusalIn(output) is { } refusal
                    ? refusal + (Proxy is { } between ? $" The proxy is {between}. Whoever manages it can let the download through, or the PC can use another network." : string.Empty)
                    : null;
    }

    /// <summary>The proxy that the environment names for an https address, as Playwright's download reads it.</summary>
    private static string? GivenIn(IReadOnlyDictionary<string, string> environment) =>
        new[] { ProxyVariable, ProxyForAllVariable }
            .Select(name => environment.TryGetValue(name, out var value) ? value : null)
            .FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value));

    /// <summary>A proxy from the environment by its host and port. A value that is no address is not repeated, because it may hold a password.</summary>
    private static string Named(string proxy) =>
        Uri.TryCreate(proxy.Contains("://", StringComparison.Ordinal) ? proxy : $"http://{proxy}", UriKind.Absolute, out var address)
            ? address.Authority
            : $"in {ProxyVariable}";

    /// <summary>The proxy Windows uses for an address, from the settings, their exceptions and a proxy script, or <see langword="null"/> for none.</summary>
    private static Uri? WindowsProxyFor(Uri address) => HttpClient.DefaultProxy.GetProxy(address);
}
