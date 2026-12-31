// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Text.Json;
using BrowserAI.Protocol;

namespace BrowserAI.Registration;

/// <summary>
/// Reads RegisterAI's documents, and refuses one written to a schema this build does not know. It
/// never throws: a document that cannot be read gives a sentence that says why.
/// </summary>
/// <remarks>
/// The contract is schema 1 with the keys of RegisterAI 1.0.0. RegisterAI gives any renamed or
/// removed key a new schema number, but may add keys, words and apps within one, so what is not
/// known here is ignored. RegisterAI 0.4.0 wrote schema 1 as well, with other keys. A result that
/// lacks a key is therefore refused by that key's name, and never read as an app with nothing
/// registered.
/// </remarks>
internal static class ToolDocuments
{
    /// <summary>The schema number this reader reads.</summary>
    public const int Schema = 1;

    /// <summary>The first RegisterAI whose documents this reader reads.</summary>
    public const string FirstVersion = "1.0.0";

    /// <summary>The keys that say which app a result is about, in every result.</summary>
    public static IReadOnlyList<string> PlaceKeys { get; } = ["harness", "harnessName", "harnessPath", "config"];

    /// <summary>The keys of an entry that this reader needs.</summary>
    public static IReadOnlyList<string> EntryKeys { get; } = ["state", "command", "resolvesTo", "enabled", "toolApproval"];

    /// <summary>
    /// The keys of a status result that this reader needs. It holds the entry's keys at its own level.
    /// </summary>
    public static IReadOnlyList<string> StatusResultKeys { get; } = [.. PlaceKeys, .. EntryKeys, "advice", "error"];

    /// <summary>The keys of a register or unregister result that this reader needs.</summary>
    public static IReadOnlyList<string> ChangeResultKeys { get; } = [.. PlaceKeys, "before", "action", "after", "said", "advice", "manual", "error"];

    /// <summary>The keys of an advice.</summary>
    public static IReadOnlyList<string> AdviceKeys { get; } = ["code", "text"];

    /// <summary>The key in <c>describe</c>'s document that lists the apps RegisterAI knows.</summary>
    public const string KnownKey = "harnesses";

    /// <summary>The key of an app's id in that list, which is what <c>--except-harness</c> takes.</summary>
    public const string KnownIdKey = "id";

    /// <summary>
    /// Reads the ids of the apps RegisterAI knows out of what <c>describe</c> printed. <c>register
    /// --except-harness</c> refuses an id that is not among them.
    /// </summary>
    /// <param name="run">The run.</param>
    /// <param name="ids">The ids, in RegisterAI's order, when at least one was read.</param>
    /// <param name="problem">Why none was read, as the middle of a sentence.</param>
    /// <returns>Whether at least one was read.</returns>
    public static bool TryReadKnown(ToolRun run, out IReadOnlyList<string> ids, out string problem)
    {
        ArgumentNullException.ThrowIfNull(run);

        ids = Read<IReadOnlyList<string>>(
            run,
            static root =>
            {
                if (!root.TryGetProperty(KnownKey, out var known))
                {
                    return (null, Older(root, KnownKey));
                }

                string[] named = [.. known.EnumerateArray().Select(static app => app.GetProperty(KnownIdKey).GetString()!)];

                return named.Length > 0 ? (named, string.Empty) : (null, "its answer named no app");
            },
            out problem) ?? [];

        return ids.Count > 0;
    }

    /// <summary>Reads one run's output.</summary>
    /// <param name="run">The run.</param>
    /// <param name="document">The document, when there is one this build can read.</param>
    /// <param name="problem">Why there is none, as the middle of a sentence.</param>
    /// <returns>Whether a document was read.</returns>
    public static bool TryRead(ToolRun run, out ToolDocument? document, out string problem)
    {
        ArgumentNullException.ThrowIfNull(run);

        document = Read<ToolDocument>(
            run,
            static root =>
            {
                var exitCode = root.GetProperty("exitCode").GetInt32();

                if (exitCode is 2)
                {
                    return (null, $"it did not understand the command line BrowserAI gave it: {WireJson.TextMember(root, "error") ?? "<no reason given>"}");
                }

                var results = root.GetProperty("results").EnumerateArray().ToList();

                return results.Select(Missing).FirstOrDefault(static key => key is not null) is { } missing
                    ? (null, Older(root, missing))
                    : (new ToolDocument(exitCode, WireJson.TextMember(root, "error"), [.. results.Select(Result)], WireJson.TextMember(root, "version")), string.Empty);
            },
            out problem);

        return document is not null;
    }

    /// <summary>
    /// What a run's document holds, or <see langword="null"/> and why not. What <paramref name="read"/> throws
    /// over a key or a value is an answer that could not be read, and that is said with what was printed.
    /// </summary>
    private static T? Read<T>(ToolRun run, Func<JsonElement, (T? Value, string Problem)> read, out string problem)
        where T : class
    {
        if (NotRun(run) is { } start)
        {
            problem = start;
            return null;
        }

        try
        {
            using var parsed = JsonDocument.Parse(run.Output);

            if (NotRead(run, parsed.RootElement) is { } refusal)
            {
                problem = refusal;
                return null;
            }

            (var value, problem) = read(parsed.RootElement);
            return value;
        }
        catch (Exception failure) when (failure is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            problem = Unreadable(run, failure);
            return null;
        }
    }

    /// <summary>Why a run printed nothing to read, or <see langword="null"/> when it ran to an exit.</summary>
    private static string? NotRun(ToolRun run) =>
        run.Failure is { } start ? $"it could not be started: {start}"
        : run.TimedOut ? "it did not finish in time and was stopped"
        : null;

    /// <summary>
    /// Why what a run printed is no document of the schema this build reads, or <see langword="null"/>
    /// when it is one.
    /// </summary>
    private static string? NotRead(ToolRun run, JsonElement root)
    {
        if (root.ValueKind is not JsonValueKind.Object || WireJson.TextMember(root, "tool") is not "registerai")
        {
            return $"it exited {Describe(run.ExitCode)} and printed something that is not a RegisterAI document: {Clip(run)}";
        }

        return !root.TryGetProperty("schema", out var schema) || schema.ValueKind is not JsonValueKind.Number || schema.GetInt32() is not Schema
            ? $"it writes schema {(root.TryGetProperty("schema", out var written) ? written.ToString() : "<none>")}, and this BrowserAI reads schema {Schema}"
            : null;
    }

    /// <summary>What is said of a RegisterAI whose answer lacks a key this build needs.</summary>
    private static string Older(JsonElement root, string missing) =>
        $"it is RegisterAI {WireJson.TextMember(root, "version") ?? "<of no version>"}, whose answer carries no '{missing}', and this BrowserAI needs RegisterAI {FirstVersion} or later";

    /// <summary>What is said of a run whose output could not be read.</summary>
    private static string Unreadable(ToolRun run, Exception failure) =>
        $"it exited {Describe(run.ExitCode)} and printed no document BrowserAI could read ({failure.Message}): {Clip(run)}";

    /// <summary>The first key this reader needs that a result does not have, or <see langword="null"/>.</summary>
    private static string? Missing(JsonElement result)
    {
        // The app's own keys come first, because an older RegisterAI gives those another name.
        if (WireJson.TextMember(result, "harness") is not { Length: > 0 })
        {
            return "harness";
        }

        if (WireJson.TextMember(result, "harnessName") is not { Length: > 0 })
        {
            return "harnessName";
        }

        if (!result.TryGetProperty("before", out var before))
        {
            return Lacks(result, StatusResultKeys);
        }

        return Lacks(result, ChangeResultKeys) ?? Lacks(before, EntryKeys) ?? Lacks(result.GetProperty("after"), EntryKeys);
    }

    private static string? Lacks(JsonElement element, IReadOnlyList<string> keys) =>
        keys.FirstOrDefault(key => !element.TryGetProperty(key, out _));

    private static ToolResult Result(JsonElement result)
    {
        // A status result holds the entry at its own level. A register or unregister result holds it twice,
        // before and after.
        var before = result.TryGetProperty("before", out var was) ? Entry(was) : Entry(result);
        var after = result.TryGetProperty("after", out var now) ? Entry(now) : before;
        var action = WireJson.TextMember(result, "action");
        var exits = ExitCodesIn(result);

        return new ToolResult(
            new AiApp(WireJson.TextMember(result, "harness")!, WireJson.TextMember(result, "harnessName")!),
            WireJson.TextMember(result, "harnessPath"),
            WireJson.TextMember(result, "config"),
            before,
            action,
            after,
            WireJson.TextMember(result, "said"),
            [.. result.GetProperty("advice").EnumerateArray().Select(item => new ToolAdvice(WireJson.TextMember(item, "code") ?? string.Empty, WireJson.TextMember(item, "text") ?? string.Empty))],
            WireJson.TextMember(result, "manual"),
            WireJson.TextMember(result, "error"),
            MayPass: exits.Contains(null) || (action is "failed" && exits.TrueForAll(static code => code is 0)));
    }

    /// <summary>
    /// How each command of the app that RegisterAI ran ended, or <see langword="null"/> for one that was cut off by its
    /// limit or never started. A status and an older RegisterAI may give no such list, which is none here.
    /// </summary>
    private static List<int?> ExitCodesIn(JsonElement result) =>
        result.TryGetProperty("ran", out var ran) && ran.ValueKind is JsonValueKind.Array
            ? [.. ran.EnumerateArray().Select(static command => command.GetProperty("exitCode") is { ValueKind: JsonValueKind.Number } code ? code.GetInt32() : (int?)null)]
            : [];

    private static ToolEntry Entry(JsonElement entry) =>
        new(
            WireJson.TextMember(entry, "state") ?? "unknown",
            WireJson.TextMember(entry, "command"),
            WireJson.TextMember(entry, "resolvesTo"),
            WireJson.TextMember(entry, "toolApproval"),
            entry.TryGetProperty("enabled", out var enabled) && enabled.ValueKind is JsonValueKind.True or JsonValueKind.False ? enabled.GetBoolean() : null);

    private static string Describe(int? exitCode) =>
        exitCode is { } code ? code.ToString(CultureInfo.InvariantCulture) : "<none>";

    /// <summary>What a run printed, both streams, cut to a length a sentence can carry.</summary>
    private static string Clip(ToolRun run)
    {
        var said = string.Join(" | ", new[] { run.Output.Trim(), run.Error.Trim() }.Where(text => text.Length > 0));

        return said.Length is 0 ? "<nothing>" : said.Length <= 300 ? said : said[..300] + " (cut)";
    }
}
