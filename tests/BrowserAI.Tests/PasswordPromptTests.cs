// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;
using Microsoft.Extensions.Logging.Abstractions;

namespace BrowserAI.Tests;

/// <summary>The browser never offers to save a password, because a caller cannot answer the offer.</summary>
/// <remarks>
/// <para>
/// After a sign-in POST Chromium opens a top-level window over the page. It is not in the
/// accessibility snapshot, so an agent cannot see or close it.
/// </para>
/// <para>
/// A test that no window opened also passes when no browser started. So a control child without the
/// switches runs beside the product's child and has to show the window, and the product's child is
/// read only after that. The control signs in when the product's child shows the page behind its own
/// sign-in, so the product's child has had longer. Chromium 154 opens the window headless too, so
/// nothing shows on the screen. See <c>internals/facts/chromium.md</c>.
/// </para>
/// </remarks>
internal sealed class PasswordPromptTests
{
    private static readonly TimeSpan LaunchPatience = TestDefaults.BrowserHang;

    /// <summary>
    /// A sign-in POST opens a window in a child launched without the switches and none in one launched
    /// with them.
    /// </summary>
    /// <remarks>
    /// Windows are compared by handle and only for processes in the child's own job: other programs
    /// open and close windows all the time, and a count stays the same when one closes and another
    /// opens. The failure message names the window's class and title and the test asserts neither,
    /// because which window Chromium opens is upstream's choice.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]
    public async Task NoWindowOpensOnASignInPostAndAControlChildProvesTheProbeCanSeeOne()
    {
        await SuiteEnvironment.RequireProvisionedChromiumAsync();

        using var scratch = await ScratchDirectory.CreateAsync("password-prompt");
        using var site = LoginSite.Start();

        // Declared before the children, so that it is released after them: a browser whose session guard
        // nobody holds is a stray to every sweeper on this PC.
        await using var guards = new SessionGuards();

        await using var product = await StartAsync(scratch, "product", withArguments: true, guards);
        await using var control = await StartAsync(scratch, "control", withArguments: false, guards);

        // The control's configuration is asserted: a control that kept the switches would show no window
        // either. The session's language comes after BrowserAI's own switches.
        await Assert.That(await ArgumentsOfAsync(product))
            .IsEquivalentTo([.. BrowserConfiguration.ChromiumArguments, BrowserConfiguration.AcceptLanguageSwitch + BrowserConfiguration.HostLocale]);
        await Assert.That(await ArgumentsOfAsync(control)).DoesNotContain("--enable-automation");

        // By its own name as well: the list above comes from the product, so a switch that the product lost is in neither.
        await Assert.That(await ArgumentsOfAsync(product)).Contains("--enable-automation");

        // The browsers are up before anything is counted. A child answers `initialize` without starting
        // a browser, so every window of the browser would count as new otherwise.
        await NavigateAsync(product, site, "product");
        await NavigateAsync(control, site, "control");

        var productBefore = WindowsOf(product);

        await SignInAsync(product, site, "product");

        // Read here and not before the product's sign-in, so that a window the control opened late for another reason is
        // not taken for the one its sign-in opens.
        var controlBefore = WindowsOf(control);
        var signsIn = Stopwatch.StartNew();

        await SignInAsync(control, site, "control");

        // The control is the clock: the product's child is read once the control has its window, and it was behind its
        // sign-in before the control began. LaunchPatience is a hang detector only.
        var appeared = await NewWindowAsync(control, controlBefore, LaunchPatience);

        await (TestContext.Current?.OutputWriter.WriteLineAsync(
            $"The control had its window {signsIn.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)} s after it began to sign in: {string.Join("; ", appeared.Select(Named))}") ?? Task.CompletedTask);

        await Assert.That(appeared.Count)
            .IsGreaterThan(0)
            .Because("the control child launched WITHOUT --enable-automation and must show the password prompt; no new window means this probe cannot see one and the product arm below proves nothing");

        var leaked = WindowsOf(product).Except(productBefore).ToList();

        await Assert.That(string.Join(
            Environment.NewLine,
            leaked.Select(static window => $"the product child opened a window: {Named(window)}")))
            .IsEmpty()
            .Because($"a sign-in POST must open nothing in front of the caller; the control opened {appeared.Count.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>The Firefox preference that suppresses the same prompt reaches the running child.</summary>
    /// <remarks>
    /// It asks the child's own resolved configuration, because upstream's <c>loadConfig</c> drops a key
    /// it does not know in silence. It does not assert the behaviour: Firefox 156 shows no prompt on a
    /// fresh profile without the preference either, so such a test could never fail.
    /// </remarks>
    [Test]
    [Property("Ring", "Browser")]

    // The key every test with a real Firefox carries: one in FirefoxTests asserts that no Firefox
    // appears while it runs.
    [NotInParallel("stray-sweep")]
    public async Task TheFirefoxRememberSignonsPreferenceReachesTheChild()
    {
        await SuiteEnvironment.RequireProvisionedFirefoxAsync();

        using var scratch = await ScratchDirectory.CreateAsync("password-prompt-firefox");

        // Held for the child's life, for the reason SessionGuards gives.
        await using var guards = new SessionGuards();

        await using var child = await StartAsync(scratch, "firefox", withArguments: true, guards, ProvisionedBrowsers.Firefox);

        var resolved = await ResolvedConfigAsync(child);
        var prefs = resolved["browser"]?["launchOptions"]?["firefoxUserPrefs"];

        await Assert.That(prefs).IsNotNull();
        await Assert.That((bool?)prefs![FirefoxProfile.RememberSignonsPreference]).IsFalse();

        // The preference beside it, so that a generator that replaces one by the other fails.
        await Assert.That((bool?)prefs[FirefoxProfile.RestartRegistrationPreference]).IsFalse();
    }

    /// <summary>Starts one child against its own session, the way the product launches one.</summary>
    /// <param name="scratch">Where the session and the config file live.</param>
    /// <param name="label">The session's directory name.</param>
    /// <param name="withArguments">Whether the generated config keeps its Chromium switches.</param>
    /// <param name="guards">Holds this session's guard for the life of the child.</param>
    /// <param name="browser">The family.</param>
    /// <returns>A started raw client.</returns>
    private static async Task<RawStdioClient> StartAsync(
        ScratchDirectory scratch,
        string label,
        bool withArguments,
        SessionGuards guards,
        string browser = ProvisionedBrowsers.Chromium)
    {
        var session = await NewSessionAsync(scratch, label, browser, guards);
        var config = BrowserConfiguration.ForSession(session, headed: false, browser, transcript: false, RunOptions.Default);
        var configFile = Path.Combine(scratch.Path, $"playwright-mcp-{label}.json");

        if (!withArguments)
        {
            // The control is the product's own config with the switches taken out, so that the two children
            // differ in that one thing only.
            var stripped = JsonNode.Parse(config.Json)?.AsObject()
                ?? throw new InvalidOperationException("the generated configuration is not a JSON object");

            _ = (stripped["browser"]?["launchOptions"]?.AsObject()?.Remove("args"));
            config = config with { Json = System.Text.Encoding.UTF8.GetBytes(stripped.ToJsonString()) };
        }

        var options = await ChildLaunch.CreateAsync(
            RepositoryPayload.Layout,
            BrowserAiPaths.BrowsersDirectory,
            scratch.Path,
            configFile,
            config);

        var child = await RawStdioClient.StartAsync(
            options.Command,
            options.Arguments,
            options.WorkingDirectory,
            options.Environment,
            LaunchPatience);

        try
        {
            _ = await child.InitializeAsync("2025-11-25");
            return child;
        }
        catch
        {
            // Nobody else has it yet, and its job would outlive the test.
            await child.DisposeAsync();
            throw;
        }
    }

    /// <summary>Navigates to a child's own login form, which is also what starts the browser.</summary>
    private static async Task NavigateAsync(RawStdioClient child, LoginSite site, string name) =>
        _ = await CallOkAsync(child, "browser_navigate", new JsonObject { ["url"] = site.UrlFor(name) });

    /// <summary>Signs a child in at its own form, and waits until its browser shows the whole page behind that.</summary>
    private static async Task SignInAsync(RawStdioClient child, LoginSite site, string name)
    {
        var submitted = await EvaluateAsync(
            child,
            name,
            "() => { document.querySelector('#username').value = 'probe-user';"
                + " document.querySelector('#password').value = 'Sup3rSecret!probe';"
                + " document.querySelector('form').submit(); return 'submitted'; }");

        await WaitUntilAsync(
            async () => (await EvaluateAsync(child, name, "() => document.readyState + ' ' + document.title")).Contains($"complete {LoginSite.SignedIn}", StringComparison.Ordinal),
            $"the {name} child never showed the page behind its sign-in, and the form's own answer was: {submitted}",
            LaunchPatience);

        await Assert.That(site.PostsFrom(name)).IsEqualTo(1).Because($"the {name} child signs in once, and without a POST there is no prompt to see");
    }

    /// <summary>
    /// Runs a script in a child's page and gives the text of the answer. A page that goes on to another address while
    /// Playwright asks it for its title gives an error, and the script has run by then, so that answer counts as well.
    /// </summary>
    private static async Task<string> EvaluateAsync(RawStdioClient child, string name, string script)
    {
        var answer = await CallAsync(child, "browser_evaluate", new JsonObject { ["function"] = script });

        return (bool?)answer["isError"] is true && !AskedAgain.ThePageWentOn(answer)
            ? throw new InvalidOperationException($"the {name} child could not run a script in its page: {LinesOf(answer)}")
            : LinesOf(answer);
    }

    /// <summary>A window's handle, class and title, for a person who reads the output.</summary>
    private static string Named(nint window) =>
        $"handle 0x{window.ToString("X", CultureInfo.InvariantCulture)}, class '{TopLevelWindows.ClassNameOf(window)}', title '{MessageWindows.TitleOf(window)}'";

    /// <summary>The Chromium switches in the child's own resolved configuration, empty when the key is absent.</summary>
    private static async Task<IReadOnlyList<string>> ArgumentsOfAsync(RawStdioClient child)
    {
        var resolved = await ResolvedConfigAsync(child);

        return [.. (resolved["browser"]?["launchOptions"]?["args"]?.AsArray() ?? [])
            .Select(argument => (string?)argument ?? string.Empty)];
    }

    /// <summary>Every top-level window owned by a process inside this child's job.</summary>
    private static HashSet<nint> WindowsOf(RawStdioClient child)
    {
        var inTheJob = child.JobProcessIds().ToHashSet();

        return [.. TopLevelWindows.All().Where(window => inTheJob.Contains(TopLevelWindows.ProcessIdOf(window)))];
    }

    /// <summary>Waits until a child owns a window it did not own before; empty when none ever appears.</summary>
    /// <remarks>The limit is a hang detector, never a claim about speed.</remarks>
    private static async Task<List<nint>> NewWindowAsync(RawStdioClient child, HashSet<nint> before, TimeSpan patience)
    {
        List<nint> now = [];

        _ = await WaitForAsync(
            () =>
            {
                now = [.. WindowsOf(child).Except(before)];
                return now.Count > 0;
            },
            patience);

        return now;
    }

    /// <summary>A session directory whose guard is taken and held, see <see cref="SessionGuards"/>.</summary>
    private static async Task<SessionPath> NewSessionAsync(ScratchDirectory scratch, string label, string browser, SessionGuards guards)
    {
        var path = SessionPath.For(Path.Combine(scratch.Path, label));
        SessionFolders.Create(path);

        return await guards.TakeAsync(path, browser, $"password prompt {label}");
    }

    /// <summary>The session guards the children of one test hold, released when the test ends.</summary>
    /// <remarks>
    /// The stray sweep of every BrowserAI on this PC ends a browser whose session directory has a
    /// <c>browserai.lock</c> it can take itself, and the suite starts about a hundred BrowserAIs. So
    /// a guard that is not held costs the test its browser, and no <c>[NotInParallel]</c> key helps.
    /// </remarks>
    private sealed class SessionGuards : IAsyncDisposable
    {
        private readonly List<SessionLock> _held = [];

        /// <summary>Takes one session's guard and holds it.</summary>
        public async Task<SessionPath> TakeAsync(SessionPath path, string browser, string purpose)
        {
            var taken = await SessionLock.TryAcquireAsync(
                path,
                new SessionLockRequest { Browser = browser, Purpose = purpose },
                NullLogger.Instance);

            _held.Add(taken.Acquired
                ?? throw new InvalidOperationException(
                    $"the suite could not take the guard on '{path.FullPath}', so a browser launched into it would be a stray: {taken.Message}"));

            return path;
        }

        /// <summary>Releases every guard, after the children are gone.</summary>
        public async ValueTask DisposeAsync()
        {
            foreach (var held in _held)
            {
                await held.DisposeAsync();
            }

            _held.Clear();
        }
    }

    /// <summary>A local site with a login form for each child, which posts to its own address, and a count of the POSTs.</summary>
    /// <remarks>
    /// It answers a POST with a page without the form, because Chromium takes that for a sign-in that
    /// worked.
    /// </remarks>
    private sealed class LoginSite : IDisposable
    {
        /// <summary>The title of the page behind the sign-in.</summary>
        public const string SignedIn = "signed in";

        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _stopping = new();
        private readonly ConcurrentDictionary<string, int> _posts = new(StringComparer.Ordinal);
        private readonly string _url;

        private LoginSite(HttpListener listener, string url)
        {
            _listener = listener;
            _url = url;
        }

        /// <summary>The address of a child's form.</summary>
        public string UrlFor(string name) => _url + name;

        /// <summary>How often a child has sent its form.</summary>
        public int PostsFrom(string name) => _posts.GetValueOrDefault("/" + name);

        /// <summary>Binds a loopback port and starts answering.</summary>
        public static LoginSite Start()
        {
            for (var port = 54_100; port < 54_200; port++)
            {
                var listener = new HttpListener();
                listener.Prefixes.Add($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/");

                try
                {
                    listener.Start();
                }
                catch (HttpListenerException)
                {
                    listener.Close();
                    continue;
                }

                var site = new LoginSite(listener, $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/");
                _ = Task.Run(site.ServeAsync, CancellationToken.None);

                return site;
            }

            throw new InvalidOperationException("no loopback port between 54100 and 54199 could be bound");
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _stopping.Cancel();
            _listener.Close();
            _stopping.Dispose();
        }

        private async Task ServeAsync()
        {
            while (!_stopping.IsCancellationRequested)
            {
                HttpListenerContext context;

                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                var post = string.Equals(context.Request.HttpMethod, "POST", StringComparison.Ordinal);

                if (post)
                {
                    _ = _posts.AddOrUpdate(context.Request.Url!.AbsolutePath, 1, static (_, times) => times + 1);
                }

                // A form without an address posts to the one it came from.
                var body = Encoding.UTF8.GetBytes(post
                    ? $"<!doctype html><title>{SignedIn}</title><h1>{SignedIn}</h1>"
                    : "<!doctype html><title>BrowserAI password probe</title>"
                        + "<form method=\"post\">"
                        + "<input id=\"username\" name=\"username\" autocomplete=\"username\">"
                        + "<input id=\"password\" name=\"password\" type=\"password\" autocomplete=\"current-password\">"
                        + "<button id=\"go\" type=\"submit\">sign in</button></form>");

                try
                {
                    context.Response.ContentType = "text/html; charset=utf-8";
                    context.Response.ContentLength64 = body.Length;

                    await context.Response.OutputStream.WriteAsync(body);
                    context.Response.Close();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
                {
                    // The browser dropped this request, as it does with one for an icon when its page goes on. The next one
                    // still wants its answer.
                }
            }
        }
    }
}
