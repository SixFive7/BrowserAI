// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using System.Runtime.CompilerServices;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Empty folders this test host names as the settings of every AI app from its first moment, so that
/// a process it starts without naming any reaches these and never a person's own; and a run in which
/// one of them does not end empty fails.
/// </summary>
/// <remarks>
/// <para>
/// <b>Added 2026-12-26, with BrowserAI's call that names no app.</b> Until then a start that forgot
/// a folder read and wrote whatever this host had been started with, which for Codex had to be
/// noticed arm by arm, and which nothing would have noticed for an app RegisterAI learned later.
/// The folders an arm needs are its own (<see cref="ScratchHomes"/>); these are what is left when an
/// arm forgets, and their content is how that shows.
/// </para>
/// <para>
/// <b>What it cannot reach</b>: a process the Task Scheduler starts, which sees nothing of this
/// host's environment. Such a background has its folders in its task's action, and a test pack
/// handed none starts no RegisterAI (<see cref="BrowserAI.Registration.HarnessHomes.ToolFor"/>). The
/// gate's clearance reads the person's own files on either side of every run for what neither sees.
/// </para>
/// <para>
/// <b>In this process's own environment</b>, before any test and before any other code of the
/// harness runs, so no arm's child can be started ahead of it. A child test host names its own.
/// </para>
/// </remarks>
internal static class HomeCanaries
{
    /// <summary>The directory the folders of this test host are in.</summary>
    public static string Root { get; } = Path.Combine(
        RepositoryLayout.Root.FullName,
        ".work",
        "harness-canaries",
        $"{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}-{DateTime.UtcNow.ToString("yyyyMMddTHHmmssfff", CultureInfo.InvariantCulture)}");

    /// <summary>Makes the folders and names them in this process's environment.</summary>
    [ModuleInitializer]
    internal static void Place()
    {
        foreach (var variable in HarnessVariables.KnownToday)
        {
            Environment.SetEnvironmentVariable(variable, Directory.CreateDirectory(Path.Combine(Root, variable)).FullName);
        }
    }

    /// <summary>
    /// What is in the folders, by a path below <see cref="Root"/>: a process of this run reached an
    /// app's settings without an arm's own folder.
    /// </summary>
    /// <returns>The entries, or none.</returns>
    public static IReadOnlyList<string> Reached() => FilesIn(Root);

    /// <summary>What is in a directory's folders, whatever is directly in it aside.</summary>
    /// <param name="root">The directory.</param>
    /// <returns>Each file, below the directory.</returns>
    internal static IReadOnlyList<string> FilesIn(string root) =>
        Directory.Exists(root)
            ? [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(root, file)).Order(StringComparer.OrdinalIgnoreCase)]
            : [];

    /// <summary>Why a run may not pass with these files in its folders, or <see langword="null"/>.</summary>
    /// <param name="reached">The files.</param>
    /// <returns>The sentence.</returns>
    internal static string? Refusal(IReadOnlyList<string> reached) =>
        reached.Count is 0
            ? null
            : $"A process this run started read or wrote an AI app's settings without being handed the arm's own folders, and reached the empty ones under '{Root}': {string.Join(", ", reached.Take(12))}{(reached.Count > 12 ? $" and {reached.Count - 12} more" : string.Empty)}. Hand it a {nameof(ScratchHomes)}: without these folders it would have been the person's own.";

    /// <summary>Takes the folders away when they are empty; what is in them otherwise stays as the evidence.</summary>
    internal static void RemoveWhenEmpty()
    {
        if (Reached().Count is 0)
        {
            _ = ScratchDirectory.RemoveTree(Root);
        }
    }
}
