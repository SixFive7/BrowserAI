// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Immutable;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using BrowserAI.Hosting;
using BrowserAI.Protocol;
using BrowserAI.Runtime;

namespace BrowserAI.Registration;

/// <summary>Whether the AI programs BrowserAI is set up in may use every BrowserAI tool without asking.</summary>
internal enum ToolsWithoutAsking
{
    /// <summary>The switch was never used. It behaves as on, but RegisterAI is handed no option, so a line a person wrote into a client's settings stays.</summary>
    NeverUsed,

    /// <summary>Every register asks RegisterAI to approve, over a stricter line too.</summary>
    On,

    /// <summary>Every register asks RegisterAI to take an approval away, and nothing else.</summary>
    Off,
}

/// <summary>
/// BrowserAI's two settings about the AI programs: which ones it is set up in, and whether
/// they may use every BrowserAI tool without asking.
/// </summary>
/// <remarks>
/// Keyed by RegisterAI's id for an app (<see cref="AiApp.Key"/>), so an app this build does not
/// know is set up like any other, and an id no RegisterAI knows is kept.
/// </remarks>
internal sealed record RegistrationSettings
{
    /// <summary>What a person who never changed anything has.</summary>
    public static RegistrationSettings Defaults { get; } = new();

    /// <summary>The apps a person switched, by id. An app that is not named is set up.</summary>
    public ImmutableDictionary<string, bool> SetUpIn { get; init; } = ImmutableDictionary<string, bool>.Empty.WithComparers(StringComparer.Ordinal);

    /// <summary>
    /// The apps a person switched off that BrowserAI still has to be taken out of, by id: from the
    /// switch until RegisterAI has answered that nothing of ours is left there.
    /// </summary>
    /// <remarks>
    /// An app's own settings do not say whether an approval of ours is left: Claude Code's is a rule
    /// in another file, which can outlive the entry. So a removal is made again at the next start
    /// after RegisterAI answered with exit code 1 or 6. Never at every start: RegisterAI also takes
    /// out the same rule where a person wrote it themselves. It is written in the same write as the
    /// switch, so a pass that never ran leaves it standing.
    /// </remarks>
    public ImmutableSortedSet<string> ToTakeOut { get; init; } = ImmutableSortedSet<string>.Empty.WithComparer(StringComparer.Ordinal);

    /// <summary>The approval switch.</summary>
    public ToolsWithoutAsking ToolsWithoutAsking { get; init; } = ToolsWithoutAsking.NeverUsed;

    /// <summary>
    /// The word BrowserAI hands RegisterAI as <c>--tool-approval</c> on every register, or
    /// <see langword="null"/> when the option is left out.
    /// </summary>
    /// <remarks>The same for every app: RegisterAI takes it where an app has nothing to set, and says so.</remarks>
    public string? ApprovalWord => ToolsWithoutAsking switch
    {
        ToolsWithoutAsking.On => ApprovalWords.Approve,
        ToolsWithoutAsking.Off => ApprovalWords.Unset,
        _ => null,
    };

    /// <summary>The apps a person switched off, by id: the only apps a run of RegisterAI names by itself (<see cref="RegistrationRuns"/>).</summary>
    public IReadOnlyList<string> SwitchedOff => [.. SetUpIn.Where(static pair => !pair.Value).Select(static pair => pair.Key).Order(StringComparer.Ordinal)];

    /// <summary>Whether BrowserAI is to be set up in an app: always, unless a person switched it off.</summary>
    public bool IsSetUpIn(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        return !SetUpIn.TryGetValue(key, out var on) || on;
    }

    /// <summary>These settings with one app switched. One that goes off is to be taken out of (<see cref="ToTakeOut"/>); one that was off already is not again.</summary>
    public RegistrationSettings With(string key, bool on)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        return this with
        {
            SetUpIn = SetUpIn.SetItem(key, on),
            ToTakeOut = on ? ToTakeOut.Remove(key) : IsSetUpIn(key) ? ToTakeOut.Add(key) : ToTakeOut,
        };
    }

    /// <summary>These settings after a pass that took BrowserAI out of apps, or could not.</summary>
    /// <param name="removals">Per app that was answered about, by id: whether BrowserAI still has to be taken out of it.</param>
    /// <returns>The new settings. An app that is switched on is never in <see cref="ToTakeOut"/>.</returns>
    public RegistrationSettings After(IReadOnlyDictionary<string, bool> removals)
    {
        ArgumentNullException.ThrowIfNull(removals);

        return this with
        {
            ToTakeOut = ToTakeOut
                .Except(removals.Where(static app => !app.Value).Select(static app => app.Key))
                .Union(removals.Where(app => app.Value && !IsSetUpIn(app.Key)).Select(static app => app.Key)),
        };
    }

    /// <summary>Whether what an app's entry reads about its approval is what these settings ask for.</summary>
    /// <param name="reads">RegisterAI's <c>toolApproval</c> for our entry, or <see langword="null"/> where it could not be read.</param>
    /// <returns><c>approve</c> alone, and with the switch off every word but that one. What could not be read is never as asked.</returns>
    /// <remarks>
    /// For the page alone, which stops repeating what RegisterAI said about an approval once a later
    /// reading agrees with the switch. RegisterAI itself decides what there is to write.
    /// </remarks>
    public bool ApprovalIsAsAsked(string? reads) =>
        ToolsWithoutAsking is ToolsWithoutAsking.Off
            ? reads is not (null or ApprovalWords.Approve)
            : reads is ApprovalWords.Approve;

    /// <summary>Whether two settings say the same, app by app.</summary>
    public bool Equals(RegistrationSettings? other) =>
        other is not null
        && ToolsWithoutAsking == other.ToolsWithoutAsking
        && ToTakeOut.SetEquals(other.ToTakeOut)
        && SetUpIn.Count == other.SetUpIn.Count
        && SetUpIn.All(pair => other.SetUpIn.TryGetValue(pair.Key, out var on) && on == pair.Value);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(ToolsWithoutAsking, SetUpIn.Count);
}

/// <summary>
/// The words RegisterAI's <c>--tool-approval</c> takes and its <c>toolApproval</c> reads, from
/// its contract at 1.0.0. An entry can also read another word of the client's own.
/// </summary>
internal static class ApprovalWords
{
    /// <summary>The option, on every register.</summary>
    public const string Option = "--tool-approval";

    /// <summary>The client runs the server's tools without asking.</summary>
    public const string Approve = "approve";

    /// <summary>An approval is taken away, and nothing else is.</summary>
    public const string Unset = "unset";

    /// <summary>The client's settings say nothing about the server.</summary>
    public const string None = "none";

    /// <summary>
    /// A person's own rule in the client's settings refuses the server's tools. It wins over an
    /// approval, and a register leaves it as it is.
    /// </summary>
    public const string Deny = "deny";

    /// <summary>
    /// A rule in the client's settings makes it ask before each of the server's tools, and wins
    /// over an approval. RegisterAI takes one that names the server alone out under
    /// <see cref="Approve"/>, and leaves one that covers other servers as well.
    /// </summary>
    public const string Ask = "ask";
}

/// <summary>What reading the settings found.</summary>
/// <param name="Settings">The settings, or <see langword="null"/> when the file could not be used.</param>
/// <param name="Unreadable">Why a file that exists could not be used, or <see langword="null"/>.</param>
/// <param name="MayPass">Whether the file can be read a little later, because Windows gave no access to it now. What is written in it stays as it is.</param>
internal readonly record struct RegistrationSettingsReading(RegistrationSettings? Settings, string? Unreadable, bool MayPass = false);

/// <summary>Where BrowserAI keeps its settings: one file under the data root.</summary>
/// <remarks>
/// <para>
/// Not in the install root, because an update replaces <c>current\</c> and a repair install
/// empties the root.
/// </para>
/// <para>
/// A file that cannot be used is never read as the defaults. The defaults set BrowserAI up
/// everywhere and approve its tools, so that would undo a person's choice at the next start. A
/// start that meets such a file changes nothing (<see cref="SettingsRegistration"/>).
/// </para>
/// </remarks>
/// <param name="path">The file.</param>
internal sealed class RegistrationSettingsFile(string path)
{
    /// <summary>The file's name, directly under the data root.</summary>
    public const string FileName = "settings.json";

    /// <summary>The schema this build writes and reads.</summary>
    public const int SchemaVersion = 1;

    /// <summary>Where the file is.</summary>
    public string Where => path;

    /// <summary>The settings of one data root.</summary>
    public static RegistrationSettingsFile In(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        return new RegistrationSettingsFile(Path.Combine(dataRoot, FileName));
    }

    /// <summary>Reads the settings: the defaults when there is no file, or why a file could not be used.</summary>
    public async Task<RegistrationSettingsReading> ReadAsync()
    {
        var (text, unreadable) = await TextRecord.ReadAsync(path).ConfigureAwait(false);

        return text is not null ? Parse(text, path)
            : unreadable is not null ? new RegistrationSettingsReading(null, $"'{path}' could not be read: {unreadable}", MayPass: true)
            : new RegistrationSettingsReading(RegistrationSettings.Defaults, null);
    }

    /// <summary>Writes the settings, beside the file and then moved over it, so a reader never meets half a file.</summary>
    /// <param name="settings">The settings.</param>
    /// <param name="patience">How long a program that has the file open is waited out, or <see langword="null"/> for the ordinary time.</param>
    /// <param name="clock">What that is counted on, or <see langword="null"/> for the PC's clock.</param>
    /// <exception cref="IOException">The file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be written.</exception>
    public async Task WriteAsync(RegistrationSettings settings, TimeSpan? patience = null, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var temporary = path + ".partial";

        if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
        {
            _ = await FileSystemThread.CreateDirectoryAsync(directory).ConfigureAwait(false);
        }

        // Written through to the disk before the move: the file system records the move on its own, so a
        // power cut could otherwise leave the name on a file whose text never reached the disk. A write
        // cut short leaves the partial, and the next one starts over it.
        var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 0, FileOptions.WriteThrough | FileOptions.Asynchronous);

        await using (stream.ConfigureAwait(false))
        {
            await stream.WriteAsync(ToUtf8(settings)).ConfigureAwait(false);
        }

        await FileSystemThread.ReplaceFileAsync(temporary, path, patience, clock).ConfigureAwait(false);
    }

    /// <summary>
    /// Moves a file that cannot be read out of the way, so that the defaults hold again. One that
    /// can be read stays where it is.
    /// </summary>
    /// <remarks>
    /// Renamed, never written over or deleted, so a person can still read what is in it. Read again
    /// before each try: a file that was unreadable because a program held it open is a person's
    /// settings once it is let go.
    /// </remarks>
    /// <param name="at">The moment, which the kept file's name carries.</param>
    /// <param name="patience">How long a program that holds the file is waited out.</param>
    /// <returns>Where the old file is now, or <see langword="null"/> when the settings can be read and nothing was moved.</returns>
    /// <exception cref="IOException">The file could not be moved.</exception>
    /// <exception cref="UnauthorizedAccessException">This account may not move the file.</exception>
    public async Task<string?> SetAsideAsync(DateTimeOffset at, TimeSpan patience)
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"settings-unreadable-{at:yyyy-MM-dd-HHmmss}.json");
        var aside = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, name);
        var moved = false;

        await FileSystemThread.WaitOutABusyDestinationAsync(
            async () =>
            {
                if ((await ReadAsync().ConfigureAwait(false)).Settings is null)
                {
                    await FileSystemThread.MoveFileAsync(path, aside, overwrite: false).ConfigureAwait(false);
                    moved = true;
                }
            },
            patience).ConfigureAwait(false);

        return moved ? aside : null;
    }

    /// <summary>
    /// The settings as the file holds them: UTF-8, LF, no BOM. The approval is written only once a
    /// person used it, so that never used stays a state of its own.
    /// </summary>
    public static byte[] ToUtf8(RegistrationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        using var buffer = new MemoryStream();

        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, NewLine = "\n" }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SchemaVersion);

            writer.WritePropertyName("setUpIn");
            writer.WriteStartObject();

            foreach (var (key, on) in settings.SetUpIn.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WriteBoolean(key, on);
            }

            writer.WriteEndObject();

            if (settings.ToolsWithoutAsking is not ToolsWithoutAsking.NeverUsed)
            {
                writer.WriteString("toolsWithoutAsking", WordOf(settings.ToolsWithoutAsking));
            }

            if (!settings.ToTakeOut.IsEmpty)
            {
                writer.WriteStartArray("toTakeOut");

                foreach (var key in settings.ToTakeOut)
                {
                    writer.WriteStringValue(key);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        return [.. buffer.ToArray(), (byte)'\n'];
    }

    /// <summary>The word a state of the approval switch is written as: <c>on</c>, <c>off</c>, or, where a report says it, <c>never-used</c>.</summary>
    public static string WordOf(ToolsWithoutAsking state) => state switch
    {
        ToolsWithoutAsking.On => "on",
        ToolsWithoutAsking.Off => "off",
        _ => "never-used",
    };

    /// <summary>Reads the settings out of the file's text, or says why this build cannot use it. <paramref name="where"/> names the file in that sentence.</summary>
    public static RegistrationSettingsReading Parse(string text, string where)
    {
        ArgumentNullException.ThrowIfNull(text);

        try
        {
            using var document = JsonDocument.Parse(text);

            return Read(document.RootElement, where);
        }
        catch (Exception failure) when (WireJson.IsUnreadable(failure))
        {
            // Half a character parses, and fails only where its text is asked for.
            return Unusable(where, $"{(failure is JsonException ? "it is not JSON" : "it holds a text that cannot be read")} ({failure.Message})");
        }
    }

    private static RegistrationSettingsReading Read(JsonElement root, string where)
    {
        if (root.ValueKind is not JsonValueKind.Object)
        {
            return Unusable(where, "it holds no object");
        }

        if (!root.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind is not JsonValueKind.Number || !schema.TryGetInt32(out var number) || number is not SchemaVersion)
        {
            return Unusable(where, $"its schemaVersion is {(root.TryGetProperty("schemaVersion", out var written) ? written.GetRawText() : "missing")}, and this BrowserAI reads {SchemaVersion}");
        }

        var setUpIn = ImmutableDictionary<string, bool>.Empty.WithComparers(StringComparer.Ordinal);

        if (root.TryGetProperty("setUpIn", out var clients))
        {
            if (clients.ValueKind is not JsonValueKind.Object)
            {
                return Unusable(where, "its setUpIn is not an object");
            }

            foreach (var client in clients.EnumerateObject())
            {
                if (client.Name.Length is 0)
                {
                    return Unusable(where, "its setUpIn has an entry without a name, which says nothing about any app");
                }

                if (client.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return Unusable(where, $"its setUpIn names '{client.Name}' with {client.Value.GetRawText()}, which is neither true nor false");
                }

                setUpIn = setUpIn.SetItem(client.Name, client.Value.GetBoolean());
            }
        }

        var approval = ToolsWithoutAsking.NeverUsed;

        if (root.TryGetProperty("toolsWithoutAsking", out var word))
        {
            switch (word.ValueKind is JsonValueKind.String ? word.GetString() : null)
            {
                case "on":
                    approval = ToolsWithoutAsking.On;
                    break;

                case "off":
                    approval = ToolsWithoutAsking.Off;
                    break;

                default:
                    return Unusable(where, $"its toolsWithoutAsking is {word.GetRawText()}, which is neither \"on\" nor \"off\"");
            }
        }

        // Not a choice of the person's, so a part of it that is something else is dropped and does not make the file unusable.
        var settings = new RegistrationSettings { SetUpIn = setUpIn, ToolsWithoutAsking = approval };
        var toTakeOut = root.TryGetProperty("toTakeOut", out var apps) && apps.ValueKind is JsonValueKind.Array
            ? apps.EnumerateArray().Where(static app => app.ValueKind is JsonValueKind.String).Select(static app => app.GetString()!).Where(app => app.Length > 0 && !settings.IsSetUpIn(app))
            : [];

        return new RegistrationSettingsReading(settings with { ToTakeOut = settings.ToTakeOut.Union(toTakeOut) }, null);
    }

    private static RegistrationSettingsReading Unusable(string where, string why) =>
        new(null, $"'{where}' cannot be used as BrowserAI's settings: {why}. Nothing is set up or removed at a start until it can be read.");
}
