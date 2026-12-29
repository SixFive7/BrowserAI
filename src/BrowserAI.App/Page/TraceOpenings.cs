// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace BrowserAI.App.Page;

/// <summary>Opens a trace in Playwright's viewer for the tab that a trace's link opened.</summary>
/// <param name="clock">The page's clock.</param>
/// <param name="patience">How long the tab waits before it says that the trace is still opening.</param>
internal sealed class TraceOpenings(TimeProvider clock, PagePatience patience)
{
    private readonly Lock _gate = new();

    /// <summary>
    /// The traces being opened in the viewer, by file, so that a tab that asks again waits for the same opening.
    /// One that has ended stays until a tab takes it, or for <see cref="ProcessBounds.PageOpeningKept"/>.
    /// </summary>
    private readonly Dictionary<string, Task<string?>> _openingTraces = [with(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// What the tab of a trace's link says when the trace cannot be opened. Its files can still be there:
    /// a trace is opened through the session it is listed under, and that session may have closed.
    /// </summary>
    internal const string TraceIsGone = "BrowserAI cannot open this trace any more. It was deleted or renamed, or its session has closed since the page listed it. A closed session's traces are still in its folder. You can close this tab.";

    /// <summary>
    /// What that tab shows while other work on the file-system thread is ahead of the trace. The browser
    /// asks again by itself, until the answer is the trace.
    /// </summary>
    internal static string TraceIsOpening { get; } = string.Create(CultureInfo.InvariantCulture, $"""
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="color-scheme" content="light dark">
        <meta http-equiv="refresh" content="{(int)ProcessBounds.PageHoldsWatchPeriod.TotalSeconds}">
        <title>Opening the trace</title>
        </head>
        <body>
        <p>BrowserAI is still busy with other files. This tab opens the trace as soon as BrowserAI gets to it.</p>
        </body>
        </html>

        """);

    internal const string ViewerIsMissing = "Playwright's trace viewer is missing from this BrowserAI, so a trace cannot be opened from here. Reinstalling BrowserAI puts it back. You can close this tab.";

    /// <summary>Sends the tab that a trace's link opened on to the viewer, or says what is not there.</summary>
    /// <remarks>
    /// It is a redirect, so that no page carries the viewer's address with its token. The trace's folder is
    /// listed on the file-system thread, where other work can be ahead of it for minutes. After
    /// <see cref="ProcessBounds.PageReadPatience"/> the tab says so, where it would stay blank.
    /// </remarks>
    /// <param name="context">The tab's request.</param>
    /// <param name="trace">The trace its link names, or <see langword="null"/> where the page lists none by that name.</param>
    /// <param name="viewers">Playwright's viewer, which can be missing from this BrowserAI.</param>
    /// <param name="open">Opens a trace and gives its address, or <see langword="null"/> where it cannot be opened.</param>
    public async Task AnswerAsync(HttpContext context, TraceEntry? trace, TraceViewers viewers, Func<TraceEntry, Task<string?>> open)
    {
        if (trace is not null)
        {
            var opening = OpeningOf(trace, open);

            if (!await patience.EndsInTimeAsync(opening).ConfigureAwait(false))
            {
                await PageService.WriteAsync(context, "text/html; charset=utf-8", TraceIsOpening).ConfigureAwait(false);
                return;
            }

            LetGoOf(trace, opening);

            if (await opening.ConfigureAwait(false) is { } address)
            {
                context.Response.StatusCode = StatusCodes.Status303SeeOther;
                context.Response.Headers.Location = address;
                return;
            }
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync(viewers.IsThere ? TraceIsGone : ViewerIsMissing, context.RequestAborted).ConfigureAwait(false);
    }

    /// <summary>
    /// The opening of a trace that no tab has taken yet, or a new one, so that a tab that asks every second starts
    /// nothing more. One that ends between two of its requests waits for the next: without that, an opening that
    /// always takes a little too long would start again each time and never show the trace.
    /// </summary>
    private Task<string?> OpeningOf(TraceEntry trace, Func<TraceEntry, Task<string?>> open)
    {
        Task<string?> opening;

        lock (_gate)
        {
            if (_openingTraces.TryGetValue(trace.Path, out var running))
            {
                return running;
            }

            _openingTraces[trace.Path] = opening = openAsync();
        }

        _ = forgetAsync();
        return opening;

        // Yields first, so that nothing of an opening runs under the lock.
        async Task<string?> openAsync()
        {
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

            return await open(trace).ConfigureAwait(false);
        }

        // For a tab that was closed before it asked again: a later click opens the trace as it is then.
        async Task forgetAsync()
        {
            await ((Task)opening).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await Task.Delay(ProcessBounds.PageOpeningKept, clock).ConfigureAwait(false);
            LetGoOf(trace, opening);
        }
    }

    /// <summary>Takes an opening out of the list, unless the list has a newer one of the same trace.</summary>
    private void LetGoOf(TraceEntry trace, Task<string?> opening)
    {
        lock (_gate)
        {
            if (_openingTraces.TryGetValue(trace.Path, out var listed) && ReferenceEquals(listed, opening))
            {
                _ = _openingTraces.Remove(trace.Path);
            }
        }
    }
}
