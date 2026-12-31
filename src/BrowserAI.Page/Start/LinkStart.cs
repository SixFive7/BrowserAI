// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Background;
using BrowserAI.Interop;
using BrowserAI.Page.Interop;
using BrowserAI.Registration;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Page.Start;

/// <summary>What a link start does on the screen: it opens a folder, and tells the person when that did not work.</summary>
/// <param name="OpenFolder">Opens a folder in Explorer, and says whether the shell took it.</param>
/// <param name="TellThePerson">Shows a box with a title and a text, and completes once it is closed.</param>
internal sealed record LinkDesktop(Func<string, Task<bool>> OpenFolder, Func<string, string, Task> TellThePerson)
{
    public static LinkDesktop Windows { get; } = new(
        directory => ShellInterop.OnAShellThreadAsync(() => ShellInterop.OpenInExplorer(directory), "BrowserAI link's Explorer"),
        UserPrompt.TellAsync);
}

/// <summary>
/// The start Windows makes for one of the page's folder links: it asks the background whether the
/// link is the page's, and opens the folder itself.
/// </summary>
/// <remarks>
/// <para>
/// This process opens the folder because Windows lets a process that a person's click started bring
/// its own window to the front, and not the background, which the Task Scheduler started. What a
/// browser and a folder do is in <c>internals/facts/windows.md</c>.
/// </para>
/// <para>
/// Any web page can show a link of this scheme. So the link has to carry the token of the page the
/// background serves now, and with no background to ask, this start writes one line in the log and
/// does nothing else: a click on a stranger's page must not start BrowserAI. It shows no box either, nor for a
/// link that the background refuses, because that one can be a stranger's.
/// </para>
/// <para>
/// A background that runs and does not answer in time gets a box, because a folder that does not open looks like a click
/// that was missed. A stranger's link gets that box then as well, and nothing more than the box.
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

    /// <summary>
    /// Asks the background about one link and opens the folder it answers with. Zero when a folder was
    /// opened, one otherwise. The log never gets the link's token. A build that is not installed has no
    /// scheme of its own (<see langword="null"/>), and reads a link of any scheme BrowserAI could have
    /// registered.
    /// </summary>
    /// <remarks>
    /// <paramref name="bound"/> is how long the background may take, and <see cref="ProcessBounds.LinkStartBound"/> when
    /// none is given. A test whose background shares its busy process gives a longer one, or a
    /// <paramref name="clock"/> of its own.
    /// </remarks>
    public static async Task<int> RunAsync(string link, string? scheme, string pipeName, LinkDesktop desktop, ILogger logger, TimeSpan? bound = null, TimeProvider? clock = null)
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
        var answer = await BackgroundClient.AskAsync(pipeName, BackgroundPipe.Link, ParametersOf(ask), bound ?? ProcessBounds.LinkStartBound, clock: clock).ConfigureAwait(false);

        switch (answer.Outcome)
        {
            case BackgroundAnswerOutcome.Refused:
                LinkLog.Refused(logger, described, answer.Sentence ?? "It gave no reason.");
                return 1;

            case BackgroundAnswerOutcome.NoAnswer:
                LinkLog.NoBackground(logger, described, answer.Sentence ?? "It did not answer.");
                await desktop.TellThePerson(NotOpenedTitle, NoAnswerText).ConfigureAwait(false);
                return 1;

            case not BackgroundAnswerOutcome.Answered:
                LinkLog.NoBackground(logger, described, answer.Sentence ?? "It did not answer.");
                return 1;
        }

        if (answer.ResultMember("open") is not { Length: > 0 } directory)
        {
            LinkLog.AnsweredWithNothing(logger, described);
            return 1;
        }

        try
        {
            if (await desktop.OpenFolder(directory).ConfigureAwait(false))
            {
                LinkLog.Opened(logger, described, directory);
                return 0;
            }

            LinkLog.NotOpened(logger, described, directory);
        }
#pragma warning disable CA1031 // Whatever it was, the person who clicked is told that the folder did not open, and the log says why.
        catch (Exception failure)
#pragma warning restore CA1031
        {
            LinkLog.OpeningFailed(logger, failure, described, directory);
        }

        await desktop.TellThePerson(NotOpenedTitle, NotOpenedText(directory)).ConfigureAwait(false);
        return 1;
    }

    private const string NotOpenedTitle = "BrowserAI could not open the folder";

    private const string NoAnswerText = "BrowserAI did not answer, so no folder was opened. A busy PC can cause that.\n\nChoose the folder on BrowserAI's page again.";

    private static string NotOpenedText(string directory) =>
        $"Windows did not open this folder:\n\n{directory}\n\nLook whether it is still there: open Explorer and type its path in the address bar.";

    /// <summary>What a link asks for, or <see langword="null"/> when it is not one of BrowserAI's.</summary>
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

    /// <summary>One line each, and never the token.</summary>
    private static partial class LinkLog
    {
        [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "A folder link reached BrowserAI while no background answered, so nothing was opened ({Link}). {Why}")]
        public static partial void NoBackground(ILogger logger, string link, string why);

        [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "BrowserAI's background refused a folder link, so nothing was opened ({Link}). {Sentence}")]
        public static partial void Refused(ILogger logger, string link, string sentence);

        [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "A folder link opened {Directory} in Explorer ({Link}).")]
        public static partial void Opened(ILogger logger, string link, string directory);

        [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "BrowserAI was started for a link of {Length} characters that is not one of its folder links, so nothing was asked or opened.")]
        public static partial void NotALink(ILogger logger, int length);

        [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Explorer did not open {Directory} for a folder link ({Link}): the shell refused it, so nothing was opened.")]
        public static partial void NotOpened(ILogger logger, string link, string directory);

        [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "Explorer did not open {Directory} for a folder link ({Link}): asking the shell failed, so nothing was opened.")]
        public static partial void OpeningFailed(ILogger logger, Exception failure, string link, string directory);

        [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "BrowserAI's background answered a folder link with no folder to open, so nothing was opened ({Link}).")]
        public static partial void AnsweredWithNothing(ILogger logger, string link);
    }
}
