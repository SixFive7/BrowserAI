// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// What git says about this repository: the files it holds, the tag that is
/// exactly at HEAD, what is not committed, and what a release's tag holds.
/// </summary>
/// <remarks>
/// <para>
/// <b>Git is the oracle here, never the source of truth.</b> The suite has to
/// run on an export with no git in it, which is why
/// <see cref="RepositoryLayout"/> walks the disk instead of shelling out -- and
/// that objection does not reach this type, because nothing here is asked unless
/// git answers. Absent, <see cref="SuiteCapability.Git"/> reads ABSENT in the
/// coverage block and <see cref="RepositoryFilesAsync"/>'s one reader skips
/// loudly, exactly as every other absent capability does.
/// <see cref="TagExactlyAtHeadAsync"/>'s reader does not skip and must not:
/// absent git it reads <see langword="null"/>, which is <i>no tag here</i>, and
/// the claim it guards only gets weaker -- see the remark on that member.
/// </para>
/// <para>
/// ⚠️ <b>This exists because the walk's own remark was false by 520 files while
/// nothing noticed.</b> It claimed the walk yielded the same files as
/// <c>git ls-files</c> -- verified once, by hand, on 2026-08-17, and never again.
/// When agent worktrees appeared under <c>.claude/worktrees/</c>, ignored by git
/// and not pruned by the walk, every tree-as-text scan read a second checkout as
/// repository content: the fragment scan counted <b>2,378</b> against a real
/// <b>797</b>, and three gate arms went red for a reason no message named. A
/// sentence in a remark cannot notice that. This can.
/// </para>
/// <para>
/// <b>Cached and untracked-but-not-ignored, which is what "repository content"
/// means to git.</b> <c>--cached</c> alone would make a file written this minute
/// and not yet staged read as a divergence, which is the normal state of the
/// tree during any piece of work; <c>--others</c> alone would miss everything
/// committed. <c>--exclude-standard</c> is what applies <c>.gitignore</c>, and
/// it is the half that makes a stray ignored directory -- a worktree, a cache,
/// anything -- a divergence and not agreement.
/// </para>
/// <para>
/// <b><c>-z</c> and not one path per line.</b> Git quotes and escapes a path
/// holding a space, a quote or a non-ASCII byte when it writes one per line, so
/// a line reader would compare an escaped spelling against a real one and report
/// a file present in both as missing from each. The NUL-separated form is never
/// quoted.
/// </para>
/// </remarks>
internal static class GitOracle
{
    /// <summary>How long git gets to answer before this is treated as a hang.</summary>
    /// <remarks>
    /// <b>A hang detector, not a promptness claim.</b> <c>git ls-files</c> over a
    /// few hundred paths is milliseconds; what this bounds is a git that never
    /// returns -- a credential helper prompting on a redirected stdin, an index on
    /// a filesystem that went away. Without it the whole suite hangs instead of
    /// failing, which is the one outcome no gate can report.
    /// </remarks>
    private static readonly TimeSpan Patience = TestDefaults.ProcessHang;

    // Awaited by every caller since 2026-10-11, the maintainer's decision 54.
    // Corrected that day (previously "Blocking on the async probe, deliberately,
    // and it is safe for one reason: SuiteEnvironment.StateOf is synchronous"):
    // StateOf is asynchronous since that day, so nothing has to wait on the probe.
    private static readonly Lazy<Task<bool>> Available = new(ProbeAsync, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Whether git can answer questions about the tree the suite is running in.
    /// </summary>
    /// <remarks>
    /// <b>Asked as "is this a work tree", not as "is there a git.exe".</b> The
    /// two absences this has to cover are a machine with no git installed and an
    /// export with no repository in it, and only a question put to git from the
    /// repository root answers both at once. It also settles the third case
    /// nobody thinks of -- a git that starts and then refuses -- which a
    /// <c>File.Exists</c> probe would call present.
    /// </remarks>
    /// <returns>Whether it can.</returns>
    public static Task<bool> IsAvailableAsync() => Available.Value;

    /// <summary>
    /// Every path git considers part of this repository: tracked, plus untracked
    /// and not ignored.
    /// </summary>
    /// <returns>Repository-relative paths with forward slashes, as git spells them.</returns>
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
                // A nested repository is listed as the directory itself and
                // not as its contents. It is not a file, cannot be compared
                // against one, and the divergence it stands for is reported by
                // the walk's side of the comparison anyway.
                .Where(path => !path.EndsWith('/', StringComparison.Ordinal)),
        ];
    }

    /// <summary>The tag that is exactly at HEAD, if HEAD carries one.</summary>
    /// <remarks>
    /// <para>
    /// <b><c>git describe --tags --exact-match</c>, which is the whole of the
    /// question.</b> Distance zero or nothing: <c>--exact-match</c> makes a
    /// commit one past the tag an <i>error</i> and not a
    /// <c>v1.0.0-1-g&lt;sha&gt;</c> string somebody then has to parse the
    /// distance out of. Today's tree is the case that matters -- <c>v1.0.0</c>
    /// sits on <c>0455ca7</c> and HEAD is 215 commits past it, and this answers
    /// <see langword="null"/> for that as firmly as it does for an untagged
    /// repository.
    /// </para>
    /// <para>
    /// ⚠️ <b>A refusal and an absence are the same answer here, deliberately.</b>
    /// No git, no repository, HEAD not tagged and a git that started and then
    /// declined all read <see langword="null"/> -- <i>this commit is not a
    /// release</i>. The one reader uses it to <b>relax</b> a requirement, so
    /// every one of those states leaves the stricter claim standing; there is no
    /// arrangement in which failing to reach git turns a red into a green.
    /// </para>
    /// </remarks>
    /// <returns>The tag name as git spells it, or <see langword="null"/>.</returns>
    public static async Task<string?> TagExactlyAtHeadAsync()
    {
        if (!await IsAvailableAsync())
        {
            return null;
        }

        var (exitCode, output, _) = await RunAsync("describe", "--tags", "--exact-match");

        return exitCode is 0 && output.Trim() is { Length: > 0 } tag ? tag : null;
    }

    /// <summary>The commit at HEAD, in full.</summary>
    /// <returns>The commit, or <see langword="null"/> when git is absent or did not say.</returns>
    public static async Task<string?> HeadAsync()
    {
        if (!await IsAvailableAsync())
        {
            return null;
        }

        var (exitCode, output, _) = await RunAsync("rev-parse", "HEAD");

        return exitCode is 0 && output.Trim() is { Length: > 0 } commit ? commit : null;
    }

    /// <summary>What a working tree holds that its commit does not: every path changed, staged or new, and none git ignores.</summary>
    /// <remarks>
    /// <para>
    /// <b><c>status --porcelain -z</c>, whose spelling git keeps from version to version.</b> An
    /// entry is two letters, a space and the path; a rename carries the old path in a field of
    /// its own, which is read past. A folder that is new as a whole is one entry.
    /// </para>
    /// <para>
    /// <b><c>--untracked-files=normal</c></b>, which is git's own default and which a person's
    /// settings may switch off: a new file that is compiled in would then go unnamed.
    /// </para>
    /// <para>
    /// <b><c>--no-optional-locks</c></b>, because a status writes the index back when it can, and
    /// another git at work in the same tree would find it locked.
    /// </para>
    /// </remarks>
    /// <param name="workingTree">The working tree, or <see langword="null"/> for the one the suite runs in.</param>
    /// <returns>The paths with forward slashes, or <see langword="null"/> when git is absent or did not say.</returns>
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
    /// Whether anything under <paramref name="within"/> has changed since the
    /// last commit that touched <paramref name="path"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two questions of git, and the pair is the point.</b>
    /// <c>log -1 --format=%H -- &lt;path&gt;</c> is the commit that last wrote the
    /// file, and <c>diff --name-only &lt;that&gt;..HEAD -- &lt;within&gt;</c> is what
    /// has landed since. The answer is <i>has work outrun the record of it</i>,
    /// which is a question no single git command asks.
    /// </para>
    /// <para>
    /// ⚠️ <b><see langword="null"/> is <i>could not ask</i> and is never
    /// <i>no</i>.</b> No git, no repository, a path git has never seen, a
    /// command that failed: every one of those answers <see langword="null"/>,
    /// and the one reader uses this to <b>relax</b> a requirement, so each of
    /// them leaves the stricter claim standing.
    /// </para>
    /// </remarks>
    /// <param name="path">The file whose last commit starts the range.</param>
    /// <param name="within">The paths to look for changes under.</param>
    /// <returns>
    /// <see langword="true"/> when something changed, <see langword="false"/>
    /// when nothing did, <see langword="null"/> when git could not answer.
    /// </returns>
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

    /// <summary>Every path a release's tag holds, its folders included.</summary>
    /// <remarks>
    /// <b><c>ls-tree -r -t</c> on <c>refs/tags/</c> and the tag</b>: the full name, so a branch
    /// or a path spelled like the tag cannot answer for it, and <c>-t</c> so a link to a folder
    /// is found as well as one to a file. <see langword="null"/> is <i>could not ask</i>: no git,
    /// or no such tag in this checkout.
    /// </remarks>
    /// <param name="tag">The tag, as git spells it, <c>v1.0.0</c>.</param>
    /// <returns>The paths with forward slashes, or <see langword="null"/>.</returns>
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
            // No git on PATH at all: the export case, and the one absence this
            // whole type is allowed to have.
            return false;
        }
    }

    private static Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] arguments) =>
        RunInAsync(RepositoryLayout.Root.FullName, arguments);

    private static async Task<(int ExitCode, string Output, string Error)> RunInAsync(string workingTree, params string[] arguments)
    {
        // -C, although the working directory is already the root. A host started
        // somewhere else, or a git resolving the working directory through a
        // junction, would otherwise answer about a different repository -- and
        // the answer would look perfectly ordinary.
        //
        // Through the product's launcher since 2026-10-11, decision 54, whose pipes
        // are read without parking a thread; both streams are drained concurrently,
        // as they were, because taking them in turn deadlocks the moment the other
        // fills its pipe buffer, and `ls-files` over this tree is tens of kilobytes.
        var run = await ChildRunner.RunAsync("git", ["-C", workingTree, .. arguments], workingTree, Patience);

        // The process this method started and nothing else was terminated at the
        // patience: never a tree walk, never a pid found by name.
        return run.ExitCode is { } exitCode
            ? (exitCode, run.StandardOutput, run.StandardError)
            : throw new InvalidOperationException(
                $"git did not answer within {Patience.TotalSeconds.ToString(CultureInfo.InvariantCulture)}s and was terminated, so the walk has nothing to be compared against.");
    }
}
