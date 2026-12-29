// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Interop;

/// <summary>One live process that runs an image BrowserAI owns.</summary>
/// <param name="ProcessId">
/// Its pid, which says something only together with <paramref name="CreatedFileTime"/>.
/// </param>
/// <param name="CreatedFileTime">Its creation time, or 0 when Windows would not say.</param>
/// <param name="ImagePath">
/// The full path of its executable, or <see cref="UnknownProgram"/>. For a person to read, and never to
/// act on a process by.
/// </param>
internal sealed record RunningImage(int ProcessId, long CreatedFileTime, string ImagePath)
{
    /// <summary>What stands in the place of a path that Windows would not give.</summary>
    public const string UnknownProgram = "a program that Windows would not name, so it may be one of this folder";
}
