// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Runtime;

/// <summary>The log lines of provisioning.</summary>
/// <remarks>Event ids start at 60, after those of <see cref="Sessions.SessionToolLog"/>.</remarks>
internal static partial class ProvisioningLog
{
    /// <summary>A download has started.</summary>
    [LoggerMessage(
        EventId = 60,
        Level = LogLevel.Information,
        Message = "Provisioning {Browser} revision {Revision} into {Root}. init does not wait for this; browser calls wait until it lands.")]
    public static partial void Downloading(ILogger logger, string browser, string revision, string root);

    /// <summary>The browser's folder appeared, so unpacking has begun.</summary>
    [LoggerMessage(
        EventId = 61,
        Level = LogLevel.Information,
        Message = "Extracting {Browser}; the download took {AfterSeconds} s.")]
    public static partial void Extracting(ILogger logger, string browser, int afterSeconds);

    /// <summary>An install finished, with its markers.</summary>
    [LoggerMessage(
        EventId = 62,
        Level = LogLevel.Information,
        Message = "Provisioned {Browser} revision {Revision} in {Seconds} s into {Directory}.")]
    public static partial void Installed(ILogger logger, string browser, string revision, int seconds, string directory);

    /// <summary>Everything the installer wrote. Its lines are the only record of which mirror each part came from.</summary>
    [LoggerMessage(EventId = 63, Level = LogLevel.Debug, Message = "install-browser {Browser} wrote: {Output}")]
    public static partial void InstallerSaid(ILogger logger, string browser, string output);

    /// <summary>The installer exited badly, or left a marker out.</summary>
    [LoggerMessage(
        EventId = 64,
        Level = LogLevel.Error,
        Message = "The installer for {Browser} exited with code {ExitCode} without completing. {Tail}")]
    public static partial void InstallerRefused(ILogger logger, string browser, int exitCode, string tail);

    /// <summary>One of the caps was reached and the installer was stopped.</summary>
    [LoggerMessage(
        EventId = 65,
        Level = LogLevel.Error,
        Message = "The {Cap} cap of {Minutes} minutes fired while provisioning {Browser}; its job was closed, and the browser's folder is removed unless it was complete.")]
    public static partial void CapReached(ILogger logger, string browser, string cap, int minutes);

    /// <summary>Another process holds the machine-wide mutex.</summary>
    [LoggerMessage(
        EventId = 66,
        Level = LogLevel.Information,
        Message = "Another BrowserAI process is already provisioning {Browser}; watching for its marker, not downloading a second copy.")]
    public static partial void AnotherProcessIsInstalling(ILogger logger, string browser);

    /// <summary>The process that holds the mutex is alive and has written nothing for the whole stall cap.</summary>
    [LoggerMessage(
        EventId = 67,
        Level = LogLevel.Critical,
        Message = "The process provisioning {Browser} still holds the mutex and has written nothing under the browsers root for {Minutes} minutes. This process stopped waiting; it cannot stop that install, which belongs to another process.")]
    public static partial void HolderStalled(ILogger logger, string browser, int minutes);

    /// <summary>The previous holder of the mutex died in the middle of its install.</summary>
    [LoggerMessage(
        EventId = 68,
        Level = LogLevel.Warning,
        Message = "The process that was provisioning {Browser} died holding the mutex; whatever it left in {Directory} is removed before the next download, unless there is a session in it.")]
    public static partial void AbandonedInstallFound(ILogger logger, string browser, string directory);

    /// <summary>A reinstall deletes a folder.</summary>
    [LoggerMessage(
        EventId = 69,
        Level = LogLevel.Warning,
        Message = "browserai_reinstall_browser is deleting {Directory} and re-provisioning {Browser}. Nothing on this machine has a browser open from it.")]
    public static partial void Reinstalling(ILogger logger, string browser, string directory);

    /// <summary>An install threw. The caller gets the state, and this line has the cause.</summary>
    [LoggerMessage(
        EventId = 70,
        Level = LogLevel.Error,
        Message = "Provisioning {Browser} failed. The state is reported to the caller; this is the cause.")]
    public static partial void Failed(ILogger logger, string browser, Exception exception);

    /// <summary>The holder of the mutex let go without leaving a complete browser, so this process installs it.</summary>
    [LoggerMessage(
        EventId = 71,
        Level = LogLevel.Information,
        Message = "The process that held the {Browser} provisioning mutex let go without completing {Directory}, so this process is installing it, not waiting for a marker that is not coming.")]
    public static partial void TheOtherProcessLetGoWithoutInstalling(ILogger logger, string browser, string directory);

    /// <summary>A reinstall deleted nothing, because an install is running. At debug level, because the tool asks again every second.</summary>
    [LoggerMessage(
        EventId = 72,
        Level = LogLevel.Debug,
        Message = "browserai_reinstall_browser did not delete {Directory} yet: somebody holds the {Browser} provisioning mutex, so an installer is extracting into that tree right now. Deleting it here would leave a directory that is neither install, which upstream would then mark complete.")]
    public static partial void ReinstallDeferred(ILogger logger, string browser, string directory);

    /// <summary>The browser is complete and a helper beside it is not, so the installer runs for the helper. It skips what carries its marker.</summary>
    [LoggerMessage(
        EventId = 73,
        Level = LogLevel.Information,
        Message = "{Browser} revision {Revision} is complete in {Root}, and {Helpers} beside it is missing; running the installer for what is missing.")]
    public static partial void FetchingHelpers(ILogger logger, string browser, string revision, string helpers, string root);

    /// <summary>Another installer works in this browsers root, so this one has not started yet.</summary>
    [LoggerMessage(
        EventId = 74,
        Level = LogLevel.Information,
        Message = "{Browser} waits for the install of another browser into {Root} to end, because one is installed at a time.")]
    public static partial void WaitsForItsTurn(ILogger logger, string browser, string root);

    /// <summary>The other installer stood still for longer than its own caps allow, and this attempt stopped waiting for it.</summary>
    [LoggerMessage(
        EventId = 75,
        Level = LogLevel.Error,
        Message = "{Browser} was not installed: the install of another browser into {Root} had to end first, and nothing has been written there for {Minutes} minutes.")]
    public static partial void TurnNeverCame(ILogger logger, string browser, string root, int minutes);

    /// <summary>Windows' proxy goes to the installer, which does not look for it itself.</summary>
    [LoggerMessage(
        EventId = 76,
        Level = LogLevel.Information,
        Message = "The browser installer goes out through {Proxy}, the proxy Windows is set to.")]
    public static partial void ThroughWindowsProxy(ILogger logger, string proxy);

    /// <summary>Windows' proxy is of a kind the installer cannot use, so the installer goes out without one.</summary>
    [LoggerMessage(
        EventId = 77,
        Level = LogLevel.Warning,
        Message = "Windows is set to the proxy {Proxy}, which the browser installer cannot use; it goes out without a proxy.")]
    public static partial void WindowsProxyIsOfNoUse(ILogger logger, string proxy);

    /// <summary>Windows did not say which proxy it is set to, so the installer goes out without one.</summary>
    [LoggerMessage(
        EventId = 78,
        Level = LogLevel.Warning,
        Message = "Windows did not say which proxy it is set to; the browser installer goes out without one.")]
    public static partial void WindowsProxyIsUnknown(ILogger logger, Exception failure);

    /// <summary>What an install that broke off left would not all go, so the installer starts beside it and removes it itself.</summary>
    [LoggerMessage(
        EventId = 79,
        Level = LogLevel.Warning,
        Message = "What an earlier install of {Browser} left in {Directory} could not all be removed before the download:\n{Kept}")]
    public static partial void LeftoversStay(ILogger logger, string browser, string directory, string kept);

    /// <summary>A session lies in the folder the installer downloads into, so what is there stays.</summary>
    [LoggerMessage(
        EventId = 80,
        Level = LogLevel.Warning,
        Message = "{Directory} is not emptied before the download into it, because there is a BrowserAI session in it or it could not be looked through.")]
    public static partial void DownloadFolderKept(ILogger logger, string directory);
}
