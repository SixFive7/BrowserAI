// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.App.Interop;
using BrowserAI.App.Page;
using BrowserAI.Coordination;
using BrowserAI.Registration;
using Microsoft.Extensions.Logging;

namespace BrowserAI.App;

/// <summary>What a link start opens with: Explorer, or what stands in for it.</summary>
/// <param name="OpenFolder">Opens a folder in Explorer, and says whether the shell took it.</param>
internal sealed record LinkDesktop(Func<string, Task<bool>> OpenFolder)
{
    /// <summary>The person's desktop: Explorer, on a thread of its own in a single-threaded apartment.</summary>
    public static LinkDesktop Windows { get; } = new(
        directory => ShellInterop.OnAShellThreadAsync(() => ShellInterop.OpenInExplorer(directory), "BrowserAI link's Explorer"));
}

/// <summary>
/// The start Windows makes for one of the dashboard's folder links: it asks the background
/// whether the link is the page's, and opens the folder itself.
/// </summary>
/// <remarks>
/// <para>
/// <b>55 a, the maintainer's words of 2026-10-11 verbatim: <i>"55 a"</i>.</b> The browser
/// hands the link to Windows, and Windows starts this program with
/// <see cref="LinkScheme.LinkArgument"/> and the link. A process started that way may bring a
/// window to the front, which the background the Task Scheduler started may not:
/// measured on 2026-10-11 in his Firefox 157.0.1 with a scratch profile, a folder came to the
/// front when the link's own process opened it (<c>internals/kb/windows/loopback-page.md</c>). <i>Until
/// 2026-12-25 a link could also ask for Windows' folder picker (75 a), for the setup in one
/// project, which the maintainer's 235 removed.</i>
/// </para>
/// <para>
/// <b>It asks the background first, over the pipe</b>: the token the link carries has to be
/// the token of the page the background serves now, and the link names what it opens by the
/// page's own names, so a link another page drew opens nothing.
/// </para>
/// <para>
/// <b>71 a, the maintainer's words verbatim: <i>"71 a"</i></b>: with no background to ask, it
/// writes one line in the log and does nothing else. It starts no background and opens no
/// tab, because any web page can show a link of this scheme, and a click there would then
/// start BrowserAI. The page that stopped answering says to start BrowserAI from the Start
/// Menu.
/// </para>
/// </remarks>
internal static partial class LinkStart
{
    /// <summary>The arguments of a start, and for a link's start only the ones a link's start can have.</summary>
    /// <remarks>
    /// Windows puts the link between quotes into the registered command, so a program that hands
    /// Windows a link with a quote in it unescaped lets the link's author end that argument and
    /// write further ones. Whatever is neither the link, nor the data root an install can write
    /// behind it, nor the pipe the suite names, is dropped here, and so none of it can make this
    /// start the background, a relay, or a hook of the installer. A pipe has to be a background's
    /// on this PC, because Windows signs in to the other PC a pipe's name can point at.
    /// </remarks>
    /// <param name="args">The command line.</param>
    /// <returns>The arguments to go by; <paramref name="args"/> itself for a start that is no link's.</returns>
    public static string[] WithNothingAddedToALink(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Length is 0 || !string.Equals(args[0], LinkScheme.LinkArgument, StringComparison.Ordinal))
        {
            return args;
        }

        List<string> kept = [.. args.Take(2)];

        for (var index = 2; index < args.Length - 1; index += 2)
        {
            var ours = args[index] is Program.DataRootArgument
                || (args[index] is BackgroundPipe.PipeArgument && args[index + 1].StartsWith(BackgroundPipe.NamePrefix, StringComparison.Ordinal));

            if (!ours)
            {
                break;
            }

            kept.Add(args[index]);
            kept.Add(args[index + 1]);
        }

        return [.. kept];
    }

    /// <summary>The link a start was handed, or <see langword="null"/> for a start that is no link's.</summary>
    /// <param name="args">The command line.</param>
    /// <returns>The link.</returns>
    public static string? LinkFrom(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        for (var index = 0; index < args.Count - 1; index++)
        {
            if (string.Equals(args[index], LinkScheme.LinkArgument, StringComparison.Ordinal))
            {
                return args[index + 1];
            }
        }

        return null;
    }

    /// <summary>Asks the background about one link, and opens what it answers.</summary>
    /// <param name="link">The link, as Windows passed it.</param>
    /// <param name="scheme">
    /// This install's scheme, or <see langword="null"/> for a build that is not installed,
    /// which reads a link of any scheme BrowserAI could have registered.
    /// </param>
    /// <param name="pipeName">The background's pipe.</param>
    /// <param name="desktop">Explorer: <see cref="LinkDesktop.Windows"/> in the product.</param>
    /// <param name="logger">Where the one line it writes goes, never with the token.</param>
    /// <returns>Zero when a folder was opened, and one otherwise.</returns>
    public static async Task<int> RunAsync(string link, string? scheme, string pipeName, LinkDesktop desktop, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentNullException.ThrowIfNull(desktop);
        ArgumentNullException.ThrowIfNull(logger);

        if (Read(link, scheme) is not { } ask)
        {
            LinkLog.NotALink(logger, link.Length);
            return 1;
        }

        var described = PageLinks.Described(ask);
        var answer = await BackgroundClient.AskAsync(pipeName, BackgroundPipe.Link, ParametersOf(ask), CoordinatorProtocol.HandOutBound).ConfigureAwait(false);

        switch (answer.Outcome)
        {
            case BackgroundAnswerOutcome.Refused:
                LinkLog.Refused(logger, described, answer.Sentence ?? "It gave no reason.");
                return 1;

            case not BackgroundAnswerOutcome.Answered:
                LinkLog.NoBackground(logger, described, answer.Sentence ?? "It did not answer.");
                return 1;
        }

        if (answer.ResultMember("open") is not { Length: > 0 } directory)
        {
            // An answer, and not a refusal: the background answered, with nothing to act on.
            LinkLog.AnsweredWithNothing(logger, described);
            return 1;
        }

        // The reader's pass of 2026-10-12: a folder the shell did not open has a line of its
        // own, where the line for an opened one was written whatever it answered.
        if (await desktop.OpenFolder(directory).ConfigureAwait(false))
        {
            LinkLog.Opened(logger, described, directory);
            return 0;
        }

        LinkLog.NotOpened(logger, described, directory);
        return 1;
    }

    /// <summary>
    /// A link read with this install's scheme, or, for a build that is not installed, with the
    /// scheme the link carries when it is one BrowserAI could have registered.
    /// </summary>
    /// <param name="link">The link.</param>
    /// <param name="scheme">This install's scheme, or <see langword="null"/>.</param>
    /// <returns>What it asks for, or <see langword="null"/>.</returns>
    internal static LinkAsk? Read(string link, string? scheme)
    {
        ArgumentNullException.ThrowIfNull(link);

        if (scheme is { Length: > 0 })
        {
            return PageLinks.Parse(link, scheme);
        }

        var colon = link.IndexOf(':', StringComparison.Ordinal);
        var carried = colon > 0 ? link[..colon] : string.Empty;

        return carried.Equals(LinkScheme.ShippingScheme, StringComparison.OrdinalIgnoreCase)
            || carried.StartsWith(LinkScheme.ShippingScheme + "-", StringComparison.OrdinalIgnoreCase)
                ? PageLinks.Parse(link, carried)
                : null;
    }

    /// <summary>The question's parameters, as the background's pipe reads them.</summary>
    private static string ParametersOf(LinkAsk ask)
    {
        var parameters = new JsonObject
        {
            ["verb"] = PageLinks.NameOf(ask.Verb),
            ["token"] = ask.Token,
        };

        if (ask.Folder is { } folder)
        {
            parameters["folder"] = folder;
        }

        if (ask.Session is { } session)
        {
            parameters["session"] = session;
        }

        return parameters.ToJsonString();
    }

    /// <summary>The link start's own records: one line each, never the token.</summary>
    private static partial class LinkLog
    {
        // 71 a, 2026-10-11: the one line, and nothing else.
        [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "A folder link reached BrowserAI while no background answered, so nothing was opened ({Link}). {Why}")]
        public static partial void NoBackground(ILogger logger, string link, string why);

        [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "BrowserAI's background refused a folder link, so nothing was opened ({Link}). {Sentence}")]
        public static partial void Refused(ILogger logger, string link, string sentence);

        // Corrected 2026-10-12 (previously "A folder link opened {Directory} in Explorer
        // ({Link}), and the shell said {Opened}.", written whatever the shell answered).
        [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "A folder link opened {Directory} in Explorer ({Link}).")]
        public static partial void Opened(ILogger logger, string link, string directory);

        [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "BrowserAI was started for a link of {Length} characters that is not one of its folder links, so nothing was asked or opened.")]
        public static partial void NotALink(ILogger logger, int length);

        [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Explorer did not open {Directory} for a folder link ({Link}): the shell refused it, so nothing was opened.")]
        public static partial void NotOpened(ILogger logger, string link, string directory);

        [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "BrowserAI's background answered a folder link with no folder to open, so nothing was opened ({Link}).")]
        public static partial void AnsweredWithNothing(ILogger logger, string link);
    }
}
