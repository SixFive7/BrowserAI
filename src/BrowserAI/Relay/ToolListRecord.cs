// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BrowserAI.Interop;
using BrowserAI.Protocol;
using BrowserAI.Runtime;

namespace BrowserAI.Relay;

/// <summary>The tool list a relay's client was last answered, as the record keeps it.</summary>
/// <param name="Digest">The SHA-256 of the <c>tools/list</c> result the client was answered, in lower-case hexadecimal.</param>
/// <param name="Build">The version of the relay that answered it, for the log.</param>
/// <param name="ListedAt">When it was answered.</param>
internal sealed record ListedToolList(string Digest, string Build, DateTimeOffset ListedAt);

/// <summary>Where a relay keeps the tool list its client was last answered, and where the next relay that client starts finds it.</summary>
/// <remarks>
/// <para>
/// Claude Code calls a server it started again from the list its first connection fetched. The relay refuses such a
/// call once, because the list may come from another build; this record tells it that the list is its own.
/// </para>
/// <para>
/// The list belongs to the client's process, so the key is that process's id and creation time, with the relay's own
/// command line beside them, because two registrations of BrowserAI in one client hold two lists. A record that is
/// absent or cannot be read counts as none, and the relay then refuses.
/// </para>
/// </remarks>
internal interface IToolListRecord
{
    /// <summary>
    /// What this relay's client was last answered, or <see langword="null"/> when there is no record,
    /// it cannot be read, or the client cannot be told.
    /// </summary>
    Task<ListedToolList?> ReadAsync();

    /// <summary>Records that this relay's client was just answered a list.</summary>
    /// <exception cref="IOException">The record could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The record's folder may not be written.</exception>
    Task WriteAsync(ListedToolList listed);
}

/// <summary>The digest a record names a tool list by.</summary>
internal static class ToolListDigest
{
    /// <summary>The SHA-256 of a <c>tools/list</c> result, exactly as the client was answered it, in lower-case hexadecimal.</summary>
    public static string Of(ReadOnlySpan<byte> result) => Convert.ToHexStringLower(SHA256.HashData(result));
}

/// <summary>The record as one file under the data root for each client process and command line.</summary>
/// <remarks>
/// <para>
/// The file is <c>&lt;client pid&gt;-&lt;client creation FILETIME&gt;-&lt;SHA-256 of the relay's command
/// line&gt;.json</c> in <see cref="DirectoryName"/>. It is written beside itself and renamed over, so a reader meets
/// the old record or the new one, and the rename waits for a program that has either file open. A write that fails
/// removes the record it could not replace, because that one names a list the client no longer holds.
/// </para>
/// <para>
/// The first write of a relay also removes the records of clients that have gone, by the process their names carry.
/// </para>
/// </remarks>
internal sealed partial class ToolListRecordFile : IToolListRecord
{
    /// <summary>The folder under the data root that holds the records.</summary>
    public const string DirectoryName = "tool-lists";

    private const string Extension = ".json";

    private readonly string _directory;
    private readonly Lazy<string?> _path;
    private readonly TimeSpan? _patience;
    private readonly TimeProvider? _clock;
    private int _pruned;

    /// <summary>Creates the record of one relay's client.</summary>
    /// <param name="dataRoot">The data root the relay serves.</param>
    /// <param name="client">Reads the client process, the relay's parent, or answers <see langword="null"/> when it cannot be read. Asked once, on first use.</param>
    /// <param name="commandLine">The relay's own command line, as Windows handed it.</param>
    /// <param name="patience">How long a write waits for a program that has the record open, or <see langword="null"/> for the time every record has.</param>
    /// <param name="clock">What that is counted on, or <see langword="null"/> for the PC's clock.</param>
    public ToolListRecordFile(string dataRoot, Func<ProcessStamp?> client, string commandLine, TimeSpan? patience = null, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(commandLine);

        _patience = patience;
        _clock = clock;
        _directory = Path.Combine(dataRoot, DirectoryName);
        _path = new Lazy<string?>(() => client() is { } stamp ? PathFor(dataRoot, stamp, commandLine) : null);
    }

    /// <summary>Where the record of one client process and command line lives.</summary>
    public static string PathFor(string dataRoot, ProcessStamp client, string commandLine)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        ArgumentNullException.ThrowIfNull(commandLine);

        var registration = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(commandLine)));

        return Path.Combine(
            dataRoot,
            DirectoryName,
            string.Create(CultureInfo.InvariantCulture, $"{client.ProcessId}-{client.CreatedFileTime}-{registration}{Extension}"));
    }

    /// <summary>The relay's parent, or <see langword="null"/> when it cannot be read.</summary>
    public static ProcessStamp? Parent() =>
        ProcessLiveness.ReadParent() is { } parent ? new ProcessStamp(parent.ProcessId, parent.CreatedFileTime) : null;

    /// <summary>
    /// The client process a file name names, or <see langword="null"/> when the name is neither a record's nor that of a
    /// file its write left beside it. What this answers a process for is removed once that process has gone.
    /// </summary>
    internal static ProcessStamp? ClientOf(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        return NameOfARecord().Match(fileName) is { Success: true } name
            && int.TryParse(name.Groups["pid"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var pid)
            && long.TryParse(name.Groups["created"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var created)
                ? new ProcessStamp(pid, created)
                : null;
    }

    /// <summary>What <see cref="PathFor"/> makes, alone or with the ending of <see cref="WriteAsync"/>'s file beside it.</summary>
    [GeneratedRegex(@"\A(?<pid>[1-9][0-9]*)-(?<created>[1-9][0-9]*)-[0-9a-f]{64}\.json(\.[1-9][0-9]*\.tmp)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex NameOfARecord();

    /// <inheritdoc />
    public async Task<ListedToolList?> ReadAsync()
    {
        if (_path.Value is not { } path)
        {
            return null;
        }

        byte[] bytes;

        try
        {
            bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Absent, a folder that is not there, or refused: no record.
            return null;
        }

        return Parse(bytes);
    }

    /// <inheritdoc />
    public async Task WriteAsync(ListedToolList listed)
    {
        ArgumentNullException.ThrowIfNull(listed);

        if (_path.Value is not { } path)
        {
            // A client the relay cannot read has no key a record could be found by.
            return;
        }

        _ = await FileSystemThread.CreateDirectoryAsync(_directory).ConfigureAwait(false);

        var temporary = path + "." + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + ".tmp";

        try
        {
            await File.WriteAllBytesAsync(temporary, Serialised(listed)).ConfigureAwait(false);
            await FileSystemThread.ReplaceFileAsync(temporary, path, _patience, _clock).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The client holds the list it was just answered, and the old record names the one before, so
            // neither file may stay.
            await TryRemoveAsync(temporary).ConfigureAwait(false);
            await TryRemoveAsync(path).ConfigureAwait(false);

            throw;
        }

        if (Interlocked.Exchange(ref _pruned, 1) is 0)
        {
            await RemoveTheRecordsOfClientsThatHaveGoneAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Removes a file, and says nothing when it cannot: the caller reports the failure that matters.</summary>
    private static async Task TryRemoveAsync(string path)
    {
        try
        {
            await FileSystemThread.DeleteFileAsync(path).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // Held by a reader, or refused. It goes with its client's record once that client has gone.
        }
    }

    /// <summary>The record as its file holds it.</summary>
    internal static byte[] Serialised(ListedToolList listed)
    {
        ArgumentNullException.ThrowIfNull(listed);

        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("digest", listed.Digest);
            writer.WriteString("build", listed.Build);
            writer.WriteString("listedAt", listed.ListedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>The record a file's bytes hold, or <see langword="null"/> when they do not hold one.</summary>
    internal static ListedToolList? Parse(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var reader = new Utf8JsonReader(bytes);

            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;

            return root.ValueKind is JsonValueKind.Object
                && WireJson.TextMember(root, "digest") is { } digest
                && digest.Length == SHA256.HashSizeInBytes * 2
                && digest.All(char.IsAsciiHexDigitLower)
                && WireJson.TextMember(root, "build") is { } build
                && WireJson.TextMember(root, "listedAt") is { } at
                && DateTimeOffset.TryParseExact(at, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var listedAt)
                    ? new ListedToolList(digest, build, listedAt)
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Removes every file of the folder whose name names a client process that has gone. It never throws: a file that
    /// cannot be listed or removed is left for the next relay.
    /// </summary>
    private async Task RemoveTheRecordsOfClientsThatHaveGoneAsync()
    {
        IReadOnlyList<string> files;

        try
        {
            files = await FileSystemThread.RunAsync(() => FileSystemThread.Here.Files(_directory)).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var file in files)
        {
            if (ClientOf(Path.GetFileName(file)) is not { } client || StillRuns(client))
            {
                continue;
            }

            try
            {
                await FileSystemThread.DeleteFileAsync(file).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Held by a reader, or refused: the next relay that writes tries again.
            }
        }
    }

    /// <summary>Whether a client process still runs. One whose state cannot be read counts as running, so its record stays.</summary>
    private static bool StillRuns(ProcessStamp client)
    {
        try
        {
            return ProcessLiveness.IsAlive(client.ProcessId, client.CreatedFileTime);
        }
        catch (Win32Exception)
        {
            return true;
        }
    }
}
