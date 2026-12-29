// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BrowserAI.Sessions;

/// <summary>The arguments every tool takes, so that a call with an argument its tool does not have is refused.</summary>
/// <remarks>
/// <para>
/// It is read from the same rewritten <c>tools/list</c> the caller got, and never from a table in code: a
/// table would go on accepting what Playwright removed.
/// </para>
/// <para>
/// Only names are checked, and never whether a required argument is there. Playwright's schemas mark an
/// argument that has a default as required, such as <c>scale</c> of <c>browser_take_screenshot</c>, and
/// accept a call without it.
/// </para>
/// </remarks>
internal sealed class ToolSignatures
{
    private const string ToolsMember = "tools";
    private const string NameMember = "name";
    private const string SchemaMember = "inputSchema";
    private const string PropertiesMember = "properties";
    private const string RequiredMember = "required";

    private readonly FrozenDictionary<string, ToolSignature> _tools;

    private ToolSignatures(FrozenDictionary<string, ToolSignature> tools, IReadOnlyList<ToolSignature> inOrder)
    {
        _tools = tools;
        InOrder = inOrder;
    }

    /// <summary>Every tool, in the order of the list: BrowserAI's first, then Playwright's in its own order.</summary>
    public IReadOnlyList<ToolSignature> InOrder { get; }

    /// <summary>Reads a <c>tools/list</c> result as BrowserAI answers it, after the rewrite.</summary>
    public static ToolSignatures From(JsonObject result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var tools = new Dictionary<string, ToolSignature>(StringComparer.Ordinal);
        var inOrder = new List<ToolSignature>();

        foreach (var node in result[ToolsMember] as JsonArray ?? [])
        {
            if (node is not JsonObject tool
                || tool[NameMember] is not JsonValue name
                || name.GetValueKind() is not JsonValueKind.String)
            {
                continue;
            }

            var schema = tool[SchemaMember] as JsonObject;

            var arguments = (schema?[PropertiesMember] as JsonObject ?? [])
                .Select(property => property.Key)
                .ToList();

            var required = (schema?[RequiredMember] as JsonArray ?? [])
                .OfType<JsonValue>()
                .Where(entry => entry.GetValueKind() is JsonValueKind.String)
                .Select(entry => entry.GetValue<string>())
                .ToFrozenSet(StringComparer.Ordinal);

            var signature = new ToolSignature
            {
                Name = name.GetValue<string>(),
                Arguments = arguments,
                Required = required,
                Definition = (JsonObject)tool.DeepClone(),
            };

            if (tools.TryAdd(signature.Name, signature))
            {
                inOrder.Add(signature);
            }
        }

        return new ToolSignatures(tools.ToFrozenDictionary(StringComparer.Ordinal), inOrder);
    }

    /// <summary>Every tool in the list, one line each: its name and what it does. A refusal carries this and not the full definitions, because AI apps cut an error result that long.</summary>
    public string Catalogue() =>
        string.Join('\n', InOrder.Select(tool => tool.WhatItDoes() is { Length: > 0 } said ? $"- {tool.Name}: {said}" : $"- {tool.Name}"));

    /// <summary>One tool's signature, or <see langword="null"/> when the list does not carry it.</summary>
    public ToolSignature? Find(string? tool) =>
        tool is not null && _tools.TryGetValue(tool, out var signature) ? signature : null;
}

/// <summary>What one tool takes.</summary>
internal sealed record ToolSignature
{
    /// <summary>The tool's name, as the list spells it.</summary>
    public required string Name { get; init; }

    /// <summary>Every argument it takes, in the order its schema lists them.</summary>
    public required IReadOnlyList<string> Arguments { get; init; }

    /// <summary>The arguments its schema marks required.</summary>
    public required IReadOnlySet<string> Required { get; init; }

    /// <summary>The tool's whole definition, as the list carried it.</summary>
    public required JsonObject Definition { get; init; }

    /// <summary>Every argument a call carried that this tool does not take, in the order the call carried them.</summary>
    public IReadOnlyList<string> Unrecognised(JsonObject? arguments) =>
        arguments is null
            ? []
            : [.. arguments.Select(argument => argument.Key).Where(name => !Arguments.Contains(name, StringComparer.Ordinal))];

    /// <summary>The tool's definition as text: its description, then a line for every argument. Every word comes from <see cref="Definition"/>.</summary>
    /// <remarks>An argument with a default is often marked required as well, so both are shown.</remarks>
    public string Rendered()
    {
        var text = new StringBuilder(Name);

        if (Text(Definition["description"]) is { Length: > 0 } description)
        {
            _ = text.Append(": ").Append(description);
        }

        if (Arguments.Count is 0)
        {
            return text.Append("\nIt takes no arguments.").ToString();
        }

        _ = text.Append("\nArguments:");

        var properties = Definition["inputSchema"]?["properties"] as JsonObject;

        foreach (var name in Arguments)
        {
            var property = properties?[name] as JsonObject;
            var facts = new List<string>();

            if (Required.Contains(name))
            {
                facts.Add("required");
            }

            if (Text(property?["type"]) is { Length: > 0 } type)
            {
                facts.Add(type);
            }

            if (property?["enum"] is JsonArray values)
            {
                facts.Add($"one of {string.Join(", ", values.Select(Shown))}");
            }

            if (property?.ContainsKey("default") is true)
            {
                facts.Add($"default {Shown(property["default"])}");
            }

            _ = text.Append("\n- '").Append(name).Append('\'');

            if (facts.Count is not 0)
            {
                _ = text.Append(" (").AppendJoin(", ", facts).Append(')');
            }

            if (Text(property?["description"]) is { Length: > 0 } said)
            {
                _ = text.Append(": ").Append(said);
            }
        }

        return text.ToString();
    }

    /// <summary>One line saying what the tool does, or the empty string when its definition says nothing.</summary>
    /// <remarks>
    /// The tool's own title, or else the first sentence of its description. Playwright's titles are in
    /// <c>annotations</c> and come last, because they do not tell its tools apart: <c>browser_click</c> and
    /// <c>browser_mouse_click_xy</c> are both "Click" there.
    /// </remarks>
    public string WhatItDoes()
    {
        if (Text(Definition["title"]) is { Length: > 0 } title)
        {
            return title.Trim();
        }

        if (Text(Definition["description"]) is { Length: > 0 } description)
        {
            var line = description.Split('\n', 2)[0].Trim();
            var stop = line.IndexOf(". ", StringComparison.Ordinal);

            return stop < 0 ? line : line[..(stop + 1)];
        }

        return Text(Definition["annotations"]?["title"])?.Trim() ?? string.Empty;
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() is JsonValueKind.String ? value.GetValue<string>() : null;

    /// <summary>A value as a reader writes it: a string in quotes, anything else as its JSON.</summary>
    private static string Shown(JsonNode? node) =>
        Text(node) is { } text ? $"'{text}'" : node?.ToJsonString() ?? "null";
}
