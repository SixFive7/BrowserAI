// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using System.Text.Json.Nodes;
using BrowserAI.Sessions;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The committed <c>tool-verdicts.json</c>, read through the product's own parser, and
/// changed copies of it for a test. The build compiles this file into the binary, and
/// <c>BuiltInToolListTests</c> asserts that the two are the same.
/// </summary>
internal static class RepositoryVerdicts
{
    public static string Path { get; } =
        System.IO.Path.Combine(RepositoryLayout.Root.FullName, ToolVerdicts.FileName);

    /// <summary>The committed file, parsed from the copy the build compiled in.</summary>
    public static ToolVerdicts Committed { get; } = ToolVerdicts.Parse(RepositoryCopy.Bytes(RepositoryCopy.ToolVerdicts), Path);

    /// <summary>
    /// Every tool this build denies, in the file's order. Read from the file, so that a new
    /// denial is covered by every test over the set. An empty list is refused, because every
    /// test that a denied tool is absent would then pass without checking anything.
    /// </summary>
    public static IReadOnlyList<ToolVerdict> TheDenials { get; } =
        Committed.Upstream.Where(row => row.Kind is ToolVerdictKind.Deny).ToList() switch
        {
            [] => throw new InvalidOperationException(
                $"{ToolVerdicts.FileName} carries no 'deny' row at all, and every arm that asserts a withheld tool is "
                + "absent from the surface would pass by measuring nothing. If a denial really was withdrawn, the arms "
                + "that name one have to be withdrawn in the same change."),
            var rows => rows,
        };

    /// <summary>How many tools this build denies, which every count of the tool list uses.</summary>
    public static int Count => TheDenials.Count;

    /// <summary>
    /// One denial, for a test that needs a single tool. The oldest one and not the file's first,
    /// because the file follows upstream's order, which can change.
    /// </summary>
    public static ToolVerdict ADenial { get; } =
        TheDenials.OrderBy(row => row.Since, StringComparer.Ordinal)
            .ThenBy(row => row.Name, StringComparer.Ordinal)
            .First();

    /// <summary>The committed file's text, for a test that changes it.</summary>
    public static async Task<string> TextAsync() => await File.ReadAllTextAsync(Path);

    /// <summary>A fresh parse of the committed file, for a test that changes it.</summary>
    public static async Task<JsonObject> DocumentAsync() => JsonNode.Parse(await TextAsync())!.AsObject();

    /// <summary>Parses a changed copy as the product parses the real one. <paramref name="origin"/> names it in a failure.</summary>
    public static ToolVerdicts Parse(JsonObject document, string origin = "a rig copy of tool-verdicts.json")
    {
        ArgumentNullException.ThrowIfNull(document);

        return ToolVerdicts.Parse(Encoding.UTF8.GetBytes(document.ToJsonString()), origin);
    }

    /// <summary>
    /// The committed file with one more denial. A real denial added for a test would move the
    /// tool counts the documents give.
    /// </summary>
    public static async Task<ToolVerdicts> DenyingAsync(string tool, string why, string since = "2026-08-26")
    {
        var document = await DocumentAsync();

        document["upstream"]![tool] = new JsonObject
        {
            ["verdict"] = "deny",
            ["why"] = why,
            ["since"] = since,
        };

        return Parse(document, $"a rig copy of tool-verdicts.json denying '{tool}'");
    }

    /// <summary>The committed file without one tool's row, for a tool nobody has judged.</summary>
    public static async Task<ToolVerdicts> WithoutAsync(string tool)
    {
        var document = await DocumentAsync();

        _ = document["upstream"]!.AsObject().Remove(tool);

        return Parse(document, $"a rig copy of tool-verdicts.json with no row for '{tool}'");
    }
}
