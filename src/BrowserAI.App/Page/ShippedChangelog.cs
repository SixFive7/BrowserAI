// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text;
using BrowserAI.Hosting;

namespace BrowserAI.App.Page;

/// <summary>The changelog this build was made from, embedded in the executable.</summary>
internal static class ShippedChangelog
{
    /// <summary>The resource's name, as the project file gives it.</summary>
    public const string ResourceName = "BrowserAI.CHANGELOG.md";

    /// <summary>The whole changelog, or <see langword="null"/> when the build carries none.</summary>
    public static string? Text() =>
        EmbeddedResource.BytesOf(typeof(ShippedChangelog).Assembly, ResourceName) is { } bytes
            ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetString(bytes)
            : null;

    /// <summary>Every release in the changelog, in its order; none when the build carries no changelog.</summary>
    public static IReadOnlyList<ChangelogSection> Releases() =>
        Text() is { } text ? ChangelogPageContent.Releases(text) : [];

    /// <summary>The section for the version this binary is, or <see langword="null"/>.</summary>
    public static ChangelogSection? ForThisBuild() =>
        Text() is { } text ? ChangelogPageContent.SectionFor(text, BuildVersion.Current) : null;
}
