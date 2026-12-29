// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrowserAI.Sessions;

/// <summary>Where a call naming a tool is answered, if it is answered at all.</summary>
internal enum ToolVerdictKind
{
    /// <summary>Forwarded unchanged to the browser server of the session it names.</summary>
    Allow,

    /// <summary>Refused, and kept out of <c>tools/list</c> entirely.</summary>
    Deny,

    /// <summary>BrowserAI answers it itself.</summary>
    Answer,
}

/// <summary>One tool, and what this build does with a call naming it.</summary>
/// <param name="Name">The tool name, exactly as the file spells it.</param>
/// <param name="Kind">Where the call is answered.</param>
/// <param name="Why">Why the tool is denied. For people only: a denied tool is answered like a tool BrowserAI does not have.</param>
/// <param name="Since">When it was denied, as an ISO date.</param>
/// <param name="Note">For an allowed tool, a short note appended to its description after <see cref="SessionToolSurface.NoteMarker"/>, or <see langword="null"/>.</param>
/// <param name="Refusals">For an allowed tool, the calls BrowserAI refuses in a session whose settings make them unsafe, or <see langword="null"/>.</param>
/// <param name="Switch">For an allowed tool that runs only while the person has it switched on, what the row says of that, or <see langword="null"/>.</param>
internal sealed record ToolVerdict(
    string Name,
    ToolVerdictKind Kind,
    string? Why,
    string? Since,
    string? Note = null,
    IReadOnlyList<ArgumentRefusal>? Refusals = null,
    ToolSwitch? Switch = null)
{
    /// <summary>The refusal that answers one call of this tool, or <see langword="null"/> when the call may pass.</summary>
    /// <param name="arguments">The caller's arguments, as they arrived.</param>
    /// <param name="isOn">Whether a setting of the run is on in the session the call named.</param>
    /// <returns>The first refusal that applies.</returns>
    public ArgumentRefusal? RefusalFor(JsonObject? arguments, Func<string, bool> isOn) =>
        Refusals?.FirstOrDefault(refusal => refusal.Applies(arguments, isOn));
}

/// <summary>One argument of an allowed tool that BrowserAI refuses while a setting of the session is on. It is data, and the code that applies it names no tool.</summary>
/// <remarks>
/// <para>
/// The case is <c>isolatedContext</c> of <c>browser_tabs</c> with <c>captureNetwork</c> on. Playwright writes
/// the HTTP Archive of every context to the same path, and the default context's write comes last and erases
/// what an isolated context recorded. Playwright will not change this (microsoft/playwright#44199).
/// </para>
/// <para>
/// A value counts when it is a string that is not empty and not one of <see cref="Exempt"/>. A value of
/// another type is left for Playwright to refuse.
/// </para>
/// </remarks>
/// <param name="Argument">The argument, as the tool's own schema spells it.</param>
/// <param name="Exempt">Values of it that do not turn the refusal on: the JSON member <c>except</c>.</param>
/// <param name="Setting">The setting that must be on, one of <see cref="SessionRunSettings.Switches"/>: the JSON member <c>while</c>.</param>
/// <param name="Refusal">What a caller reads after BrowserAI's own first sentence: why, and what to do instead.</param>
/// <param name="Why">The record of the judgement. For people only: a caller reads <see cref="Refusal"/>.</param>
/// <param name="Since">The ISO date it was judged.</param>
/// <param name="Until">What ends it, or <see langword="null"/> for a refusal that stands for good.</param>
internal sealed record ArgumentRefusal(
    string Argument,
    IReadOnlyList<string> Exempt,
    string Setting,
    string Refusal,
    string Why,
    string Since,
    string? Until)
{
    /// <summary>Whether a call with these arguments, in a session with these settings on, is refused.</summary>
    public bool Applies(JsonObject? arguments, Func<string, bool> isOn)
    {
        ArgumentNullException.ThrowIfNull(isOn);

        return arguments?[Argument] is JsonValue value
            && value.TryGetValue<string>(out var named)
            && named.Length > 0
            && !Exempt.Contains(named, StringComparer.Ordinal)
            && isOn(Setting);
    }
}

/// <summary>Every tool BrowserAI knows of, and what it does with each, read from the <c>tool-verdicts.json</c> compiled into the binary.</summary>
/// <remarks>
/// <para>
/// A name without a row is refused, so a tool that a new Playwright adds is not forwarded before somebody has
/// judged it. Playwright itself looks a name up only after it has started a browser, and puts the caller's
/// text back into its answer. A test holds the file to the tool list in both directions.
/// </para>
/// <para>
/// A file that is missing or malformed fails loudly and names itself. An empty set would refuse every tool
/// and say nothing about the cause.
/// </para>
/// </remarks>
internal sealed class ToolVerdicts
{
    /// <summary>The file the build compiles in, at the repository root.</summary>
    public const string FileName = "tool-verdicts.json";

    /// <summary>The name the build gives the file it compiles into the binary.</summary>
    public const string ResourceName = "BrowserAI.tool-verdicts.json";

    private static readonly Lazy<ToolVerdicts> CompiledVerdicts = new(FromResource);

    /// <summary>The verdicts this binary was built with.</summary>
    /// <remarks>Read on first use and not in a static initializer, so that a failure carries the loader's own message and not a type initializer's.</remarks>
    /// <exception cref="InvalidOperationException">The build embedded no verdicts, or ones this code cannot read.</exception>
    public static ToolVerdicts Compiled => CompiledVerdicts.Value;

    /// <summary>The only schema this build can read. Another one is refused, or it would be read by the half this code recognises.</summary>
    public const int SchemaVersion = 1;

    private const string UpstreamMember = "upstream";
    private const string AuthoredMember = "authored";
    private const string VerdictMember = "verdict";
    private const string WhyMember = "why";
    private const string SinceMember = "since";
    private const string NoteMember = "note";
    private const string RefuseMember = "refuse";
    private const string SwitchMember = "switch";
    private const string InsteadMember = "instead";
    private const string ArgumentMember = "argument";
    private const string ExceptMember = "except";
    private const string WhileMember = "while";
    private const string RefusalMember = "refusal";
    private const string UntilMember = "until";
    private const string SchemaVersionMember = "schemaVersion";

    /// <summary>Every member an argument refusal has, in the order the file writes them.</summary>
    private static readonly string[] RefusalMembers = [ArgumentMember, ExceptMember, WhileMember, RefusalMember, WhyMember, SinceMember, UntilMember];

    /// <summary>Every member a row's switch has, in the order the file writes them.</summary>
    private static readonly string[] SwitchMembers = [InsteadMember, WhyMember, SinceMember];
    private const string JudgedAgainstMember = "judgedAgainst";

    private readonly FrozenDictionary<string, ToolVerdict> _rows;

    private ToolVerdicts(
        string origin,
        IReadOnlyList<ToolVerdict> upstream,
        IReadOnlyList<ToolVerdict> authored,
        IReadOnlyDictionary<string, string> judgedAgainst)
    {
        Origin = origin;
        Upstream = upstream;
        Authored = authored;
        JudgedAgainst = judgedAgainst;

        _rows = upstream.Concat(authored).ToFrozenDictionary(row => row.Name, StringComparer.Ordinal);
    }

    /// <summary>Where this was read from, so that every refusal can name it.</summary>
    public string Origin { get; }

    /// <summary>Playwright's tools, in the file's own order.</summary>
    public IReadOnlyList<ToolVerdict> Upstream { get; }

    /// <summary>BrowserAI's own tools, in the file's own order. A test holds them equal to <c>SessionToolSurface.Names</c>, which is what advertises them.</summary>
    public IReadOnlyList<ToolVerdict> Authored { get; }

    /// <summary>The package versions the judgements were made against. A test compares them with the committed payload lock; nothing does at run time.</summary>
    public IReadOnlyDictionary<string, string> JudgedAgainst { get; }

    private static ToolVerdicts FromResource()
    {
        // Copied out of the image's memory and not read through a stream; EmbeddedResource says why.
        var bytes = Hosting.EmbeddedResource.BytesOf(typeof(ToolVerdicts).Assembly, ResourceName)
            ?? throw new InvalidOperationException(
                $"This BrowserAI was built without its tool verdicts: the resource '{ResourceName}' is not in the binary, so it cannot tell which tools it may forward.");

        return Parse(bytes, ResourceName);
    }

    /// <summary>Reads the file from bytes. Every failure names <paramref name="origin"/>.</summary>
    /// <param name="json">The file's bytes.</param>
    /// <param name="origin">What to call it in a failure message.</param>
    /// <returns>The verdicts.</returns>
    /// <exception cref="InvalidOperationException">The bytes are not a verdicts file this build can read.</exception>
    public static ToolVerdicts Parse(ReadOnlySpan<byte> json, string origin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);

        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(json.ToArray());
        }
        catch (JsonException malformed)
        {
            throw new InvalidOperationException(
                $"'{origin}' is not readable JSON, so BrowserAI cannot tell which tools it is allowed to forward: {malformed.Message}",
                malformed);
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.ValueKind is not JsonValueKind.Object)
            {
                throw Unreadable(origin, $"its root is {root.ValueKind}, not an object");
            }

            if (!root.TryGetProperty(SchemaVersionMember, out var schema)
                || schema.ValueKind is not JsonValueKind.Number
                || !schema.TryGetInt32(out var version)
                || version != SchemaVersion)
            {
                throw Unreadable(
                    origin,
                    $"its '{SchemaVersionMember}' is not {SchemaVersion}, which is the only shape this build of BrowserAI can read");
            }

            var upstream = Rows(root, origin, UpstreamMember, authored: false);
            var authored = Rows(root, origin, AuthoredMember, authored: true);

            if (upstream.Count is 0)
            {
                throw Unreadable(origin, $"its '{UpstreamMember}' names no tool at all, and a verdicts file with no rows refuses every call");
            }

            var duplicates = upstream.Select(row => row.Name)
                .Intersect(authored.Select(row => row.Name), StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToList();

            if (duplicates.Count > 0)
            {
                throw Unreadable(
                    origin,
                    $"'{string.Join("', '", duplicates)}' appears in both '{UpstreamMember}' and '{AuthoredMember}', so one name carries two verdicts");
            }

            return new ToolVerdicts(origin, upstream, authored, Judgements(root, origin));
        }
    }

    /// <summary>The verdict for one tool, or <see langword="null"/> when nobody judged it.</summary>
    public ToolVerdict? Find(string? tool) =>
        tool is not null && _rows.TryGetValue(tool, out var verdict) ? verdict : null;

    /// <summary>Whether a tool of Playwright's is left out of the list BrowserAI advertises.</summary>
    /// <remarks>
    /// Only a denied tool is. One that nobody judged stays in the list and is refused when it is called;
    /// leaving those out as well would make a file that failed to load look like an empty tool list.
    /// </remarks>
    public bool IsWithheldFromTheSurface(string? tool) =>
        Find(tool) is { Kind: ToolVerdictKind.Deny };

    /// <summary>Decides one call to a tool that the browser server would otherwise get.</summary>
    /// <remarks>
    /// A denied tool and one nobody judged get different answers, because only the second is a gap in this build.
    /// BrowserAI's own tools do not come here, but an unknown name that begins with <c>browserai_</c> does.
    /// </remarks>
    public ToolDecision Decide(string? tool) =>
        Find(tool) switch
        {
            { Kind: ToolVerdictKind.Allow } => ToolDecision.Allowed,
            // Answered like a tool BrowserAI does not have, by the proxy, which holds the tool list for that answer.
            { Kind: ToolVerdictKind.Deny } => ToolDecision.Withheld,
            _ => ToolDecision.Refused(SessionErrors.ToolHasNoVerdict()),
        };

    private static Dictionary<string, string> Judgements(JsonElement root, string origin)
    {
        if (!root.TryGetProperty(JudgedAgainstMember, out var judged) || judged.ValueKind is not JsonValueKind.Object)
        {
            throw Unreadable(origin, $"it carries no '{JudgedAgainstMember}' object saying which upstream the judgements were made against");
        }

        var versions = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var package in judged.EnumerateObject())
        {
            if (package.Value.ValueKind is not JsonValueKind.String || package.Value.GetString() is not { Length: > 0 } resolved)
            {
                throw Unreadable(origin, $"'{JudgedAgainstMember}.{package.Name}' is not a version string");
            }

            versions[package.Name] = resolved;
        }

        return versions.Count is 0
            ? throw Unreadable(origin, $"'{JudgedAgainstMember}' names no package, so nothing says which upstream was judged")
            : versions;
    }

    private static List<ToolVerdict> Rows(JsonElement root, string origin, string member, bool authored)
    {
        if (!root.TryGetProperty(member, out var rows) || rows.ValueKind is not JsonValueKind.Object)
        {
            throw Unreadable(origin, $"it carries no '{member}' object");
        }

        var verdicts = new List<ToolVerdict>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var row in rows.EnumerateObject())
        {
            // JSON allows the same name twice, and TryGetProperty answers the last one: a file with both "allow" and
            // "deny" for one tool would pass silently.
            if (!seen.Add(row.Name))
            {
                throw Unreadable(
                    origin,
                    $"'{row.Name}' appears twice in '{member}', so one name carries two verdicts and a reader would take whichever was written second");
            }

            verdicts.Add(Row(origin, member, row, authored));
        }

        return verdicts;
    }

    private static ToolVerdict Row(string origin, string member, JsonProperty row, bool authored)
    {
        if (row.Value.ValueKind is not JsonValueKind.Object)
        {
            throw Unreadable(origin, $"'{member}.{row.Name}' is {row.Value.ValueKind}, not an object");
        }

        if (!row.Value.TryGetProperty(VerdictMember, out var word) || word.ValueKind is not JsonValueKind.String)
        {
            throw Unreadable(origin, $"'{member}.{row.Name}' carries no '{VerdictMember}'");
        }

        var kind = word.GetString() switch
        {
            "allow" => ToolVerdictKind.Allow,
            "deny" => ToolVerdictKind.Deny,
            "answer" => ToolVerdictKind.Answer,
            var other => throw Unreadable(
                origin,
                $"'{member}.{row.Name}' carries the verdict '{other}', and the only verdicts are 'allow', 'deny' and 'answer'"),
        };

        // A row in the wrong half says something nobody meant. "answer" on a Playwright tool claims that BrowserAI
        // implements it, and "allow" on one of BrowserAI's own claims that this file decides whether it runs.
        if (authored && kind is not ToolVerdictKind.Answer)
        {
            throw Unreadable(
                origin,
                $"'{member}.{row.Name}' is one of BrowserAI's own tools and carries the verdict '{word.GetString()}'. Authored tools are always 'answer': the door does not judge them, because being in SessionToolSurface.Names IS the judgement");
        }

        if (authored && !SessionToolSurface.IsAuthored(row.Name))
        {
            // An exact match and not a prefix, or a row about a tool that does not exist would load.
            throw Unreadable(
                origin,
                $"'{member}.{row.Name}' is in '{AuthoredMember}' and is not one of BrowserAI's own tools -- those are exactly: {string.Join(", ", SessionToolSurface.Names)}");
        }

        if (!authored && kind is ToolVerdictKind.Answer)
        {
            throw Unreadable(
                origin,
                $"'{member}.{row.Name}' carries 'answer', which says BrowserAI implements it. Upstream's tools are 'allow' or 'deny'");
        }

        var why = Optional(row.Value, WhyMember);
        var since = Optional(row.Value, SinceMember);
        var note = Note(origin, member, row, kind);
        var refusals = Refusals(origin, member, row, kind);
        var behind = Switch(origin, member, row, kind);

        if (kind is not ToolVerdictKind.Deny)
        {
            return new ToolVerdict(row.Name, kind, why, since, note, refusals, behind);
        }

        if (why is not { Length: > 0 })
        {
            throw Unreadable(
                origin,
                $"'{member}.{row.Name}' is denied and carries no '{WhyMember}'. The '{WhyMember}' is the only record of the judgement: no caller reads it, and without it nobody can judge the tool again");
        }

        return since is { Length: > 0 }
            ? new ToolVerdict(row.Name, kind, why, since)
            : throw Unreadable(origin, $"'{member}.{row.Name}' is denied and carries no '{SinceMember}' saying when that was judged");
    }

    /// <summary>A row's note, or <see langword="null"/>. Only an allowed tool can have one, because no other tool has a description of Playwright's that a model reads.</summary>
    private static string? Note(string origin, string member, JsonProperty row, ToolVerdictKind kind)
    {
        if (!row.Value.TryGetProperty(NoteMember, out var note))
        {
            return null;
        }

        if (note.ValueKind is not JsonValueKind.String || note.GetString() is not { Length: > 0 } text)
        {
            throw Unreadable(origin, $"'{member}.{row.Name}.{NoteMember}' is not a non-empty string, and a note is text BrowserAI appends to the tool's description");
        }

        return kind is ToolVerdictKind.Allow
            ? text
            : throw Unreadable(origin, $"'{member}.{row.Name}' carries a '{NoteMember}' and its verdict is not 'allow'. A note is appended to the description of a tool BrowserAI forwards, and only an allowed tool has one a model is shown");
    }

    /// <summary>A row's argument refusals, or <see langword="null"/>. Only on an allowed tool.</summary>
    /// <remarks>A member this build does not know is refused by name, so that a misspelt <c>while</c> cannot load as a refusal that is never on.</remarks>
    private static List<ArgumentRefusal>? Refusals(string origin, string member, JsonProperty row, ToolVerdictKind kind)
    {
        if (!row.Value.TryGetProperty(RefuseMember, out var refuse))
        {
            return null;
        }

        var at = $"'{member}.{row.Name}.{RefuseMember}'";

        if (kind is not ToolVerdictKind.Allow)
        {
            throw Unreadable(origin, $"'{member}.{row.Name}' carries a '{RefuseMember}' and its verdict is not 'allow'. An argument refusal narrows the calls of a tool BrowserAI forwards, and a tool it does not forward has no call to narrow");
        }

        if (refuse.ValueKind is not JsonValueKind.Array || refuse.GetArrayLength() is 0)
        {
            throw Unreadable(origin, $"{at} is not a non-empty array of argument refusals");
        }

        var refusals = new List<ArgumentRefusal>();

        foreach (var rule in refuse.EnumerateArray())
        {
            var where = $"{at}[{refusals.Count}]";

            if (rule.ValueKind is not JsonValueKind.Object)
            {
                throw Unreadable(origin, $"{where} is {rule.ValueKind}, not an object");
            }

            OnlyKnownMembers(origin, where, rule, "an argument refusal", RefusalMembers);

            var setting = Required(origin, where, rule, WhileMember);

            if (!SessionRunSettings.Switches.Contains(setting, StringComparer.Ordinal))
            {
                throw Unreadable(origin, $"{where}.{WhileMember} is '{setting}', and a refusal is turned on by one of the per-run settings that are on or off: {string.Join(", ", SessionRunSettings.Switches)}");
            }

            refusals.Add(new ArgumentRefusal(
                Required(origin, where, rule, ArgumentMember),
                Values(origin, where, rule),
                setting,
                Required(origin, where, rule, RefusalMember),
                Required(origin, where, rule, WhyMember),
                Required(origin, where, rule, SinceMember),
                Ending(origin, where, rule)));
        }

        return refusals;
    }

    /// <summary>What a row says of the person's switch, or <see langword="null"/>. Only on an allowed tool.</summary>
    /// <remarks>A row whose switch cannot be read is an error and never a tool without one: it would run without the person.</remarks>
    private static ToolSwitch? Switch(string origin, string member, JsonProperty row, ToolVerdictKind kind)
    {
        if (!row.Value.TryGetProperty(SwitchMember, out var written))
        {
            return null;
        }

        var where = $"'{member}.{row.Name}.{SwitchMember}'";

        if (kind is not ToolVerdictKind.Allow)
        {
            throw Unreadable(origin, $"{where} is there and the verdict is not 'allow'. A tool that BrowserAI does not forward has nothing to switch on");
        }

        if (written.ValueKind is not JsonValueKind.Object)
        {
            throw Unreadable(origin, $"{where} is {written.ValueKind}, not an object");
        }

        OnlyKnownMembers(origin, where, written, "a switch", SwitchMembers);

        return new ToolSwitch(
            Required(origin, where, written, InsteadMember),
            Required(origin, where, written, WhyMember),
            Required(origin, where, written, SinceMember));
    }

    private static void OnlyKnownMembers(string origin, string where, JsonElement written, string what, string[] members)
    {
        foreach (var field in written.EnumerateObject())
        {
            if (!members.Contains(field.Name, StringComparer.Ordinal))
            {
                throw Unreadable(origin, $"{where} carries '{field.Name}', and {what} has exactly these members: {string.Join(", ", members)}");
            }
        }
    }

    /// <summary>What ends a refusal, or <see langword="null"/> when it carries no <c>until</c> and stands for good. An empty one is an error.</summary>
    private static string? Ending(string origin, string where, JsonElement rule) =>
        !rule.TryGetProperty(UntilMember, out var value)
            ? null
            : value.ValueKind is JsonValueKind.String && value.GetString() is { Length: > 0 } text
                ? text
                : throw Unreadable(origin, $"{where}.{UntilMember} is there and is not a non-empty string. A refusal that stands for good carries no '{UntilMember}' at all");

    private static string Required(string origin, string where, JsonElement rule, string member) =>
        rule.TryGetProperty(member, out var value) && value.ValueKind is JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : throw Unreadable(origin, $"{where} carries no '{member}' as a non-empty string");

    private static List<string> Values(string origin, string where, JsonElement rule)
    {
        if (!rule.TryGetProperty(ExceptMember, out var except))
        {
            return [];
        }

        if (except.ValueKind is not JsonValueKind.Array)
        {
            throw Unreadable(origin, $"{where}.{ExceptMember} is not an array of the values that do not turn the refusal on");
        }

        var values = new List<string>();

        foreach (var value in except.EnumerateArray())
        {
            values.Add(value.ValueKind is JsonValueKind.String && value.GetString() is { } text
                ? text
                : throw Unreadable(origin, $"{where}.{ExceptMember} holds {value.ValueKind}, and every value in it is a string"));
        }

        return values;
    }

    private static string? Optional(JsonElement row, string member) =>
        row.TryGetProperty(member, out var value) && value.ValueKind is JsonValueKind.String
            ? value.GetString()
            : null;

    private static InvalidOperationException Unreadable(string origin, string what) =>
        new($"'{origin}' is not a tool-verdicts file this build can read: {what}. "
            + "Nothing was loaded, and BrowserAI will not serve with an empty verdict set -- deny-by-default would refuse every call and name nothing.");
}

/// <summary>Whether one call may proceed, and why not if it may not. A refusal carries its text and not a code, because a model reads it.</summary>
internal readonly record struct ToolDecision
{
    private ToolDecision(bool allowed, string? refusal)
    {
        IsAllowed = allowed;
        Refusal = refusal;
    }

    /// <summary>The call may proceed.</summary>
    public static ToolDecision Allowed { get; } = new(allowed: true, refusal: null);

    /// <summary>The tool is denied: the call may not proceed, and whoever holds the tool list answers it as a tool BrowserAI does not have.</summary>
    public static ToolDecision Withheld { get; } = new(allowed: false, refusal: null);

    /// <summary>Why the call was refused, or <see langword="null"/> when it was not or when it is <see cref="Withheld"/>.</summary>
    public string? Refusal { get; }

    /// <summary>Whether the call may proceed.</summary>
    public bool IsAllowed { get; }

    /// <summary>Builds a refusal with the text the caller reads.</summary>
    public static ToolDecision Refused(string refusal) => new(allowed: false, refusal);
}
