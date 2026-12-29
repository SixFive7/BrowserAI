// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// What git says about this repository: its files, the tag at HEAD, what is not committed, and what
/// a release's tag holds.
/// </summary>
/// <remarks>
/// <para>
/// The suite has to run on an export without git too. So <see cref="RepositoryLayout"/> walks the
/// disk, and what git says is only compared with that. Without git every member answers that it
/// could not ask, <see cref="SuiteCapability.Git"/> is absent in the coverage block, and the test
/// that compares the files is skipped.
/// </para>
/// <para>
/// <c>-z</c> is used wherever paths are read, because git quotes and escapes a path with a space or
/// a non-ASCII character when it writes one per line.
/// </para>
/// </remarks>
internal static class GitOracle
{
    /// <summary>
    /// A hang detector, for a git that never returns, as one does that asks for a password.
    /// </summary>
    private static readonly TimeSpan Patience = TestDefaults.ProcessHang;

    private static readonly Lazy<Task<bool>> Available = new(ProbeAsync, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Whether git can answer questions about this tree. Git itself is asked, from the repository's
    /// root, because looking for a git.exe would not find an export without a repository, or a git
    /// that refuses.
    /// </summary>
    public static Task<bool> IsAvailableAsync() => Available.Value;

    /// <summary>
    /// Every path that belongs to the repository: tracked, or untracked and not ignored, so that a
    /// file that is not staged yet counts too. The paths are relative, with forward slashes.
    /// </summary>
    public static async Task<IReadOnlyList<string>> RepositoryFilesAsync()
    {
        var (exitCode, output, error) = await RunAsync("ls-files", "-z", "--cached", "--others", "--exclude-standard");

        if (exitCode is not 0)
        {
            throw new InvalidOperationException(
                $"'git ls-files' exited {exitCode.ToString(CultureInfo.InvariantCulture)} in '{RepositoryLayout.Root.FullName}', so the walk has nothing to be compared against: {error}");
        }

        return
        [
            .. output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
                // A nested repository is listed as its folder. It is no file and cannot be compared
                // with one.
                .Where(path => !path.EndsWith('/', StringComparison.Ordinal)),
        ];
    }

    /// <summary>
    /// The files that git holds although a rule of the ignore file covers them, or one of
    /// <paramref name="more"/>, which are rules of the same kind. What a person ignores in every repository does not count.
    /// </summary>
    public static async Task<IReadOnlyList<string>> HeldAndIgnoredAsync(params string[] more)
    {
        var (exitCode, output, error) = await RunAsync(["ls-files", "-z", "--cached", "--ignored", "--exclude-per-directory=.gitignore", .. more.Select(static rule => "--exclude=" + rule)]);

        return exitCode is 0
            ? output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            : throw new InvalidOperationException($"'git ls-files --ignored' exited {exitCode.ToString(CultureInfo.InvariantCulture)} in '{RepositoryLayout.Root.FullName}': {error}");
    }

    /// <summary>
    /// Which of these paths a rule of the ignore file covers. None of them has to exist. What a person ignores in every
    /// repository does not count.
    /// </summary>
    public static async Task<IReadOnlyList<string>> IgnoredAsync(params string[] paths)
    {
        var (exitCode, output, error) = await RunAsync(["-c", "core.excludesFile=", "-c", "core.quotePath=false", "check-ignore", "--no-index", "--", .. paths]);

        // One is its answer when no rule covers any of them.
        return exitCode is 0 or 1
            ? output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : throw new InvalidOperationException($"'git check-ignore' exited {exitCode.ToString(CultureInfo.InvariantCulture)} in '{RepositoryLayout.Root.FullName}': {error}");
    }

    /// <summary>The tag that is exactly at HEAD, or <see langword="null"/>.</summary>
    /// <remarks>
    /// <c>--exact-match</c> makes a commit past the tag an error and not a name like
    /// <c>v1.0.0-1-g...</c>. When git cannot answer, the result is <see langword="null"/> too. Its
    /// readers use a tag only to relax a requirement, so that answer keeps the stricter one.
    /// </remarks>
    public static async Task<string?> TagExactlyAtHeadAsync()
    {
        if (!await IsAvailableAsync())
        {
            return null;
        }

        var (exitCode, output, _) = await RunAsync("describe", "--tags", "--exact-match");

        return exitCode is 0 && output.Trim() is { Length: > 0 } tag ? tag : null;
    }

    public static async Task<string?> HeadAsync()
    {
        if (!await IsAvailableAsync())
        {
            return null;
        }

        var (exitCode, output, _) = await RunAsync("rev-parse", "HEAD");

        return exitCode is 0 && output.Trim() is { Length: > 0 } commit ? commit : null;
    }

    /// <summary>
    /// Every path that is changed, staged or new in a working tree and that git does not ignore, or
    /// <see langword="null"/> when git could not answer. Without <paramref name="workingTree"/> it
    /// is the tree the suite runs in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An entry of <c>status --porcelain -z</c> is two letters, a space and the path. A rename has
    /// the old path in a field of its own, which is skipped. A folder that is new as a whole is one
    /// entry.
    /// </para>
    /// <para>
    /// <c>--untracked-files=normal</c> is git's default, given here because a person's settings can
    /// switch it off. <c>--no-optional-locks</c> keeps the status from writing the index, which
    /// another git at work in the tree would find locked.
    /// </para>
    /// </remarks>
    public static async Task<IReadOnlyList<string>?> UncommittedAsync(string? workingTree = null)
    {
        if (!await IsAvailableAsync())
        {
            return null;
        }

        var (exitCode, output, _) = await RunInAsync(workingTree ?? RepositoryLayout.Root.FullName, "--no-optional-locks", "status", "--porcelain", "-z", "--untracked-files=normal");

        if (exitCode is not 0)
        {
            return null;
        }

        var fields = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var changed = new List<string>();

        for (var index = 0; index < fields.Length; index++)
        {
            changed.Add(fields[index][3..]);

            if (fields[index][0] is 'R' or 'C' || fields[index][1] is 'R' or 'C')
            {
                index++;
            }
        }

        return changed;
    }

    /// <summary>
    /// Whether anything under <paramref name="within"/> changed after the last commit that touched
    /// <paramref name="path"/>. It is <see langword="null"/> when git could not answer, which must
    /// not be read as no.
    /// </summary>
    public static async Task<bool?> AnythingChangedSinceTheLastCommitTouchingAsync(string path, params string[] within)
    {
        ArgumentNullException.ThrowIfNull(within);

        if (!await IsAvailableAsync())
        {
            return null;
        }

        var (found, commit, _) = await RunAsync("log", "-1", "--format=%H", "--", path);

        if (found is not 0 || commit.Trim() is not { Length: > 0 } sha)
        {
            return null;
        }

        var (diffed, changed, _) = await RunAsync([.. new[] { "diff", "--name-only", sha + "..HEAD", "--" }, .. within]);

        return diffed is 0 ? changed.Trim().Length > 0 : null;
    }

    /// <summary>
    /// Every path that a release's tag holds, folders included, or <see langword="null"/> without
    /// git or without that tag in this checkout.
    /// </summary>
    /// <remarks>
    /// The tag is given as <c>refs/tags/</c> and its name, so that a branch of the same name cannot
    /// answer for it.
    /// </remarks>
    public static async Task<IReadOnlySet<string>?> PathsAtTagAsync(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);

        if (!await IsAvailableAsync())
        {
            return null;
        }

        var (exitCode, output, _) = await RunAsync("ls-tree", "-r", "-t", "-z", "--name-only", "refs/tags/" + tag);

        return exitCode is 0 ? output.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal) : null;
    }

    private static async Task<bool> ProbeAsync()
    {
        try
        {
            var (exitCode, output, _) = await RunAsync("rev-parse", "--is-inside-work-tree");

            return exitCode is 0 && output.Trim().Equals("true", StringComparison.Ordinal);
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            return false;
        }
    }

    private static Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] arguments) =>
        RunInAsync(RepositoryLayout.Root.FullName, arguments);

    private static async Task<(int ExitCode, string Output, string Error)> RunInAsync(string workingTree, params string[] arguments)
    {
        // With -C, because the working directory can lead git to another repository, through a
        // junction for example.
        var run = await ChildRunner.RunAsync("git", ["-C", workingTree, .. arguments], workingTree, Patience);

        // Only the process this method started was ended, by its handle.
        return run.ExitCode is { } exitCode
            ? (exitCode, run.StandardOutput, run.StandardError)
            : throw new InvalidOperationException(
                $"git did not answer within {Patience.TotalSeconds.ToString(CultureInfo.InvariantCulture)}s and was terminated, so the walk has nothing to be compared against.");
    }
}
