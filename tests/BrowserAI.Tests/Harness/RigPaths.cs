// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Hosting;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Paths for a rig that needs a scratch app root and a real browser. The index, logs and
/// instances are scratch, so that a test's folders do not show in the developer's own
/// <c>browserai_list</c>. The browsers root is the real one, because a scratch one is a
/// 200 MB download for every test. Nothing may write to it here.
/// </summary>
internal sealed class RigPaths(string rootAppDir, string browsersDirectory) : IAppPaths
{
    private readonly LocalAppDataPaths _scratch = new(rootAppDir);

    /// <inheritdoc />
    public string RootAppDir => _scratch.RootAppDir;

    /// <inheritdoc />
    public string LogDirectory => _scratch.LogDirectory;

    /// <inheritdoc />
    public string BrowsersDirectory { get; } = browsersDirectory;

    /// <inheritdoc />
    public string IndexDirectory => _scratch.IndexDirectory;

    /// <inheritdoc />
    public string InstanceRoot => _scratch.InstanceRoot;
}
