// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Concurrent;

namespace BrowserAI.Sessions;

/// <summary>The openings that have not published their session yet, and whether a session may be published now.</summary>
/// <remarks>
/// An install takes every session that is open and closes it. An opening that was under way goes on without its client,
/// and a session that it published after that would have a browser beside the installer. So from the step that takes the
/// sessions on none is published, and the install also waits until these openings have let go of what they started.
/// </remarks>
/// <param name="live">The sessions this process has open, by their key.</param>
/// <param name="gate">Guards the step in which every session is taken, and so this too.</param>
internal sealed class OpeningsUnderWay(ConcurrentDictionary<string, LiveSession> live, Lock gate)
{
    private readonly HashSet<Opening> _openings = [];

    /// <summary>Whether no session is published now, because an update installs.</summary>
    /// <remarks>Set in the step that takes the sessions, so that every session is either taken or refused.</remarks>
    public bool AreRefused
    {
        get
        {
            lock (gate)
            {
                return field;
            }
        }

        set
        {
            lock (gate)
            {
                field = value;
            }
        }
    }

    /// <summary>Begins an opening, which counts until its session is published or what this answers is disposed.</summary>
    public Opening Begin()
    {
        var opening = new Opening(this);

        lock (gate)
        {
            _ = _openings.Add(opening);
        }

        return opening;
    }

    /// <summary>Waits for every opening that is under way now.</summary>
    public Task WaitForEveryOneAsync()
    {
        lock (gate)
        {
            return Task.WhenAll(_openings.Select(static opening => opening.Over));
        }
    }

    /// <summary>One opening.</summary>
    internal sealed class Opening(OpeningsUnderWay all) : IDisposable
    {
        private readonly TaskCompletionSource _over = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Ends with the opening.</summary>
        public Task Over => _over.Task;

        /// <summary>Publishes the session, or answers that none may be published now.</summary>
        /// <param name="session">The session. Whoever takes every session has it from here on.</param>
        public bool TryPublish(LiveSession session)
        {
            lock (all.Gate)
            {
                if (all.AreRefused)
                {
                    return false;
                }

                all.Live[session.Location.Key] = session;
            }

            Dispose();
            return true;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            lock (all.Gate)
            {
                _ = all._openings.Remove(this);
            }

            _ = _over.TrySetResult();
        }
    }

    private ConcurrentDictionary<string, LiveSession> Live => live;

    private Lock Gate => gate;
}
