// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>What BrowserAI's pages call a client: one wording on every page.</summary>
internal static class ClientNames
{
    /// <summary>What a client that gave no name is called.</summary>
    public const string Unnamed = "unnamed client";

    /// <summary>A client's name and version, its name alone, or <see cref="Unnamed"/>. A version without a name says nothing, so it is left out.</summary>
    public static string Of(string? name, string? version) =>
        (name, version) switch
        {
            ({ Length: > 0 }, { Length: > 0 }) => $"{name} {version}",
            ({ Length: > 0 }, _) => name,
            _ => Unnamed,
        };
}
