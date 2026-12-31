// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Updates;

/// <summary>Log messages of the background's update core and of the after-update start.</summary>
/// <remarks>
/// Event ids from 30 up, because <c>UpdateLog</c> holds the lower ones in the same category,
/// <c>BrowserAI.Updates</c>. 44 is retired: a saved query may still ask for it.
/// </remarks>
internal static partial class BackgroundUpdateLog
{
    [LoggerMessage(
        EventId = 30,
        Level = LogLevel.Information,
        Message = "BrowserAI checks {ManifestUrl} for updates, at most once every {Minutes} minutes.")]
    public static partial void Watching(ILogger logger, string manifestUrl, double minutes);

    [LoggerMessage(
        EventId = 31,
        Level = LogLevel.Debug,
        Message = "This BrowserAI was not installed by Velopack, so it never checks for updates. That is the normal state under a checkout, a `dotnet run` and every test host.")]
    public static partial void NotInstalled(ILogger logger);

    [LoggerMessage(
        EventId = 32,
        Level = LogLevel.Error,
        Message = "The update source the install named was refused, so BrowserAI never checks for updates: {Reason}")]
    public static partial void SourceRefused(ILogger logger, string reason);

    [LoggerMessage(
        EventId = 33,
        Level = LogLevel.Information,
        Message = "BrowserAI {Version} is a pre-release build and its update source {ManifestUrl} is a URL, so it never checks for updates. A pre-release build checks a folder source only.")]
    public static partial void PreReleaseNeverChecksAUrl(ILogger logger, string version, string manifestUrl);

    [LoggerMessage(
        EventId = 34,
        Level = LogLevel.Information,
        Message = "No earlier update check is recorded in {Where}, so the first check runs now.")]
    public static partial void FirstCheckNoRecord(ILogger logger, string where);

    [LoggerMessage(
        EventId = 35,
        Level = LogLevel.Warning,
        Message = "The record of the last update check in {Where} could not be read, so the first check runs now: {Reason}")]
    public static partial void FirstCheckUnreadable(ILogger logger, string where, string reason);

    [LoggerMessage(
        EventId = 36,
        Level = LogLevel.Warning,
        Message = "The record in {Where} says the last update check was at {LastCheck:O}, which is later than now, so the first check runs now.")]
    public static partial void FirstCheckRecordAhead(ILogger logger, string where, DateTimeOffset lastCheck);

    [LoggerMessage(
        EventId = 37,
        Level = LogLevel.Information,
        Message = "The last update check was at {LastCheck:O}, more than {Minutes} minutes ago, so the first check runs now.")]
    public static partial void FirstCheckRecordOld(ILogger logger, DateTimeOffset lastCheck, double minutes);

    [LoggerMessage(
        EventId = 38,
        Level = LogLevel.Information,
        Message = "The last update check was at {LastCheck:O}, so the next one runs at {Due:O}.")]
    public static partial void FirstCheckLater(ILogger logger, DateTimeOffset lastCheck, DateTimeOffset due);

    [LoggerMessage(
        EventId = 39,
        Level = LogLevel.Warning,
        Message = "Could not record this update check in {Where}, so a restart within the next {Minutes} minutes may check again: {Reason}")]
    public static partial void StampUnwritable(ILogger logger, string where, double minutes, string reason);

    [LoggerMessage(
        EventId = 40,
        Level = LogLevel.Information,
        Message = "Checking for updates at {ManifestUrl}.")]
    public static partial void Checking(ILogger logger, string manifestUrl);

    [LoggerMessage(
        EventId = 41,
        Level = LogLevel.Debug,
        Message = "No update is available at {ManifestUrl}.")]
    public static partial void NothingAvailable(ILogger logger, string manifestUrl);

    [LoggerMessage(
        EventId = 42,
        Level = LogLevel.Information,
        Message = "Update {Version} of package '{PackId}' is available. deltas={DeltaCount} fullPackageBytes={FullPackageSize}")]
    public static partial void Found(ILogger logger, string version, string packId, int deltaCount, long fullPackageSize);

    [LoggerMessage(
        EventId = 43,
        Level = LogLevel.Warning,
        Message = "The update source offers {Version} of package '{Offered}' and this install is package '{Installed}', so it is neither downloaded nor applied.")]
    public static partial void ForeignPackage(ILogger logger, string version, string offered, string installed);

    [LoggerMessage(
        EventId = 45,
        Level = LogLevel.Debug,
        Message = "Update {Version} was found while the relays were being asked or an update was installing, so it is left for the next check.")]
    public static partial void FoundWhileBusy(ILogger logger, string version);

    [LoggerMessage(
        EventId = 46,
        Level = LogLevel.Debug,
        Message = "Downloading update {Version}: {Percent}%.")]
    public static partial void DownloadProgress(ILogger logger, string version, int percent);

    /// <summary>The package is on disk, and the download has changed the install already.</summary>
    [LoggerMessage(
        EventId = 47,
        Level = LogLevel.Information,
        Message = "Update {Version} is downloaded and staged. The download already rewrote Update.exe and removed the installed version's own package, so the install is changed although nothing is applied yet.")]
    public static partial void Staged(ILogger logger, string version);

    [LoggerMessage(
        EventId = 48,
        Level = LogLevel.Warning,
        Message = "The download of update {Version} was abandoned because {Why}. Nothing was applied, and the next check tries again.")]
    public static partial void DownloadAbandoned(ILogger logger, string version, string why);

    [LoggerMessage(
        EventId = 49,
        Level = LogLevel.Information,
        Message = "Update {Version} is held until nothing uses BrowserAI.")]
    public static partial void Held(ILogger logger, string version);

    [LoggerMessage(
        EventId = 50,
        Level = LogLevel.Warning,
        Message = "The package of update {Version} is no longer on disk, so nothing is held; the next check downloads what the source offers.")]
    public static partial void HeldPackageGone(ILogger logger, string version);

    [LoggerMessage(
        EventId = 51,
        Level = LogLevel.Information,
        Message = "Update {Version} was downloaded by an earlier run and is held.")]
    public static partial void StagedAtStart(ILogger logger, string version);

    [LoggerMessage(
        EventId = 52,
        Level = LogLevel.Information,
        Message = "Nothing holds update {Version}, so BrowserAI asks its {Count} relay(s) whether they may end.")]
    public static partial void Asking(ILogger logger, string version, int count);

    [LoggerMessage(
        EventId = 53,
        Level = LogLevel.Information,
        Message = "Update {Version} is called off because {Why}. Every relay goes back to normal and none ends.")]
    public static partial void CalledOff(ILogger logger, string version, string why);

    [LoggerMessage(
        EventId = 54,
        Level = LogLevel.Information,
        Message = "Every relay agreed, so update {Version} installs now.")]
    public static partial void InstallingAgreed(ILogger logger, string version);

    [LoggerMessage(
        EventId = 55,
        Level = LogLevel.Information,
        Message = "Nothing holds update {Version} and no relay is connected, so it installs now.")]
    public static partial void InstallingUnasked(ILogger logger, string version);

    [LoggerMessage(
        EventId = 56,
        Level = LogLevel.Information,
        Message = "The person chose Install now, so update {Version} installs now: every relay ends and every session closes first.")]
    public static partial void InstallingNow(ILogger logger, string version);

    [LoggerMessage(
        EventId = 57,
        Level = LogLevel.Information,
        Message = "Update {Version} is handed to Update.exe, which applies it once process {ProcessId} exits and then starts BrowserAI with {Arguments}.")]
    public static partial void HandedOver(ILogger logger, string version, int processId, string arguments);

    [LoggerMessage(
        EventId = 58,
        Level = LogLevel.Error,
        Message = "Update {Version} could not be handed to Update.exe, so nothing was installed and BrowserAI keeps running the version it has.")]
    public static partial void HandOverFailed(ILogger logger, string version, Exception failure);

    [LoggerMessage(
        EventId = 59,
        Level = LogLevel.Information,
        Message = "Install now for {Version} was refused: {Why}")]
    public static partial void InstallNowRefused(ILogger logger, string version, string why);

    /// <summary>The relays had not all ended in time.</summary>
    [LoggerMessage(
        EventId = 60,
        Level = LogLevel.Warning,
        Message = "Not every relay had ended within {Seconds} s; Update.exe ends whatever is left under the install root.")]
    public static partial void RelaysDidNotEnd(ILogger logger, double seconds);

    [LoggerMessage(
        EventId = 61,
        Level = LogLevel.Warning,
        Message = "Update {Version} was not installed, because not every session had closed within {Minutes} minutes. Still closing: {Sessions}.")]
    public static partial void SessionsDidNotClose(ILogger logger, string version, double minutes, string sessions);

    [LoggerMessage(
        EventId = 62,
        Level = LogLevel.Warning,
        Message = "The {Toast} update toast could not be raised.")]
    public static partial void ToastFailed(ILogger logger, string toast, Exception failure);

    [LoggerMessage(
        EventId = 63,
        Level = LogLevel.Warning,
        Message = "{What} failed.")]
    public static partial void SeamFailed(ILogger logger, string what, Exception failure);

    [LoggerMessage(
        EventId = 64,
        Level = LogLevel.Warning,
        Message = "The update check failed. Nothing was changed, and the next check runs in {Minutes} minutes.")]
    public static partial void PassFailed(ILogger logger, double minutes, Exception failure);

    [LoggerMessage(
        EventId = 65,
        Level = LogLevel.Warning,
        Message = "The update check did not answer within its budget of {BudgetMinutes} minutes and was abandoned. That is a slow or dead source, not a defect here.")]
    public static partial void CheckTimedOut(ILogger logger, double budgetMinutes);

    [LoggerMessage(
        EventId = 66,
        Level = LogLevel.Error,
        Message = "A step of the update core failed; it looks again at the next change or check.")]
    public static partial void TickFailed(ILogger logger, Exception failure);

    [LoggerMessage(
        EventId = 67,
        Level = LogLevel.Error,
        Message = "The background could not be asked to exit after the hand-over; Update.exe ends it once its 60 s wait runs out.")]
    public static partial void ExitRequestFailed(ILogger logger, Exception failure);

    [LoggerMessage(
        EventId = 68,
        Level = LogLevel.Information,
        Message = "BrowserAI {Version} is installed: this start is the version the update was for.")]
    public static partial void AfterUpdateInstalled(ILogger logger, string version);

    [LoggerMessage(
        EventId = 69,
        Level = LogLevel.Warning,
        Message = "The update to {Target} failed: this start is still {Running}. Velopack's own account is in {Log}.")]
    public static partial void AfterUpdateFailed(ILogger logger, string target, string running, string log);

    [LoggerMessage(
        EventId = 70,
        Level = LogLevel.Warning,
        Message = "An after-update start was given '{Target}' and is '{Running}', and one of the two is not a version, so no toast is raised.")]
    public static partial void AfterUpdateNotAVersion(ILogger logger, string target, string running);

    [LoggerMessage(
        EventId = 71,
        Level = LogLevel.Warning,
        Message = "The background went down before update {Version} was handed to the installer, so nothing was installed.")]
    public static partial void InstallAbandoned(ILogger logger, string version);

    [LoggerMessage(
        EventId = 72,
        Level = LogLevel.Information,
        Message = "Update {Version} was tried before and did not install. Tries so far: {Tries}. It does not install by itself before {Until:u}, and Install now on the page does not wait for that.")]
    public static partial void TriedBefore(ILogger logger, string version, int tries, DateTimeOffset until);

    [LoggerMessage(
        EventId = 73,
        Level = LogLevel.Warning,
        Message = "The record of the last try to install an update, {Where}, cannot be used, so no update waits because of it: {Why}")]
    public static partial void LastTryUnreadable(ILogger logger, string where, string why);

    [LoggerMessage(
        EventId = 74,
        Level = LogLevel.Warning,
        Message = "The try to install an update could not be recorded in {Where}. If the update does not install, the next try comes after the shortest wait. {Why}")]
    public static partial void LastTryUnwritable(ILogger logger, string where, string why);

    [LoggerMessage(
        EventId = 75,
        Level = LogLevel.Information,
        Message = "The record of the last try to install an update, {Where}, is about the version that runs now and could not be removed: {Why}")]
    public static partial void LastTryNotRemoved(ILogger logger, string where, string why);

    [LoggerMessage(
        EventId = 76,
        Level = LogLevel.Information,
        Message = "The package of update {Version} was deleted, so that the next check downloads it again and Update.exe is written anew.")]
    public static partial void PackageDropped(ILogger logger, string version);

    [LoggerMessage(
        EventId = 77,
        Level = LogLevel.Warning,
        Message = "The package of update {Version} could not be deleted, so the next try is made with the same package and the same Update.exe.")]
    public static partial void PackageNotDropped(ILogger logger, string version, Exception failure);

    [LoggerMessage(
        EventId = 78,
        Level = LogLevel.Information,
        Message = "Update {Version} cannot be installed now, because {Program} has {Held} open. Nothing was closed for it. BrowserAI looks again at {Again:u}.")]
    public static partial void ProgramInTheWay(ILogger logger, string version, string program, string held, DateTimeOffset again);

    [LoggerMessage(
        EventId = 79,
        Level = LogLevel.Warning,
        Message = "Whether another program has a file of BrowserAI's open was not known within {Seconds} s.")]
    public static partial void InstallFolderLookTooLong(ILogger logger, double seconds);

    [LoggerMessage(
        EventId = 80,
        Level = LogLevel.Warning,
        Message = "The look for a program in the way of update {Version} did not get to its end, so nothing was closed. BrowserAI looks again at {Again:u}.")]
    public static partial void InstallFolderLookUnfinished(ILogger logger, string version, DateTimeOffset again);

    [LoggerMessage(
        EventId = 81,
        Level = LogLevel.Warning,
        Message = "{Looks} looks in a row for a program in the way of update {Version} did not get to their end, so the update goes on without that answer.")]
    public static partial void InstallFolderLookGivenUp(ILogger logger, int looks, string version);

    [LoggerMessage(
        EventId = 82,
        Level = LogLevel.Warning,
        Message = "Update {Version} was not installed, because it would delete the session in {Directory}, which is inside BrowserAI's own program folder. Nothing was closed for it. Move that folder to another place once its browser is closed and the conversation that used it has ended, or have an agent destroy the session. BrowserAI looks again at {Again:u}.")]
    public static partial void SessionInTheProgramFolder(ILogger logger, string version, string directory, DateTimeOffset again);

    [LoggerMessage(
        EventId = 83,
        Level = LogLevel.Information,
        Message = "Update {Version} was about to install without asking, and an app is connecting to BrowserAI, so it waits for that app.")]
    public static partial void AnAppConnects(ILogger logger, string version);
}
