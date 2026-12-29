// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Runtime;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The calls with which <see cref="TreeDelete"/> removes the suite's scratch, made on the
/// caller's thread. The product makes them on its file-system thread. A test's teardown is a
/// synchronous <c>Dispose</c> and cannot wait for that.
/// </summary>
internal sealed class SuiteTreeCalls : ITreeCalls
{
    public static readonly SuiteTreeCalls Instance = new();

    private SuiteTreeCalls()
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Files(string directory) => [.. Directory.EnumerateFiles(directory)];

    /// <inheritdoc />
    public IReadOnlyList<string> Directories(string directory) => [.. Directory.EnumerateDirectories(directory)];

    /// <inheritdoc />
    public void DeleteFile(string path) => File.Delete(path);

    /// <inheritdoc />
    public void DeleteEmptyDirectory(string path) => Directory.Delete(path);
}
