// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.CompilerServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Empty folders that this test host sets as the settings folders of the AI apps, before anything
/// else runs. A process that a test starts without folders of its own reaches these and not a
/// person's settings, and a run in which one of them does not end empty fails.
/// </summary>
/// <remarks>
/// <para>
/// They are set in this process's own environment, so that every child inherits them. A test uses
/// its own folders (<see cref="ScratchHomes"/>), and these catch the one that forgets to.
/// </para>
/// <para>
/// A process that the Task Scheduler starts does not inherit them. It gets its folders through its
/// task's action, and a test pack without any starts no RegisterAI
/// (<see cref="BrowserAI.Registration.HarnessHomes.ToolFor"/>).
/// </para>
/// </remarks>
internal static class HomeCanaries
{
    /// <summary>The directory that holds this test host's folders.</summary>
    public static string Root { get; } = Path.Combine(
        RepositoryLayout.Root.FullName,
        ".work",
        "harness-canaries",
        $"{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}-{DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff", CultureInfo.InvariantCulture)}");

    /// <summary>Makes the folders and sets them in this process's environment.</summary>
    [ModuleInitializer]
    internal static void Place()
    {
        foreach (var variable in HarnessVariables.KnownToday)
        {
            Environment.SetEnvironmentVariable(variable, Directory.CreateDirectory(Path.Combine(Root, variable)).FullName);
        }
    }

    /// <summary>
    /// The files in the folders, by their path below <see cref="Root"/>. Each was written by a
    /// process that had no folders of the test's own.
    /// </summary>
    public static IReadOnlyList<string> Reached() => FilesIn(Root);

    /// <summary>Every file below a directory, by its relative path.</summary>
    internal static IReadOnlyList<string> FilesIn(string root) =>
        Directory.Exists(root)
            ? [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(root, file)).Order(StringComparer.OrdinalIgnoreCase)]
            : [];

    /// <summary>
    /// Why a run fails with these files in its folders, or <see langword="null"/> when there are
    /// none.
    /// </summary>
    internal static string? Refusal(IReadOnlyList<string> reached) =>
        reached.Count is 0
            ? null
            : $"A process this run started read or wrote an AI app's settings without being handed the arm's own folders, and reached the empty ones under '{Root}': {string.Join(", ", reached.Take(12))}{(reached.Count > 12 ? $" and {reached.Count - 12} more" : string.Empty)}. Hand it a {nameof(ScratchHomes)}: without these folders it would have been the person's own.";

    /// <summary>Removes the folders when they are empty. Otherwise they stay as evidence.</summary>
    internal static void RemoveWhenEmpty()
    {
        if (Reached().Count is 0)
        {
            _ = ScratchDirectory.RemoveTree(Root);
        }
    }
}
