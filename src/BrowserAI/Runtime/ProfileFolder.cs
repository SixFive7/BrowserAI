// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Sessions;

namespace BrowserAI.Runtime;

/// <summary>A session's profile folder from the outside: whether a browser can be started on it, and whether a running Chromium is really on it.</summary>
/// <remarks>
/// Chromium does not say in words that it cannot use a profile folder. When the folder cannot be made it puts a box on the
/// desktop and waits, so the call runs into Playwright's three-minute timeout. When the folder refuses the account it ends
/// with exit code 21, which Playwright reports as "Browser is already in use". And a Windows policy named
/// <c>UserDataDir</c> replaces the folder on the command line without a word. <c>internals/facts/chromium.md</c> says
/// how to check each again.
/// </remarks>
internal static class ProfileFolder
{
    /// <summary>The file a running Chromium holds in its profile folder.</summary>
    /// <remarks>
    /// Chromium opens it with <c>FILE_FLAG_DELETE_ON_CLOSE</c>, so Windows removes it however the
    /// browser ends, and its existence means a Chromium runs there.
    /// </remarks>
    public const string ChromiumLockFileName = "lockfile";

    /// <summary>Why no browser can be started on a profile folder, or <see langword="null"/> when one can.</summary>
    /// <remarks>It does what a browser does first: it makes the folder when it is missing, and makes a file in it that goes again as it is closed.</remarks>
    public static async Task<string?> WhyUnusableAsync(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);

        try
        {
            await FileSystemThread.CreatePrivateDirectoryAsync(profileDirectory).ConfigureAwait(false);

            using var probe = File.OpenHandle(
                Path.Combine(profileDirectory, $"browserai-{Guid.NewGuid():N}.tmp"),
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                FileOptions.Asynchronous | FileOptions.DeleteOnClose);

            return null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return failure.Message;
        }
    }

    /// <summary>
    /// Whether a Chromium runs on this folder now: its lock file is there. Windows deletes that file when the
    /// browser ends, however it ends; only a power failure can leave one behind.
    /// </summary>
    public static bool HoldsAChromium(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);

        // A metadata query, which may be made outside the file-system thread.
        return File.Exists(Path.Combine(profileDirectory, ChromiumLockFileName));
    }

    /// <summary>The folder a running Chromium really keeps its profile in, or <see langword="null"/> when no window of the process names one.</summary>
    /// <remarks>
    /// Chromium gives an invisible window the folder it settled on as its title, after its policy and its fall-back. Any program
    /// can make such a window, so only the windows of the browser's own main process are asked.
    /// </remarks>
    public static string? OfTheChromium(int processId)
    {
        foreach (var window in MessageWindows.Walk(MessageWindows.ChromiumSingletonClass).Windows)
        {
            if (window.ProcessId == processId && MessageWindows.TitleOf(window.Handle) is { } title && Path.IsPathFullyQualified(title))
            {
                return title;
            }
        }

        return null;
    }
}

/// <summary>A browser server that was not started because its session's profile folder cannot be used.</summary>
/// <remarks>An exception for the reason <see cref="FirefoxProfileLockedException"/> is one.</remarks>
internal sealed class ProfileUnusableException : Exception
{
    /// <summary>Creates the refusal, with the sentence of <see cref="SessionErrors.ProfileCannotBeUsed"/>.</summary>
    public ProfileUnusableException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the refusal.</summary>
    public ProfileUnusableException()
        : base("The profile folder cannot be used.")
    {
    }

    /// <summary>Creates the refusal, with the error catalogue's sentence and what was under it.</summary>
    public ProfileUnusableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
