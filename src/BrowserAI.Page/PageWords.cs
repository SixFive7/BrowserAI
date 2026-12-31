// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Proxy;
using BrowserAI.Updates;

namespace BrowserAI.Page;

/// <summary>The page's words for what it shows, the same on every page.</summary>
/// <remarks>
/// A conversation is a chat in an app. An app is any that RegisterAI can set up. A session is the folder an
/// agent made, and a browser is a session's running browser. An app is <i>set up</i>, and not registered. No
/// page says <i>client</i> for an app, or shows a process id outside the details for troubleshooting. The
/// update toast, the log and the status report have their own words.
/// </remarks>
internal static class PageWords
{
    public const string UnnamedApp = "Unnamed app";

    /// <summary>The app that a client's <c>clientInfo.name</c> stands for, or that name itself.</summary>
    public static string AppOf(string? clientName) =>
        KnownClients.AppOf(clientName) ?? (clientName is { Length: > 0 } named ? named : UnnamedApp);

    /// <summary>The app and its version. DeepSeek Harness's client gives a version that is not the app's, so that app stands without one.</summary>
    public static string AppWithVersion(string? clientName, string? version) =>
        version is { Length: > 0 } && clientName is { Length: > 0 } && !KnownClients.ServesTheWholeApp(clientName) ? $"{AppOf(clientName)} {version}" : AppOf(clientName);

    public static bool IsCodex(string? clientName) => KnownClients.Matches(clientName, KnownClients.Codex);

    /// <summary>Where a conversation runs: <i>Claude Code in VS Code</i>, <i>Claude Code in a terminal</i>, or the app.</summary>
    public static string PlaceOf(string? clientName, ClientWindow? window, RelayReconnect reconnect)
    {
        var app = AppOf(clientName);

        if (!KnownClients.Matches(clientName, KnownClients.ClaudeCode))
        {
            return app;
        }

        // A Claude Code without a window that reconnects by itself may be a print run, so only the one that
        // needs /mcp is called a terminal.
        return window is not null ? $"{app} in VS Code"
            : reconnect is RelayReconnect.McpReconnect ? $"{app} in a terminal"
            : app;
    }

    /// <summary>A conversation as the person sees it called: its title in quotes, or BrowserAI's own words when it has none.</summary>
    public static string ConversationOf(ConversationName? name, string? clientName, string? folder) =>
        (name ?? ClientFolder.Unnamed(AppOf(clientName), KnownClients.ServesTheWholeApp(clientName) ? null : folder)).Shown();

    /// <summary>
    /// What a conversation's app needs once an update has ended its connection. DeepSeek Harness's sentence comes from
    /// reading its code and not from a measurement, so it promises no reconnect.
    /// </summary>
    public static string Reconnect(RelayReconnect reconnect, string? clientName) => reconnect switch
    {
        RelayReconnect.None => "Reconnects by itself after an update.",
        RelayReconnect.McpReconnect => "After an update, run /mcp in that terminal, choose BrowserAI, then Reconnect.",
        RelayReconnect.NewConversation => "After an update, BrowserAI is back only in a new conversation.",
        _ when KnownClients.Matches(clientName, KnownClients.DeepSeekHarness) =>
            $"After an update it tries to reconnect by itself for about two and a half minutes. If BrowserAI is not back in it by then, restart {AppOf(clientName)}.",
        _ => "After an update it may need BrowserAI reconnected: BrowserAI cannot tell whether this app reconnects by itself.",
    };

    public static string NameOf(string directory) => ClientFolder.NameOf(directory) ?? directory;

    /// <summary>A size as Windows' Explorer shows one: whole kilobytes and megabytes, and gigabytes to one place.</summary>
    public static string Size(long bytes)
    {
        const double Kilo = 1024;
        const double Mega = Kilo * 1024;
        const double Giga = Mega * 1024;

        return bytes switch
        {
            < 0 => "0 KB",
            < (long)Mega => string.Create(CultureInfo.InvariantCulture, $"{Math.Ceiling(bytes / Kilo):0} KB"),
            < (long)Giga => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(bytes / Mega, MidpointRounding.AwayFromZero):0} MB"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / Giga:0.0} GB"),
        };
    }

    public static string Minutes(TimeSpan span) =>
        string.Create(CultureInfo.InvariantCulture, $"{(long)span.TotalMinutes} min");

    /// <summary>A moment as a clock on this PC shows it, to the minute.</summary>
    public static string Clock(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>The same, with the date before it on any day but the one the page is drawn on.</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now) =>
        at.ToLocalTime().Date == now.ToLocalTime().Date
            ? Clock(at)
            : at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static string ClockToTheSecond(DateTimeOffset at) => at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>How the background was started, as the words after <i>started</i>, or <see langword="null"/> when nothing said.</summary>
    public static string? StartedHow(BackgroundStart how) => how switch
    {
        BackgroundStart.SignIn => "at sign-in",
        BackgroundStart.Person => "when you opened BrowserAI",
        BackgroundStart.Installer => "by the installer",
        BackgroundStart.AfterUpdate => "again after an update",
        BackgroundStart.AfterFailedUpdate => "again after an update that failed",
        _ => null,
    };

    /// <summary>Where the updates come from, as the words after <i>from</i>, or <see langword="null"/> when there is no source.</summary>
    public static string? SourceOf(UpdateWatch watch) => watch.Source switch
    {
        UpdateSourceKind.GitHubReleases => "GitHub releases",
        UpdateSourceKind.Folder => "a folder on this PC",
        UpdateSourceKind.Url => watch.Location,
        _ => null,
    };

    /// <summary>Where the updates come from, as the words after <i>checked</i>.</summary>
    public static string CheckedWhere(UpdateWatch watch) => watch.Source switch
    {
        UpdateSourceKind.GitHubReleases => "GitHub releases",
        UpdateSourceKind.Folder => "its update folder",
        UpdateSourceKind.Url => watch.Location ?? "its update address",
        _ => "its update source",
    };

    /// <summary>One thing or several, counted: <i>1 session folder</i>, <i>3 session folders</i>.</summary>
    public static string Count(int count, string one, string many) =>
        string.Create(CultureInfo.InvariantCulture, $"{count} {(count is 1 ? one : many)}");
}
