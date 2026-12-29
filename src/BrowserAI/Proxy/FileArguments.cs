// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Collections.Frozen;
using System.Text.Json.Nodes;
using BrowserAI.Interop;
using BrowserAI.Protocol;

namespace BrowserAI.Proxy;

/// <summary>The arguments of Playwright's tools that name a file, and which of them names one on another computer.</summary>
/// <remarks>
/// <para>
/// Playwright refuses a file outside the session's <c>output</c> folder, but it follows the links in the name
/// before it does. For a name such as <c>\\server\share\x.png</c> that is a connection to that computer, on which
/// Windows signs in as this user. So such a name never reaches Playwright.
/// </para>
/// <para>
/// Decided on the characters alone, because any look at the file would make that connection. A drive letter that
/// the person mapped to a share is let through: that computer is their own choice.
/// </para>
/// </remarks>
internal static class FileArguments
{
    /// <summary>The names of the arguments. <c>FileArgumentTests</c> holds that no tool of the built-in list has another one.</summary>
    public static FrozenSet<string> Names { get; } = FrozenSet.Create(StringComparer.Ordinal, "bodyFile", "filename", "paths");

    /// <summary>The first argument that names a file on another computer, or a device, or <see langword="null"/>.</summary>
    /// <param name="arguments">The call's arguments.</param>
    public static string? OnAnotherComputer(JsonObject? arguments) =>
        arguments?.Select(static argument => argument.Key).FirstOrDefault(name => Names.Contains(name) && Values(arguments[name]).Any(VolumeIdentity.IsUncOrDeviceSpelling));

    /// <summary>The names in one argument, which has one of them or a list. Anything else is left for Playwright to refuse.</summary>
    private static IEnumerable<string> Values(JsonNode? argument) =>
        (argument is JsonArray list ? list : (IEnumerable<JsonNode?>)[argument]).Select(WireJson.Text).OfType<string>();
}
