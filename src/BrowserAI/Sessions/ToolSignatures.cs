// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Frozen;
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
