// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

namespace BrowserAI.Tests.Harness;

/// <summary>
/// The two shells the gate drivers run under, by absolute path. <see cref="JobObjectScope"/>
/// hands the path straight to <c>CreateProcessW</c>, which does not look on the search path
/// for it. <see langword="null"/> when a shell is not installed.
/// </summary>
internal static class Shells
{
    public static string? PowerShell { get; } = OnSearchPath("pwsh.exe");

    public static string? GitBash { get; } = BashBeside(OnSearchPath("git.exe"));

    /// <summary>A text in single quotes, the way PowerShell reads it back. A path can have an apostrophe in it.</summary>
    public static string Quoted(string text) => "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";

    private static string? OnSearchPath(string file) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(Path.IsPathFullyQualified)
            .Select(directory => Path.Combine(directory, file))
            .FirstOrDefault(File.Exists);

    /// <summary>
    /// The bash of Git for Windows, found from its git. MinGit has none, and then this is
    /// <see langword="null"/>.
    /// </summary>
    private static string? BashBeside(string? git)
    {
        // Git is at cmd\git.exe or mingw64\bin\git.exe under the install root, and bash at
        // bin\bash.exe, so three levels up covers both.
        var directory = git is null ? null : Path.GetDirectoryName(git);

        for (var level = 0; level < 3 && directory is not null; level++, directory = Path.GetDirectoryName(directory))
        {
            var bash = Path.Combine(directory, "bin", "bash.exe");

            if (File.Exists(bash))
            {
                return bash;
            }
        }

        return null;
    }
}
