// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Text.Json;

namespace BrowserAI.Tests;

/// <summary>
/// The versions the build resolved, read from the records of them in the repository.
/// </summary>
/// <remarks>
/// Four steps write four records: the payload build writes
/// <c>upstream/payload/package-lock.json</c>, NuGet restore <c>packages.lock.json</c>, the snapshot
/// generator <c>upstream/snapshots/tools-list.json</c>, and <c>build/payload/Get-RegisterAi.ps1</c>
/// <c>upstream/payload/registerai.json</c>. They are committed, so the tests also run on a clone where
/// nobody has built a payload.
/// </remarks>
internal static class ResolvedVersions
{
    /// <summary>The version of an npm package that the last payload build resolved.</summary>
    public static async Task<string?> FromPayloadLockAsync(string package)
    {
        using var lockFile = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "upstream", "payload", "package-lock.json")));

        return lockFile.RootElement.GetProperty("packages").TryGetProperty($"node_modules/{package}", out var entry)
            ? entry.GetProperty("version").GetString()
            : null;
    }

    /// <summary>
    /// The version of a NuGet package, or <see langword="null"/> when no project references it. That is
    /// an ordinary state: the marker test names the upstreams that are in it.
    /// </summary>
    public static async Task<string?> FromNuGetLocksAsync(string package)
    {
        foreach (var project in RepositoryLayout.ProjectFiles)
        {
            var path = Path.Combine(project.DirectoryName!, "packages.lock.json");
            if (!File.Exists(path))
            {
                continue;
            }

            using var lockFile = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            foreach (var framework in lockFile.RootElement.GetProperty("dependencies").EnumerateObject())
            {
                foreach (var dependency in framework.Value.EnumerateObject())
                {
                    if (string.Equals(dependency.Name, package, StringComparison.OrdinalIgnoreCase)
                        && dependency.Value.TryGetProperty("resolved", out var resolved))
                    {
                        return resolved.GetString();
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The RegisterAI release the last payload build took, or <see langword="null"/> when the stamp
    /// names no version.
    /// </summary>
    public static async Task<string?> FromRegisterAiStampAsync()
    {
        using var stamp = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "upstream", "payload", "registerai.json")));

        return stamp.RootElement.TryGetProperty("version", out var version) ? version.GetString() : null;
    }

    /// <summary>
    /// A version the snapshot generator recorded, such as the node it ran under. The generator refuses
    /// to run under another node than the payload's own.
    /// </summary>
    public static async Task<string?> FromSnapshotProvenanceAsync(string key)
    {
        using var snapshot = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(RepositoryLayout.Root.FullName, "upstream", "snapshots", "tools-list.json")));

        return snapshot.RootElement.GetProperty("resolvedFrom").TryGetProperty(key, out var value)
            ? value.GetString()
            : null;
    }
}
