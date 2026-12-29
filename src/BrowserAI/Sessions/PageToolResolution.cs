// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json.Nodes;

namespace BrowserAI.Sessions;

/// <summary>
/// What one <c>browserai_page_tool</c> call became: the <c>tools/call</c> to forward, or a refusal.
/// </summary>
/// <param name="Name">The page's own name for the tool, as the caller typed it.</param>
/// <param name="WireName">The name the child is asked for.</param>
/// <param name="Call">The <c>tools/call</c> parameters, when there is a call to make.</param>
/// <param name="Refusal">What the caller is told when there is none.</param>
internal sealed record PageToolResolution(string Name, string WireName, JsonObject? Call, string? Refusal)
{
    public static PageToolResolution Refused(string refusal) =>
        new(string.Empty, string.Empty, null, refusal);

    public static PageToolResolution Forwarding(string name, string wireName, JsonObject call) =>
        new(name, wireName, call, null);
}
