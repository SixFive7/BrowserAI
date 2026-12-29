// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The tools a child exposes for a set of capabilities, computed from the committed
/// <c>tools-list.json</c>, so that no test has a list of names of its own.
/// </summary>
/// <remarks>
/// Playwright always enables the <c>core*</c> capabilities, whatever the config says.
/// <c>UpstreamSnapshotTests.TheCapabilityFilterReproducesTheRecordedSurfaces</c> checks this
/// computation against the snapshot's own default list.
/// </remarks>
internal static class UpstreamSurface
{
    /// <summary>The tools a child exposes with these capabilities, in upstream's order.</summary>
    public static async Task<IReadOnlyList<string>> ForAsync(IEnumerable<string> capabilities)
    {
        using var snapshot = await SnapshotAsync();

        var enabled = new HashSet<string>(
            snapshot.RootElement.GetProperty("unconditionalCapabilities").EnumerateArray().Select(value => value.GetString()!),
            StringComparer.Ordinal);

        enabled.UnionWith(capabilities);

        var capabilityOf = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var group in snapshot.RootElement.GetProperty("toolsByCapability").EnumerateObject())
        {
            foreach (var tool in group.Value.EnumerateArray())
            {
                capabilityOf[tool.GetString()!] = group.Name;
            }
        }

        return
        [
            .. snapshot.RootElement.GetProperty("tools").EnumerateArray()
                .Select(tool => tool.GetProperty("name").GetString()!)
                .Where(name => capabilityOf.TryGetValue(name, out var capability) && enabled.Contains(capability)),
        ];
    }

    /// <summary>
    /// Which tools have a parameter of each name. A test uses it to see that a name the product
    /// keeps by hand still exists upstream.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> ToolsCarryingParameterAsync()
    {
        using var snapshot = await SnapshotAsync();

        var carriers = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var tool in snapshot.RootElement.GetProperty("tools").EnumerateArray())
        {
            if (!tool.TryGetProperty("inputSchema", out var schema)
                || !schema.TryGetProperty("properties", out var properties))
            {
                continue;
            }

            foreach (var property in properties.EnumerateObject())
            {
                if (!carriers.TryGetValue(property.Name, out var tools))
                {
                    tools = [];
                    carriers[property.Name] = tools;
                }

                tools.Add(tool.GetProperty("name").GetString()!);
            }
        }

        return carriers.ToDictionary(
            entry => entry.Key,
            entry => (IReadOnlyList<string>)entry.Value,
            StringComparer.Ordinal);
    }

    /// <summary>
    /// The capabilities that have at least one tool. Upstream also declares some without any, such
    /// as <c>core-install</c>.
    /// </summary>
    public static async Task<IReadOnlyList<string>> CapabilitiesCarryingToolsAsync()
    {
        using var snapshot = await SnapshotAsync();

        return
        [
            .. snapshot.RootElement.GetProperty("toolsByCapability").EnumerateObject()
                .Where(group => group.Value.GetArrayLength() > 0)
                .Select(group => group.Name),
        ];
    }

    /// <summary>The tools that these capabilities bring, in the order of the snapshot's groups.</summary>
    public static async Task<IReadOnlyList<string>> BroughtByAsync(params string[] capabilities)
    {
        using var snapshot = await SnapshotAsync();

        return
        [
            .. snapshot.RootElement.GetProperty("toolsByCapability").EnumerateObject()
                .Where(group => capabilities.Contains(group.Name, StringComparer.Ordinal))
                .SelectMany(group => group.Value.EnumerateArray())
                .Select(tool => tool.GetString()!),
        ];
    }

    /// <summary>The capabilities upstream enables whatever the config says.</summary>
    public static async Task<IReadOnlyList<string>> UnconditionalCapabilitiesAsync()
    {
        using var snapshot = await SnapshotAsync();

        return
        [
            .. snapshot.RootElement.GetProperty("unconditionalCapabilities").EnumerateArray().Select(value => value.GetString()!),
        ];
    }

    /// <summary>How many tools the snapshot has in all.</summary>
    public static async Task<int> SnapshotToolCountAsync()
    {
        using var snapshot = await SnapshotAsync();

        return snapshot.RootElement.GetProperty("tools").GetArrayLength();
    }

    /// <summary>The capabilities the real child answers <c>initialize</c> with, as compact JSON.</summary>
    public static async Task<string> ServerCapabilitiesAsync()
    {
        using var snapshot = await SnapshotAsync();

        // Parsed and written again, because the snapshot is indented and the double's text is not.
        return System.Text.Json.Nodes.JsonNode.Parse(
            snapshot.RootElement.GetProperty("serverCapabilities").GetRawText())!.ToJsonString();
    }

    /// <summary>The tools a child exposes with nothing configured, as the snapshot recorded them.</summary>
    public static async Task<IReadOnlyList<string>> DefaultSurfaceAsync()
    {
        using var snapshot = await SnapshotAsync();

        return
        [
            .. snapshot.RootElement.GetProperty("defaultSurface").EnumerateArray().Select(name => name.GetString()!),
        ];
    }

    /// <summary>
    /// The snapshot's tools as a <c>tools/list</c> result for a fake child. It has to be compact:
    /// each line on the pipe is one message, so indented JSON would arrive as hundreds of broken
    /// ones.
    /// </summary>
    public static async Task<string> SnapshotToolsListResultAsync()
    {
        using var snapshot = await SnapshotAsync();

        return new System.Text.Json.Nodes.JsonObject
        {
            ["tools"] = System.Text.Json.Nodes.JsonNode.Parse(snapshot.RootElement.GetProperty("tools").GetRawText()),
        }.ToJsonString();
    }

    /// <summary>Upstream's description of every tool, in the snapshot's order.</summary>
    public static async Task<IReadOnlyList<(string Name, string Description)>> SnapshotDescriptionsAsync()
    {
        using var snapshot = await SnapshotAsync();

        return
        [
            .. snapshot.RootElement.GetProperty("tools").EnumerateArray()
                .Select(tool => (
                    tool.GetProperty("name").GetString()!,
                    tool.TryGetProperty("description", out var description) ? description.GetString()! : string.Empty)),
        ];
    }

    private static async Task<JsonDocument> SnapshotAsync() =>
        JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "upstream", "snapshots", "tools-list.json")));
}
