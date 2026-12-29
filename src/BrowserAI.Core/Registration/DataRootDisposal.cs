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
/// What it held when the question was asked, or <c>0</c> when there was nothing to ask about.
/// </param>
/// <param name="Asked">Whether a person was asked.</param>
/// <param name="Failures">Every file and folder a removal could not delete.</param>
internal sealed record DataRootDisposalReport(
    DataRootChoice Choice,
    string DataRoot,
    long Bytes,
    bool Asked,
    IReadOnlyList<string> Failures);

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
/// <see cref="HookRegistration"/> asks only when everything an uninstall must do is done.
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

    /// <summary>
    /// The whole question. It names the directory and its size, so that the person sees what would have
    /// to be downloaded again.
    /// </summary>
    public static string Question(string dataRoot, long bytes) =>
        $"BrowserAI's data is kept separately from the program and has not been removed:\n\n"
        + $"{dataRoot}\n{Describe(bytes)} -- downloaded browsers, the index of your session directories, and the log.\n\n"
        + "Delete it as well?\n\n"
        + "No keeps it, and installing BrowserAI again finds it exactly as it is. Yes deletes it. After a new install, each browser is downloaded again the first time a session needs it. A session you made inside this folder is deleted with it, its logins included. Sessions anywhere else stay as they are.";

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
    /// <returns>What was decided.</returns>
    /// <remarks>
    /// The hook's own log lies in the data root and is open while this runs, so the caller closes it
    /// first and then calls <see cref="RemoveAsync"/>.
    /// </remarks>
    public static async Task<DataRootDisposalReport> ChooseAsync(IAppPaths paths, bool silent, Func<string, Task<bool>> ask, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(ask);
        ArgumentNullException.ThrowIfNull(logger);

        var dataRoot = paths.RootAppDir;

        if (!HoldsAnythingWorthAsking(paths))
        {
            // Nothing to ask about: the hook's own log and the registration record are all there is, and those
            // are what somebody reads after an uninstall.
            DataRootLog.NothingToDispose(logger, dataRoot);

            return new DataRootDisposalReport(DataRootChoice.Keep, dataRoot, 0, Asked: false, []);
        }

        var bytes = await BytesUnderAsync(dataRoot).ConfigureAwait(false);
        var size = Describe(bytes);
        var asked = false;

        var choice = await DecideAsync(silent, () =>
        {
            asked = true;
            return ask(Question(dataRoot, bytes));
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
    /// Through <see cref="TreeDelete"/>, which removes a junction itself and never what it points at,
    /// and names everything it could not remove. A junction inside a browser profile would otherwise
    /// empty a folder nobody named.
    /// </remarks>
    public static async Task<DataRootDisposalReport> RemoveAsync(DataRootDisposalReport decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        if (decision.Choice is DataRootChoice.Keep)
        {
            return decision;
        }

        var failures = new List<string>();

        await TreeDelete.RemoveAsync(decision.DataRoot, failures).ConfigureAwait(false);

        return decision with { Failures = failures };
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

    /// <summary>What a directory tree holds, in bytes, or <c>0</c> when it could not be measured.</summary>
    /// <remarks>
    /// Junctions are skipped, because one could lead into another tree or in a circle. A file that
    /// cannot be read is skipped too.
    /// </remarks>
    public static Task<long> BytesUnderAsync(string directory) => FileSystemThread.RunAsync(() => BytesUnderHere(directory));

    private static long BytesUnderHere(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        try
        {
            long total = 0;

            foreach (var file in FileSystemThread.Here.FilesWithSizes(directory, "*", options))
            {
                total += file.Length;
            }

            return total;
        }
#pragma warning disable CA1031 // A size that cannot be measured counts as zero, and is no reason to fail an uninstall.
        catch (Exception)
#pragma warning restore CA1031
        {
            return 0;
        }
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
    /// <summary>The data root holds nothing to ask about.</summary>
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Uninstall: the data root '{DataRoot}' holds no browser, no list of sessions and no files of a run, so nothing was asked and it stays.")]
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
}
