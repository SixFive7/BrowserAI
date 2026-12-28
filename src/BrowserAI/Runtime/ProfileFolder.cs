// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using BrowserAI.Sessions;

namespace BrowserAI.Runtime;

/// <summary>
/// A session's profile folder from the outside: whether a browser can be started on it, asked
/// before the start, and whether a Chromium that runs is really on it, asked after.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-28.</b> A profile folder a Chromium cannot use does not fail in words.
/// Where the folder cannot be made, Chromium puts a box on the desktop and waits behind it, so
/// the call runs into Playwright's three-minute launch timeout; once somebody closes the box it
/// runs on a folder of its own choice. Where the folder is there and refuses the account it ends
/// with exit code 21, which Playwright reads as <i>Browser is already in use</i> and answers with
/// an option BrowserAI does not have. And a Windows policy named <c>UserDataDir</c> takes the
/// place of the folder on the command line without a word. All of it is measured or read in
/// <see href="../../../internals/kb/chromium/profiles.md">the kb</see> and in
/// <see href="../../../internals/kb/playwright/configuration.md#policy">its entry on policy</see>.
/// </para>
/// </remarks>
internal static class ProfileFolder
{
    /// <summary>The file a running Chromium holds in its profile folder.</summary>
    /// <remarks>
    /// Chromium opens it with <c>FILE_FLAG_DELETE_ON_CLOSE</c>, so Windows takes it away however
    /// the browser ends, and that it is there says that a Chromium runs on this folder.
    /// </remarks>
    public const string ChromiumLockFileName = "lockfile";

    /// <summary>Why no browser can be started on a profile folder, or <see langword="null"/> when one can.</summary>
    /// <remarks>
    /// <b>It does what a browser does first</b>: the folder is made when it is missing, and a file
    /// is made in it and goes again as it is closed. One of each per browser server, so a session
    /// pays for it once.
    /// </remarks>
    /// <param name="profileDirectory">The profile folder, Playwright's <c>userDataDir</c>.</param>
    /// <returns>What Windows said, or <see langword="null"/>.</returns>
    public static async Task<string?> WhyUnusableAsync(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);

        try
        {
            _ = await FileSystemThread.CreateDirectoryAsync(profileDirectory).ConfigureAwait(false);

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

    /// <summary>Whether a Chromium runs on this folder now.</summary>
    /// <param name="profileDirectory">The profile folder.</param>
    /// <returns>Whether its <see cref="ChromiumLockFileName"/> is there.</returns>
    public static bool HoldsAChromium(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);

        // A metadata query, which the file-system thread's ban leaves where it is.
        return File.Exists(Path.Combine(profileDirectory, ChromiumLockFileName));
    }

    /// <summary>The folder a running Chromium says it keeps its profile in.</summary>
    /// <remarks>
    /// Chromium gives a window no person sees the folder it settled on as its title, after its
    /// policy and its fall-back. Its other windows of that class have no title or one that is no
    /// path. Any program can make such a window, so only the browser's own process is asked.
    /// </remarks>
    /// <param name="processId">The browser's main process.</param>
    /// <returns>The folder, or <see langword="null"/> when no window of the process names one.</returns>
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
/// <remarks>
/// An exception for the reason <see cref="FirefoxProfileLockedException"/> is one: the check stands
/// in the one function every start of a browser server goes through, which has no other way to say
/// that there is none.
/// </remarks>
internal sealed class ProfileUnusableException : Exception
{
    /// <summary>Creates the refusal.</summary>
    /// <param name="message">The error catalogue's sentence, <see cref="SessionErrors.ProfileCannotBeUsed"/>.</param>
    public ProfileUnusableException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the refusal.</summary>
    public ProfileUnusableException()
        : base("The profile folder cannot be used.")
    {
    }

    /// <summary>Creates the refusal.</summary>
    /// <param name="message">The error catalogue's sentence.</param>
    /// <param name="innerException">What was under it.</param>
    public ProfileUnusableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
