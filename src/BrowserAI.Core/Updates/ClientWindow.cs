// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Updates;

/// <summary>
/// One VS Code window: the extension host that started the Claude Code of a relay's client. Two
/// windows on one folder are two groups with one label, which is what the person sees too.
/// </summary>
/// <param name="Key">What tells one window from another: the extension host's pid and creation time, as the relay read them.</param>
/// <param name="Folder">The folder the window has open, which is the folder the relay runs in, or <see langword="null"/>.</param>
internal sealed record ClientWindow(string Key, string? Folder)
{
    /// <summary>What a page calls the window. Every relay of this build sends its folder, so the form without one is a guard.</summary>
    public string Label() => ClientFolder.NameOf(Folder) is { } name ? $"VS Code window on {name}" : "VS Code window";
}
