// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>Writes a session's entry into an index, for a test that reads the index next.</summary>
internal static class IndexEntries
{
    /// <summary>
    /// Records a session, and again until the index has its entry. BrowserAI gives the entry up when another program has
    /// its new file open for more than <see cref="SessionTimes.IndexMoveBudget"/>, because the next use of the session
    /// writes it again. A virus scanner on a busy PC does that.
    /// </summary>
    /// <remarks>
    /// Not for a test about an entry that cannot be written, and not where the entry has to be a new one: an entry that is
    /// there already ends it.
    /// </remarks>
    /// <param name="index">The index.</param>
    /// <param name="session">The session.</param>
    public static async Task RecordUntilKnownAsync(this SessionIndex index, SessionPath session)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(session);

        await index.RecordAsync(session);

        if (!index.Knows(session))
        {
            await WaitUntilAsync(
                async () =>
                {
                    Patience.AskedAgain("a session's entry in the index", SessionTimes.IndexMoveBudget);
                    await index.RecordAsync(session);
                    return index.Knows(session);
                },
                $"the index never got its entry for '{session.FullPath}'");
        }

        // A write that was given up can leave its new file behind, for the same reason, and so can one over an entry that
        // was there already. A test that counts the files of the index would count that one too.
        await WaitUntilAsync(
            () => Directory.EnumerateFiles(index.Root, $"{session.IndexKey}.new-*").All(IsDeleted),
            $"a new file of the entry for '{session.FullPath}' stayed in the index");
    }

    private static bool IsDeleted(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception held) when (held is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
