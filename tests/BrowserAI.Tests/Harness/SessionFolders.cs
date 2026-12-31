// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Storage;
using Microsoft.Extensions.Logging.Abstractions;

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

    /// <summary>
    /// A session that was opened and closed before the test, by a BrowserAI that left no trace of it: it is in no index.
    /// </summary>
    public static async Task<SessionPath> PlantAsync(string directory)
    {
        var path = SessionPath.For(directory);

        Create(path);
        await (await SessionLock.TryAcquireAsync(
            path,
            new SessionLockRequest { Browser = ProvisionedBrowsers.Chromium, Purpose = "a session the suite put there" },
            NullLogger.Instance)).Acquired!.DisposeAsync();

        return path;
    }

    /// <summary>
    /// Whether a session's <c>browserai.lock</c> is there, for a test that waits until a destroy has deleted it.
    /// </summary>
    public static async Task<bool> GuardIsThereAsync(SessionPath path)
    {
        ArgumentNullException.ThrowIfNull(path);

        try
        {
            return await LockFile.ReadAsync(path.LockFile) is not null;
        }
        catch (Exception replacing) when (replacing is IOException or UnauthorizedAccessException)
        {
            // Refused for the instant of a rename or a deletion, so it is there or was a moment ago.
            return true;
        }
    }
}
