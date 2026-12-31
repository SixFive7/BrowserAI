// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using BrowserAI.Interop;

namespace BrowserAI.Tests.Harness;

/// <summary>
/// Keeps the scratch folder of a failed test, and says in the failure where it is.
/// </summary>
/// <remarks>
/// <para>
/// The folder holds each session's record, with how its browser ended, and the next run would
/// delete it with the rest of the scratch. It is moved and not copied: a move within a volume is a
/// rename, whatever the size of the browser profile in it. The move is tried again until the last
/// handle in the folder is closed, because a process that has just ended can still have some open.
/// If it never succeeds, the message says so beside the test's own failure.
/// </para>
/// <para>
/// Nothing deletes a kept folder. A gate driver copies it into the records of its run.
/// </para>
/// </remarks>
internal static class KeptOnRed
{
    /// <summary>
    /// Where kept folders go. It is outside <c>.work\test-scratch</c>, which every run clears.
    /// </summary>
    public static string Root => Path.Combine(RepositoryLayout.Root.FullName, ".work", "kept");

    /// <summary>
    /// Moves a failed test's folder under <paramref name="keptRoot"/>, and returns the exception to
    /// throw in place of <paramref name="failure"/>: the same message, and then where the folder
    /// is.
    /// </summary>
    /// <param name="folder">The test's scratch folder.</param>
    /// <param name="failure">What the test failed with. It becomes the inner exception.</param>
    /// <param name="arm">A short name for the test, which goes into the kept folder's name.</param>
    /// <param name="keptRoot">
    /// Where kept folders go, or <see langword="null"/> for <see cref="Root"/>.
    /// </param>
    public static async Task<Exception> KeepAsync(string folder, Exception failure, string arm, string? keptRoot = null)
    {
        ArgumentNullException.ThrowIfNull(failure);

        var said = await KeepAsync(folder, arm, keptRoot);

        return new InvalidOperationException($"{failure.Message}{Environment.NewLine}{Environment.NewLine}{said}", failure);
    }

    /// <summary>
    /// Moves a test's folder under <paramref name="keptRoot"/>, and returns a sentence that says
    /// where it is, or why it could not be kept. A test that passes and wants to keep its folder
    /// calls this one.
    /// </summary>
    /// <param name="folder">The test's scratch folder.</param>
    /// <param name="arm">A short name for the test, which goes into the kept folder's name.</param>
    /// <param name="keptRoot">
    /// Where kept folders go, or <see langword="null"/> for <see cref="Root"/>.
    /// </param>
    public static async Task<string> KeepAsync(string folder, string arm, string? keptRoot = null)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(arm);

        var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var parent = Path.Combine(keptRoot ?? Root, $"{stamp}-{Environment.ProcessId.ToString(CultureInfo.InvariantCulture)}-{arm}-{Guid.NewGuid().ToString("N")[..8]}");
        var destination = Path.Combine(parent, Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)));

        try
        {
            _ = Directory.CreateDirectory(parent);
            await MoveOnceReleasedAsync(folder, destination);
            return $"The arm's scratch folder is kept at '{destination}', where no reclaim reaches it. Each session folder in it holds the session's record: every close, with its reason and the browser's exit code.";
        }
        catch (Exception unkept) when (unkept is IOException or UnauthorizedAccessException or TimeoutException)
        {
            return $"The arm's scratch folder '{folder}' could not be kept at '{destination}': {unkept.GetType().Name}: {unkept.Message}";
        }
    }

    /// <summary>
    /// Renames a folder once nothing holds a file in it any more. The parent of the new name has to exist, and a
    /// folder that is not there fails at once, because no wait brings it back.
    /// </summary>
    /// <param name="from">The folder.</param>
    /// <param name="to">Its new name.</param>
    /// <param name="whenHeld">Called after every try that something in the folder stopped.</param>
    public static async Task MoveOnceReleasedAsync(string from, string to, Action? whenHeld = null)
    {
        var waited = Stopwatch.StartNew();
        string? held = null;

        while (true)
        {
            try
            {
                Directory.Move(from, to);

                if (held is not null)
                {
                    Patience.WaitedFor(held, waited.Elapsed);
                }

                return;
            }
            catch (Exception refused) when (refused is UnauthorizedAccessException or (IOException and not DirectoryNotFoundException))
            {
                // Once, because looking through a browser's profile takes a while.
                held ??= WhatIsHeldIn(from);

                if (waited.Elapsed > TestDefaults.ProcessHang)
                {
                    throw new TimeoutException($"'{from}' could not be renamed. {Patience.RanOut(held, waited.Elapsed, TestDefaults.ProcessHang)}.", refused);
                }

                whenHeld?.Invoke();
                await Task.Delay(TimeSpan.FromMilliseconds(25));
            }
        }
    }

    /// <summary>
    /// Renames a folder once no other program holds a file in it any more. A virus scanner can have a file open that
    /// was just written, and Windows renames no folder with an open file in it.
    /// </summary>
    /// <remarks>
    /// What this process has open in the folder is not waited for and ends the test. Most tests run BrowserAI in their
    /// own process, and the garbage collector can close a handle that BrowserAI forgot while a test waits. A folder that
    /// has the new name already ends the test too.
    /// </remarks>
    /// <param name="from">The folder.</param>
    /// <param name="to">Its new name.</param>
    public static Task MoveOnceOthersLetGoAsync(string from, string to) => MoveOnceReleasedAsync(from, to, () =>
    {
        if (Path.Exists(to))
        {
            throw new IOException($"'{from}' could not be renamed, because there is a '{to}'");
        }

        if (OpenInThisProcess(from) is { } open)
        {
            throw new IOException($"'{from}' could not be renamed, because this process has '{open}' open");
        }
    });

    /// <summary>
    /// Waits until no other program holds a file in a folder, for what a test or BrowserAI does with the folder next and
    /// tries once.
    /// </summary>
    /// <remarks>
    /// A rename there and back asks that, because it meets every handle in the folder. As with
    /// <see cref="MoveOnceOthersLetGoAsync"/>, what this process has open ends the test.
    /// </remarks>
    /// <param name="folder">The folder, which has its own name again afterwards.</param>
    public static async Task WaitUntilOthersLetGoAsync(string folder)
    {
        await MoveOnceOthersLetGoAsync(folder, $"{folder}.probe");
        await MoveOnceOthersLetGoAsync($"{folder}.probe", folder);
    }

    /// <summary>The folder, or something in it, that this process has open.</summary>
    private static string? OpenInThisProcess(string folder) =>
        OpenIn(folder).FirstOrDefault(static path => FileUsers.Of(path).Contains(Environment.ProcessId));

    /// <summary>What in a folder somebody has open, and who, for a sentence about a wait.</summary>
    private static string WhatIsHeldIn(string folder) =>
        OpenIn(folder).FirstOrDefault() is { } path
            ? $"'{Path.GetFileName(path)}' in '{Path.GetFileName(folder)}' held by {TestFiles.HoldersOf(path)}"
            : $"'{Path.GetFileName(folder)}' held by somebody who had let go when it was asked who";

    /// <summary>The folder and everything in it that somebody has open.</summary>
    private static IEnumerable<string> OpenIn(string folder) =>
        Directory.GetFileSystemEntries(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Append(folder)
            .Where(FileUsers.IsOpenElsewhere);
}
