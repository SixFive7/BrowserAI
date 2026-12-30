// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.RegularExpressions;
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
internal sealed partial record InstallerNetwork
{
    /// <summary>Makes Node trust the certificates of Windows beside its own.</summary>
    public const string SystemCertificatesVariable = "NODE_USE_SYSTEM_CA";

    /// <summary>The variable Playwright's download takes its proxy from, and the one a person sets for a proxy with a password.</summary>
    public const string ProxyVariable = "HTTPS_PROXY";

    /// <summary>The variable it falls back to.</summary>
    private const string ProxyForAllVariable = "ALL_PROXY";

    /// <summary>The variable that names the sites which are reached without the proxy.</summary>
    private const string ExceptionsVariable = "NO_PROXY";

    /// <summary>What <see cref="InstallerGuard"/> says when a proxy wants to know who is asking.</summary>
    private const string SignInWanted = "answered by itself, with code 407";

    /// <summary>How to write a name or a password that has one of the characters an address uses itself.</summary>
    private const string PercentSigns = @"In the name and the password, write # as %23, / as %2F, ? as %3F, \ as %5C, @ as %40, : as %3A and % as %25.";

    /// <summary>What stands in the place of what is not repeated.</summary>
    private const string LeftOut = "(left out)";

    /// <summary>
    /// The sites that a download comes from: Playwright's own two, and after the first the one where that sends every
    /// Chromium. Windows can have another way out for each of them.
    /// </summary>
    public static IReadOnlyList<string> DownloadSites { get; } = ["cdn.playwright.dev", "storage.googleapis.com", "playwright.download.prss.microsoft.com"];

    /// <summary>An installer that goes out without a proxy.</summary>
    public static InstallerNetwork Direct { get; } = new();

    /// <summary>What the installer's environment gets for this.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Variables { get; private init; } = [new(SystemCertificatesVariable, "1")];

    /// <summary>The proxy the installer uses, as a host and a port and never with a password, or <see langword="null"/> without one.</summary>
    public string? Proxy { get; private init; }

    /// <summary>The proxy Windows is set to when the installer cannot use that kind, otherwise <see langword="null"/>.</summary>
    public string? OfNoUse { get; private init; }

    /// <summary>The variable whose proxy cannot be read as an address, or <see langword="null"/>.</summary>
    private string? Unreadable { get; init; }

    /// <summary>The proxy as the environment has it, with a password when it has one, or <see langword="null"/>. Never said or logged.</summary>
    private string? Given { get; init; }

    /// <summary>Finds the way out for one install.</summary>
    /// <remarks>
    /// <para>
    /// A proxy in the environment wins, because somebody chose it for programs like this one. Windows is
    /// asked on a thread of its own: with a proxy script it may have to fetch and run that first.
    /// </para>
    /// <para>
    /// Playwright looks for a proxy again at each redirect, so every site that Windows reaches without one becomes an
    /// exception. The environment holds one proxy: where Windows names two, the first serves both.
    /// </para>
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

        // In the order in which Playwright's download looks.
        foreach (var variable in (string[])[ProxyVariable, ProxyForAllVariable])
        {
            if (environment.TryGetValue(variable, out var given) && !string.IsNullOrWhiteSpace(given))
            {
                return Through(variable, given);
            }
        }

        var ways = new List<(string Site, Uri? Proxy)>();

        try
        {
            using var asking = new DedicatedThread("BrowserAI Windows proxy");

            foreach (var site in DownloadSites)
            {
                var proxy = await asking.RunAsync(() => (windowsProxyFor ?? WindowsProxyFor)(new Uri($"https://{site}/")))
                    .WaitAsync(SessionTimes.WindowsProxyAnswer).ConfigureAwait(false);

                ways.Add((site, proxy));
            }
        }
#pragma warning disable CA1031 // What Windows did say holds, and without any answer the installer goes out by itself.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            ProvisioningLog.WindowsProxyIsUnknown(logger, failure);
        }

        var direct = ways.Where(static way => way.Proxy is null).Select(static way => way.Site);
        var network = Through(
            ways.Select(static way => way.Proxy).FirstOrDefault(static proxy => proxy is not null),
            environment.GetValueOrDefault(ExceptionsVariable) is { Length: > 0 } own ? direct.Prepend(own) : direct);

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
    /// <param name="proxy">The proxy, or <see langword="null"/>.</param>
    /// <param name="exceptions">What is reached without it, as <c>NO_PROXY</c> has it. Nothing at all stands for no exceptions.</param>
    private static InstallerNetwork Through(Uri? proxy, IEnumerable<string> exceptions) =>
        proxy switch
        {
            null => Direct,
            _ when proxy.Scheme == Uri.UriSchemeHttp || proxy.Scheme == Uri.UriSchemeHttps => new InstallerNetwork
            {
                Variables = [.. Direct.Variables, new(ProxyVariable, proxy.AbsoluteUri), new(ExceptionsVariable, string.Join(',', exceptions))],
                Proxy = proxy.Authority,
            },
            _ => new InstallerNetwork { OfNoUse = $"{proxy.Scheme}://{proxy.Authority}" },
        };

    /// <summary>The way out through the proxy that a variable names.</summary>
    /// <remarks>
    /// A name or a password with a character that an address uses itself moves the end of the host, and then a part of
    /// the password stands where the port does. So a value with a sign-in counts as an address only when the sign-in
    /// was found in it.
    /// </remarks>
    private static InstallerNetwork Through(string variable, string given) =>
        Uri.TryCreate(given.Contains("://", StringComparison.Ordinal) ? given : $"http://{given}", UriKind.Absolute, out var address)
        && (!given.Contains('@', StringComparison.Ordinal) || (address.UserInfo.Length > 0 && !BarePercentSign().IsMatch(given)))
            ? new InstallerNetwork { Given = given, Proxy = address.Authority }
            : new InstallerNetwork { Given = given, Proxy = $"in {variable}", Unreadable = variable };

    /// <summary>What the installer wrote, without a password and without words that somebody on the network chose.</summary>
    /// <remarks>
    /// All of it goes to an AI and into the log. Node prints an address that it cannot read, whole. And the error of
    /// a download holds what was answered, which an AI would read as BrowserAI's own words.
    /// </remarks>
    /// <param name="output">Everything the installer wrote.</param>
    public string Quotable(string output)
    {
        ArgumentNullException.ThrowIfNull(output);

        if (Given?.Trim() is { } given && given.Contains('@', StringComparison.Ordinal))
        {
            // Node prints two backslashes for one.
            output = output
                .Replace(given.Replace(@"\", @"\\", StringComparison.Ordinal), LeftOut, StringComparison.Ordinal)
                .Replace(given, LeftOut, StringComparison.Ordinal);
        }

        return Answered().Replace(SignIn().Replace(output, $"//{LeftOut}@"), LeftOut);
    }

    /// <summary>What a failed install adds when the way out is the reason, or <see langword="null"/>.</summary>
    /// <param name="output">Everything the installer wrote.</param>
    public string? Explain(string output)
    {
        ArgumentNullException.ThrowIfNull(output);

        return OfNoUse is { } unused
            ? $"Windows is set to the proxy {unused}, and the installer can use only an HTTP proxy. If your network has one, set the environment variable {ProxyVariable} of your Windows account to it, as http://host:port, and sign out of Windows and in again."
            : Unreadable is { } variable
                ? $"The proxy in {variable} is not an address of the form http://name:password@host:port. {PercentSigns}"
                : Proxy is { } proxy && output.Contains(SignInWanted, StringComparison.Ordinal)
                    ? $"The proxy {proxy} asks for a sign-in, and the installer cannot use the one of Windows. If the proxy takes a name and a password, set the environment variable {ProxyVariable} of your Windows account to http://name:password@{proxy}, and sign out of Windows and in again. {PercentSigns}"
                    : InstallerGuard.RefusalIn(output) is { } refusal
                        ? refusal + (Proxy is { } between ? $" The proxy is {between}. Whoever manages it can let the download through, or the PC can use another network." : string.Empty)
                        : null;
    }

    /// <summary>The sign-in of an address, up to the last sign before the host.</summary>
    [GeneratedRegex(@"//\S*@", RegexOptions.CultureInvariant)]
    private static partial Regex SignIn();

    /// <summary>What a server or a proxy answered, in the two errors that hold it. It can have quotation marks and line breaks of its own.</summary>
    [GeneratedRegex(@"(?<=returned code \d+ body ').*(?='\. URL: )|(?<=from proxy CONNECT response: "").*(?=""\s*$)", RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Answered();

    /// <summary>A percent sign that begins no written character. Playwright's download stops at one.</summary>
    [GeneratedRegex("%(?![0-9A-Fa-f]{2})", RegexOptions.CultureInvariant)]
    private static partial Regex BarePercentSign();

    /// <summary>The proxy Windows uses for an address, from the settings, their exceptions and a proxy script, or <see langword="null"/> for none.</summary>
    private static Uri? WindowsProxyFor(Uri address) => HttpClient.DefaultProxy.GetProxy(address);
}
