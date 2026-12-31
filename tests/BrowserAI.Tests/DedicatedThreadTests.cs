// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using System.Globalization;
using BrowserAI.Runtime;
using BrowserAI.Sessions;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// A thread of its own that runs queued work for callers that await it, and the file-system thread built on it.
/// </summary>
internal sealed class DedicatedThreadTests
{
    /// <summary>
    /// Each item takes a number when it runs. The results themselves say nothing about the order, because
    /// <c>Task.WhenAll</c> hands them back in the order of the tasks.
    /// </summary>
    [Test]
    public async Task WorkRunsOnTheThreadOfItsOwnInTheOrderItWasHandedOver()
    {
        using var thread = new DedicatedThread("dedicated-thread-order");
        var caller = Environment.CurrentManagedThreadId;
        var ran = 0;

        var runs = Enumerable.Range(0, 50)
            .Select(index => thread.RunAsync(() => (Index: index, Ran: Interlocked.Increment(ref ran) - 1, Thread: Environment.CurrentManagedThreadId)))
            .ToList();

        var results = await Task.WhenAll(runs).WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(string.Join(",", results.Select(static result => result.Ran))).IsEqualTo(string.Join(",", results.Select(static result => result.Index)));
        await Assert.That(results.Select(static result => result.Thread).Distinct().Count()).IsEqualTo(1);
        await Assert.That(results[0].Thread).IsNotEqualTo(caller);
    }

    [Test]
    public async Task AFailureReachesItsCallerAndTheThreadRunsTheNextItem()
    {
        using var thread = new DedicatedThread("dedicated-thread-failure");

        var failing = thread.RunAsync(static () => throw new InvalidOperationException("the item's own failure"));
        var next = thread.RunAsync(static () => 7);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => failing.WaitAsync(TestDefaults.InProcessHang));

        await Assert.That(failure!.Message).IsEqualTo("the item's own failure");
        await Assert.That(await next.WaitAsync(TestDefaults.InProcessHang)).IsEqualTo(7);
    }

    /// <summary>
    /// A caller's code that continued on the thread would hold it for every other caller. Without
    /// <c>TaskCreationOptions.RunContinuationsAsynchronously</c> that happens only when a continuation is registered
    /// before the item completes, so one hand-over mostly passes: this makes two hundred and also reads the option
    /// itself.
    /// </summary>
    [Test]
    public async Task AnAwaitingCallerContinuesOffTheThread()
    {
        using var thread = new DedicatedThread("dedicated-thread-continuation");

        var first = thread.RunAsync(static () => Environment.CurrentManagedThreadId);
        var options = first.CreationOptions;
        _ = await first.WaitAsync(TestDefaults.InProcessHang);

        var landedOnTheThreadAt = 0;

        for (var handOver = 1; handOver <= 200 && landedOnTheThreadAt is 0; handOver++)
        {
            var worker = await thread.RunAsync(static () => Environment.CurrentManagedThreadId).WaitAsync(TestDefaults.InProcessHang);

            // Where the continuation of the await above ran.
            if (Environment.CurrentManagedThreadId == worker)
            {
                landedOnTheThreadAt = handOver;
            }
        }

        // Off whichever thread this is, so a continuation that landed on the thread lets it go.
        await Task.Yield();

        using (Assert.Multiple())
        {
            await Assert.That(landedOnTheThreadAt).IsEqualTo(0);
            await Assert.That(options & TaskCreationOptions.RunContinuationsAsynchronously).IsEqualTo(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    [Test]
    public async Task AnItemHandedOverFromTheThreadRunsAtOnce()
    {
        using var thread = new DedicatedThread("dedicated-thread-inline");

        var (ranAtOnce, inner) = await thread.RunAsync(() =>
        {
            var inner = thread.RunAsync(static () => 3);

            // Queued behind the item that is running, it would wait for itself.
            return (inner.IsCompletedSuccessfully, inner);
        }).WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(ranAtOnce).IsTrue();
        await Assert.That(await inner).IsEqualTo(3);
    }

    /// <summary>
    /// A thousand items, so that most of them are still queued when <c>Complete</c> is called; a single one would have
    /// left the queue by then.
    /// </summary>
    [Test]
    public async Task ACompletedThreadRunsWhatItHoldsEndsAndRefusesMoreWork()
    {
        var thread = new DedicatedThread("dedicated-thread-complete");

        var held = Enumerable.Range(0, 1000).Select(index => thread.RunAsync(() => index)).ToList();
        thread.Complete();

        var results = await Task.WhenAll(held).WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(results.Length).IsEqualTo(1000);
        await thread.Ended.WaitAsync(TestDefaults.InProcessHang);
        _ = Assert.Throws<ObjectDisposedException>(() => _ = thread.RunAsync(static () => 2));

        // A second end changes nothing.
        thread.Complete();
        thread.Dispose();
    }

    [Test]
    public async Task TheCallsTheBanKeepsOnTheFileSystemThreadRefuseACallerOnAnyOtherThread()
    {
        using var scratch = await ScratchDirectory.CreateAsync("file-system-thread-refusal");
        var directory = Path.Combine(scratch.Path, "made-here");

        await Assert.That(FileSystemThread.IsCurrent).IsFalse();
        _ = Assert.Throws<InvalidOperationException>(() => _ = FileSystemThread.Here.CreateDirectory(directory));
        _ = Assert.Throws<InvalidOperationException>(() => FileSystemThread.Here.CreatePrivateDirectory(directory));
        await Assert.That(Directory.Exists(directory)).IsFalse();
        _ = Assert.Throws<InvalidOperationException>(() => _ = FileSystemThread.Here.Entries(scratch.Path, 1));

        var (onTheThread, exists) = await FileSystemThread.RunAsync(() => (FileSystemThread.IsCurrent, FileSystemThread.Here.CreateDirectory(directory).Exists))
            .WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(onTheThread).IsTrue();
        await Assert.That(exists).IsTrue();
    }

    /// <summary>
    /// A walk through every folder below one meets a link sooner or later, and two that lead up have no end. The refusal
    /// stands at the one door to every listing, so a new walk meets it in its first test.
    /// </summary>
    [Test]
    public async Task AWalkOfEveryDepthThatFollowsLinksIsRefused()
    {
        using var scratch = await ScratchDirectory.CreateAsync("file-system-thread-links");
        await File.WriteAllTextAsync(Path.Combine(scratch.Path, "one.txt"), "one");

        Func<EnumerationOptions, object?>[] walks =
        [
            options => FileSystemThread.Here.Files(scratch.Path, "*", options),
            options => FileSystemThread.Here.FirstFile(scratch.Path, "*", options),
        ];

        foreach (var walk in walks)
        {
            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => FileSystemThread.RunAsync(() => walk(new() { RecurseSubdirectories = true })));

            EnumerationOptions[] taken =
            [
                new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint },
                new() { RecurseSubdirectories = true, MaxRecursionDepth = 3 },
                new(),
            ];

            foreach (var options in taken)
            {
                await Assert.That(await FileSystemThread.RunAsync(() => walk(options)).WaitAsync(TestDefaults.InProcessHang)).IsNotNull();
            }
        }
    }

    [Test]
    public async Task EveryAsynchronousMemberMakesItsCallOnTheFileSystemThread()
    {
        using var scratch = await ScratchDirectory.CreateAsync("file-system-thread-members");
        var directory = Path.Combine(scratch.Path, "a");
        var renamed = Path.Combine(scratch.Path, "b");
        var file = Path.Combine(renamed, "one.txt");
        var moved = Path.Combine(renamed, "two.txt");

        // Each of these members tries once, and a virus scanner can have open what was just made.
        _ = await FileSystemThread.CreateDirectoryAsync(directory).WaitAsync(TestDefaults.InProcessHang);
        await KeptOnRed.WaitUntilOthersLetGoAsync(directory);
        await FileSystemThread.MoveDirectoryAsync(directory, renamed).WaitAsync(TestDefaults.InProcessHang);
        await File.WriteAllTextAsync(file, "one");
        await KeptOnRed.WaitUntilOthersLetGoAsync(renamed);
        await FileSystemThread.MoveFileAsync(file, moved, overwrite: false).WaitAsync(TestDefaults.InProcessHang);

        var listed = await FileSystemThread.RunAsync(() => FileSystemThread.Here.Files(renamed)).WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(listed).IsEquivalentTo([moved]);
        await Assert.That(await FileSystemThread.RunAsync(() => FileSystemThread.Here.Entries(scratch.Path, 1).Single().FullName).WaitAsync(TestDefaults.InProcessHang)).IsEqualTo(renamed);

        await KeptOnRed.WaitUntilOthersLetGoAsync(renamed);
        await FileSystemThread.DeleteFileAsync(moved).WaitAsync(TestDefaults.InProcessHang);
        await KeptOnRed.WaitUntilOthersLetGoAsync(renamed);
        await FileSystemThread.DeleteEmptyDirectoryAsync(renamed).WaitAsync(TestDefaults.InProcessHang);

        await Assert.That(Directory.Exists(renamed)).IsFalse();
    }

    /// <summary>
    /// Windows refuses a rename over a file that somebody has open, with one of two errors. That a record's writer uses
    /// this move is held by <c>HouseRuleTests.EveryMoveIntoPlaceWaitsOutAHolderOfTheFileItReplaces</c>.
    /// </summary>
    [Test]
    public async Task AMoveIntoPlaceWaitsOutAHolderOfTheFileItReplacesAndAnswersAnyOtherFailureAtOnce()
    {
        // The two refusals a file somebody holds gives a rename over it, then the move.
        var refusals = new Queue<Exception>(
        [
            new UnauthorizedAccessException("Access to the path is denied."),
            new IOException("The process cannot access the file because it is being used by another process.", unchecked((int)0x80070020)),
        ]);
        var tries = 0;

        await FileSystemThread.WaitOutABusyDestinationAsync(() =>
        {
            tries++;
            return refusals.TryDequeue(out var refusal) ? Task.FromException(refusal) : Task.CompletedTask;
        }, TestDefaults.InProcessHang).WaitAsync(TestDefaults.ProcessHang);

        await Assert.That(tries).IsEqualTo(3);

        // Without a budget of its own the caller gets the program's. A refusal is an answer then only when this thread stood
        // still for all of it.
        var began = Stopwatch.StartNew();
        var refused = false;

        try
        {
            await FileSystemThread.WaitOutABusyDestinationAsync(() =>
            {
                var first = !refused;

                refused = true;
                return first ? Task.FromException(new UnauthorizedAccessException("Access to the path is denied.")) : Task.CompletedTask;
            }).WaitAsync(TestDefaults.InProcessHang);
        }
        catch (UnauthorizedAccessException) when (began.Elapsed >= SessionTimes.RenameBudget)
        {
            await (TestContext.Current?.OutputWriter.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"The program's own budget of {SessionTimes.RenameBudget.TotalSeconds:F0} s was over after one try, {began.Elapsed.TotalSeconds:F1} s in. That a second try follows was not tested in this run.")) ?? Task.CompletedTask);
        }

        // Anything else is not a holder passing through, and is the answer at once.
        var once = 0;

        _ = await Assert.ThrowsAsync<FileNotFoundException>(() => FileSystemThread.WaitOutABusyDestinationAsync(() =>
        {
            once++;
            return Task.FromException(new FileNotFoundException("The file written beside the record is not there."));
        }));

        await Assert.That(once).IsEqualTo(1);

        // A holder that stays is waited for as long as the caller says, and is then the answer. The time is read and not
        // the number of tries, because one try can take the whole time on a busy PC.
        var budget = TimeSpan.FromMilliseconds(100);
        var waited = Stopwatch.StartNew();

        _ = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => FileSystemThread.WaitOutABusyDestinationAsync(
            static () => Task.FromException(new UnauthorizedAccessException("Access to the path is denied.")),
            budget).WaitAsync(TestDefaults.InProcessHang));

        await Assert.That(waited.Elapsed).IsGreaterThanOrEqualTo(budget);

        // A real record, held open the way a reader holds it.
        using var scratch = await ScratchDirectory.CreateAsync("file-system-thread-replace");
        var record = Path.Combine(scratch.Path, "record.txt");
        var beside = record + ".partial";

        await File.WriteAllTextAsync(record, "old");
        await File.WriteAllTextAsync(beside, "new");

        Task replacing;

        await using (var reader = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous))
        {
            replacing = FileSystemThread.ReplaceFileAsync(beside, record, TestDefaults.InProcessHang);

            // The move's first try was handed to the thread before ReplaceFileAsync returned, so this item runs
            // after that try was refused.
            await FileSystemThread.RunAsync(static () => { }).WaitAsync(TestDefaults.InProcessHang);

            await Assert.That(replacing.IsFaulted).IsFalse().Because("the move's first refusal over a held record was its answer");
        }

        await replacing.WaitAsync(TestDefaults.ProcessHang);

        await Assert.That(await File.ReadAllTextAsync(record)).IsEqualTo("new");
        await Assert.That(File.Exists(beside)).IsFalse();
    }
}
