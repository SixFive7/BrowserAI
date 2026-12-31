// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using Microsoft.Extensions.Logging;

namespace BrowserAI.Sessions;

/// <summary>The log messages of the session tools.</summary>
internal static partial class SessionToolLog
{
    /// <summary>A session was opened, by an init or by a resume.</summary>
    [LoggerMessage(EventId = 40, Level = LogLevel.Information, Message = "Session open at {Directory}, headed: {Headed}; created by this connection: {CreatedHere}.")]
    public static partial void Opened(ILogger logger, string directory, bool headed, bool createdHere);

    /// <summary>The <c>why</c> that a caller gave for one call about a session.</summary>
    /// <remarks>
    /// It is free text of a model's, written as it came. The session's record keeps every
    /// <c>why</c>; this line is for the shared log, and gets there only with the session's
    /// <c>debug</c> on.
    /// </remarks>
    [LoggerMessage(EventId = 47, Level = LogLevel.Information, Message = "{Tool}: {Why}")]
    public static partial void Why(ILogger logger, string tool, string why);

    /// <summary>
    /// The <c>why</c> that a caller gave for a call about a session that is not open.
    /// </summary>
    /// <remarks>
    /// It names the folder, because a closed session has no log of its own open, and in the process
    /// log the line could be about any session.
    /// </remarks>
    [LoggerMessage(EventId = 48, Level = LogLevel.Information, Message = "{Tool} on the closed session at {Directory}: {Why}")]
    public static partial void WhyForClosedSession(ILogger logger, string tool, string directory, string why);

    /// <summary>A resume found the recorded path gone and repaired the record.</summary>
    [LoggerMessage(
        EventId = 41,
        Level = LogLevel.Warning,
        Message = "Session directory moved: browserai.data recorded '{Recorded}', where this session is no longer, and it was opened at '{Actual}'. The record has been repaired.")]
    public static partial void DirectoryMoved(ILogger logger, string recorded, string actual);

    /// <summary>A session directory was deleted.</summary>
    [LoggerMessage(EventId = 42, Level = LogLevel.Information, Message = "Session destroyed at {Directory}; {CouldNotRemove} item(s) could not be removed.")]
    public static partial void Destroyed(ILogger logger, string directory, int couldNotRemove);

    /// <summary>A session's purpose was replaced.</summary>
    [LoggerMessage(EventId = 43, Level = LogLevel.Information, Message = "Purpose of {Directory} changed from '{Previous}' to '{Purpose}'.")]
    public static partial void PurposeChanged(ILogger logger, string directory, string previous, string purpose);

    /// <summary>The folder was locked and the child could not be started.</summary>
    [LoggerMessage(EventId = 44, Level = LogLevel.Error, Message = "Session at {Directory} was locked but its browser runtime could not be started; the lock has been released.")]
    public static partial void CouldNotOpen(ILogger logger, string directory, Exception failure);

    /// <summary>An opening that was under way when an update began to install was not published.</summary>
    [LoggerMessage(EventId = 73, Level = LogLevel.Information, Message = "Session at {Directory} was not opened, because an update is being installed; everything that its opening started is ended.")]
    public static partial void NotOpenedForAnUpdate(ILogger logger, string directory);

    /// <summary>
    /// A call that needs the browser was refused because its browser could not be installed.
    /// </summary>
    [LoggerMessage(
        EventId = 45,
        Level = LogLevel.Information,
        Message = "'{Tool}' was refused because {Browser} could not be installed. The session stays open.")]
    public static partial void CallRefusedWithoutItsBrowser(ILogger logger, string tool, string browser);

    /// <summary>A call waits for its browser's download, and goes on by itself after it.</summary>
    [LoggerMessage(
        EventId = 57,
        Level = LogLevel.Information,
        Message = "'{Tool}' on the session at {Directory} waits until {Browser} is downloaded, and goes on by itself after that.")]
    public static partial void WaitsForItsBrowser(ILogger logger, string tool, string directory, string browser);

    /// <summary>The session index could not be listed, so an answer says nothing about other sessions.</summary>
    [LoggerMessage(
        EventId = 72,
        Level = LogLevel.Warning,
        Message = "The session index could not be listed. The session opened all the same; its answer says nothing about other sessions.")]
    public static partial void IndexCouldNotBeListed(ILogger logger, Exception failure);

    /// <summary>The provisioning state could not be read at all.</summary>
    /// <remarks>
    /// No refusal, because the browser may well be installed. When it is missing, the launch says
    /// so with its own cause.
    /// </remarks>
    [LoggerMessage(
        EventId = 46,
        Level = LogLevel.Warning,
        Message = "Whether {Browser} is provisioned could not be determined; the call was allowed through, not refused on a guess.")]
    public static partial void ProvisioningUnreadable(ILogger logger, string browser, Exception failure);

    /// <summary>A connection took over a session whose client had gone.</summary>
    [LoggerMessage(
        EventId = 51,
        Level = LogLevel.Information,
        Message = "The session at {Directory} was kept while no client drove it, and {Connection} drives it now; its browser never closed.")]
    public static partial void TakenOver(ILogger logger, string directory, string connection);

    /// <summary>
    /// A session's client went, and the host keeps the session. <c>until</c> is a clause that says
    /// what ends it.
    /// </summary>
    [LoggerMessage(
        EventId = 52,
        Level = LogLevel.Information,
        Message = "The client driving the session at {Directory} went away ({Connection}). Its browser is kept {Until}.")]
    public static partial void KeptWithoutAClient(ILogger logger, string directory, string connection, string until);

    /// <summary>
    /// A session whose client went was released, and why. Into the process log, because the
    /// session's own log is being torn down.
    /// </summary>
    [LoggerMessage(
        EventId = 53,
        Level = LogLevel.Information,
        Message = "Released the session at {Directory}, which no client drove: {Why}")]
    public static partial void ReleasedWithoutAClient(ILogger logger, string directory, string why);

    /// <summary>
    /// Releasing a session whose client went failed, and the session is left to the shutdown of
    /// this process.
    /// </summary>
    [LoggerMessage(
        EventId = 54,
        Level = LogLevel.Error,
        Message = "Releasing the session at {Directory}, which no client drove, failed. Its child's job still ends its browser when this process ends.")]
    public static partial void ReleaseFailed(ILogger logger, string directory, Exception failure);

    /// <summary>
    /// A look into a session was answered or refused, and its row is not in that session's record.
    /// </summary>
    /// <remarks>
    /// This line is then the only place where the look is kept, so it carries who looked and why,
    /// as the row would.
    /// </remarks>
    [LoggerMessage(
        EventId = 55,
        Level = LogLevel.Warning,
        Message = "{By} looked at the session at {Directory}, and the look could not be written into the session's record. Their why: {Why} The reason: {Reason}")]
    public static partial void LookNotRecorded(ILogger logger, string by, string directory, string why, string reason);

    /// <summary>
    /// A destroy ended with the session's record still there, because something kept it open.
    /// </summary>
    [LoggerMessage(
        EventId = 56,
        Level = LogLevel.Warning,
        Message = "The session at {Directory} is not destroyed yet: something kept its record open for the {Patience} the destroy waited. {CouldNotRemove} item(s) could not be removed, and the session stays in the index.")]
    public static partial void NotYetDestroyed(ILogger logger, string directory, TimeSpan patience, int couldNotRemove);

    /// <summary>A destroy came to another session in the folder, which it left, and stopped.</summary>
    [LoggerMessage(
        EventId = 94,
        Level = LogLevel.Warning,
        Message = "The destroy of the session at {Directory} stopped: {Others} other session(s) came into its folder while it was at work, and were left as they are. The session's own record still stands: {TheRecordStands}.")]
    public static partial void StoppedAtAnotherSession(ILogger logger, string directory, int others, bool theRecordStands);

    /// <summary>
    /// A destroy could not get the folder's gate for its last pass, and deleted nothing more.
    /// </summary>
    [LoggerMessage(
        EventId = 61,
        Level = LogLevel.Warning,
        Message = "The session at {Directory} is not destroyed yet: another BrowserAI held the directory's gate for the {Patience} the destroy waited, so the rest was left where it is and the session stays in the index.")]
    public static partial void NotDestroyedWithoutTheGate(ILogger logger, string directory, TimeSpan patience);

    /// <summary>
    /// A call waits for this machine's browsers, and goes on by itself after that.
    /// </summary>
    [LoggerMessage(
        EventId = 58,
        Level = LogLevel.Information,
        Message = "'{Tool}' waits for this machine's browsers and goes on by itself after that: {Why}.")]
    public static partial void WaitsForTheBrowsers(ILogger logger, string tool, string why);

    /// <summary>A valid call was held back once, and its caller told how to go on.</summary>
    [LoggerMessage(
        EventId = 59,
        Level = LogLevel.Information,
        Message = "'{Tool}' on {Directory} was held back once. The same call goes through when it comes again.")]
    public static partial void CallHeldBack(ILogger logger, string tool, string directory);

    // Event ids that an older build wrote. They are used for nothing else.
    // RETIRED-EVENT-IDS: 49, 50
}
