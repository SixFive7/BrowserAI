// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace BrowserAI.Tests.Harness;

/// <summary>What became of the installer lock in this run.</summary>
internal enum InstallerLockState
{
    /// <summary>Nothing has asked yet.</summary>
    Unread,

    /// <summary>This process took it, and lets it go when the session ends.</summary>
    Taken,

    /// <summary>
    /// It is held by a live process that this one was told about in its environment: a gate driver,
    /// or the test host that started this one.
    /// </summary>
    Declared,

    /// <summary>
    /// Another process held it for longer than the wait, so the installer tests do not run.
    /// </summary>
    NotTaken,
}

/// <summary>What to do after one reading of the lock file.</summary>
internal enum InstallerLockStep
{
    /// <summary>There is no lock: create it.</summary>
    Create,

    /// <summary>The holder this process was told about has it, and is alive.</summary>
    Covered,

    /// <summary>A holder that is gone left it behind: remove it and look again.</summary>
    Stale,

    /// <summary>Another live process has it: wait.</summary>
    Wait,
}

/// <summary>
/// The holder a lock file names. The creation time is <see langword="null"/> when the holder wrote
/// none.
/// </summary>
internal readonly record struct InstallerLockHolder(int ProcessId, long? CreatedFileTime);

/// <summary>
/// <c>.work\installer.lock</c>, which the suite holds for a whole session, because
/// <c>RealInstallerTests</c> installs a test pack on this machine. Two runs at once would share one
/// Add/Remove key, one Start Menu title and one user PATH.
/// </summary>
/// <remarks>
/// <para>
/// A holder creates the file, writes one line with its pid and creation time, and deletes the
/// file when it is done. The file of a holder that is gone is taken
/// over. A live holder is waited for, for <see cref="TestDefaults.InstallerLockWait"/> at most, and
/// after that the installer tests do not run in this session.
/// </para>
/// <para>
/// A gate driver takes the lock before it starts the test host and names itself in
/// <see cref="DeclarationVariable"/>. The host then neither waits for the lock nor lets it go. A
/// host that takes the lock does the same for the test hosts it starts.
/// </para>
/// <para>
/// There is one file for every checkout of this repository: a linked worktree uses the main
/// checkout's, because what is installed is shared by the whole machine.
/// </para>
/// </remarks>
internal static partial class InstallerLock
{
    /// <summary>The variable in which a holder names itself for the processes it starts.</summary>
    public const string DeclarationVariable = "BROWSERAI_INSTALLER_LOCK_HELD";

    public const string Title = "installer lock";

    /// <summary>
    /// How long a file that names no holder may be one that is still being written.
    /// </summary>
    private static readonly TimeSpan UnreadableGrace = TimeSpan.FromSeconds(10);

    private static readonly Lock Gate = new();
    private static InstallerLockState _state = InstallerLockState.Unread;
    private static string _detail = "not asked";
    private static InstallerLockHolder? _mine;

    public static Task<string> FilePathAsync() => LazyFilePath.Value;

    private static readonly Lazy<Task<string>> LazyFilePath = new(
        async () => Path.Combine(await WorkDirectoryAsync(), "installer.lock"),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public static InstallerLockState State
    {
        get
        {
            lock (Gate)
            {
                return _state;
            }
        }
    }

    /// <summary>Whether this run may run the installer tests.</summary>
    public static bool IsHeldForThisRun => State is InstallerLockState.Taken or InstallerLockState.Declared;

    /// <summary>What happened, in one clause, for the coverage block and the capability.</summary>
    public static string Detail
    {
        get
        {
            lock (Gate)
            {
                return _detail;
            }
        }
    }

    public static string CoverageRow
    {
        get
        {
            lock (Gate)
            {
                var word = _state switch
                {
                    InstallerLockState.Taken => "TAKEN  ",
                    InstallerLockState.Declared => "HELD   ",
                    InstallerLockState.NotTaken => "WAITED ",
                    _ => "UNREAD ",
                };

                return "  " + Title.PadRight(20) + word + "  " + _detail;
            }
        }
    }

    /// <summary>What a holder writes to name itself: its pid and its creation time.</summary>
    public static string TokenOf(InstallerLockHolder holder) =>
        holder.CreatedFileTime is { } created
            ? string.Create(CultureInfo.InvariantCulture, $"pid={holder.ProcessId} created={created}")
            : string.Create(CultureInfo.InvariantCulture, $"pid={holder.ProcessId}");

    /// <summary>
    /// The holder that a lock file's text or a declaration names, or <see langword="null"/> when it
    /// names none. The pid can be written as <c>pid=123</c> or as <c>pid 123</c>, which somebody
    /// who makes the file by hand may write.
    /// </summary>
    public static InstallerLockHolder? Parse(string? text)
    {
        if (text is null || PidPattern().Match(text) is not { Success: true } pid
            || !int.TryParse(pid.Groups["pid"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var processId))
        {
            return null;
        }

        long? created = CreatedPattern().Match(text) is { Success: true } time
            && long.TryParse(time.Groups["created"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

        return new InstallerLockHolder(processId, created);
    }

    /// <summary>
    /// What to do after one reading of the lock, as a pure function of what was read.
    /// </summary>
    /// <param name="fileText">
    /// The lock file's text, or <see langword="null"/> when there is no file.
    /// </param>
    /// <param name="declared">
    /// The declaration in this process's environment, or <see langword="null"/>.
    /// </param>
    /// <param name="isAlive">Whether a holder is a live process.</param>
    /// <param name="age">How long ago the file was last written.</param>
    public static InstallerLockStep Decide(string? fileText, string? declared, Func<InstallerLockHolder, bool> isAlive, TimeSpan age)
    {
        ArgumentNullException.ThrowIfNull(isAlive);

        if (fileText is null)
        {
            return InstallerLockStep.Create;
        }

        if (Parse(fileText) is not { } holder)
        {
            // Somebody who makes the file by hand makes it first and writes into it after that.
            return age < UnreadableGrace ? InstallerLockStep.Wait : InstallerLockStep.Stale;
        }

        if (!isAlive(holder))
        {
            return InstallerLockStep.Stale;
        }

        return Parse(declared) is { } told && told == holder
            ? InstallerLockStep.Covered
            : InstallerLockStep.Wait;
    }

    /// <summary>
    /// Takes the lock for this session, or waits for a live holder, or finds that the lock is
    /// covered. The session hook calls this once.
    /// </summary>
    public static async Task TakeAsync()
    {
        lock (Gate)
        {
            if (_state is not InstallerLockState.Unread)
            {
                return;
            }
        }

        var me = new InstallerLockHolder(Environment.ProcessId, ProcessIdentity.CreationTimeOf(Environment.ProcessId));
        var (state, detail) = await AcquireAsync(await FilePathAsync(), me, Environment.GetEnvironmentVariable(DeclarationVariable), TestDefaults.InstallerLockWait);

        if (state is InstallerLockState.Taken)
        {
            // For the test hosts this one starts. They would otherwise wait for it.
            Environment.SetEnvironmentVariable(DeclarationVariable, TokenOf(me));
        }

        lock (Gate)
        {
            _state = state;
            _mine = state is InstallerLockState.Taken ? me : null;
            _detail = detail;
        }
    }

    /// <summary>Takes one lock file, or waits for it for as long as it may.</summary>
    /// <param name="path">The lock file.</param>
    /// <param name="me">Who takes it.</param>
    /// <param name="declared">The holder this process was told about, or <see langword="null"/>.</param>
    /// <param name="patience">How long a live holder, or a file that cannot be read, removed or made, is waited out.</param>
    /// <param name="beforeRemoval">For a test: runs between the decision that a file is stale and its removal.</param>
    /// <returns>What became of it, and that in one clause.</returns>
    /// <remarks>
    /// Each look is made with <c>installer.lock.guard</c> open for nobody else. Without that, two looks can both find
    /// one stale file, and the second then removes the file the first has just made, so both have the lock.
    /// </remarks>
    internal static async Task<(InstallerLockState State, string Detail)> AcquireAsync(
        string path,
        InstallerLockHolder me,
        string? declared,
        TimeSpan patience,
        Func<Task>? beforeRemoval = null)
    {
        var clock = Stopwatch.StartNew();
        var waited = false;

        while (true)
        {
            string why;
            var pause = TimeSpan.FromMilliseconds(200);

            try
            {
                _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);

                await using var guard = new FileStream(path + ".guard", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 1, FileOptions.Asynchronous);

                var (text, age) = await ReadAsync(path);

                switch (Decide(text, declared, IsAlive, age))
                {
                    case InstallerLockStep.Covered:
                        return (InstallerLockState.Declared, $"held by {declared}, alive, the holder named in {DeclarationVariable}: this run neither waited for it nor lets it go");

                    case InstallerLockStep.Wait:
                        why = $"'{text!.Trim()}' held {path}";
                        pause = TimeSpan.FromSeconds(2);
                        break;

                    case var step:
                        if (step is InstallerLockStep.Stale)
                        {
                            await (beforeRemoval?.Invoke() ?? Task.CompletedTask);
                            File.Delete(path);
                        }

                        await CreateAsync(path, me);

                        return (InstallerLockState.Taken, $"taken by this run ({TokenOf(me)}){(waited ? " after waiting for another holder" : string.Empty)}, and let go when the session ends: {path}");
                }
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Another look has the guard, or the file cannot be read, removed or made.
                why = $"{path} could not be taken ({failure.Message})";
            }

            if (clock.Elapsed >= patience)
            {
                return (InstallerLockState.NotTaken, $"{why} for the whole of the suite's wait, so the installer arms do not run in this session");
            }

            waited = true;
            await Task.Delay(pause);
        }
    }

    /// <summary>Lets go of the lock when this run took it.</summary>
    /// <remarks>Without the guard: while this process lives, nobody else touches its file.</remarks>
    public static async Task ReleaseAsync()
    {
        InstallerLockHolder? mine;

        lock (Gate)
        {
            mine = _state is InstallerLockState.Taken ? _mine : null;
        }

        if (mine is null)
        {
            return;
        }

        var path = await FilePathAsync();

        try
        {
            // Only a file that still names this process: another holder's file must stay.
            if (Parse((await ReadAsync(path)).Text) == mine)
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static bool IsAlive(InstallerLockHolder holder)
    {
        if (holder.CreatedFileTime is { } created)
        {
            return ProcessIdentity.IsAlive(holder.ProcessId, created);
        }

        try
        {
            _ = ProcessIdentity.CreationTimeOf(holder.ProcessId);
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// The <c>.work</c> folder of the main checkout, also from a linked worktree.
    /// </summary>
    private static async Task<string> WorkDirectoryAsync()
    {
        var root = RepositoryLayout.Root.FullName;
        var dotGit = Path.Combine(root, ".git");

        try
        {
            // A linked worktree's .git is a file that names its git directory, and the `commondir`
            // file there names the main one.
            if (File.Exists(dotGit)
                && (await File.ReadAllTextAsync(dotGit)).Trim() is { } pointer
                && pointer.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
            {
                var gitDirectory = Path.GetFullPath(pointer["gitdir:".Length..].Trim(), root);
                var commonFile = Path.Combine(gitDirectory, "commondir");

                if (File.Exists(commonFile)
                    && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(
                        Path.GetFullPath((await File.ReadAllTextAsync(commonFile)).Trim(), gitDirectory))) is { Length: > 0 } main)
                {
                    root = main;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return Path.Combine(root, ".work");
    }

    /// <summary>A lock file's text and age. The text is <see langword="null"/> when there is no file.</summary>
    private static async Task<(string? Text, TimeSpan Age)> ReadAsync(string path)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            return (await reader.ReadToEndAsync(), DateTime.UtcNow - File.GetLastWriteTimeUtc(path));
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException)
        {
            return (null, TimeSpan.Zero);
        }
    }

    /// <summary>Makes the lock file. It fails when there is one, which only somebody without the guard can have made.</summary>
    private static async Task CreateAsync(string path, InstallerLockHolder me)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);

        await stream.WriteAsync(Encoding.UTF8.GetBytes(string.Create(
            CultureInfo.InvariantCulture,
            $"holder=suite {TokenOf(me)} at={DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}\n")));
    }

    [GeneratedRegex(@"\bpid(?:=|\s)(?<pid>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex PidPattern();

    [GeneratedRegex(@"\bcreated=(?<created>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex CreatedPattern();
}
