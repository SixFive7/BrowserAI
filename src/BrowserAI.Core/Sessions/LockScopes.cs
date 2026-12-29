// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>The named locks of this product, in one place, so that two components cannot disagree about a name.</summary>
/// <remarks>
/// <list type="table">
///   <item>
///     <term>One session directory, while it is created or taken</term>
///     <description><c>Global\BrowserAI-{sha256(path)[..32]}</c>, held for milliseconds</description>
///   </item>
///   <item>
///     <term>One session, proving who owns it</term>
///     <description><c>browserai.lock</c> opened <c>FileShare.Read</c>, held for the session's life</description>
///   </item>
///   <item>
///     <term>The machine, for the sweep</term>
///     <description><c>Global\BrowserAI-Sweep</c>, held for one sweep pass</description>
///   </item>
///   <item>
///     <term>One install root, for the markers older builds left</term>
///     <description><c>Global\BrowserAI-Live-{sha256(root)[..32]}</c>, held while they are reclaimed</description>
///   </item>
///   <item>
///     <term>One browser under one browsers root, for a download</term>
///     <description><c>Global\BrowserAI-Provision-{sha256[..32]}</c>, held while it is fetched or replaced</description>
///   </item>
///   <item>
///     <term>One browsers root, for the installer at work in it</term>
///     <description>The same name over another key, held while an installer runs. Always taken after the one of the browser</description>
///   </item>
///   <item>
///     <term>One install and data root, for a registration pass</term>
///     <description><c>Global\BrowserAI-Registration-{install[..32]}-{data[..32]}</c>, held for one pass over the clients' entries and for an update hook's steps</description>
///   </item>
///   <item>
///     <term>One background's record</term>
///     <description><c>Global\BrowserAI-Record-{sha256(path)[..32]}</c>, held for one change to the file</description>
///   </item>
/// </list>
/// <para>
/// A scope that is held for a session's life is never waited for: the caller gets the answer who
/// has it, and decides itself whether to try again. The sweep is skipped when somebody holds it,
/// because the holder scans the same store.
/// </para>
/// <para>
/// Every name is <c>Global\</c>, with no <c>Local\</c> fallback. A <c>Local\</c> name is scoped to
/// the logon session, so a Remote Desktop session and the console one would each get their own
/// lock, and both would report success over one directory.
/// </para>
/// </remarks>
internal static class LockScopes
{
    /// <summary>The only namespace prefix this product uses for a named object.</summary>
    public const string GlobalPrefix = @"Global\";

    /// <summary>The per-directory mutex's fixed prefix.</summary>
    public const string PerDirectoryPrefix = $@"{GlobalPrefix}BrowserAI-";

    /// <summary>
    /// How many hex characters of the path's SHA-256 go into a mutex name: 128 bits. The worst a
    /// collision does is make two directories wait for each other for a few milliseconds.
    /// </summary>
    public const int PerDirectoryHashLength = 32;

    /// <summary>The machine-wide sweep mutex.</summary>
    public const string Sweep = $@"{GlobalPrefix}BrowserAI-Sweep";

    /// <summary>The fixed prefix of the lock on a background's record.</summary>
    public const string BackgroundRecordPrefix = $@"{GlobalPrefix}BrowserAI-Record-";

    /// <summary>
    /// The bounded wait on the per-directory gate, which covers creating or taking a session
    /// directory.
    /// </summary>
    /// <remarks>
    /// A hang detector and no budget. It has to outlast <see cref="RenameWindowWaitsInsideTheGate"/>
    /// waits of <c>RenameWindow.Budget</c> in one hold, 90 s, plus the queue of the other processes
    /// that take the same directory: shorter, and a caller is told that a process is stuck while the
    /// holder is only waiting. Most processes never queue here, because
    /// <c>SessionLock.ProbeForHolderAsync</c> answers who the holder is in front of the gate; the
    /// size does not count on that. <c>SessionLockTests.TheGateOutlastsEveryWaitTakenInsideIt</c>
    /// holds the sum.
    /// </remarks>
    public static TimeSpan PerDirectoryGate => SessionTimes.PerDirectoryGate;

    /// <summary>
    /// How many waits of <c>RenameWindow.Budget</c> one hold of <see cref="PerDirectoryGate"/> can
    /// contain, one after another. A new wait inside the gate has to be counted here.
    /// </summary>
    /// <remarks>
    /// The three of <c>SessionLock.TakeOrReportAsync</c>: reading the record, moving
    /// <c>browserai.lock</c> into place, and opening it again to hold it.
    /// </remarks>
    public static int RenameWindowWaitsInsideTheGate => 3;

    /// <summary>Zero, for every lock a caller can reason about: contention is answered at once with who holds it.</summary>
    public static TimeSpan NeverWaits => TimeSpan.Zero;

}
