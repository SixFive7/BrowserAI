// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Immutable;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using BrowserAI.Runtime;

namespace BrowserAI.Registration;

/// <summary>Whether the AI programs BrowserAI is set up in may use every BrowserAI tool without asking.</summary>
/// <remarks>
/// <b>Three states, 231 b and 232 b of 2026-12-21.</b> A person who never touched the switch
/// gets what <see cref="On"/> gives, and RegisterAI is handed no option at all, so that a line
/// a person wrote into a client's settings stays.
/// </remarks>
internal enum ToolsWithoutAsking
{
    /// <summary>The switch was never used: it behaves as on, and RegisterAI is handed no option.</summary>
    NeverUsed,

    /// <summary>Switched on: every register asks RegisterAI to approve, over a stricter line too.</summary>
    On,

    /// <summary>Switched off: every register asks RegisterAI to take an approval away, and nothing else.</summary>
    Off,
}

/// <summary>
/// BrowserAI's two settings about the AI programs: which ones it is set up in, and whether
/// they may use every BrowserAI tool without asking.
/// </summary>
/// <remarks>
/// <para>
/// <b>229, 231 b and 232 b.</b> The maintainer's words of 2026-12-15, verbatim: <i>"229 I want
/// registration (if enabled in the browserai settings and by default it is) to make sure the
/// registration is re-done if need be on every install, update and launch so that it follows
/// the settings as set in browserai."</i> A client is set up unless a person switched it off,
/// and the approval behaves as on until a person switches it.
/// </para>
/// <para>
/// <b>Keyed by RegisterAI's id for an app</b> (<see cref="AiApp.Key"/>), so an app this build has
/// never heard of is set up like any other, an id no RegisterAI knows is kept as it is, and nothing
/// here names one app's own option.
/// </para>
/// </remarks>
internal sealed record RegistrationSettings
{
    /// <summary>What a person who never changed anything has.</summary>
    public static RegistrationSettings Defaults { get; } = new();

    /// <summary>The apps a person switched, by RegisterAI's id; an app not named is set up.</summary>
    public ImmutableDictionary<string, bool> SetUpIn { get; init; } = ImmutableDictionary<string, bool>.Empty.WithComparers(StringComparer.Ordinal);

    /// <summary>
    /// The apps a person switched off that BrowserAI still has to be taken out of, by id: from the
    /// moment of the switch until RegisterAI has answered that nothing of ours is left there.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-27, the one thing a start remembers.</b> What an app's own settings read says
    /// whether an entry of ours is there, and not whether an approval is: Claude Code's is a rule in
    /// another file, which can outlive the entry, and which RegisterAI takes out in an
    /// <c>unregister</c> that finds no entry as well. So each switch that goes off gets one, whatever
    /// is read, and a removal that RegisterAI answered with exit code 1 or 6 is made again at the
    /// next start: the entry can be gone after either, and its approval still there. <b>Never at
    /// every start</b>: RegisterAI also takes out the same rule where a person wrote it themselves.
    /// </para>
    /// <para>
    /// <b>Kept with the switch it belongs to, and not in the record of a pass</b>, the build's choice,
    /// for the maintainer's review: it is written in the same write as the switch, so a pass that a
    /// stop, a time limit, a crash or a RegisterAI without an answer kept from running leaves it
    /// standing, and <see cref="RegistrationRecord"/> stays a file nothing reads back.
    /// </para>
    /// </remarks>
    public ImmutableSortedSet<string> ToTakeOut { get; init; } = ImmutableSortedSet<string>.Empty.WithComparer(StringComparer.Ordinal);

    /// <summary>The approval switch.</summary>
    public ToolsWithoutAsking ToolsWithoutAsking { get; init; } = ToolsWithoutAsking.NeverUsed;

    /// <summary>
    /// The word BrowserAI hands RegisterAI as <c>--tool-approval</c> on every register, or
    /// <see langword="null"/> when the option is left out.
    /// </summary>
    /// <remarks>
    /// <b>The same word for every app</b>: RegisterAI takes it where an app has nothing to set,
    /// and says so in an advice, so BrowserAI never decides which apps are covered.
    /// </remarks>
    public string? ApprovalWord => ToolsWithoutAsking switch
    {
        ToolsWithoutAsking.On => ApprovalWords.Approve,
        ToolsWithoutAsking.Off => ApprovalWords.Unset,
        _ => null,
    };

    /// <summary>The apps a person switched off, by id: the only apps a run of RegisterAI names by itself (<see cref="RegistrationRuns"/>).</summary>
    public IReadOnlyList<string> SwitchedOff => [.. SetUpIn.Where(static pair => !pair.Value).Select(static pair => pair.Key).Order(StringComparer.Ordinal)];

    /// <summary>Whether BrowserAI is to be set up in an app.</summary>
    /// <param name="key">The app's <see cref="AiApp.Key"/>.</param>
    /// <returns>Whether it is: always, unless a person switched it off.</returns>
    public bool IsSetUpIn(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        return !SetUpIn.TryGetValue(key, out var on) || on;
    }

    /// <summary>These settings with one app switched. One that goes off is to be taken out of (<see cref="ToTakeOut"/>), and one that was off already is not again.</summary>
    /// <param name="key">The app's <see cref="AiApp.Key"/>.</param>
    /// <param name="on">Whether BrowserAI is to be set up in it.</param>
    /// <returns>The new settings.</returns>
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

    /// <summary>
    /// Whether what an app's entry reads about its approval is what these settings ask for.
    /// </summary>
    /// <param name="reads">
    /// RegisterAI's <c>toolApproval</c> for an entry of this install's: <c>approve</c>,
    /// <c>none</c> when the app's settings say nothing, another word as the app has it, or
    /// <see langword="null"/> where RegisterAI could not read them.
    /// </param>
    /// <returns>
    /// Whether it is: <c>approve</c> alone, and with the switch off every word but that one. What
    /// could not be read is never as asked.
    /// </returns>
    /// <remarks>
    /// <b>Read by the page alone</b>, to stop repeating what RegisterAI said about an approval once
    /// a later reading agrees with the switch. <i>Corrected 2026-12-26 (previously
    /// <c>ApprovalDiffers</c>, by which a start decided whether to run RegisterAI at all)</i>: every
    /// start runs it, and RegisterAI decides what there is to write.
    /// </remarks>
    public bool ApprovalIsAsAsked(string? reads) =>
        ToolsWithoutAsking is ToolsWithoutAsking.Off
            ? reads is not (null or ApprovalWords.Approve)
            : reads is ApprovalWords.Approve;

    /// <summary>Whether two settings say the same, app by app.</summary>
    /// <param name="other">The other settings.</param>
    /// <returns>Whether they do.</returns>
    public bool Equals(RegistrationSettings? other) =>
        other is not null
        && ToolsWithoutAsking == other.ToolsWithoutAsking
        && ToTakeOut.SetEquals(other.ToTakeOut)
        && SetUpIn.Count == other.SetUpIn.Count
        && SetUpIn.All(pair => other.SetUpIn.TryGetValue(pair.Key, out var on) && on == pair.Value);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(ToolsWithoutAsking, SetUpIn.Count);
}

/// <summary>The words RegisterAI's <c>--tool-approval</c> takes and its <c>toolApproval</c> reads.</summary>
/// <remarks>
/// <b>RegisterAI's own words, from its contract at 1.0.0</b>:
/// <c>approve</c> and <c>unset</c> for the option, and <c>approve</c>, <c>none</c>, <c>ask</c>,
/// <c>deny</c> or another word of the client's for what an entry reads. None of them is one
/// client's own option. <i>Corrected 2026-12-25 (previously "from its contract at 0.4.0", without
/// <c>ask</c> and <c>deny</c>).</i>
/// </remarks>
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
    /// A rule in the client's own settings refuses the server's tools: RegisterAI's reading of a
    /// rule that is the person's, which a register leaves as it is and which wins over an
    /// approval. Added 2026-12-21, from RegisterAI's candidate of 0.5.0, which reads it for
    /// Claude Code.
    /// </summary>
    public const string Deny = "deny";

    /// <summary>
    /// A rule in the client's own settings makes it ask before each of the server's tools, and wins
    /// over an approval. RegisterAI takes one that names the server alone out under
    /// <see cref="Approve"/>, and leaves one that covers other servers as well. Added 2026-12-25,
    /// from RegisterAI 1.0.0, which reads it for Claude Code.
    /// </summary>
    public const string Ask = "ask";
}

/// <summary>What reading the settings found.</summary>
/// <param name="Settings">The settings, or <see langword="null"/> when the file could not be used.</param>
/// <param name="Unreadable">Why a file that exists could not be used, or <see langword="null"/>.</param>
internal readonly record struct RegistrationSettingsReading(RegistrationSettings? Settings, string? Unreadable);

/// <summary>Where BrowserAI keeps its settings: one file under the data root.</summary>
/// <remarks>
/// <para>
/// <b>Under the data root, per user, where an update does not touch it</b>, for the reason the
/// log and the registration record are there (<see cref="Hosting.IAppPaths"/>): an update
/// replaces <c>current\</c>, and a repair install empties the install root. The background, the
/// page it serves and the installer's hooks read the same file.
/// </para>
/// <para>
/// <b>A file that cannot be used is never read as the defaults.</b> The defaults set
/// BrowserAI up everywhere and approve its tools, so reading a file that says otherwise as the
/// defaults would undo a person's choice at the next start. Such a file is an answer of its
/// own, and a start that meets it changes nothing (<see cref="SettingsRegistration"/>).
/// </para>
/// <para>
/// <b>Written beside itself and moved into place</b>, through
/// <see cref="FileSystemThread.ReplaceFileAsync"/>, which waits out a reader holding the file
/// (the maintainer's 157 a), so a reader never meets half a file.
/// </para>
/// <para>
/// <b>Its text goes through to the disk before the move</b>, since 2026-12-28 (previously it
/// was written through Windows' cache alone). The move is recorded by the file system on its
/// own, so a power cut soon after a switch could leave the name on a file whose text never
/// reached the disk, and BrowserAI then follows no settings until a person acts. That end
/// state was read from how the two writes are ordered and never produced.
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
    /// <param name="dataRoot">The data root.</param>
    /// <returns>The file.</returns>
    public static RegistrationSettingsFile In(string dataRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        return new RegistrationSettingsFile(Path.Combine(dataRoot, FileName));
    }

    /// <summary>Reads the settings.</summary>
    /// <returns>The settings, the defaults when there is no file, or why a file could not be used.</returns>
    public async Task<RegistrationSettingsReading> ReadAsync()
    {
        string text;

        try
        {
            text = await File.ReadAllTextAsync(path).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return new RegistrationSettingsReading(RegistrationSettings.Defaults, null);
        }
        catch (DirectoryNotFoundException)
        {
            return new RegistrationSettingsReading(RegistrationSettings.Defaults, null);
        }
        catch (IOException failure)
        {
            return new RegistrationSettingsReading(null, $"'{path}' could not be read: {failure.Message}");
        }
        catch (UnauthorizedAccessException failure)
        {
            return new RegistrationSettingsReading(null, $"'{path}' could not be read: {failure.Message}");
        }

        return Parse(text, path);
    }

    /// <summary>Writes the settings.</summary>
    /// <param name="settings">What to write.</param>
    /// <returns>The write.</returns>
    /// <exception cref="IOException">The file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be written.</exception>
    public async Task WriteAsync(RegistrationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var temporary = path + ".partial";

        if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
        {
            _ = await FileSystemThread.CreateDirectoryAsync(directory).ConfigureAwait(false);
        }

        // Through to the disk before the move, so that no power cut leaves the name on a file
        // without its text. A write cut short leaves the partial, and the next one starts over it.
        var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 0, FileOptions.WriteThrough | FileOptions.Asynchronous);

        await using (stream.ConfigureAwait(false))
        {
            await stream.WriteAsync(ToUtf8(settings)).ConfigureAwait(false);
        }

        await FileSystemThread.ReplaceFileAsync(temporary, path).ConfigureAwait(false);
    }

    /// <summary>
    /// Moves a file that cannot be read out of the way, so that the defaults hold again; one that
    /// can be read stays where it is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Added 2026-12-28 for the page's reset</b>, the maintainer's words verbatim: <i>"260.5
    /// would it not be better to offer the user to reset to defaults?"</i> The file is renamed,
    /// never written over and never deleted, so whatever a person can still read in it is theirs.
    /// </para>
    /// <para>
    /// <b>Read again before each try</b>: the page can be older than the file, and a file that was
    /// unreadable because a program held it open is a person's settings once it is let go. A holder
    /// is waited out for <paramref name="patience"/>, and then it is an answer of its own.
    /// </para>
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

    /// <summary>The settings as the file holds them.</summary>
    /// <param name="settings">The settings.</param>
    /// <returns>UTF-8, LF, no BOM, with a trailing newline.</returns>
    /// <remarks>
    /// <b>The approval is written only once a person used it</b>, so a file holds
    /// <c>toolsWithoutAsking</c> only after a person switched it, and never used stays
    /// a state of its own across a write of the clients' switches. <c>toTakeOut</c>, since
    /// 2026-12-27, is there only while an app is in it.
    /// </remarks>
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
    /// <param name="state">The state.</param>
    /// <returns>The word.</returns>
    public static string WordOf(ToolsWithoutAsking state) => state switch
    {
        ToolsWithoutAsking.On => "on",
        ToolsWithoutAsking.Off => "off",
        _ => "never-used",
    };

    /// <summary>Reads the settings out of the file's text.</summary>
    /// <param name="text">The text.</param>
    /// <param name="where">The file, for the sentence when it cannot be used.</param>
    /// <returns>The settings, or why the text is not settings this build can use.</returns>
    public static RegistrationSettingsReading Parse(string text, string where)
    {
        ArgumentNullException.ThrowIfNull(text);

        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException failure)
        {
            return Unusable(where, $"it is not JSON ({failure.Message})");
        }

        using (document)
        {
            var root = document.RootElement;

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

            // Not a choice of the person's, so what cannot be read of it is nothing remembered, and no reason to follow nothing.
            var settings = new RegistrationSettings { SetUpIn = setUpIn, ToolsWithoutAsking = approval };
            var toTakeOut = root.TryGetProperty("toTakeOut", out var apps) && apps.ValueKind is JsonValueKind.Array
                ? apps.EnumerateArray().Where(static app => app.ValueKind is JsonValueKind.String).Select(static app => app.GetString()!).Where(app => app.Length > 0 && !settings.IsSetUpIn(app))
                : [];

            return new RegistrationSettingsReading(settings with { ToTakeOut = settings.ToTakeOut.Union(toTakeOut) }, null);
        }
    }

    private static RegistrationSettingsReading Unusable(string where, string why) =>
        new(null, $"'{where}' cannot be used as BrowserAI's settings: {why}. Nothing is set up or removed at a start until it can be read.");
}
