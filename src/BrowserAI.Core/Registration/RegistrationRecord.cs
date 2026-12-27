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
/// <b>Nothing reads it back.</b> It is written for a person and for the suite, never consulted to
/// decide anything: each app's own configuration is the single source of truth about what is
/// registered, and a cache of somebody else's state is a second answer that can be wrong. That is
/// also why there is no parser here -- a file only a human reads cannot desynchronise from a reader
/// that does not exist. ⚠️ <i>Corrected 2026-12-26 (previously "<b>One thing in it is read back,
/// since 2026-12-21: an approval a client did not keep.</b>", so that a start did not ask an app
/// again for what it had not kept)</i>: RegisterAI 1.0.0 answers a start that has nothing to
/// write without writing, so there is nothing to remember (<see cref="SettingsRegistration"/>).
/// <i>Added 2026-12-27</i>: the one thing a start does remember, a removal that is still to be made,
/// is kept with the switch it belongs to (<see cref="RegistrationSettings.ToTakeOut"/>), and not here.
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
    /// <see cref="AiApp.Key"/>, and what stayed at the top is only
    /// what is true of the pass as a whole.
    /// </para>
    /// <para>
    /// <b>3 since 2026-12-21 (previously <c>2</c>)</b>: each client carries what its entry reads
    /// about the approval afterwards, <c>toolApproval</c>, and the file carried
    /// <c>approvalNotKept</c>, the one part a start read back.
    /// </para>
    /// <para>
    /// <b>4 since 2026-12-26 (previously <c>3</c>)</b>: <c>clients</c> holds every app RegisterAI
    /// answered about, by its own id and name, each with RegisterAI's <c>error</c>, <c>advice</c>
    /// and, where a change failed, <c>manual</c>; the top level carries <c>problem</c>, for a pass
    /// that could say nothing about any app, whose <c>clients</c> is then empty.
    /// <c>approvalNotKept</c> is gone, and so is each client's <c>scope</c>, which was always the
    /// user's. <i>Since 2026-12-27, in the same schema</i>, an <c>advice</c> whose text the
    /// <c>error</c> holds already is left out, and <c>manual</c> stands only where the line does what
    /// was asked and no more.
    /// </para>
    /// </remarks>
    public const int CurrentSchemaVersion = 4;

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
    /// <param name="passes">What the pass concluded, one entry per app.</param>
    /// <param name="problem">Why the pass says nothing about any app, or part of it, or <see langword="null"/>.</param>
    /// <param name="intent">Which lifecycle event ran it.</param>
    /// <param name="version">The BrowserAI version the hook was given.</param>
    /// <param name="when">When it ran.</param>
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
    /// ⚠️ <b>ONE ENTRY PER APP, AND ONE AGGREGATE -- 2026-09-24.</b> The only
    /// thing reduced across them is <c>isWhatWasAskedFor</c>, because it is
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
        string? problem,
        RegistrationIntent intent,
        string version,
        DateTimeOffset when)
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
            writer.WriteBoolean("isWhatWasAskedFor", RegistrationPass.IsAsAsked(passes, problem));
            writer.WriteString("server", McpRegistrar.ServerName);
            writer.WriteString("browserAiVersion", version);
            WriteNullable(writer, "problem", problem);

            writer.WritePropertyName("clients");
            writer.WriteStartArray();

            foreach (var pass in passes)
            {
                writer.WriteStartObject();
                writer.WriteString("key", pass.Key);
                writer.WriteString("displayName", pass.DisplayName);
                writer.WriteString("outcome", pass.Report.Status.ToString());
                writer.WriteBoolean("isWhatWasAskedFor", pass.Report.IsWhatWasAskedFor);

                WriteNullable(writer, "client", pass.Report.ClientPath);
                WriteNullable(writer, "command", pass.Report.Command);
                WriteNullable(writer, "toolApproval", pass.Report.ToolApproval);
                WriteNullable(writer, "error", pass.Report.Error);

                writer.WritePropertyName("advice");
                writer.WriteStartArray();

                foreach (var advice in pass.Report.AdviceBesideTheError)
                {
                    writer.WriteStartObject();
                    writer.WriteString("code", advice.Code);
                    writer.WriteString("text", advice.Text);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();

                WriteNullable(writer, "manual", pass.Report.Manual);
                writer.WriteString("detail", pass.Report.Detail);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.ToArray();
    }

    /// <summary>Writes the record, replacing whatever was there.</summary>
    /// <param name="dataRoot">The data root, <see cref="Hosting.IAppPaths.RootAppDir"/>.</param>
    /// <param name="passes">What the pass concluded, one entry per app.</param>
    /// <param name="problem">Why the pass says nothing about any app, or part of it, or <see langword="null"/>.</param>
    /// <param name="intent">Which lifecycle event ran it.</param>
    /// <param name="version">The BrowserAI version the hook was given.</param>
    /// <param name="when">When it ran.</param>
    /// <returns>The path written.</returns>
    public static async Task<string> WriteAsync(
        string dataRoot,
        IReadOnlyList<ClientRegistration> passes,
        string? problem,
        RegistrationIntent intent,
        string version,
        DateTimeOffset when)
    {
        var path = PathFor(dataRoot);

        _ = await FileSystemThread.CreateDirectoryAsync(dataRoot).ConfigureAwait(false);
        await File.WriteAllBytesAsync(path, ToUtf8(passes, problem, intent, version, when)).ConfigureAwait(false);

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
