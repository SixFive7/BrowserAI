// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Interop;
using Microsoft.Win32;

namespace BrowserAI.Registration;

/// <summary>A PATH value as the registry holds it.</summary>
/// <param name="Text">The value, exactly as stored, unexpanded.</param>
/// <param name="Kind"><see cref="RegistryValueKind.ExpandString"/> or <see cref="RegistryValueKind.String"/>.</param>
internal sealed record UserPathValue(string Text, RegistryValueKind Kind);

/// <summary>
/// Where the user's PATH lives, and how a change to it is announced. A seam, so that a test never
/// writes the person's own PATH; the product uses <see cref="RegistryUserPathStore.User"/>.
/// </summary>
internal interface IUserPathStore
{
    /// <summary>Where this store is, for a log line.</summary>
    string Where { get; }

    /// <summary>The value, or <see langword="null"/> when there is none.</summary>
    /// <exception cref="IOException">There is one, and it is no text.</exception>
    UserPathValue? Read();

    /// <summary>
    /// Puts a value in the place of another, or removes it, in one step. It writes nothing and answers
    /// <see langword="false"/> when the value is no longer the one named.
    /// </summary>
    /// <param name="before">The value as it was read, or <see langword="null"/> for none.</param>
    /// <param name="after">The value to write, or <see langword="null"/> for none.</param>
    /// <exception cref="IOException">The value cannot be replaced in one step at this moment, and nothing was written.</exception>
    bool TryReplace(UserPathValue? before, UserPathValue? after);

    /// <summary>Tells running programs that the environment changed. It returns once each window has answered or had its second.</summary>
    void Announce();
}

/// <summary>A PATH value in the registry.</summary>
/// <param name="hive">The hive.</param>
/// <param name="subKey">The key under it.</param>
/// <param name="announce">Whether a change is broadcast to every top-level window.</param>
/// <param name="open">What opens the key in a transaction, or <see langword="null"/> for <see cref="TransactedKey.Open"/>. A test hands one that gives none.</param>
internal sealed class RegistryUserPathStore(RegistryKey hive, string subKey, bool announce, Func<RegistryKey, string, TransactedKey?>? open = null) : IUserPathStore
{
    /// <summary>The value's name.</summary>
    public const string ValueName = "Path";

    /// <summary><c>HKCU\Environment\Path</c>, the user's own PATH, announced on change.</summary>
    public static RegistryUserPathStore User { get; } = new(Registry.CurrentUser, "Environment", announce: true);

    /// <inheritdoc/>
    public string Where => $@"{hive.Name}\{subKey}\{ValueName}";

    /// <inheritdoc/>
    public UserPathValue? Read()
    {
        using var key = hive.OpenSubKey(subKey, writable: false);

        return key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) switch
        {
            null => null,
            string text => new UserPathValue(text, key.GetValueKind(ValueName)),

            // Taken for a value that is not there, it would be replaced and all that it holds lost.
            _ => throw new IOException($"The value is no text but {key.GetValueKind(ValueName)}, so nothing was written."),
        };
    }

    /// <summary>What happens right before a change counts, for the test that writes the value then.</summary>
    public Action? BeforeItCounts { get; init; }

    /// <inheritdoc/>
    public bool TryReplace(UserPathValue? before, UserPathValue? after)
    {
        using var change = (open ?? TransactedKey.Open)(hive, subKey)
            ?? throw new IOException("Windows gave no transaction for the registry. What another program writes at the same moment could be lost, so nothing was written.");

        try
        {
            Put(change.Key, after);
        }
        catch (IOException failure) when (TransactedKey.IsLost(failure))
        {
            return false;
        }

        // Read outside the transaction, so it is what others wrote before the line above. What they write after that
        // line ends the transaction.
        if (Read() != before)
        {
            return false;
        }

        BeforeItCounts?.Invoke();
        return change.TryCommit();
    }

    private static void Put(RegistryKey key, UserPathValue? value)
    {
        if (value is null)
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        else
        {
            key.SetValue(ValueName, value.Text, value.Kind);
        }
    }

    /// <inheritdoc/>
    public void Announce()
    {
        if (announce)
        {
            _ = EnvironmentBroadcast.Announce();
        }
    }
}

/// <summary>What one change to the user's PATH did.</summary>
internal enum UserPathChange
{
    /// <summary>The entry was not there and was appended.</summary>
    Added,

    /// <summary>The entry was already there, so nothing was written.</summary>
    AlreadyThere,

    /// <summary>The entry was there and was taken off.</summary>
    Removed,

    /// <summary>The entry was not there, so nothing was written.</summary>
    NotThere,

    /// <summary>The PATH could not be read or written.</summary>
    Failed,
}

/// <summary>What a change to the user's PATH concluded.</summary>
/// <param name="Change">The change.</param>
/// <param name="Entry">The folder it was about.</param>
/// <param name="Detail">One sentence for the log.</param>
internal sealed record UserPathReport(UserPathChange Change, string Entry, string Detail);

/// <summary>
/// The install's <c>current\</c> folder on the user's PATH: put there by the install and update
/// hooks, and taken off by the uninstall hook.
/// </summary>
/// <remarks>
/// <para>
/// Needed by the project files people have that name <c>BrowserAI.exe</c> alone. Codex expands no
/// variable in a server's command, so a shared file cannot name this install's folder; both Codex
/// and Claude Code find the bare name through the PATH.
/// </para>
/// <para>
/// Each install adds and removes only its own entry, spelled as the absolute path of its own
/// folder, so a test pack under a scratch root never touches the real install's entry.
/// </para>
/// <para>
/// Appended after a separator even when the value already ends in one, so that taking the entry
/// off gives back the value it was added to, byte for byte. The value's kind is kept.
/// </para>
/// <para>
/// Windows has no lock for this value, and other installers write it too. So it is replaced only while it is
/// still the one that was read (<see cref="IUserPathStore.TryReplace"/>), and the change is made anew when it
/// moved. A value that keeps moving is left alone.
/// </para>
/// </remarks>
internal static class UserPath
{
    /// <summary>How often a change is made anew because somebody else wrote the value meanwhile.</summary>
    private const int Attempts = 5;

    /// <summary>The separator Windows uses between PATH entries.</summary>
    private const char Separator = ';';

    /// <summary>The folder an install puts on the PATH: the one its server is in.</summary>
    public static string EntryFor(RegistrationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        return Path.GetDirectoryName(target.Command)
            ?? throw new ArgumentException($"'{target.Command}' has no folder.", nameof(target));
    }

    /// <summary>Puts an entry on the PATH, unless it is there already. Never throws.</summary>
    public static UserPathReport Add(IUserPathStore store, string entry)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry);

        var refused = $"Could not put '{entry}' on the PATH at {store.Where}";

        // It would be two entries: added again at each update, and never found at an uninstall.
        if (entry.Contains(Separator, StringComparison.Ordinal))
        {
            return new UserPathReport(UserPathChange.Failed, entry, $"{refused}: a semicolon ends an entry there, and the path of this folder has one.");
        }

        return Change(store, entry, refused, value =>
        {
            if (value is not null && Segments(value.Text).Any(segment => Names(segment, entry)))
            {
                return (value, new UserPathReport(UserPathChange.AlreadyThere, entry, $"'{entry}' is already on the PATH at {store.Where}, so nothing was written."));
            }

            return (
                value is null
                    ? new UserPathValue(entry, RegistryValueKind.ExpandString)
                    : value with { Text = value.Text + Separator + entry },
                new UserPathReport(UserPathChange.Added, entry, $"Put '{entry}' on the PATH at {store.Where}, so a program started from now on finds BrowserAI.exe by name."));
        });
    }

    /// <summary>Takes an entry off the PATH, as <see cref="Add"/> wrote it. Never throws.</summary>
    public static UserPathReport Remove(IUserPathStore store, string entry)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry);

        return Change(store, entry, $"Could not take '{entry}' off the PATH at {store.Where}", value =>
        {
            if (value is null)
            {
                return (null, new UserPathReport(UserPathChange.NotThere, entry, $"There is no PATH at {store.Where}, so '{entry}' was not on it."));
            }

            var segments = Segments(value.Text);
            var kept = segments.Where(segment => !Names(segment, entry)).ToList();

            if (kept.Count == segments.Count)
            {
                return (value, new UserPathReport(UserPathChange.NotThere, entry, $"'{entry}' was not on the PATH at {store.Where}, so nothing was written."));
            }

            // A value that held this entry and nothing else was created by Add, and goes. A value that is
            // empty text now was empty text before the entry was appended, and stays.
            return (
                kept.Count is 0 ? null : value with { Text = string.Join(Separator, kept) },
                new UserPathReport(UserPathChange.Removed, entry, $"Took '{entry}' off the PATH at {store.Where}."));
        });
    }

    /// <summary>
    /// Begins to tell the open windows of a change, or gives <see langword="null"/> when there was none. The change itself
    /// is made by then.
    /// </summary>
    /// <remarks>
    /// On a thread of its own, because each window is told in turn and may take a second, and nobody knows how many there
    /// are. The hook does the rest of its work and then waits for as long as it has left (<see cref="AnnouncedAsync"/>).
    /// </remarks>
    public static Task<bool>? BeginToAnnounce(IUserPathStore store, UserPathReport? report)
    {
        ArgumentNullException.ThrowIfNull(store);

        return report?.Change is UserPathChange.Added or UserPathChange.Removed
            ? WindowsCallThread.RunAsync(ApartmentState.MTA, "BrowserAI PATH announcement", () =>
            {
                store.Announce();
                return true;
            })
            : null;
    }

    /// <summary>Waits until the windows were told, and says in the report when that took too long.</summary>
    /// <param name="report">What the change concluded.</param>
    /// <param name="announcing">What <see cref="BeginToAnnounce"/> began.</param>
    /// <param name="patience">How long it is waited for.</param>
    /// <param name="clock">What that is counted on.</param>
    public static async Task<UserPathReport?> AnnouncedAsync(UserPathReport? report, Task<bool>? announcing, TimeSpan patience, TimeProvider clock)
    {
        if (report is null || announcing is null)
        {
            return report;
        }

        try
        {
            _ = await announcing.WaitAsync(patience, clock).ConfigureAwait(false);
            return report;
        }
        catch (TimeoutException)
        {
            return report with { Detail = $"{report.Detail} Not every open window was told of it in time, so a program that is open now can keep the old PATH until it is started again." };
        }
    }

    /// <summary>
    /// Makes one change to the value as it stands when it is written. Never throws.
    /// </summary>
    /// <param name="store">Where the PATH lives.</param>
    /// <param name="entry">The folder it is about.</param>
    /// <param name="refused">How the sentence of a failure begins.</param>
    /// <param name="edit">The value after the change, <see langword="null"/> for none, and what to report.</param>
    private static UserPathReport Change(IUserPathStore store, string entry, string refused, Func<UserPathValue?, (UserPathValue? After, UserPathReport Report)> edit)
    {
        try
        {
            for (var attempt = 0; attempt < Attempts; attempt++)
            {
                var before = store.Read();
                var (after, report) = edit(before);

                if (after == before)
                {
                    return report;
                }

                if (!store.TryReplace(before, after))
                {
                    continue;
                }

                return report;
            }

            return new UserPathReport(UserPathChange.Failed, entry, $"{refused}: another program changed the PATH {Attempts} times meanwhile, and overwriting it could lose what that program put there.");
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new UserPathReport(UserPathChange.Failed, entry, $"{refused}: {failure.Message}");
        }
    }

    /// <summary>A PATH value's entries in order, empty ones included.</summary>
    public static List<string> Segments(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return [.. text.Split(Separator)];
    }

    /// <summary>Whether a PATH entry is exactly this folder, case and a trailing separator aside.</summary>
    public static bool Names(string segment, string entry) =>
        string.Equals(Trimmed(segment), Trimmed(entry), StringComparison.OrdinalIgnoreCase);

    private static string Trimmed(string path) =>
        path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
