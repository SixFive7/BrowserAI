// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Registration;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A user PATH that lives in this object only, for tests that run an installer hook in this
/// process. Without it the hook would write the person's own PATH.
/// </summary>
internal sealed class ScratchUserPath : IUserPathStore
{
    public UserPathValue? Value { get; set; }

    /// <summary>How many times a change was announced.</summary>
    public int Announcements { get; private set; }

    /// <summary>What happens while the open windows are told, on the thread that tells them.</summary>
    public Action? WhenAnnounced { get; set; }

    /// <summary>How many times the value was written or deleted.</summary>
    public int Writes { get; private set; }

    /// <inheritdoc/>
    public string Where => "the suite's own scratch PATH";

    /// <summary>What another program does to the value right after a read, once for each entry.</summary>
    public Queue<Action<ScratchUserPath>> AfterReads { get; } = new();

    /// <inheritdoc/>
    public UserPathValue? Read()
    {
        var read = Value;

        if (AfterReads.TryDequeue(out var others))
        {
            others(this);
        }

        return read;
    }

    /// <inheritdoc/>
    public bool TryReplace(UserPathValue? before, UserPathValue? after)
    {
        if (Value != before)
        {
            return false;
        }

        Value = after;
        Writes++;
        return true;
    }

    /// <inheritdoc/>
    public void Announce()
    {
        Announcements++;
        WhenAnnounced?.Invoke();
    }
}
