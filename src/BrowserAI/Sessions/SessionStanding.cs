// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;
using BrowserAI.Storage;

namespace BrowserAI.Sessions;

/// <summary>
/// What is being done with a session at this moment: whether something drives it, and whether a
/// destroy has touched it.
/// </summary>
/// <remarks>In one place, so that <c>browserai_list</c> and <c>browserai_catch_up</c> say the same.</remarks>
/// <param name="live">The sessions this process has open, by their key.</param>
internal sealed class SessionStanding(ConcurrentDictionary<string, LiveSession> live)
{
    private readonly ConcurrentDictionary<string, LiveSession> _live = live;

    /// <summary>The sessions this process is deleting right now, by their key.</summary>
    private readonly ConcurrentDictionary<string, DestroyMark> _destroying = new(StringComparer.Ordinal);

    /// <summary>The mark of a destroy that has not begun: it says nothing until <see cref="DestroyMark.Begin"/>.</summary>
    public DestroyMark MarkOf(SessionPath session) => new(_destroying, session.Key);

    /// <summary>
    /// Whether a <c>browserai_destroy</c> has touched a session that is still there.
    /// </summary>
    public enum DestroyStands
    {
        /// <summary>None has.</summary>
        None,

        /// <summary>One is deleting it at this moment.</summary>
        UnderWay,

        /// <summary>One began and did not finish.</summary>
        CutOff,
    }

    /// <summary>
    /// A destroy of this process, in <c>_destroying</c> from the moment it takes the session apart
    /// until the last file it can delete is gone.
    /// </summary>
    public sealed class DestroyMark(ConcurrentDictionary<string, DestroyMark> destroying, string key) : IDisposable
    {
        /// <summary>Says that the destroy has begun. A second call changes nothing.</summary>
        public void Begin() => destroying[key] = this;

        /// <summary>Says that it is over, and leaves the mark of a later destroy alone.</summary>
        public void Dispose() => destroying.TryRemove(new KeyValuePair<string, DestroyMark>(key, this));
    }

    /// <summary>What a destroy has to do with a session at this moment.</summary>
    /// <remarks>
    /// This process knows its own destroys, and the record tells of the others. A destroy of
    /// another BrowserAI is under way while the guard is held and nobody took the session since it
    /// began. Once that one lets the guard go for its last pass it reads as cut off, and the words
    /// for that, "has not finished", are true of both.
    /// </remarks>
    /// <param name="session">The canonicalised session directory.</param>
    /// <param name="record">Its record, or <c>null</c> when it could not be read.</param>
    public DestroyStands DestroyOf(SessionPath session, SessionRecord? record)
    {
        if (_destroying.ContainsKey(session.Key))
        {
            return DestroyStands.UnderWay;
        }

        if (record?.DestroyBegun is null)
        {
            return DestroyStands.None;
        }

        return record.ItsHolderBeganADestroy && SessionLock.ProbeLiveness(session).State is SessionLiveness.Held
            ? DestroyStands.UnderWay
            : DestroyStands.CutOff;
    }

    /// <summary>
    /// The line <c>browserai_list</c> prints about whether a session is being driven right now.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It asks the kernel about <c>browserai.lock</c>, through
    /// <see cref="SessionLock.ProbeLiveness"/>. Asking about the process would need a handle that
    /// this user may not be allowed, on a pid that Windows may have reused. Opening the record
    /// costs far more, and can create a file in a folder nobody asked it to touch.
    /// </para>
    /// <para>
    /// The answer is one of three, because a guard that cannot be read is an open question. Calling
    /// it free could cost a caller a session it is about to destroy.
    /// </para>
    /// <para>
    /// The holder is not named: a sharing violation says that the file is held and not by whom, and
    /// the record inside can describe an earlier holder.
    /// </para>
    /// <para>
    /// A session that is being destroyed is told as that, because the destroy is what holds it.
    /// </para>
    /// </remarks>
    /// <param name="session">The canonicalised session directory.</param>
    /// <param name="record">Its record, or <c>null</c> when it could not be read.</param>
    public string InUse(SessionPath session, SessionRecord? record)
    {
        if (DestroyOf(session, record) is DestroyStands.UnderWay)
        {
            return $"in use: no, it is being destroyed -- a {SessionToolSurface.Destroy} call is deleting it right now, so its files go while you read this, and what is missing was deleted.";
        }

        if (_live.ContainsKey(session.Key))
        {
            return "in use: YES -- this BrowserAI process is driving it right now.";
        }

        var answer = SessionLock.ProbeLiveness(session);

        return answer.State switch
        {
            SessionLiveness.Held =>
                $"in use: YES -- something holds '{session.LockFile}' right now. That is the kernel's answer about the file, not about who: the guard names whoever took the directory, so this does not say which process.",

            SessionLiveness.NotHeld =>
                $"in use: no -- nothing held '{session.LockFile}'. It is a snapshot, not a reservation: another agent can open the session immediately afterwards.",

            _ =>
                $"in use: UNKNOWN -- {answer.Why} Treat it as possibly in use; this is not the same answer as 'no'.",
        };
    }
}
