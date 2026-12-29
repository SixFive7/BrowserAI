// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using BrowserAI.Registration;
using BrowserAI.Runtime;

namespace BrowserAI.App;

/// <summary>The whole of <see cref="AppState"/> as one JSON file, for <c>--report</c>.</summary>
/// <remarks>
/// <para>
/// A person attaches this file when BrowserAI does not work, and it lets the suite check what the
/// application reads without a page or a person.
/// </para>
/// <para>
/// It is written with <see cref="Utf8JsonWriter"/>. A serializer would need reflection, which NativeAOT
/// refuses, or a source-generated context, which is a second description of the same shape.
/// </para>
/// <para>
/// It goes to a path and never to <c>stdout</c>: this is a Windows-subsystem program with no console.
/// </para>
/// </remarks>
internal static class StatusReport
{
    /// <summary>The version of the report's shape.</summary>
    public const int SchemaVersion = 4;

    /// <summary>Writes the report and answers its full path.</summary>
    public static async Task<string> WriteAsync(AppState state, string path)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));

        if (directory is { Length: > 0 })
        {
            _ = await FileSystemThread.CreateDirectoryAsync(directory).ConfigureAwait(false);
        }

        // The report names the apartment of the thread that the shell's calls run on, so it is asked of one.
        var apartment = await Interop.ShellInterop.OnAShellThreadAsync(
            static () => Thread.CurrentThread.GetApartmentState(),
            "BrowserAI report apartment").ConfigureAwait(false);

        await File.WriteAllBytesAsync(path, ToUtf8(state, apartment)).ConfigureAwait(false);

        return Path.GetFullPath(path);
    }

    /// <summary>The report as UTF-8 with LF line ends and no byte order mark.</summary>
    public static byte[] ToUtf8(AppState state, ApartmentState shellApartment)
    {
        ArgumentNullException.ThrowIfNull(state);

        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(
            buffer,
            new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n" }))
        {
            writer.WriteStartObject();

            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteString("product", "BrowserAI");
            writer.WriteString("version", state.Version);
            writer.WriteString("writtenAt", DateTimeOffset.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture));

            // ShellExecuteW hands a call to shell extensions, which may need a single-threaded apartment. Only
            // the published binary can say whether its shell thread is in one, because the suite's own host is
            // another program, so the report names it.
            writer.WriteString("apartment", shellApartment.ToString());

            WriteNullable(writer, "installRoot", state.InstallRoot);
            writer.WriteString("dataRoot", state.DataRoot);
            WriteNullable(writer, "serverCommand", state.ServerCommand);
            WriteNullable(writer, "serverRefusal", state.ServerRefusal);
            writer.WriteString("status", state.StatusSentence());
            WriteNullable(writer, "lastUpdateCheck", state.LastUpdateCheck);

            writer.WritePropertyName("settings");
            WriteSettings(writer, state.Settings, state.Clients);

            WriteNullable(writer, "unanswered", state.Unanswered);

            // Each app has an entry of its own, because what is wrong is almost always wrong in one of them.
            writer.WritePropertyName("clients");
            writer.WriteStartArray();

            foreach (var client in state.Clients)
            {
                writer.WriteStartObject();
                writer.WriteString("key", client.Client.Key);
                writer.WriteString("displayName", client.Client.DisplayName);
                WriteNullable(writer, "clientPath", client.ClientPath);
                writer.WriteBoolean("clientFound", client.ClientFound);
                writer.WriteString("status", client.StatusSentence());

                writer.WritePropertyName("userScope");
                WriteEntry(writer, client.UserScope);

                WriteNullable(writer, "error", client.Error);
                writer.WriteStartArray("advice");

                foreach (var advice in client.Advice)
                {
                    writer.WriteStartObject();
                    writer.WriteString("code", advice.Code);
                    writer.WriteString("text", advice.Text);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        buffer.Write("\n"u8);

        return buffer.WrittenSpan.ToArray();
    }

    private static void WriteEntry(Utf8JsonWriter writer, RegistrationView view)
    {
        writer.WriteStartObject();
        writer.WriteString("file", view.File);
        WriteNullable(writer, "command", view.Command);
        writer.WriteString("ownership", view.Ownership.ToString());
        WriteNullable(writer, "toolApproval", view.ToolApproval);

        if (view.Enabled is { } enabled)
        {
            writer.WriteBoolean("enabled", enabled);
        }
        else
        {
            writer.WriteNull("enabled");
        }

        WriteNullable(writer, "unreadable", view.Unreadable);
        writer.WriteEndObject();
    }

    /// <summary>
    /// BrowserAI's settings, or why they could not be read, or <see langword="null"/> when nothing read them.
    /// There is a switch for each app RegisterAI answered about, and for each app that a person switched and
    /// it did not answer about, because the file keeps that choice.
    /// </summary>
    private static void WriteSettings(Utf8JsonWriter writer, RegistrationSettingsReading? reading, IReadOnlyList<ClientState> clients)
    {
        if (reading is not { } read)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartObject();

        if (read.Settings is { } settings)
        {
            writer.WritePropertyName("setUpIn");
            writer.WriteStartObject();

            foreach (var key in clients.Select(static client => client.Client.Key).Union(settings.SetUpIn.Keys.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                writer.WriteBoolean(key, settings.IsSetUpIn(key));
            }

            writer.WriteEndObject();
            writer.WriteString("toolsWithoutAsking", RegistrationSettingsFile.WordOf(settings.ToolsWithoutAsking));
        }

        WriteNullable(writer, "unreadable", read.Unreadable);
        writer.WriteEndObject();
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
