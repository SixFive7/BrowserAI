// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;
using BrowserAI.Runtime;

namespace BrowserAI.Tests.Harness;

/// <summary>One generated key, as a dotted path, and the value BrowserAI wrote.</summary>
internal sealed record ConfigOpinion(string Path, JsonNode Value);

/// <summary>Every key of a generated config, which the round trip looks up in the child's own answer.</summary>
internal static class ConfigOpinions
{
    extension(GeneratedConfig config)
    {
        /// <summary>Every leaf of the config as a dotted path and its value.</summary>
        /// <remarks>Read back out of the bytes, so that the list cannot claim a key the file does not carry.</remarks>
        public IReadOnlyList<ConfigOpinion> Opinions
        {
            get
            {
                var opinions = new List<ConfigOpinion>();
                Walk(JsonNode.Parse(config.Json)!.AsObject(), string.Empty, opinions);
                return opinions;
            }
        }
    }

    private static void Walk(JsonObject node, string prefix, List<ConfigOpinion> opinions)
    {
        foreach (var (name, value) in node)
        {
            var path = prefix.Length is 0 ? name : $"{prefix}.{name}";

            if (value is JsonObject nested)
            {
                Walk(nested, path, opinions);
            }
            else if (value is not null)
            {
                // An array is one value: upstream replaces it whole, and a check per element would pass a list that
                // was merged with something else.
                opinions.Add(new ConfigOpinion(path, value));
            }
        }
    }
}
