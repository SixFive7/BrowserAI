// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Hosting;

/// <summary>
/// The data root and the folders under it, for each kind of state. Why the data root stands apart
/// from the install root is said at <see cref="IAppPaths"/>.
/// </summary>
/// <param name="rootAppDir">
/// The data root: what <c>--data-root</c> or a test hands in, or <see langword="null"/> for
/// <c>%LocalAppData%\BrowserAI</c>.
/// </param>
internal sealed class LocalAppDataPaths(string? rootAppDir = null) : IAppPaths
{
    /// <summary>
    /// The folder under <c>%LocalAppData%</c> that holds BrowserAI's data. It has the plain name
    /// because it outlives every install; the install root is the one with a suffix.
    /// </summary>
    public const string FolderName = "BrowserAI";

    /// <summary>The data root every process uses when nothing names another.</summary>
    public static string Default { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        FolderName);

    /// <summary>The environment variable that gives an install a data root of its own.</summary>
    /// <remarks>
    /// Only the installer's hooks read it, and they write it as <c>--data-root</c> into what they
    /// register. A running BrowserAI does not read it, because a process that the Task Scheduler starts
    /// never sees its installer's environment. The suite uses it to test a first run against an empty
    /// browsers folder.
    /// </remarks>
    public const string RootVariable = "BROWSERAI_ROOT";

    /// <inheritdoc />
    public string RootAppDir { get; } = rootAppDir ?? Default;

    /// <inheritdoc />
    public string LogDirectory => Path.Combine(RootAppDir, "logs");

    /// <inheritdoc />
    public string BrowsersDirectory => Path.Combine(RootAppDir, "browsers");

    /// <inheritdoc />
    public string IndexDirectory => Path.Combine(RootAppDir, "index");

    /// <inheritdoc />
    public string InstanceRoot => Path.Combine(RootAppDir, "instances");
}
