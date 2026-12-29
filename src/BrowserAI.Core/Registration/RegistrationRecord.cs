// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using BrowserAI.Runtime;

namespace BrowserAI.Registration;

/// <summary>
/// The record of the last registration pass, in one small file, for a person who wonders why an app
/// does not see BrowserAI.
/// </summary>
/// <remarks>
/// It is in the data root, because Setup replaces the install root on a repair and an uninstall
/// empties it, and those are the moments a person looks. Nothing reads it back: each app's own
/// settings say what is registered, and a second answer could be wrong.
/// </remarks>
internal static class RegistrationRecord
{
    /// <summary>The schema this build writes.</summary>
    public const int CurrentSchemaVersion = 4;

    /// <summary>The record's file name, directly under the data root.</summary>
    public const string FileName = "mcp-registration.json";

    /// <summary>Where the record is, under the data root of <see cref="Hosting.IAppPaths.RootAppDir"/>.</summary>
    public static string PathFor(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        return Path.Combine(dataRoot, FileName);
    }

    /// <summary>The record as it is written to disk: UTF-8 without a byte order mark and with line feeds.</summary>
    /// <remarks>
    /// One entry per app, and no single outcome for the pass, because one word could not say which app
    /// it is about. The relaxed encoder keeps the <c>+</c> of a time zone readable, which the default
    /// one escapes.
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
            NewLine = "\n",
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

    /// <summary>Writes the record over the one that was there, and returns its path.</summary>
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
