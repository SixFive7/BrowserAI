// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A session of the published program, in whose hidden browser a test looks at a page of BrowserAI's own.
/// </summary>
/// <remarks>
/// Each call here has to succeed, or a browser that did not start shows only when a wait for the page runs out.
/// </remarks>
/// <param name="client">The published program.</param>
/// <param name="session">The session's folder.</param>
internal sealed class PageInABrowser(RawStdioClient client, string session)
{
    /// <summary>Makes the session.</summary>
    /// <param name="client">The published program.</param>
    /// <param name="session">The session's folder, which is made.</param>
    /// <param name="browser">The browser.</param>
    /// <param name="purpose">What the session's record says it is for.</param>
    public static async Task<PageInABrowser> OpenAsync(RawStdioClient client, string session, string browser, string purpose)
    {
        _ = await CallOkAsync(client, SessionToolSurface.Init, new JsonObject
        {
            ["directory"] = session,
            ["purpose"] = purpose,
            ["browser"] = browser,
            ["headed"] = false,
            ["transcript"] = false,
            ["captureNetwork"] = false,
            ["idleMinutes"] = 10,
        });

        return new PageInABrowser(client, session);
    }

    /// <summary>Opens an address in the tab, which starts the browser the first time.</summary>
    public Task NavigateAsync(string url) => DoAsync("browser_navigate", new JsonObject { ["url"] = url });

    /// <summary>Gives the window another size.</summary>
    public Task ResizeAsync(int width, int height) => DoAsync("browser_resize", new JsonObject { ["width"] = width, ["height"] = height });

    /// <summary>Makes a call that has to succeed.</summary>
    public async Task DoAsync(string tool, JsonObject arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        arguments[SessionToolSurface.SessionParameter] = session;
        arguments[SessionToolSurface.WhyParameter] = "the suite using a page of BrowserAI's own the way a person does";

        _ = await CallOkAsync(client, tool, arguments);
    }

    /// <summary>What a function answers in the page, or what Playwright says when it could not run.</summary>
    public async Task<string> EvaluateAsync(string function) =>
        LinesOf(await CallAsync(client, "browser_evaluate", new JsonObject
        {
            ["function"] = function,
            [SessionToolSurface.SessionParameter] = session,
            [SessionToolSurface.WhyParameter] = "the suite reading what a page of BrowserAI's own shows",
        }));

    /// <summary>
    /// Waits until a function answers with a text in it. When it never does, the failure has the last answer.
    /// </summary>
    /// <param name="function">The function, which may run any number of times.</param>
    /// <param name="text">What has to be in its answer.</param>
    /// <param name="because">Why it has to be, or nothing where the test says that itself.</param>
    /// <param name="patience">The limit, <see cref="TestDefaults.BrowserHang"/> when none is given.</param>
    /// <param name="file">The file that waits.</param>
    /// <param name="line">Its line.</param>
    public Task ShowsAsync(
        string function,
        string text,
        string because = "",
        TimeSpan? patience = null,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0) =>
        ShowsAsync(function, answer => answer.Contains(text, StringComparison.Ordinal), $"the page shows '{text}'", because, patience, file, line);

    /// <summary>Waits until a function's answer satisfies a condition. When it never does, the failure has the last answer.</summary>
    /// <param name="function">The function, which may run any number of times.</param>
    /// <param name="satisfies">The condition.</param>
    /// <param name="what">The condition in words.</param>
    /// <param name="because">Why it has to be, or nothing where the test says that itself.</param>
    /// <param name="patience">The limit, <see cref="TestDefaults.BrowserHang"/> when none is given.</param>
    /// <param name="file">The file that waits.</param>
    /// <param name="line">Its line.</param>
    public async Task ShowsAsync(
        string function,
        Func<string, bool> satisfies,
        string what,
        string because = "",
        TimeSpan? patience = null,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        var last = string.Empty;

        await Assert.That(await WaitForAsync(async () => satisfies(last = await EvaluateAsync(function)), patience ?? TestDefaults.BrowserHang, what, file, line))
            .IsTrue()
            .Because($"{what}{(because.Length is 0 ? string.Empty : $", because {because}")}. Its last answer was: {last}");
    }

    /// <summary>Waits until as many copies of the page as given are connected. When they never are, the failure has what the tab in front says.</summary>
    /// <param name="rig">What serves the page.</param>
    /// <param name="copies">How many.</param>
    /// <param name="file">The file that waits.</param>
    /// <param name="line">Its line.</param>
    public async Task ConnectsAsync(PageRig rig, int copies = 1, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        ArgumentNullException.ThrowIfNull(rig);

        var connected = await WaitForAsync(() => rig.Page.Tabs?.Connected == copies, TestDefaults.BrowserHang, $"copies of the page that are connected: {copies}", file, line);

        await Assert.That(connected).IsTrue()
            .Because(connected ? "they are" : $"{rig.Page.Tabs?.Connected} of {copies} copies are connected, and the tab says: {await EvaluateAsync("() => document.body?.innerText ?? 'nothing yet'")}");
    }

    /// <summary>
    /// Deletes the session when a test is over. It runs in a <c>finally</c>, so it throws nothing, or that would take
    /// the place of what the test failed with. What went wrong here is in the test's output.
    /// </summary>
    public async Task EndAsync()
    {
        try
        {
            _ = await CallOkAsync(client, SessionToolSurface.Destroy, new JsonObject
            {
                ["directory"] = session,
                [SessionToolSurface.WhyParameter] = "the suite is finished with this session",
            });
        }
        catch (Exception failure) when (failure is InvalidOperationException or TimeoutException or IOException)
        {
            await (TestContext.Current?.OutputWriter.WriteLineAsync($"'{session}' was not deleted: {failure.Message}") ?? Task.CompletedTask);
        }
    }
}
