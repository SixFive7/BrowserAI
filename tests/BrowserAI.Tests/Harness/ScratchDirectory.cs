// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using BrowserAI.Runtime;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// A disposable directory under the repository's own scratch root, <c>.work\</c>, and never
/// in <c>%TEMP%</c>. What cannot be deleted stays for <see cref="ScratchRoot"/>'s sweep in a
/// later run.
/// </summary>
internal sealed class ScratchDirectory : IDisposable
{
    private readonly bool _owned;

    private ScratchDirectory(string path, bool owned = false)
    {
        Path = path;
        _owned = owned;
        _ = Directory.CreateDirectory(path);
    }

    public string Path { get; }

    /// <summary>Creates a fresh scratch directory. The label becomes part of its name.</summary>
    public static async Task<ScratchDirectory> CreateAsync(string label) =>
        new(System.IO.Path.Combine(await ScratchRoot.PathAsync(), $"{label}-{Guid.NewGuid():N}"));

    /// <summary>
    /// Creates a scratch directory inside this user's profile, for an app root given to a
    /// published BrowserAI or an installer, which refuse one outside it. Nothing else may use it.
    /// An owner record beside it keeps another checkout's sweep away while this run lives.
    /// </summary>
    public static async Task<ScratchDirectory> CreateUnderProfileAsync(string label) =>
        new(await ScratchRoot.CreateUnderProfileAsync($"{label}-{Guid.NewGuid():N}"), owned: true);

    /// <summary>
    /// Removes a tree as the product does and returns what would not go, one line each. The one
    /// way for the suite to delete a directory: <c>Directory.Delete(recursive: true)</c> is
    /// banned, because it names only one of the files it could not remove.
    /// </summary>
    public static IReadOnlyList<string> RemoveTree(string path)
    {
        var survivors = new List<string>();

        TreeDelete.Walk(path, survivors, SuiteTreeCalls.Instance);

        return survivors;
    }

    /// <summary>
    /// The same, tried again until <paramref name="patience"/> is over. A process that was
    /// terminated can be gone from the process table while Windows still closes its files. No test
    /// may assert on how long it takes.
    /// </summary>
    public static async Task<IReadOnlyList<string>> RemoveTreeWhenReleasedAsync(string path, TimeSpan patience)
    {
        var survivors = new List<string>();
        var waited = Stopwatch.StartNew();

        while (true)
        {
            survivors.Clear();
            TreeDelete.Walk(path, survivors, SuiteTreeCalls.Instance);

            if (survivors.Count is 0)
            {
                Patience.WaitedFor($"the end of the last hold on '{System.IO.Path.GetFileName(path)}', before it could be deleted", waited.Elapsed);
                return survivors;
            }

            if (waited.Elapsed > patience)
            {
                _ = Patience.RanOut($"the end of the last hold on '{System.IO.Path.GetFileName(path)}', before it could be deleted", waited.Elapsed, patience);
                return survivors;
            }

            await Task.Delay(200).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose() =>
        // What would not go is left for the sweep; a teardown does not fail a test over it. A
        // folder in the profile takes its owner record with it.
        _ = _owned ? ScratchRoot.RemoveOwned(Path) : RemoveTree(Path);
}
