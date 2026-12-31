// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.Background;

/// <summary>How a background ended cleanly, as its record says.</summary>
internal enum BackgroundEnd
{
    /// <summary>It was asked through its pipe to close every session and end, by the uninstall hook or the suite.</summary>
    Stopped,

    /// <summary>It ended to let an update install, after every relay agreed or a person chose to install it now.</summary>
    Update,

    /// <summary>Windows told it that the session is ending: a sign-out or a shutdown.</summary>
    SessionEnding,

    /// <summary>Its window was asked to close: by the Task Scheduler's End command, by <c>schtasks /end</c> or by another program.</summary>
    EndCommand,

    /// <summary>
    /// It would not serve out of its data root or its install root and ended at once. That is a setting that
    /// a person has to change and not a crash, so the record carries what was refused and how to put it right
    /// (<see cref="BackgroundRecordState.Refusal"/>).
    /// </summary>
    Refused,

    /// <summary>
    /// An end this build has no name for, which it reads and never writes. It is not taken for a crash: the
    /// relay compares the version that wrote the record with its own, and calls it a bug for the same version
    /// and an update or a downgrade for another (<c>BackgroundAbsence.UnreadableEnd</c>).
    /// </summary>
    Unrecognised,
}

/// <summary>
/// What one background's record says. One without <see cref="Ended"/> runs or has crashed. The exit code
/// and its time come from a relay that held a handle on the background when it went.
/// <see cref="SignedInAt"/> is the sign-in it ran in (<see cref="WindowsSession.SignedInAt"/>), or
/// <see langword="null"/> when Windows gave none or a BrowserAI wrote the record that kept none.
/// </summary>
internal sealed record BackgroundRecordState(
    int ProcessId,
    long CreatedFileTime,
    DateTimeOffset StartedAt,
    string Build,
    string Image,
    BackgroundEnd? Ended,
    DateTimeOffset? EndedAt,
    int? ExitCode,
    DateTimeOffset? ExitedAt,
    RootRefusal? Refusal = null,
    long? SignedInAt = null);

/// <summary>
/// The file that a background writes when it starts and marks when it ends cleanly, so that every relay
/// can tell a crash: an end without that mark.
/// </summary>
/// <remarks>
/// <para>
/// After a crash every call is answered at once with a sentence that sends the person to the log and to
/// the Start Menu. Nothing starts the background again by itself; only that person's start clears the
/// record. A sign-out, a shutdown and the Task Scheduler's End command reach the background's hidden
/// window and are recorded as clean ends.
/// </para>
/// <para>
/// Each background has a file of its own under the data root, named after its pipe. It is replaced whole,
/// so a reader finds the old record or the new one. A record that cannot be read counts as none: a relay
/// then says that no background runs, and not that one crashed.
/// </para>
/// <para>
/// A pid is reused within seconds, so a background is identified by its pid and its creation time
/// together.
/// </para>
/// <para>
/// Relays, a person's start and the background itself all change it, and most changes belong to one background
/// alone. So each looks whose record it is and changes it under one lock (<see cref="LockNameFor"/>): a relay that
/// wrote how the last background ended over the record of the next one would have that one read as a crash later.
/// </para>
/// </remarks>
internal static class BackgroundRecord
{
    public const string DirectoryName = "background";

    public static string PathFor(string dataRoot, string pipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);

        var leaf = pipeName[(pipeName.LastIndexOf('\\', StringComparison.Ordinal) + 1)..];
        var safe = new StringBuilder(leaf.Length);

        foreach (var character in leaf)
        {
            _ = safe.Append(char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' ? character : '_');
        }

        return Path.Combine(dataRoot, DirectoryName, safe + ".json");
    }

    /// <summary>The machine-wide lock under which one record is changed.</summary>
    public static string LockNameFor(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var key = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()));

        return $"{LockScopes.BackgroundRecordPrefix}{Convert.ToHexString(key)[..LockScopes.PerDirectoryHashLength]}";
    }

    /// <summary>
    /// How long a write keeps trying to rename itself over a record that a reader has open, and how long it waits
    /// for another change to end. It only catches one that hangs, because a read takes one call.
    /// </summary>
    public static TimeSpan WriteBound { get; } = ProcessBounds.BackgroundRecordWriteBound;

    public static TimeSpan WriteRetry { get; } = ProcessBounds.BackgroundRecordWriteRetry;

    /// <summary>Writes this process's record as a background that runs, over that of the background before it.</summary>
    /// <param name="path">The record.</param>
    /// <param name="build">The version that runs.</param>
    /// <param name="image">Its executable.</param>
    /// <param name="now">When it started.</param>
    /// <param name="patience">How long it waits for another change and for a reader. Only a test gives another time than <see cref="WriteBound"/>.</param>
    /// <exception cref="IOException">Somebody kept the record open for longer than that.</exception>
    /// <exception cref="UnauthorizedAccessException">The record may not be written.</exception>
    public static async Task<BackgroundRecordState> StartedAsync(string path, string build, string image, DateTimeOffset now, TimeSpan? patience = null)
    {
        var state = Running(build, image, now);

        await WhileNobodyElseChangesItAsync(path, () => WriteAsync(path, state, patience), patience).ConfigureAwait(false);
        return state;
    }

    /// <summary>
    /// Tries once to write the record that this process could not write when it started, and answers whether it did.
    /// The record of a background that started later stays, and so does everything once this one has recorded its end.
    /// </summary>
    /// <param name="path">The record.</param>
    /// <param name="build">The version that runs.</param>
    /// <param name="image">Its executable.</param>
    /// <param name="startedAt">When it started.</param>
    /// <param name="hasEnded">Whether this process is recording its end, or has.</param>
    /// <remarks>
    /// It waits for nobody and writes nothing without the lock, because the end of this process waits for that lock
    /// while Windows waits for the process.
    /// </remarks>
    public static async Task<bool> StartedLateAsync(string path, string build, string image, DateTimeOffset startedAt, Func<bool> hasEnded)
    {
        ArgumentNullException.ThrowIfNull(hasEnded);

        var state = Running(build, image, startedAt);
        var written = false;

        try
        {
            await WhileNobodyElseChangesItAsync(path, async () =>
            {
                var there = await ReadUnlessHeldAsync(path).ConfigureAwait(false);

                // The end is noted before it asks for this lock, so one that is not seen here still finds the record.
                if (!hasEnded() && !(there?.CreatedFileTime > state.CreatedFileTime))
                {
                    await WriteAsync(path, state, TimeSpan.Zero).ConfigureAwait(false);
                    written = true;
                }
            }, TimeSpan.Zero, onlyWithTheLock: true).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return written;
    }

    /// <summary>What the record of this process says while it runs.</summary>
    private static BackgroundRecordState Running(string build, string image, DateTimeOffset startedAt) =>
        new(
            Environment.ProcessId,
            ProcessLiveness.CreationTimeOfThisProcess(),
            startedAt,
            build,
            image,
            Ended: null,
            EndedAt: null,
            ExitCode: null,
            ExitedAt: null,
            SignedInAt: WindowsSession.SignedInAt());

    /// <summary>
    /// Marks this process's record as ended cleanly, and answers whether it did. Answers
    /// <see langword="false"/> when the record is not this process's or could not be written; the end then
    /// reads as a crash. It does not throw for a failed write, because it runs in the hidden window's
    /// procedure at a sign-out and in an update's hand-over, where that would end the process halfway.
    /// </summary>
    /// <param name="path">The record.</param>
    /// <param name="how">How this process ends.</param>
    /// <param name="now">When it ends.</param>
    /// <param name="patience">How long it waits for another change and for a reader. Only a test gives another time than <see cref="WriteBound"/>.</param>
    public static async Task<bool> EndedCleanlyAsync(string path, BackgroundEnd how, DateTimeOffset now, TimeSpan? patience = null)
    {
        var ended = false;

        try
        {
            await WhileNobodyElseChangesItAsync(path, async () =>
            {
                if (await ReadAsync(path).ConfigureAwait(false) is { } state && IsOf(state, Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess()))
                {
                    await WriteAsync(path, state with { Ended = how, EndedAt = now }, patience).ConfigureAwait(false);
                    ended = true;
                }
            }, patience).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return ended;
    }

    /// <summary>
    /// Writes this process's record as a background that refused its root. The process writes it itself
    /// before it exits, because no relay has a handle on a background that never opened its pipe. Without a
    /// record a relay would hold each call for its whole bound and then say that no background runs.
    /// </summary>
    /// <exception cref="IOException">The record could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The record's folder may not be written.</exception>
    public static async Task<BackgroundRecordState> RefusedAsync(string path, string build, string image, RootRefusal refusal, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(refusal);

        var state = new BackgroundRecordState(
            Environment.ProcessId,
            ProcessLiveness.CreationTimeOfThisProcess(),
            now,
            build,
            image,
            Ended: BackgroundEnd.Refused,
            EndedAt: now,
            ExitCode: null,
            ExitedAt: null,
            Refusal: refusal);

        await WhileNobodyElseChangesItAsync(path, () => WriteAsync(path, state)).ConfigureAwait(false);
        return state;
    }

    /// <summary>
    /// Writes what a relay saw of its background's end. Answers whether the record tells of it, which it does not when it
    /// is another background's or already says that it ended cleanly.
    /// </summary>
    /// <param name="path">The record.</param>
    /// <param name="processId">The background's pid.</param>
    /// <param name="createdFileTime">When its process was made.</param>
    /// <param name="exitCode">Its exit code, or <see langword="null"/> when it could not be read.</param>
    /// <param name="endedAt">When it ended, read from the process, or <see langword="null"/> from a relay that only found it gone.</param>
    /// <param name="now">The time of that find, which stands in the record until somebody knows better.</param>
    /// <param name="patience">How long it waits for another change and for a reader. Only a test gives another time than <see cref="WriteBound"/>.</param>
    /// <remarks>
    /// Several relays write, some of them days later, and all of them have to name one time and the log of that day. So a
    /// find leaves alone what stands there, and the time at which the process ended is the same whoever reads it.
    /// </remarks>
    public static async Task<bool> ExitedAsync(string path, int processId, long createdFileTime, int? exitCode, DateTimeOffset? endedAt, DateTimeOffset now, TimeSpan? patience = null)
    {
        var tells = false;

        await WhileNobodyElseChangesItAsync(path, async () =>
        {
            if (await ReadAsync(path).ConfigureAwait(false) is { Ended: null } state && IsOf(state, processId, createdFileTime))
            {
                var told = state with { ExitCode = state.ExitCode ?? exitCode, ExitedAt = endedAt ?? state.ExitedAt ?? now };

                if (told != state)
                {
                    await WriteAsync(path, told, patience).ConfigureAwait(false);
                }

                tells = true;
            }
        }, patience).ConfigureAwait(false);

        return tells;
    }

    /// <summary>
    /// Removes the record of one background, and waits a reader of it out for as long as a write does. The record of
    /// another background stays.
    /// </summary>
    /// <param name="path">The record.</param>
    /// <param name="of">What the record said when the caller decided to remove it.</param>
    /// <param name="patience">How long it waits for another change and for a reader. Only a test gives another time than <see cref="WriteBound"/>.</param>
    /// <exception cref="IOException">Somebody kept the record open for longer than that.</exception>
    /// <exception cref="UnauthorizedAccessException">The record may not be removed.</exception>
    public static async Task ClearAsync(string path, BackgroundRecordState of, TimeSpan? patience = null)
    {
        ArgumentNullException.ThrowIfNull(of);

        await WhileNobodyElseChangesItAsync(path, async () =>
        {
            if (await ReadAsync(path).ConfigureAwait(false) is { } state && IsOf(state, of.ProcessId, of.CreatedFileTime))
            {
                await WaitingAReaderOutAsync(() => FileSystemThread.DeleteFileAsync(path), patience).ConfigureAwait(false);
            }
        }, patience).ConfigureAwait(false);
    }

    /// <summary>Reads a record, or <see langword="null"/> when there is none or it cannot be read.</summary>
    public static async Task<BackgroundRecordState?> ReadAsync(string path)
    {
        try
        {
            return await ReadUnlessHeldAsync(path).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads a record, or <see langword="null"/> when there is none or it is not one.</summary>
    /// <exception cref="IOException">Another program holds it.</exception>
    /// <exception cref="UnauthorizedAccessException">It may not be read.</exception>
    private static async Task<BackgroundRecordState?> ReadUnlessHeldAsync(string path)
    {
        byte[] bytes;

        try
        {
            bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;

            return new BackgroundRecordState(
                root.GetProperty("pid").GetInt32(),
                root.GetProperty("created").GetInt64(),
                DateTimeOffset.Parse(root.GetProperty("startedAt").GetString()!, CultureInfo.InvariantCulture),
                root.GetProperty("build").GetString() ?? string.Empty,
                root.GetProperty("image").GetString() ?? string.Empty,
                EndOf(root),
                Time(root, "endedAt"),
                root.TryGetProperty("exitCode", out var code) && code.ValueKind is JsonValueKind.Number ? code.GetInt32() : null,
                Time(root, "exitedAt"),
                RefusalOf(root),
                root.TryGetProperty("signedInAt", out var signedInAt) && signedInAt.ValueKind is JsonValueKind.Number ? signedInAt.GetInt64() : null);
        }
        catch (Exception failure) when (failure is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentNullException)
        {
            return null;
        }
    }

    /// <summary>
    /// The end a record names, or <see langword="null"/> when it names none. Names are compared exactly,
    /// because <c>Enum.Parse</c> also takes a number or a list of names; those are
    /// <see cref="BackgroundEnd.Unrecognised"/> here.
    /// </summary>
    private static BackgroundEnd? EndOf(JsonElement root)
    {
        if (WireJson.TextMember(root, "ended") is not { Length: > 0 } name)
        {
            return null;
        }

        foreach (var known in Enum.GetValues<BackgroundEnd>())
        {
            if (string.Equals(known.ToString(), name, StringComparison.Ordinal))
            {
                return known;
            }
        }

        return BackgroundEnd.Unrecognised;
    }

    /// <summary>What a refused root was, or <see langword="null"/> when the record does not carry all of it.</summary>
    private static RootRefusal? RefusalOf(JsonElement root)
    {
        if (!root.TryGetProperty("refused", out var refused) || refused.ValueKind is not JsonValueKind.Object)
        {
            return null;
        }

        JudgedRoot? which = WireJson.TextMember(refused, "which") switch
        {
            "data" => JudgedRoot.Data,
            "install" => JudgedRoot.Install,
            _ => null,
        };

        return which is { } judged
            && WireJson.TextMember(refused, "root") is { Length: > 0 } path
            && WireJson.TextMember(refused, "why") is { Length: > 0 } why
            && WireJson.TextMember(refused, "remedy") is { Length: > 0 } remedy
                ? new RootRefusal(judged, path, why, remedy)
                : null;
    }

    private static DateTimeOffset? Time(JsonElement root, string name) =>
        WireJson.TextMember(root, name) is { } text ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture) : null;

    private static async Task WriteAsync(string path, BackgroundRecordState state, TimeSpan? patience = null)
    {
        _ = await FileSystemThread.CreateDirectoryAsync(Path.GetDirectoryName(path)!).ConfigureAwait(false);

        var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("pid", state.ProcessId);
            writer.WriteNumber("created", state.CreatedFileTime);
            writer.WriteString("startedAt", state.StartedAt.ToString("O", CultureInfo.InvariantCulture));

            if (state.SignedInAt is { } signedInAt)
            {
                writer.WriteNumber("signedInAt", signedInAt);
            }

            writer.WriteString("build", state.Build);
            writer.WriteString("image", state.Image);

            if (state.Ended is { } how)
            {
                writer.WriteString("ended", how.ToString());
            }

            if (state.EndedAt is { } endedAt)
            {
                writer.WriteString("endedAt", endedAt.ToString("O", CultureInfo.InvariantCulture));
            }

            if (state.ExitCode is { } exitCode)
            {
                writer.WriteNumber("exitCode", exitCode);
            }

            if (state.ExitedAt is { } exitedAt)
            {
                writer.WriteString("exitedAt", exitedAt.ToString("O", CultureInfo.InvariantCulture));
            }

            if (state.Refusal is { } refusal)
            {
                writer.WriteStartObject("refused");
                writer.WriteString("which", refusal.Which is JudgedRoot.Install ? "install" : "data");
                writer.WriteString("root", refusal.Root);
                writer.WriteString("why", refusal.Why);
                writer.WriteString("remedy", refusal.Remedy);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        // Written beside the record and renamed over it, so a reader never finds half a file.
        var temporary = path + "." + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + ".tmp";

        await File.WriteAllBytesAsync(temporary, buffer.ToArray()).ConfigureAwait(false);

        try
        {
            await WaitingAReaderOutAsync(() => FileSystemThread.MoveFileAsync(temporary, path, overwrite: true), patience).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // A write that gives up removes its own file.
            try
            {
                await FileSystemThread.DeleteFileAsync(temporary).ConfigureAwait(false);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // The rename's failure is the one worth reporting.
            }

            throw;
        }
    }

    private static bool IsOf(BackgroundRecordState state, int processId, long createdFileTime) =>
        state.ProcessId == processId && state.CreatedFileTime == createdFileTime;

    /// <summary>Makes one change to a record under its lock.</summary>
    /// <remarks>
    /// Without the lock when Windows does not give it, or when somebody has it for longer than <see cref="WriteBound"/>:
    /// a background that wrote no record would be worse than two changes that meet. A change that can be made later is
    /// made <paramref name="onlyWithTheLock"/>, and not at all without it.
    /// </remarks>
    private static async Task WhileNobodyElseChangesItAsync(string path, Func<Task> change, TimeSpan? patience = null, bool onlyWithTheLock = false)
    {
        MachineMutex? mutex = null;
        MutexHold? hold = null;

        try
        {
            mutex = MachineMutex.Create(LockNameFor(path));
            hold = await mutex.HoldAsync(patience ?? WriteBound).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException or NotSupportedException)
        {
            // The remarks above.
        }

        try
        {
            if (hold is { Held: true } || !onlyWithTheLock)
            {
                await change().ConfigureAwait(false);
            }
        }
        finally
        {
            if (hold is not null)
            {
                await hold.DisposeAsync().ConfigureAwait(false);
            }

            mutex?.Dispose();
        }
    }

    /// <summary>Tries a change to the record again while a reader has it open, until <see cref="WriteBound"/> has passed.</summary>
    /// <remarks>
    /// Windows refuses to rename over a file that anybody has open, also when it is shared for deletion, and to delete
    /// one that is open without that share. A reader takes the record in one call.
    /// </remarks>
    private static async Task WaitingAReaderOutAsync(Func<Task> change, TimeSpan? patience)
    {
        var deadline = Environment.TickCount64 + (long)(patience ?? WriteBound).TotalMilliseconds;

        while (true)
        {
            try
            {
                await change().ConfigureAwait(false);
                return;
            }
            catch (Exception failure) when (failure is (IOException and not DirectoryNotFoundException) or UnauthorizedAccessException && Environment.TickCount64 < deadline)
            {
                await Task.Delay(WriteRetry).ConfigureAwait(false);
            }
        }
    }
}
