// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Makes a session directory's folders for a test that builds a session by hand. The product
/// makes them on its file-system thread; this uses the calling thread.
/// </summary>
internal static class SessionFolders
{
    public static void Create(SessionPath path)
    {
        ArgumentNullException.ThrowIfNull(path);

        _ = Directory.CreateDirectory(path.FullPath);
        _ = Directory.CreateDirectory(Path.Combine(path.FullPath, SessionLayout.ProfileFolderName));
        _ = Directory.CreateDirectory(Path.Combine(path.FullPath, SessionLayout.OutputFolderName));
        _ = Directory.CreateDirectory(Path.Combine(path.FullPath, SessionLayout.DownloadsFolderName));
    }
}
