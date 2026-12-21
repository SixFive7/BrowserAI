// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using BrowserAI.Runtime;

namespace BrowserAI.Registration;

/// <summary>
/// The registration's state on disk: what happened, when, and to what.
/// </summary>
/// <remarks>
/// <para>
/// <b>It exists because a log line is not discoverable state.</b> The
/// requirement is that a registration which did not happen says so -- and the
/// place a person looks when a client cannot see BrowserAI is not the middle of
/// a rolling log written weeks ago by an installer. This is one small file with
/// one answer in it, and its <c>outcome</c> is the whole finding.
/// </para>
/// <para>
/// ⚠️ <b>It is in the DATA root, outside the install root entirely -- corrected
/// 2026-09-15 (previously "It is a sibling of <c>current\</c>, never a child. An
/// update replaces that directory wholesale, so a record written inside it would
/// be deleted by the event most likely to have produced the line somebody came
/// to read").</b> The <c>current\</c> half was right and too narrow: a sibling
/// of <c>current\</c> is still inside the install root, which <c>Setup.exe</c>
/// renames aside and deletes on a repair install and which uninstall empties.
/// Those are the two events a person is most likely to be reading this file
/// after -- <i>the reinstall did not fix it</i> and <i>did the uninstall
/// unregister me?</i> -- and under the old layout the file was gone by the time
/// they looked. Same rule as the log, the browsers and the session index
/// (<see cref="Hosting.IAppPaths"/>), now with the same root.
/// </para>
/// <para>
/// <b>One thing in it is read back, since 2026-12-21: an approval a client did not keep.</b>
/// <i>Corrected 2026-12-21 (previously "<b>Nothing reads it back.</b> It is written for a
/// person and for the suite, never consulted to decide anything: the client's own
/// configuration is the single source of truth about what is registered, and a cache of
/// somebody else's state is a second answer that can be wrong. That is also why there is no
/// parser here -- a file only a human reads cannot desynchronise from a reader that does not
/// exist.")</i>, the maintainer's 229 of 2026-12-15, verbatim: <i>"229 I want registration (if
/// enabled in the browserai settings and by default it is) to make sure the registration is
/// re-done if need be on every install, update and launch so that it follows the settings as
/// set in browserai."</i> A start that follows the settings and asks a client for an approval
/// the client does not keep, such as a Codex that does not know the setting, would ask again at
/// every start and start that client's app-server each time. So <c>approvalNotKept</c> remembers the client,
/// its executable by path, size and time, the word asked and what its entry read, and a start
/// of the same BrowserAI version asks that client again only once one of them differs
/// (<see cref="ReadNotKeptAsync"/>, read by <see cref="SettingsRegistration"/>). Everything else
/// is still written for a person and for the suite, and what is registered is still what the
/// client's own configuration says: nothing else in this file is consulted.
/// </para>
/// </remarks>
internal static class RegistrationRecord
{
    /// <summary>The schema this build writes.</summary>
    /// <remarks>
    /// <para>
    /// ⚠️ <b>2 since 2026-09-24 (previously <c>1</c>), when a hook stopped being
    /// about one client.</b> Schema 1 carried one <c>outcome</c>, one
    /// <c>client</c> and one <c>detail</c> at the top level, which was the whole
    /// finding while there was one client to find it about. With two, a single
    /// word cannot say which of them did not happen -- so the per-client fields
    /// moved into <c>clients</c>, keyed by
    /// <see cref="RegistrationClient.Key"/>, and what stayed at the top is only
    /// what is true of the pass as a whole.
    /// </para>
    /// <para>
    /// <b>3 since 2026-12-21 (previously <c>2</c>)</b>: each client carries what its entry reads
    /// about the approval afterwards, <c>toolApproval</c>, and the file carries
    /// <c>approvalNotKept</c>, the one part a start reads back.
    /// </para>
    /// </remarks>
    public const int CurrentSchemaVersion = 3;

    /// <summary>The record's file name, directly under the data root.</summary>
    public const string FileName = "mcp-registration.json";

    /// <summary>Where the record lives.</summary>
    /// <param name="dataRoot">The data root, <see cref="Hosting.IAppPaths.RootAppDir"/>.</param>
    /// <returns>The record's absolute path.</returns>
    public static string PathFor(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        return Path.Combine(dataRoot, FileName);
    }

    /// <summary>Serialises a pass exactly as it is written to disk.</summary>
    /// <param name="passes">What the pass concluded, one entry per client.</param>
    /// <param name="intent">Which lifecycle event ran it.</param>
    /// <param name="version">The BrowserAI version the hook was given.</param>
    /// <param name="when">When it ran.</param>
    /// <param name="notKept">The approvals a client did not keep, or <see langword="null"/> for none.</param>
    /// <returns>UTF-8 bytes, LF-separated, no BOM.</returns>
    /// <remarks>
    /// <para>
    /// <b>The relaxed encoder, and the reason is the reader:</b> the default
    /// escapes <c>+</c>, so every ISO 8601 timestamp east of UTC would round-trip
    /// perfectly and be unreadable by the person this file exists for.
    /// *(Corrected 2026-08-26, previously "for the same reason
    /// <c>browserai.json</c> uses one" -- that file is gone, and the timestamps it
    /// carried are columns in <c>browserai.data</c> now, where no encoder sees
    /// them.)*
    /// </para>
    /// <para>
    /// ⚠️ <b>ONE ENTRY PER CLIENT, AND ONE AGGREGATE -- 2026-09-24.</b> The only
    /// thing reduced across clients is <c>isWhatWasAskedFor</c>, because it is
    /// the one question with an answer for the pass as a whole: <i>did
    /// everything that was asked for happen?</i> There is deliberately no
    /// top-level <c>outcome</c> any more. Two clients produce two outcomes, and
    /// a single word for both would have to invent an order of badness -- at
    /// which point the file answers a question nobody asked and hides the one
    /// they did.
    /// </para>
    /// </remarks>
    public static byte[] ToUtf8(
        IReadOnlyList<ClientRegistration> passes,
        RegistrationIntent intent,
        string version,
        DateTimeOffset when,
        IReadOnlyList<ApprovalNotKept>? notKept = null)
    {
        ArgumentNullException.ThrowIfNull(passes);

        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", CurrentSchemaVersion);
            writer.WriteString("when", when.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("intent", intent.ToString());
            writer.WriteBoolean("isWhatWasAskedFor", passes.All(pass => pass.Report.IsWhatWasAskedFor));
            writer.WriteString("server", McpRegistrar.ServerName);
            writer.WriteString("browserAiVersion", version);

            writer.WritePropertyName("clients");
            writer.WriteStartArray();

            foreach (var pass in passes)
            {
                writer.WriteStartObject();
                writer.WriteString("key", pass.Key);
                writer.WriteString("displayName", pass.DisplayName);
                writer.WriteString("scope", "user");
                writer.WriteString("outcome", pass.Report.Status.ToString());
                writer.WriteBoolean("isWhatWasAskedFor", pass.Report.IsWhatWasAskedFor);

                WriteNullable(writer, "client", pass.Report.ClientPath);
                WriteNullable(writer, "command", pass.Report.Command);
                WriteNullable(writer, "toolApproval", pass.Report.ToolApproval);

                writer.WriteString("detail", pass.Report.Detail);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();

            writer.WritePropertyName("approvalNotKept");
            writer.WriteStartArray();

            foreach (var remembered in notKept ?? [])
            {
                writer.WriteStartObject();
                writer.WriteString("key", remembered.Key);
                WriteNullable(writer, "asked", remembered.Asked);
                WriteNullable(writer, "reads", remembered.Reads);
                writer.WriteString("client", remembered.ClientPath);
                writer.WriteNumber("clientSize", remembered.ClientSize);
                writer.WriteString("clientWrittenAt", remembered.ClientWrittenAt.ToString("O", CultureInfo.InvariantCulture));
                writer.WriteString("since", remembered.Since.ToString("O", CultureInfo.InvariantCulture));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    /// <summary>The approvals a client did not keep, as the record remembers them.</summary>
    /// <param name="dataRoot">The data root.</param>
    /// <returns>
    /// The BrowserAI version that wrote the record and what it remembers; no version and
    /// nothing when there is no record, or one this build cannot read, which costs one more
    /// try and nothing else.
    /// </returns>
    public static async Task<(string? Version, IReadOnlyList<ApprovalNotKept> NotKept)> ReadNotKeptAsync(string dataRoot)
    {
        string text;

        try
        {
            text = await File.ReadAllTextAsync(PathFor(dataRoot)).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return (null, []);
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;

            if (root.ValueKind is not JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind is not JsonValueKind.Number || schema.GetInt32() != CurrentSchemaVersion
                || !root.TryGetProperty("approvalNotKept", out var list) || list.ValueKind is not JsonValueKind.Array)
            {
                return (null, []);
            }

            var version = root.TryGetProperty("browserAiVersion", out var written) && written.ValueKind is JsonValueKind.String ? written.GetString() : null;
            var remembered = new List<ApprovalNotKept>();

            foreach (var item in list.EnumerateArray())
            {
                // A memory this build cannot read in full is no memory: one more try, nothing else.
                if (item.ValueKind is JsonValueKind.Object
                    && Text(item, "key") is { } key
                    && Text(item, "client") is { } client
                    && item.TryGetProperty("clientSize", out var size) && size.TryGetInt64(out var bytes)
                    && Text(item, "clientWrittenAt") is { } writtenAt && DateTimeOffset.TryParse(writtenAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var clientWrittenAt)
                    && Text(item, "since") is { } sinceText && DateTimeOffset.TryParse(sinceText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var since))
                {
                    remembered.Add(new ApprovalNotKept(key, Text(item, "asked"), Text(item, "reads"), client, bytes, clientWrittenAt, since));
                }
            }

            return (version, remembered);
        }
        catch (Exception failure) when (failure is JsonException or InvalidOperationException or FormatException)
        {
            return (null, []);
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;

    /// <summary>Writes the record, replacing whatever was there.</summary>
    /// <param name="dataRoot">The data root, <see cref="Hosting.IAppPaths.RootAppDir"/>.</param>
    /// <param name="passes">What the pass concluded, one entry per client.</param>
    /// <param name="intent">Which lifecycle event ran it.</param>
    /// <param name="version">The BrowserAI version the hook was given.</param>
    /// <param name="when">When it ran.</param>
    /// <returns>The path written.</returns>
    /// <param name="notKept">The approvals a client did not keep, which a start reads back, or <see langword="null"/> for none.</param>
    public static async Task<string> WriteAsync(
        string dataRoot,
        IReadOnlyList<ClientRegistration> passes,
        RegistrationIntent intent,
        string version,
        DateTimeOffset when,
        IReadOnlyList<ApprovalNotKept>? notKept = null)
    {
        var path = PathFor(dataRoot);

        _ = await FileSystemThread.CreateDirectoryAsync(dataRoot).ConfigureAwait(false);
        await File.WriteAllBytesAsync(path, ToUtf8(passes, intent, version, when, notKept)).ConfigureAwait(false);

        return path;
    }

    private static void WriteNullable(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }
}

/// <summary>An approval one client did not keep, which a start does not ask for again until something changed.</summary>
/// <param name="Key">The client's <see cref="RegistrationClient.Key"/>.</param>
/// <param name="Asked">The word that was asked for, or <see langword="null"/> when the option was left out.</param>
/// <param name="Reads">What the entry read about its approval, before and after the run.</param>
/// <param name="ClientPath">The client's executable, as RegisterAI found it.</param>
/// <param name="ClientSize">Its size in bytes when the run did not take.</param>
/// <param name="ClientWrittenAt">Its last write when the run did not take.</param>
/// <param name="Since">When the run did not take.</param>
/// <remarks>
/// <b>Keyed on the client's executable, by its path, its size and its last write</b>, so a person
/// who updates the client gets one more try with the new one. The build's choice, for his
/// review, as is the rest of the key: the word asked, what the entry read, and the BrowserAI
/// version that wrote the record.
/// </remarks>
internal sealed record ApprovalNotKept(string Key, string? Asked, string? Reads, string ClientPath, long ClientSize, DateTimeOffset ClientWrittenAt, DateTimeOffset Since)
{
    /// <summary>Whether this is the same client, asked the same, reading the same, as now.</summary>
    /// <param name="key">The client's key.</param>
    /// <param name="asked">The word that would be asked for now.</param>
    /// <param name="reads">What its entry reads now.</param>
    /// <param name="clientPath">The client's executable now.</param>
    /// <returns>Whether a start would ask that client for what it did not keep before.</returns>
    public bool Matches(string key, string? asked, string? reads, string? clientPath)
    {
        if (!string.Equals(Key, key, StringComparison.Ordinal)
            || !string.Equals(Asked, asked, StringComparison.Ordinal)
            || !string.Equals(Reads, reads, StringComparison.Ordinal)
            || clientPath is not { Length: > 0 }
            || !string.Equals(ClientPath, clientPath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var file = new FileInfo(clientPath);

        return file.Exists && file.Length == ClientSize && file.LastWriteTimeUtc == ClientWrittenAt.UtcDateTime;
    }

    /// <summary>Remembers a client that did not keep what was asked.</summary>
    /// <param name="key">The client's key.</param>
    /// <param name="asked">The word asked for.</param>
    /// <param name="reads">What its entry reads.</param>
    /// <param name="clientPath">Its executable.</param>
    /// <param name="since">When.</param>
    /// <returns>The memory, or <see langword="null"/> when the executable cannot be found to key it on.</returns>
    public static ApprovalNotKept? Of(string key, string? asked, string? reads, string? clientPath, DateTimeOffset since)
    {
        if (clientPath is not { Length: > 0 })
        {
            return null;
        }

        var file = new FileInfo(clientPath);

        return file.Exists ? new ApprovalNotKept(key, asked, reads, clientPath, file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero), since) : null;
    }
}
