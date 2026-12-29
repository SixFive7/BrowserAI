// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Globalization;
using BrowserAI.Hosting;
using BrowserAI.Interop;
using BrowserAI.Runtime;
using Microsoft.Extensions.Logging;

namespace BrowserAI.Registration;

/// <summary>What an uninstall decided about the data root.</summary>
internal enum DataRootChoice
{
    /// <summary>It stays: the default, and the answer whenever nobody could be asked.</summary>
    Keep,

    /// <summary>The person asked for it to go.</summary>
    Remove,
}

/// <summary>What the uninstall hook did about the data root, for the log and the suite.</summary>
/// <param name="Choice">Keep or remove.</param>
/// <param name="DataRoot">The directory the question was about.</param>
/// <param name="Bytes">
/// What was read of it when the question was asked, or <c>0</c> when there was nothing to ask about.
/// </param>
/// <param name="Asked">Whether a person was asked.</param>
/// <param name="Failures">Every file and folder a removal could not delete.</param>
internal sealed record DataRootDisposalReport(
    DataRootChoice Choice,
    string DataRoot,
    long Bytes,
    bool Asked,
    IReadOnlyList<string> Failures)
{
    /// <summary>The folders in which a removal left something behind, usually none.</summary>
    public IReadOnlyList<string> LeftIn { get; init; } = [];
}

/// <summary>
/// The one question an uninstall asks: whether BrowserAI's data goes with the program. Velopack
/// removes the install root only and knows nothing of the data root.
/// </summary>
/// <remarks>
/// <para>
/// Everything that cannot ask keeps the data: a silent uninstall, a parent that cannot be read, a
/// dialog that fails. Data that stays can be deleted by hand, and data that went cannot be brought
/// back.
/// </para>
/// <para>
/// It runs inside the uninstall hook, which Velopack ends after 60 seconds. So
/// <see cref="HookRegistration"/> asks only when everything an uninstall must do is done, the question
/// waits no longer than leaves time for the deletion, and the data root is moved aside in one step
/// before it is deleted. A hook that is ended during the deletion leaves nothing half deleted under the
/// data root's own name, and the next background deletes the rest (<see cref="FinishAsync"/>).
/// </para>
/// </remarks>
internal static class DataRootDisposal
{
    /// <summary>The title of the window that asks.</summary>
    public const string PromptTitle = "Uninstalling BrowserAI";

    /// <summary>Whether the uninstall that started this hook was a silent one.</summary>
    /// <param name="parentCommandLine">
    /// What started this process, or <see langword="null"/> when that could not be read.
    /// </param>
    /// <returns>Whether nobody is there to answer.</returns>
    /// <remarks>
    /// <para>
    /// Only the parent's command line tells: Velopack 1.2 passes the hook nothing about it. A command
    /// line that could not be read counts as silent, because the other answer puts a window on
    /// somebody's screen and waits for it.
    /// </para>
    /// <para>
    /// Whole arguments are compared, because <c>-s</c> also occurs inside paths.
    /// </para>
    /// </remarks>
    public static bool IsSilent(string? parentCommandLine)
    {
        if (parentCommandLine is not { Length: > 0 })
        {
            return true;
        }

        foreach (var token in parentCommandLine.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var bare = token.Trim('"');

            if (bare.Equals("--silent", StringComparison.OrdinalIgnoreCase) || bare.Equals("-s", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>What stands between a data root's name and an id in the name of a folder that it is deleted from.</summary>
    public const string SetAsideMark = ".deleting-";

    /// <summary>A new folder beside a data root, for what a person said yes to.</summary>
    /// <remarks>
    /// The name is the record of that yes. The data gets it in the same step in which it is moved, and nobody else
    /// gives a folder this name with an id behind it, so what has it can be deleted later without a question.
    /// </remarks>
    private static string NewSetAsideFor(string dataRoot) =>
        Path.TrimEndingDirectorySeparator(dataRoot) + SetAsideMark + Guid.CreateVersion7().ToString("N");

    /// <summary>The folders beside a data root that an uninstall moved aside and that are still there.</summary>
    private static IReadOnlyList<string> SetAsideHere(string dataRoot)
    {
        var root = Path.TrimEndingDirectorySeparator(dataRoot);

        if (Path.GetDirectoryName(root) is not { } parent)
        {
            return [];
        }

        var name = Path.GetFileName(root) + SetAsideMark;

        return [.. FileSystemThread.Here.Directories(parent).Where(folder =>
            Path.GetFileName(folder) is var found
            && found.StartsWith(name, StringComparison.OrdinalIgnoreCase)
            && Guid.TryParseExact(found.AsSpan(name.Length), "N", out _))];
    }

    /// <summary>
    /// How long the question may wait for an answer: what is left of Velopack's 60 s after
    /// <see cref="ProcessBounds.DataRootRemovalReserve"/> and <see cref="ProcessBounds.HookMargin"/>, or
    /// nothing when that is too short to read a question and answer it.
    /// </summary>
    /// <param name="elapsed">How long the hook has run.</param>
    public static TimeSpan PatienceAfter(TimeSpan elapsed)
    {
        var left = ProcessBounds.VelopackUninstallHookLimit - elapsed - ProcessBounds.HookMargin - ProcessBounds.DataRootRemovalReserve;

        return left >= ProcessBounds.DataRootQuestionLeast ? left : TimeSpan.Zero;
    }

    /// <summary>
    /// The whole question. It names the directory and its size, so that the person sees what would have
    /// to be downloaded again, and how long it waits.
    /// </summary>
    public static string Question(string dataRoot, string size, TimeSpan patience) =>
        $"BrowserAI's data is kept separately from the program and has not been removed:\n\n"
        + $"{dataRoot}\n{size} -- downloaded browsers, the index of your session directories, and the log.\n\n"
        + "Delete it as well?\n\n"
        + "No keeps it, and installing BrowserAI again finds it exactly as it is. Yes deletes it. After a new install, each browser is downloaded again the first time a session needs it. A session you made inside this folder is deleted with it, its logins included. Sessions anywhere else stay as they are, except one inside BrowserAI's program folder, which goes with the program.\n\n"
        + string.Create(CultureInfo.InvariantCulture, $"Without an answer in {Math.Floor(patience.TotalSeconds):0} seconds it is kept.");

    /// <summary>What the person who asked for the deletion is told when something is left.</summary>
    /// <param name="folder">The folder that is left.</param>
    public static string LeftBehind(string folder) =>
        $"BrowserAI could not delete all of its data, because another program has a part of it open. What is left is in:\n\n{folder}\n\n"
        + "Close that program, and delete the folder in Explorer. It can hold the logins of a session you made inside it.";

    /// <summary>
    /// Keep or remove. A function of its own, so that a test reaches it without a real uninstall.
    /// </summary>
    /// <param name="silent">Whether the uninstall is silent.</param>
    /// <param name="ask">Asks the question. Never called when <paramref name="silent"/>.</param>
    /// <returns>What to do.</returns>
    public static async Task<DataRootChoice> DecideAsync(bool silent, Func<Task<bool>> ask)
    {
        ArgumentNullException.ThrowIfNull(ask);

        return !silent && await ask().ConfigureAwait(false) ? DataRootChoice.Remove : DataRootChoice.Keep;
    }

    /// <summary>Asks and decides, and removes nothing.</summary>
    /// <param name="paths">The data paths.</param>
    /// <param name="silent">Whether the uninstall is silent.</param>
    /// <param name="ask">
    /// Given the question, answers whether the person said yes. The product passes
    /// <see cref="UserPrompt.AskYesNoAsync"/>.
    /// </param>
    /// <param name="logger">Where the decision is recorded.</param>
    /// <param name="patience">
    /// How long the answer may take, read just before the question (<see cref="PatienceAfter"/>). Nobody is
    /// asked when that is nothing.
    /// </param>
    /// <param name="clock">The clock the wait runs on, or <see langword="null"/> for the PC's.</param>
    /// <returns>What was decided.</returns>
    /// <remarks>
    /// The hook's own log lies in the data root and is open while this runs, so the caller closes it
    /// first and then calls <see cref="RemoveAsync"/>.
    /// </remarks>
    public static async Task<DataRootDisposalReport> ChooseAsync(IAppPaths paths, bool silent, Func<string, Task<bool>> ask, ILogger logger, Func<TimeSpan> patience, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(patience);

        var dataRoot = paths.RootAppDir;

        if (!HoldsAnythingWorthAsking(paths))
        {
            // Nothing to ask about: the hook's own log and the registration record are all there is, and those
            // are what somebody reads after an uninstall.
            DataRootLog.NothingToDispose(logger, dataRoot);

            return new DataRootDisposalReport(DataRootChoice.Keep, dataRoot, 0, Asked: false, []);
        }

        // A size that cannot be measured is no reason to fail an uninstall.
        var weight = await FileSystemThread.RunAsync(() => FolderWeight.Here(dataRoot)).ConfigureAwait(false);
        var bytes = weight?.Bytes ?? 0;
        var size = weight switch
        {
            { AreAll: true } => Describe(bytes),
            { Bytes: > 0 } => "at least " + Describe(bytes),
            _ => "size unknown",
        };
        var asked = false;
        var wait = patience();

        if (!silent && wait <= TimeSpan.Zero)
        {
            DataRootLog.NoTimeToAsk(logger, dataRoot, size);

            return new DataRootDisposalReport(DataRootChoice.Keep, dataRoot, bytes, Asked: false, []);
        }

        var choice = await DecideAsync(silent, async () =>
        {
            asked = true;

            try
            {
                return await ask(Question(dataRoot, size, wait)).WaitAsync(wait, clock ?? TimeProvider.System).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The window goes with this process.
                DataRootLog.NotAnswered(logger, wait.TotalSeconds);
                return false;
            }
        }).ConfigureAwait(false);

        if (choice is DataRootChoice.Keep)
        {
            DataRootLog.Kept(logger, dataRoot, size, silent, asked);
        }
        else
        {
            DataRootLog.Removing(logger, dataRoot, size);
        }

        return new DataRootDisposalReport(choice, dataRoot, bytes, asked, []);
    }

    /// <summary>
    /// Carries out a <see cref="DataRootChoice.Remove"/>, and does nothing for a
    /// <see cref="DataRootChoice.Keep"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The data root is moved aside first, which is one step, so that a hook that is ended meanwhile does
    /// not leave half a data root that a later install takes for its own. Windows refuses that move while a
    /// program has something open inside. Then each folder and file directly in it is moved by itself, and what
    /// is in use stays whole where it is.
    /// </para>
    /// <para>
    /// Whoever asked for the deletion hears what stays before the rest is deleted, because that can take all the
    /// time that the hook has left.
    /// </para>
    /// <para>
    /// Through <see cref="TreeDelete"/>, which removes a junction itself and never what it points at,
    /// and names everything it could not remove. A junction inside a browser profile would otherwise
    /// empty a folder nobody named. A session inside the data root goes too: <see cref="Question"/> says so, and the
    /// person said yes.
    /// </para>
    /// </remarks>
    /// <param name="decision">What was decided.</param>
    /// <param name="tell">Told of a folder in which something is left, or <see langword="null"/>.</param>
    /// <param name="delete">Deletes a tree, or <see langword="null"/> for <see cref="TreeDelete.RemoveWithSessionsAsync"/>. A test hands another.</param>
    public static async Task<DataRootDisposalReport> RemoveAsync(DataRootDisposalReport decision, Func<string, Task>? tell = null, Func<string, List<string>, Task>? delete = null)
    {
        ArgumentNullException.ThrowIfNull(decision);

        if (decision.Choice is DataRootChoice.Keep)
        {
            return decision;
        }

        tell ??= static _ => Task.CompletedTask;
        delete ??= TreeDelete.RemoveWithSessionsAsync;

        var aside = NewSetAsideFor(decision.DataRoot);
        var failures = new List<string>();
        var left = new List<string>();

        try
        {
            // A program that only passes through, such as a scanner, is waited out.
            await FileSystemThread.WaitOutABusyDestinationAsync(() => FileSystemThread.MoveDirectoryAsync(decision.DataRoot, aside), ProcessBounds.DataRootMovePatience).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            if (await FileSystemThread.RunAsync(() => MoveInPartsHere(decision.DataRoot, aside, failures)).ConfigureAwait(false))
            {
                left.Add(decision.DataRoot);
            }
        }

        var told = left.Count > 0 ? tell(decision.DataRoot) : Task.CompletedTask;

        await delete(aside, failures).ConfigureAwait(false);
        await told.ConfigureAwait(false);

        if (Directory.Exists(aside))
        {
            left.Add(aside);
            await tell(aside).ConfigureAwait(false);
        }

        return decision with { Failures = failures, LeftIn = left };
    }

    /// <summary>
    /// Moves aside what can be moved of a data root that a program has something open in, and answers whether
    /// something stays. Inside an item on the file-system thread.
    /// </summary>
    private static bool MoveInPartsHere(string dataRoot, string aside, List<string> failures)
    {
        try
        {
            _ = FileSystemThread.Here.CreateDirectory(aside);

            foreach (var entry in FileSystemThread.Here.Entries(dataRoot, int.MaxValue))
            {
                MoveOne(entry, Path.Combine(aside, entry.Name), failures);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            failures.Add($"  {dataRoot}\\: {failure.Message}");
        }

        if (failures.Count > 0)
        {
            return true;
        }

        // Empty now. A program that has only the folder itself open keeps nothing of the person's there.
        TreeDelete.RemoveHere(dataRoot, failures);
        return false;
    }

    private static void MoveOne(FileSystemInfo entry, string to, List<string> failures)
    {
        try
        {
            if (entry is DirectoryInfo)
            {
                FileSystemThread.Here.MoveDirectory(entry.FullName, to);
            }
            else
            {
                FileSystemThread.Here.MoveFile(entry.FullName, to, overwrite: false);
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            failures.Add($"  {entry.FullName}: {failure.Message}");
        }
    }

    /// <summary>Deletes what an uninstall moved aside and did not get to delete, and nothing else beside the data root.</summary>
    /// <param name="dataRoot">The data root, which itself is not touched.</param>
    /// <param name="logger">Where it reports.</param>
    public static async Task FinishAsync(string dataRoot, ILogger logger)
    {
        foreach (var aside in await FileSystemThread.RunAsync(() => SetAsideHere(dataRoot)).ConfigureAwait(false))
        {
            var failures = new List<string>();

            await TreeDelete.RemoveWithSessionsAsync(aside, failures).ConfigureAwait(false);

            DataRootLog.Finished(logger, aside, failures.Count);
        }
    }

    /// <summary>
    /// Whether the data root holds anything a person would mind losing: browsers, the session index or
    /// a run's files. The folder itself always exists, because the hook's log is in it.
    /// </summary>
    public static bool HoldsAnythingWorthAsking(IAppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        return Directory.Exists(paths.BrowsersDirectory)
            || Directory.Exists(paths.IndexDirectory)
            || Directory.Exists(paths.InstanceRoot);
    }

    /// <summary>The size as the question states it.</summary>
    private static string Describe(long bytes) => bytes switch
    {
        <= 0 => "empty",
        < 1024L * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:F0} KB"),
        < 1024L * 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):F1} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024 * 1024):F2} GB"),
    };
}

/// <summary>The log messages about the data root at an uninstall.</summary>
internal static partial class DataRootLog
{
    /// <summary>The data root holds nothing to ask about. The folder is there, because this log is in it.</summary>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Uninstall: the data root '{DataRoot}' holds no browsers, no sessions and no list of them, only the log and the records, so nobody is asked and it stays.")]
    public static partial void NothingToDispose(ILogger logger, string dataRoot);

    /// <summary>The data root stays.</summary>
    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Information,
        Message = "Uninstall: keeping BrowserAI's data root '{DataRoot}' ({Size}). silent={Silent} asked={Asked}. Installing BrowserAI again finds it as it is; delete it by hand to reclaim the space.")]
    public static partial void Kept(ILogger logger, string dataRoot, string size, bool silent, bool asked);

    /// <summary>The data root is about to be deleted.</summary>
    /// <remarks>
    /// Written before the deletion, because this log goes with it. What the deletion did goes into the
    /// installer's own log.
    /// </remarks>
    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Information,
        Message = "Uninstall: removing BrowserAI's data root '{DataRoot}' ({Size}) at the user's request. This log is inside it and goes with it.")]
    public static partial void Removing(ILogger logger, string dataRoot, string size);

    /// <summary>The hook has too little time left for a question.</summary>
    [LoggerMessage(
        EventId = 4,
        Level = LogLevel.Warning,
        Message = "Uninstall: keeping BrowserAI's data root '{DataRoot}' ({Size}) without a question, because the steps before it left too little of the time Velopack gives. Delete it by hand to reclaim the space.")]
    public static partial void NoTimeToAsk(ILogger logger, string dataRoot, string size);

    /// <summary>Nobody answered in time.</summary>
    [LoggerMessage(
        EventId = 5,
        Level = LogLevel.Information,
        Message = "Uninstall: nobody answered whether the data goes within {Seconds:0} s, so it is kept.")]
    public static partial void NotAnswered(ILogger logger, double seconds);

    /// <summary>What an earlier uninstall moved aside was deleted.</summary>
    [LoggerMessage(
        EventId = 6,
        Level = LogLevel.Information,
        Message = "The data that an earlier uninstall was asked to delete and did not finish was deleted from '{Directory}'. Left behind: {Left} files and folders.")]
    public static partial void Finished(ILogger logger, string directory, int left);
}
