// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using BrowserAI.Interop;
using BrowserAI.Sessions;

namespace BrowserAI.Runtime;

/// <summary>Firefox's profile lock: the check that refuses a launch on a profile that is open, and which process has it open.</summary>
/// <remarks>
/// <para>
/// The check is needed although a session's own lock already keeps two browsers off one profile. Playwright looks
/// only for Chromium's <c>lockfile</c>, so nothing upstream refuses a held Firefox profile: Firefox puts a dialog on the
/// desktop, and the launch waits out Playwright's three-minute timeout with nothing said.
/// </para>
/// <para>
/// Only a sharing violation proves that a profile is held. Firefox never deletes <c>parent.lock</c>, so every profile
/// that was ever used has one, and a check on existence would refuse every second launch.
/// </para>
/// </remarks>
internal static class FirefoxProfile
{
    /// <summary>Firefox's profile lock file, as it is spelled on Windows.</summary>
    public const string LockFileName = "parent.lock";

    /// <summary>The preference that stops Firefox registering itself with Windows for a restart after a reboot or an update.</summary>
    /// <remarks>
    /// Without it Windows starts Firefox again with the original command line, the session's profile included. Firefox 153.0
    /// reads the preference while it runs and unregisters. Chromium needs nothing like it: Playwright's command line is longer
    /// than the 1,023 characters Windows accepts, so its registration fails. <c>internals/kb/firefox.md</c> and
    /// <c>internals/kb/chromium.md</c> say how to check them again.
    /// </remarks>
    public const string RestartRegistrationPreference = "toolkit.winRegisterApplicationRestart";

    /// <summary>The preference that stops Firefox offering to remember a password, a prompt over the page that an agent cannot answer.</summary>
    /// <remarks>
    /// <para>
    /// Playwright hands these preferences to Firefox after it has started and before the first page, and writes no
    /// <c>user.js</c>. A preference that Firefox reads only as it starts therefore works from a profile's second launch.
    /// </para>
    /// <para>
    /// Firefox 156.0 showed no prompt on a fresh profile without the preference either, so it is known to be set, and not known
    /// to be what keeps the prompt away.
    /// </para>
    /// </remarks>
    public const string RememberSignonsPreference = "signon.rememberSignons";

    /// <summary>The lock file inside a profile directory, Playwright's <c>userDataDir</c>.</summary>
    public static string LockFileIn(string profileDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDirectory);
        return Path.Combine(profileDirectory, LockFileName);
    }

    /// <summary>Whether a Firefox may be launched on this profile. Ask before anything starts.</summary>
    /// <remarks>
    /// Firefox shares its lock file with nobody, so any open of ours is refused while it runs. The open here shares everything,
    /// so that two BrowserAIs that check at the same moment do not refuse each other, and it never creates the file. A failure
    /// other than a sharing violation is not taken for free, because a wrong "free" costs three minutes of silence.
    /// </remarks>
    public static FirefoxProfileState Inspect(string profileDirectory)
    {
        var lockFile = LockFileIn(profileDirectory);

        try
        {
            // Opened for asynchronous I/O, and nothing is read or written: the open is the question.
            using var probe = File.OpenHandle(
                lockFile,
                FileMode.Open,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete,
                FileOptions.Asynchronous);

            return new FirefoxProfileState(FirefoxProfileLockState.Free, lockFile, []);
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            // A profile Firefox has never opened: Firefox never removes the file.
            return new FirefoxProfileState(FirefoxProfileLockState.Free, lockFile, []);
        }
        catch (IOException failure) when (IsSharingViolation(failure))
        {
            return new FirefoxProfileState(
                FirefoxProfileLockState.Held,
                lockFile,
                Holders(lockFile, out var why),
                why);
        }
        catch (Exception failure) when (failure is UnauthorizedAccessException or IOException)
        {
            return new FirefoxProfileState(
                FirefoxProfileLockState.Unknown,
                lockFile,
                [],
                failure.Message);
        }
    }

    /// <summary>Which live processes hold a profile's <c>parent.lock</c> open.</summary>
    /// <remarks>
    /// It names holders and decides nothing: the Restart Manager also names the user's own Firefox. Never end a process on this
    /// answer alone, only one that was shown to run a BrowserAI browser, by full image path and creation time.
    /// </remarks>
    /// <exception cref="Win32Exception">The Restart Manager refused the question.</exception>
    public static IReadOnlyList<FileHolder> HoldersOf(string profileDirectory) =>
        RestartManager.HoldersOf(LockFileIn(profileDirectory));

    private static IReadOnlyList<FileHolder> Holders(string lockFile, out string? why)
    {
        try
        {
            why = null;
            return RestartManager.HoldersOf(lockFile);
        }
        catch (Win32Exception failure)
        {
            // The refusal stands: the sharing violation decided it, and this only names who.
            why = failure.Message;
            return [];
        }
    }

    private static bool IsSharingViolation(IOException failure) =>
        (failure.HResult & 0xFFFF) is 32 or 33;
}

/// <summary>What a profile's <c>parent.lock</c> says about launching into it.</summary>
internal enum FirefoxProfileLockState
{
    /// <summary>Nothing holds it. A launch may proceed.</summary>
    Free,

    /// <summary>A live process holds it, so a launch would raise the desktop dialog.</summary>
    Held,

    /// <summary>It could not be examined, which is treated as a refusal.</summary>
    Unknown,
}

/// <summary>The answer of the check.</summary>
/// <param name="State">Free, held, or unexaminable.</param>
/// <param name="LockFile">The file that was examined.</param>
/// <param name="Holders">Who holds it, when Windows would say.</param>
/// <param name="Why">Why the file could not be examined, or why its holder could not be named.</param>
internal sealed record FirefoxProfileState(
    FirefoxProfileLockState State,
    string LockFile,
    IReadOnlyList<FileHolder> Holders,
    string? Why = null)
{
    public bool MayLaunch => State is FirefoxProfileLockState.Free;
}

/// <summary>A Firefox launch that was refused because its profile is already open.</summary>
/// <remarks>
/// An exception, because the check stands in the one method every child launch goes through, and that method returns launch
/// options: <see langword="null"/> options would leave a caller free to ignore the refusal.
/// </remarks>
internal sealed class FirefoxProfileLockedException : Exception
{
    /// <summary>Creates the refusal, with the error catalogue's sentence.</summary>
    public FirefoxProfileLockedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the refusal.</summary>
    public FirefoxProfileLockedException()
        : base("A Firefox profile is held by another process.")
    {
    }

    /// <summary>Creates the refusal, with the error catalogue's sentence and what was under it.</summary>
    public FirefoxProfileLockedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The refusal a config earns, or <see langword="null"/> when the launch may proceed.</summary>
    /// <remarks>Chromium refuses a second browser on one profile itself, with a clear error, so only Firefox is checked.</remarks>
    public static FirefoxProfileLockedException? For(GeneratedConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!BrowserConfiguration.IsFirefox(config.Browser))
        {
            return null;
        }

        var state = FirefoxProfile.Inspect(config.ProfileDirectory);

        return state.MayLaunch
            ? null
            : new FirefoxProfileLockedException(SessionErrors.FirefoxProfileLocked(config.ProfileDirectory, state));
    }
}
