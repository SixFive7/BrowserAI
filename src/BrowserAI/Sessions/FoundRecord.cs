// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Sessions;

/// <summary>
/// What a look for a session's record found: the record, a <c>browserai.data</c> in which nothing was ever
/// recorded, or no such file.
/// </summary>
/// <remarks>
/// Neither of the last two is a session, and each has another way out. Every tool that refuses such a folder asks
/// <see cref="WhyNone"/>, so that none says that a file is missing which is there. What is there and cannot be read, a
/// directory of that name too, is not in here: that is a <see cref="SessionRecordException"/>.
/// </remarks>
/// <param name="Record">The record, or <see langword="null"/> when the folder holds no session.</param>
/// <param name="FileIsThere">Whether <c>browserai.data</c> was there at the look.</param>
internal readonly record struct FoundRecord(SessionRecord? Record, bool FileIsThere)
{
    /// <summary>Why a call has no session to work on.</summary>
    /// <param name="location">The folder.</param>
    /// <param name="so">What that means for the call, as the end of a sentence.</param>
    /// <param name="withoutTheFile">The whole refusal of a folder without the file.</param>
    public string WhyNone(SessionPath location, string so, string withoutTheFile)
    {
        ArgumentNullException.ThrowIfNull(location);

        return !FileIsThere ? withoutTheFile
            : File.Exists(location.LockFile) ? SessionErrors.NothingWasEverRecorded(location.FullPath, so)
            : SessionErrors.NothingShowsWhoMadeTheFolder(location.FullPath, so);
    }
}
