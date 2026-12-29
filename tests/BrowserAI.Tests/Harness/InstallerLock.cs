// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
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
/// A holder creates the file with <c>FileMode.CreateNew</c>, writes one line with its pid and
/// creation time, and deletes the file when it is done. The file of a holder that is gone is taken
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
            // A holder creates the file and then writes into it, so for a moment the file names
            // nobody. Removing it then would take the lock away from a holder that thinks it has
            // it.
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
        var declared = Environment.GetEnvironmentVariable(DeclarationVariable);
        var deadline = DateTime.UtcNow + TestDefaults.InstallerLockWait;
        var waited = false;

        while (true)
        {
            var (text, busy, age) = await TryReadAsync();

            if (busy)
            {
                // Its holder has it open for writing right now.
                await Task.Delay(TimeSpan.FromMilliseconds(200));
                continue;
            }

            switch (Decide(text, declared, IsAlive, age))
            {
                case InstallerLockStep.Covered:
                    Settle(InstallerLockState.Declared, null, $"held by {declared}, alive, the holder named in {DeclarationVariable}: this run neither waited for it nor lets it go");
                    return;

                case InstallerLockStep.Create:
                    if (await TryCreateAsync(me))
                    {
                        // For the test hosts this one starts. They would otherwise wait for it.
                        Environment.SetEnvironmentVariable(DeclarationVariable, TokenOf(me));
                        Settle(
                            InstallerLockState.Taken,
                            me,
                            $"taken by this run ({TokenOf(me)}){(waited ? " after waiting for another holder" : string.Empty)}, and let go when the session ends: {await FilePathAsync()}");
                        return;
                    }

                    continue;

                case InstallerLockStep.Stale:
                    await TryRemoveIfStillAsync(text!);
                    continue;

                default:
                    if (DateTime.UtcNow >= deadline)
                    {
                        Settle(
                            InstallerLockState.NotTaken,
                            null,
                            $"'{text!.Trim()}' held {await FilePathAsync()} for the whole of the suite's wait, so the installer arms do not run in this session");
                        return;
                    }

                    waited = true;
                    await Task.Delay(TimeSpan.FromSeconds(2));
                    continue;
            }
        }
    }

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

        // Only a file that still names this process: another holder's file must stay.
        if (await TryReadAsync() is ({ } text, false, _) && Parse(text) == mine)
        {
            await TryRemoveIfStillAsync(text);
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

    private static void Settle(InstallerLockState state, InstallerLockHolder? mine, string detail)
    {
        lock (Gate)
        {
            _state = state;
            _mine = mine;
            _detail = detail;
        }
    }

    /// <summary>
    /// The lock file's text and age. The text is <see langword="null"/> when there is no file, and
    /// busy means that it could not be opened right now.
    /// </summary>
    private static async Task<(string? Text, bool Busy, TimeSpan Age)> TryReadAsync()
    {
        try
        {
            await using var stream = new FileStream(await FilePathAsync(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            var text = await reader.ReadToEndAsync();

            return (text, false, DateTime.UtcNow - File.GetLastWriteTimeUtc(await FilePathAsync()));
        }
        catch (FileNotFoundException)
        {
            return (null, false, TimeSpan.Zero);
        }
        catch (DirectoryNotFoundException)
        {
            return (null, false, TimeSpan.Zero);
        }
        catch (IOException)
        {
            return (null, true, TimeSpan.Zero);
        }
    }

    private static async Task<bool> TryCreateAsync(InstallerLockHolder me)
    {
        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(await FilePathAsync())!);

            await using var stream = new FileStream(await FilePathAsync(), FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            var line = string.Create(
                CultureInfo.InvariantCulture,
                $"holder=suite {TokenOf(me)} at={DateTime.UtcNow:yyyy-MM-ddTHH:mm:ssZ}\n");

            await stream.WriteAsync(Encoding.UTF8.GetBytes(line));
            return true;
        }
        catch (IOException)
        {
            // Another process created it after the read.
            return false;
        }
    }

    private static async Task TryRemoveIfStillAsync(string text)
    {
        try
        {
            if (await TryReadAsync() is ({ } now, false, _) && now == text)
            {
                File.Delete(await FilePathAsync());
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex(@"\bpid(?:=|\s)(?<pid>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex PidPattern();

    [GeneratedRegex(@"\bcreated=(?<created>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex CreatedPattern();
}
