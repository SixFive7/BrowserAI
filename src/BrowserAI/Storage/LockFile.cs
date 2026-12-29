// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Text.Json;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using BrowserAI.Sessions;

namespace BrowserAI.Storage;

/// <summary><c>browserai.lock</c>: who owns a session directory.</summary>
/// <remarks>
/// <para>
/// The open handle is the lock. It shares only reading, for the session's whole life: Windows refuses a
/// second writer, admits every reader, and releases the lock when the holder dies, however it dies. So
/// there is no expiry and no heartbeat, and nobody has to guess whether a lock is stale.
/// </para>
/// <para>
/// The file is written once, when the session is taken, and never again. That is why an absent file means
/// that the directory is free. What the session says about itself is in <see cref="SessionStore"/>, in
/// another file, so a reader never has to touch the lock to see live data.
/// </para>
/// </remarks>
internal static class LockFile
{
    /// <summary>The lock file's name inside a session directory.</summary>
    public const string FileName = Sessions.SessionLayout.LockFileName;

    /// <summary>The name a new lock file has until it is renamed into place, as a pattern, so that a sweep can find what an interrupted acquisition left.</summary>
    public const string TemporaryFilePattern = Sessions.SessionLayout.NewLockFilePattern;

    private const string ProcessIdProperty = "processId";

    private const string ProcessCreatedFileTimeProperty = "processCreatedFileTime";

    private const string ClientProcessNameProperty = "clientProcessName";

    /// <summary>Writes the holder record into place and then takes the directory, for the session's life.</summary>
    /// <remarks>
    /// An acquisition that has to tell "the lock file was written and could not be held" from "nothing was
    /// changed" calls <see cref="WriteAsync"/> and <see cref="Hold"/> itself.
    /// </remarks>
    /// <exception cref="IOException">The write, the rename or the hold failed.</exception>
    public static async Task<LockFileHold> TakeAndWriteAsync(string path, LockFileHolder holder)
    {
        await WriteAsync(path, holder).ConfigureAwait(false);

        // The caller holds the per-directory gate and the file names this process, so nobody else can own it. A
        // sharing violation here is a passing probe, such as the one browserai_list makes, and is waited out.
        return await RenameWindow.WaitOutWhereNoOwnerIsPossibleAsync(() => Hold(path)).ConfigureAwait(false);
    }

    /// <summary>Writes the holder record into place and takes nothing.</summary>
    /// <remarks>
    /// The temporary file is in the same directory, because a rename is atomic only within one volume. The
    /// caller holds the per-directory gate, so what refuses the rename is a reader passing through, and that
    /// is waited out. <c>LockScopes.RenameWindowWaitsInsideTheGate</c> counts this wait.
    /// </remarks>
    /// <exception cref="IOException">The write or the rename failed; nothing was changed.</exception>
    public static async Task WriteAsync(string path, LockFileHolder holder)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(holder);

        var directory = Path.GetDirectoryName(path)
            ?? throw new IOException($"'{path}' has no directory to write into.");

        var temporary = Path.Combine(directory, $"{FileName}.new-{Guid.NewGuid():N}");

        try
        {
            // Write-through, because this record cannot be rebuilt from anything else and FlushAsync does not reach the
            // disk. The drive's own cache is not flushed. Unbuffered in the stream, so the one write goes to Windows as it is.
            var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0, FileOptions.WriteThrough | FileOptions.Asynchronous);

            await using (stream.ConfigureAwait(false))
            {
                await stream.WriteAsync(Serialise(holder)).ConfigureAwait(false);
            }

            await FileSystemThread.ReplaceFileAsync(temporary, path).ConfigureAwait(false);
        }
        finally
        {
            await TryDeleteAsync(temporary).ConfigureAwait(false);
        }
    }

    /// <summary>The holder's open. It is written once, so that nobody holds the file in another mode.</summary>
    /// <remarks>
    /// <see cref="FileShare.Read"/> is the whole mechanism: it admits every reader and refuses every writer.
    /// SQLite's own file cannot do this job, because SQLite shares both reading and writing or nothing.
    /// </remarks>
    /// <exception cref="IOException">Somebody else holds it, or it is not there.</exception>
    public static LockFileHold Hold(string path) =>
        new(new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read, bufferSize: 1, FileOptions.Asynchronous), path);

    /// <summary>Whether anything holds a session directory at this moment, without taking it.</summary>
    /// <remarks>
    /// <para>
    /// The open must ask for <see cref="FileAccess.ReadWrite"/>, or a holder does not refuse it and no owner is
    /// ever seen. For the same reason it refuses a holder's own open for the instant it lives; the two cannot
    /// be separated. It shares <c>Delete</c>, so that it does not refuse a destroy at the same moment.
    /// </para>
    /// <para>
    /// Whatever is not clear is <see cref="LockFileState.Undetermined"/> with a reason. Calling it free could
    /// cost somebody else's session.
    /// </para>
    /// </remarks>
    public static LockFileAnswer Probe(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        try
        {
            // Nothing is read or written: the open is the question.
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.Asynchronous);

            return new LockFileAnswer(LockFileState.Released, null);
        }
        catch (IOException failure) when (RenameWindow.IsSharingViolation(failure))
        {
            return new LockFileAnswer(LockFileState.Held, null);
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            // The file is written once and never replaced while a session runs, so an absence means free.
            return new LockFileAnswer(LockFileState.Free, null);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return new LockFileAnswer(
                LockFileState.Undetermined,
                $"'{path}' could not be opened, and the failure was not a sharing violation ({failure.Message}).");
        }
    }

    /// <summary>Reads the holder record from outside, or <see langword="null"/> when there is no lock file.</summary>
    /// <remarks>The open shares writing, because a live holder has write access and would refuse it otherwise.</remarks>
    /// <exception cref="InvalidDataException">There is a lock file and it is not one of ours.</exception>
    public static async Task<LockFileHolder?> ReadAsync(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        byte[] bytes;

        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);

            await using (stream.ConfigureAwait(false))
            {
                using var buffer = new MemoryStream();

                await stream.CopyToAsync(buffer).ConfigureAwait(false);
                bytes = buffer.ToArray();
            }
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        return bytes.Length is 0 ? null : Parse(bytes, path);
    }

    /// <summary>The holder record's bytes: indented UTF-8 with LF and no byte order mark, because a person opens this file.</summary>
    /// <remarks>The record's <c>holder</c> history stores the same bytes, so the two cannot disagree about one acquisition.</remarks>
    internal static byte[] Serialise(LockFileHolder holder)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteNumber(ProcessIdProperty, holder.ProcessId);
            writer.WriteNumber(ProcessCreatedFileTimeProperty, holder.ProcessCreatedFileTime);

            if (holder.ClientProcessName is { } client)
            {
                writer.WriteString(ClientProcessNameProperty, client);
            }
            else
            {
                writer.WriteNull(ClientProcessNameProperty);
            }

            writer.WriteEndObject();
        }

        return [.. buffer.WrittenSpan, (byte)'\n'];
    }

    /// <summary>Reads the holder record strictly: a file with an unknown property is somebody else's.</summary>
    /// <exception cref="InvalidDataException">It is not one of ours.</exception>
    internal static LockFileHolder Parse(byte[] bytes, string path)
    {
        int? processId = null;
        long? createdFileTime = null;
        string? client = null;
        var sawClient = false;

        try
        {
            var reader = new Utf8JsonReader(bytes);

            if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
            {
                throw Damaged(path, "it does not begin with a JSON object");
            }

            while (reader.Read() && reader.TokenType is not JsonTokenType.EndObject)
            {
                var name = reader.GetString();

                _ = reader.Read();

                switch (name)
                {
                    case ProcessIdProperty:
                        processId = reader.GetInt32();
                        break;

                    case ProcessCreatedFileTimeProperty:
                        createdFileTime = reader.GetInt64();
                        break;

                    case ClientProcessNameProperty:
                        client = reader.TokenType is JsonTokenType.Null ? null : reader.GetString();
                        sawClient = true;
                        break;

                    default:
                        throw Damaged(path, $"it carries a property BrowserAI does not write, '{name}'");
                }
            }
        }
        catch (Exception failure) when (failure is JsonException or InvalidOperationException or FormatException)
        {
            throw Damaged(path, $"it is not the JSON BrowserAI writes ({failure.Message})");
        }

        if (processId is not { } pid)
        {
            throw Damaged(path, $"it does not say '{ProcessIdProperty}'");
        }

        if (createdFileTime is not { } created)
        {
            // Refused and not defaulted. Windows reuses process ids within seconds, so with only a process id a
            // reclaim could mistake a stranger for the holder.
            throw Damaged(path, $"it does not say '{ProcessCreatedFileTimeProperty}', and a pid on its own is not an identity");
        }

        if (!sawClient)
        {
            throw Damaged(path, $"it does not say '{ClientProcessNameProperty}'");
        }

        return new LockFileHolder(pid, created, client);
    }

    private static InvalidDataException Damaged(string path, string because) =>
        new($"'{path}' is not a BrowserAI lock file: {because}. BrowserAI will not guess at ownership of a directory it cannot read the guard of.");

    private static async Task TryDeleteAsync(string path)
    {
        try
        {
            await FileSystemThread.DeleteFileAsync(path).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The rename took it already, or something else holds it. The acquisition succeeded either way.
        }
    }
}

/// <summary>What <see cref="LockFile.Probe"/> found.</summary>
internal enum LockFileState
{
    /// <summary>There is no lock file: nothing has this directory.</summary>
    Free,

    /// <summary>A live holder has it: Windows refused the open with a sharing violation.</summary>
    Held,

    /// <summary>There is a lock file and nobody holds it, which is what a killed or finished session leaves.</summary>
    Released,

    /// <summary>The question could not be answered; <see cref="LockFileAnswer.Why"/> says why. Never read this as free.</summary>
    Undetermined,
}

/// <summary>What <see cref="LockFile.Probe"/> found, with a reason only for <see cref="LockFileState.Undetermined"/>.</summary>
internal readonly record struct LockFileAnswer(LockFileState State, string? Why);

/// <summary>Who holds a session directory.</summary>
/// <param name="ProcessId">The holder's process.</param>
/// <param name="ProcessCreatedFileTime">When that process was created, as a FILETIME. The two together are its identity, because Windows reuses process ids.</param>
/// <param name="ClientProcessName">
/// The program that started the holder, or <see langword="null"/> when it could not be read. The holder is the background,
/// which Windows' task scheduler or the desktop starts, so this names no AI app and nobody is told it. It stays in the file
/// because a BrowserAI of another version refuses a lock file without it. Never choose or end a process by it.
/// </param>
internal sealed record LockFileHolder(int ProcessId, long ProcessCreatedFileTime, string? ClientProcessName)
{
    /// <summary>This process, as a holder record.</summary>
    public static LockFileHolder ForThisProcess() =>
        new(Environment.ProcessId, ProcessLiveness.CreationTimeOfThisProcess(), ProcessLiveness.ClientProcessName());

    /// <summary>Whether the process this record names still runs. It only explains: whether the directory is held is what the open says.</summary>
    public bool IsAlive() => ProcessLiveness.IsAlive(ProcessId, ProcessCreatedFileTime);
}

/// <summary>A held <c>browserai.lock</c>: the session owns its directory for as long as this object lives.</summary>
/// <remarks>
/// Nothing writes through this handle. It is opened for writing all the same, because that access is what
/// a peer's own open is refused for.
/// </remarks>
internal sealed class LockFileHold : IDisposable
{
    private readonly FileStream _stream;

    internal LockFileHold(FileStream stream, string path)
    {
        _stream = stream;
        Path = path;
    }

    /// <summary>The lock file this hold is on.</summary>
    public string Path { get; }

    /// <summary>Whether the handle is still open.</summary>
    public bool IsHeld => _stream.SafeFileHandle is { IsClosed: false, IsInvalid: false };

    /// <summary>What the lock file says, read through the handle already open, or <see langword="null"/> for an empty file.</summary>
    /// <exception cref="InvalidDataException">The file is not one of ours.</exception>
    public async Task<LockFileHolder?> ReadHolderAsync()
    {
        _stream.Position = 0;

        using var buffer = new MemoryStream();

        await _stream.CopyToAsync(buffer).ConfigureAwait(false);

        return buffer.Length is 0 ? null : LockFile.Parse(buffer.ToArray(), Path);
    }

    /// <inheritdoc />
    public void Dispose() => _stream.Dispose();
}
