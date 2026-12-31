// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>The log messages of the registration.</summary>
internal static partial class RegistrationLog
{

    /// <summary>The entry was written.</summary>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Registered '{Server}' with {App} as a user-scoped MCP server pointing at {Command}, using {Client}. It is available in every repository and needs no file in any of them.")]
    public static partial void Registered(ILogger logger, string server, string app, string command, string client);

    /// <summary>An entry was already there and was left alone.</summary>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "'{Server}' is already registered with {App}, so nothing was changed there. This build would have pointed it at {Command}; a registration that already does is never rewritten, because any arguments on it may not be ours.")]
    public static partial void AlreadyRegistered(ILogger logger, string server, string app, string command);

    /// <summary>The entry was removed.</summary>
    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Information,
        Message = "Removed '{Server}' from {App}'s user-scoped MCP servers.")]
    public static partial void Unregistered(ILogger logger, string server, string app);

    /// <summary>An entry of ours named a file that is not there any more, and names this install's now.</summary>
    [LoggerMessage(
        EventId = 11,
        Level = LogLevel.Information,
        Message = "Repaired the MCP registration with {App}: it named '{Was}', and now names '{Now}'.")]
    public static partial void Repairing(ILogger logger, string app, string was, string now);

    /// <summary>There was nothing to remove.</summary>
    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Information,
        Message = "There was no '{Server}' registered with {App} to remove. Nothing is wrong: this is what uninstalling a BrowserAI that was already unregistered looks like.")]
    public static partial void NothingToUnregister(ILogger logger, string server, string app);

    /// <summary>An app is switched off, and no entry of ours is in it.</summary>
    [LoggerMessage(
        EventId = 39,
        Level = LogLevel.Information,
        Message = "BrowserAI is switched off for {App}, and there was no entry named '{Server}' there to remove.")]
    public static partial void NothingOfOursIn(ILogger logger, string app, string server);

    /// <summary>What a pass took out, or could not, was not written into the settings.</summary>
    [LoggerMessage(
        EventId = 40,
        Level = LogLevel.Warning,
        Message = "BrowserAI could not write into '{Path}' which apps it still has to be taken out of. The next start looks again in those the file names.")]
    public static partial void NotSettled(ILogger logger, string path, Exception failure);

    /// <summary>A person reset settings that could not be read.</summary>
    [LoggerMessage(
        EventId = 41,
        Level = LogLevel.Information,
        Message = "BrowserAI's settings in '{Path}' could not be read and were reset to the defaults on the page. The old file is kept as '{Kept}'.")]
    public static partial void SettingsReset(ILogger logger, string path, string kept);

    /// <summary>A person asked for a reset, and the file could not be moved.</summary>
    [LoggerMessage(
        EventId = 42,
        Level = LogLevel.Warning,
        Message = "BrowserAI's settings in '{Path}' could not be reset, because the file could not be moved. Nothing has changed.")]
    public static partial void SettingsNotReset(ILogger logger, string path, Exception failure);

    /// <summary>
    /// One app is not on this PC. This is ordinary, because every run asks about every app RegisterAI
    /// knows; none at all is <see cref="NoAppFound"/>.
    /// </summary>
    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Information,
        Message = "{App} was not found, so BrowserAI has not registered itself with it. BrowserAI's first start that finds it does.")]
    public static partial void NoClient(ILogger logger, string app);

    /// <summary>A removal found no app to remove BrowserAI from.</summary>
    [LoggerMessage(
        EventId = 12,
        Level = LogLevel.Information,
        Message = "{App} was not found, so there is nothing to remove BrowserAI from there, and nothing was changed.")]
    public static partial void NoClientToRemoveFrom(ILogger logger, string app);

    /// <summary>A removal that the app did not do.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="app">The app's name.</param>
    /// <param name="said">What happened, in the app's own words where it had any.</param>
    /// <param name="left">Whether an entry of BrowserAI's is still there, in one sentence.</param>
    /// <param name="byHand">
    /// The sentence with the line that removes the entry by hand, starting with a space, or nothing.
    /// </param>
    [LoggerMessage(
        EventId = 13,
        Level = LogLevel.Error,
        Message = "BrowserAI could not unregister itself from {App}. {Said} {Left}{ByHand}")]
    public static partial void RemovalFailed(ILogger logger, string app, string said, string left, string byHand);

    /// <summary>BrowserAI refused to register, or to touch an entry.</summary>
    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Error,
        Message = "BrowserAI refused to register itself. {Refusal}")]
    public static partial void Refused(ILogger logger, string refusal);

    /// <summary>A registration that the app did not do.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="app">The app's name.</param>
    /// <param name="said">What happened, in the app's own words where it had any.</param>
    /// <param name="missing">What leads to the end of the sentence.</param>
    /// <param name="next">What BrowserAI does about it, and what the person does.</param>
    /// <param name="byHand">
    /// The sentence with the line that registers by hand, starting with a space, or nothing.
    /// </param>
    [LoggerMessage(
        EventId = 7,
        Level = LogLevel.Error,
        Message = "BrowserAI could not register itself with {App}. {Said} BrowserAI is installed and working{Missing} {Next}{ByHand}")]
    public static partial void Failed(ILogger logger, string app, string said, string missing, string next, string byHand);

    /// <summary>The pass threw.</summary>
    [LoggerMessage(
        EventId = 8,
        Level = LogLevel.Error,
        Message = "The MCP registration pass threw. The install itself is unaffected -- a hook that throws breaks an installer, so this is caught here and reported instead.")]
    public static partial void PassFailed(ILogger logger, Exception failure);

    /// <summary>Where the record is, and what it says of each app.</summary>
    [LoggerMessage(
        EventId = 9,
        Level = LogLevel.Information,
        Message = "MCP registration state is at {Path}: {Outcomes}")]
    public static partial void RecordWritten(ILogger logger, string path, string outcomes);

    /// <summary>The record could not be written.</summary>
    [LoggerMessage(
        EventId = 10,
        Level = LogLevel.Warning,
        Message = "The MCP registration record at {Path} could not be written. The log record above is the only account of what happened.")]
    public static partial void RecordNotWritten(ILogger logger, string path, Exception failure);

    /// <summary>A kept entry's settings were written.</summary>
    [LoggerMessage(
        EventId = 16,
        Level = LogLevel.Information,
        Message = "The '{Server}' entry in {App} was kept and its settings were written; its approval reads '{Approval}' now.")]
    public static partial void SettingsWritten(ILogger logger, string server, string app, string approval);

    /// <summary>Every app's entry was as the settings say, and nothing was written.</summary>
    [LoggerMessage(
        EventId = 17,
        Level = LogLevel.Information,
        Message = "RegisterAI had nothing to change in any AI app ({Intent}), so nothing was written.")]
    public static partial void InStep(ILogger logger, RegistrationIntent intent);

    /// <summary>A pass looked at no app, and why.</summary>
    [LoggerMessage(
        EventId = 18,
        Level = LogLevel.Information,
        Message = "BrowserAI's settings were not followed ({Intent}): {Why}")]
    public static partial void NotFollowed(ILogger logger, RegistrationIntent intent, string why);

    /// <summary>The settings could not be read, so nothing changes until they can.</summary>
    [LoggerMessage(
        EventId = 19,
        Level = LogLevel.Warning,
        Message = "BrowserAI's settings could not be read, so nothing was set up or removed ({Intent}): {Why}")]
    public static partial void SettingsUnreadable(ILogger logger, RegistrationIntent intent, string why);

    /// <summary>A build that is not installed sets nothing up.</summary>
    [LoggerMessage(
        EventId = 20,
        Level = LogLevel.Debug,
        Message = "This BrowserAI is not installed, so no app's entry is set up or removed: {Refusal}")]
    public static partial void NotInstalledFollowsNothing(ILogger logger, string refusal);

    /// <summary>
    /// This pass waits for one of another process. It is logged before the wait, so that a log that
    /// ends inside one says what it waited for.
    /// </summary>
    [LoggerMessage(
        EventId = 25,
        Level = LogLevel.Information,
        Message = "Another set-up of the AI apps is under way in this install, so this one ({Intent}) waits for it, for at most {Seconds:0} s.")]
    public static partial void WaitingForAnotherPass(ILogger logger, RegistrationIntent intent, double seconds);

    /// <summary>An uninstall that goes on beside another pass, which did not end in time.</summary>
    [LoggerMessage(
        EventId = 26,
        Level = LogLevel.Warning,
        Message = "The uninstall removes BrowserAI from the AI apps without waiting any longer: {Why}. An entry named 'browserai' that the other one adds after this stays behind in that app's own settings.")]
    public static partial void UninstallNotWaiting(ILogger logger, string why);

    /// <summary>An install or an update that goes on beside another pass, which did not end in time.</summary>
    [LoggerMessage(
        EventId = 27,
        Level = LogLevel.Warning,
        Message = "The {Intent} goes on without waiting any longer: {Why}. BrowserAI's next start makes every app's entry follow BrowserAI's settings, whichever of the two wrote it last.")]
    public static partial void HookNotWaiting(ILogger logger, RegistrationIntent intent, string why);

    /// <summary>This pass took the lock over from one that ended without letting it go.</summary>
    [LoggerMessage(
        EventId = 28,
        Level = LogLevel.Warning,
        Message = "The BrowserAI that was setting the AI apps up in this install ended before it had finished, so this one ({Intent}) takes over.")]
    public static partial void OtherPassDied(ILogger logger, RegistrationIntent intent);

    /// <summary>
    /// A RegisterAI that another process of this install started still runs. It is logged before the
    /// wait for it.
    /// </summary>
    [LoggerMessage(
        EventId = 29,
        Level = LogLevel.Warning,
        Message = "A RegisterAI that another BrowserAI of this install started still runs (pid {ProcessId}, started {Started:o}), so this set-up ({Intent}) waits for it, for at most {Seconds:0} s.")]
    public static partial void RunLeftBehind(ILogger logger, int processId, DateTimeOffset started, RegistrationIntent intent, double seconds);

    /// <summary>Such a run did not end within the wait.</summary>
    [LoggerMessage(
        EventId = 30,
        Level = LogLevel.Warning,
        Message = "The RegisterAI with pid {ProcessId} still runs, and this set-up ({Intent}) goes on without waiting any longer. If it changes an app's entry after this, BrowserAI's next start makes that entry follow BrowserAI's settings.")]
    public static partial void RunOutlastsTheWait(ILogger logger, int processId, RegistrationIntent intent);

    /// <summary>Such a run has taken longer than a run may, and is not waited for.</summary>
    [LoggerMessage(
        EventId = 33,
        Level = LogLevel.Warning,
        Message = "A RegisterAI of this install that started {Started:o} (pid {ProcessId}) should have ended long ago, so it hangs, and this set-up ({Intent}) does not wait for it.")]
    public static partial void RunHangs(ILogger logger, int processId, DateTimeOffset started, RegistrationIntent intent);

    /// <summary>Whether another RegisterAI runs could not be read.</summary>
    [LoggerMessage(
        EventId = 31,
        Level = LogLevel.Warning,
        Message = "BrowserAI could not see whether another RegisterAI of this install still runs, so this set-up ({Intent}) goes on without waiting for one.")]
    public static partial void RunsNotRead(ILogger logger, RegistrationIntent intent, Exception failure);

    /// <summary>A pass that begins later, because the installer may be about to end this BrowserAI.</summary>
    [LoggerMessage(
        EventId = 32,
        Level = LogLevel.Information,
        Message = "This set-up ({Intent}) begins in {Seconds:0.0} s: another one, or a hook of the installer, has only just ended, and the installer ends every BrowserAI of this install after a hook.")]
    public static partial void BeginsLater(ILogger logger, RegistrationIntent intent, double seconds);

    /// <summary>A pass that missed an app, or could not say anything about them, for a reason that can pass.</summary>
    [LoggerMessage(
        EventId = 43,
        Level = LogLevel.Information,
        Message = "BrowserAI could not make every AI app follow its settings now, for a reason that can pass, so it looks at them again in {Minutes:0} minutes.")]
    public static partial void LooksAgain(ILogger logger, double minutes);

    /// <summary>
    /// A run made the change, and something beside the entry, such as its approval, is not as asked.
    /// </summary>
    [LoggerMessage(
        EventId = 34,
        Level = LogLevel.Warning,
        Message = "BrowserAI's entry in {App} was handled, and not all of it is as asked: {Error}")]
    public static partial void NotAllAsAsked(ILogger logger, string app, string error);

    /// <summary>Something RegisterAI advises about one app, in its own words.</summary>
    [LoggerMessage(
        EventId = 35,
        Level = LogLevel.Information,
        Message = "RegisterAI about {App}: {Advice}")]
    public static partial void Advised(ILogger logger, string app, string advice);

    /// <summary>A run that says nothing about any app.</summary>
    [LoggerMessage(
        EventId = 36,
        Level = LogLevel.Error,
        Message = "BrowserAI's registration with the AI apps ({Intent}) was not done. {Problem}")]
    public static partial void NoAnswer(ILogger logger, RegistrationIntent intent, string problem);

    /// <summary>
    /// None of the apps RegisterAI knows is on this PC. A warning, because no app can reach this
    /// BrowserAI.
    /// </summary>
    [LoggerMessage(
        EventId = 37,
        Level = LogLevel.Warning,
        Message = "None of the AI apps RegisterAI knows was found ({Intent}), so nothing points at BrowserAI. It is installed and working, and its first start that finds an app registers itself with it.")]
    public static partial void NoAppFound(ILogger logger, RegistrationIntent intent);

    /// <summary>RegisterAI reported an action by a word this version does not know.</summary>
    [LoggerMessage(
        EventId = 38,
        Level = LogLevel.Information,
        Message = "RegisterAI reports '{Action}' for {App}, a word this BrowserAI does not know; the entry there reads as asked.")]
    public static partial void DoneOtherwise(ILogger logger, string app, string action);
}
