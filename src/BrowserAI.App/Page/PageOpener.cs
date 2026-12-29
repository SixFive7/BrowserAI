// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text;
using BrowserAI.Hosting;
using BrowserAI.Registration;
using BrowserAI.Updates;
using Microsoft.Extensions.Logging;

namespace BrowserAI.App.Page;

/// <summary>
/// What a person's start does with the address it was handed: open it in the person's own browser, or
/// write it to a file.
/// </summary>
/// <remarks>
/// The person's start opens the tab and not the background, because Windows lets a process that the
/// Start Menu started bring something to the front, and not one that the Task Scheduler started.
/// </remarks>
internal static partial class PageOpener
{
    /// <summary>The argument that names a file to write the address to, instead of opening it: for a test, which may put no tab on the screen.</summary>
    public const string WriteAddressArgument = "--write-address";

    public static string? WriteAddressFrom(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        for (var index = 0; index < args.Count - 1; index++)
        {
            if (string.Equals(args[index], WriteAddressArgument, StringComparison.Ordinal))
            {
                return args[index + 1];
            }
        }

        return null;
    }

    /// <summary>Opens a tab's address, or writes it where it was asked to go, and says whether it got there. The log never gets the token.</summary>
    public static async Task<bool> DeliverAsync(string? address, string? writeTo, Func<string, Task<bool>> open, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(logger);

        if (address is not { Length: > 0 })
        {
            OpenerLog.NoAddress(logger);
            return false;
        }

        // The shell starts whatever an address names, so nothing but the page goes to it, whoever
        // answered on the pipe.
        if (!Uri.TryCreate(address, UriKind.Absolute, out var page) || page.Scheme != Uri.UriSchemeHttp || page.Host != "127.0.0.1")
        {
            OpenerLog.NotThePage(logger);
            return false;
        }

        var port = page.Port.ToString(CultureInfo.InvariantCulture);

        if (writeTo is { Length: > 0 })
        {
            await File.WriteAllTextAsync(writeTo, address, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).ConfigureAwait(false);
            OpenerLog.Written(logger, port, writeTo);
            return true;
        }

        var opened = await open(address).ConfigureAwait(false);

        OpenerLog.Opened(logger, port, opened);
        return opened;
    }

    /// <summary>What the page knows about this BrowserAI, read once.</summary>
    public static async Task<PageFacts> FactsForAsync(IAppPaths paths, TimeSpan relayHold)
    {
        ArgumentNullException.ThrowIfNull(paths);

        var resolution = await RegistrationTarget.ResolveAsync(Environment.ProcessPath).ConfigureAwait(false);
        var target = resolution.Target;

        return new PageFacts
        {
            Version = BuildVersion.Current,
            InstallRoot = InstallLocation.RootAppDir,
            DataRoot = paths.RootAppDir,
            LogDirectory = paths.LogDirectory,
            ServerCommand = target?.Command,
            ServerArguments = target is not null ? (await InstallerSettings.SavedForAsync(target.InstallRoot, InstallLocation.AppId).ConfigureAwait(false)).RelayArguments : InstallerSettings.None.RelayArguments,
            ServerRefusal = resolution.Resolved ? null : resolution.Refusal,
            RelayHold = relayHold,

            // A build that is not installed has registered no scheme.
            LinkScheme = InstallLocation.RootAppDir is { Length: > 0 } ? LinkScheme.NameFor(InstallLocation.AppId) : null,
        };
    }

    private static partial class OpenerLog
    {
        [LoggerMessage(EventId = 7031, Level = LogLevel.Information, Message = "Opened BrowserAI's page on port {Port} with the shell; the shell said {Opened}.")]
        public static partial void Opened(ILogger logger, string port, bool opened);

        [LoggerMessage(EventId = 7032, Level = LogLevel.Information, Message = "Wrote the address of BrowserAI's page on port {Port} to {Path}, as asked, and opened nothing.")]
        public static partial void Written(ILogger logger, string port, string path);

        [LoggerMessage(EventId = 7033, Level = LogLevel.Warning, Message = "No address was handed out for BrowserAI's page, so no tab was opened.")]
        public static partial void NoAddress(ILogger logger);

        [LoggerMessage(EventId = 7034, Level = LogLevel.Warning, Message = "The address handed out is not one of BrowserAI's own page, so nothing was opened.")]
        public static partial void NotThePage(ILogger logger);
    }
}
