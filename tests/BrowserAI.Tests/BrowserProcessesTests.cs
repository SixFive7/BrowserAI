// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.ComponentModel;
using BrowserAI.Interop;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// What <see cref="BrowserProcesses.RunningFrom"/> says of a process that Windows does not let this one
/// open. The callers delete a browser's folder when the answer is that nothing runs out of it. And which processes a
/// look for one program opens.
/// </summary>
internal sealed class BrowserProcessesTests
{
    /// <summary><c>ERROR_ACCESS_DENIED</c>.</summary>
    private const int AccessDenied = 5;

    [Test]
    public async Task AProgramThisAccountMayNotOpenCountsAsRunningFromItsFolder()
    {
        using var scratch = await ScratchDirectory.CreateAsync("running-unopened");
        using var scope = new JobObjectScope();

        // The folder under a junction as well, because the kernel names the program by where it really is.
        var real = Path.Combine(scratch.Path, "real");
        var link = Path.Combine(scratch.Path, "link");

        _ = Directory.CreateDirectory(real);
        await PathAliases.JunctionAsync(link, real);

        var (process, planted) = await PlantedProcess.StartInAsync(scope, Path.Combine(real, "chromium-1", "chrome-win64"), real);

        ProcessIdentity.DenyEveryOpen(process.Id);

        await Assert.That(ProcessIdentity.OpenProcessErrorFor(process.Id)).IsEqualTo(AccessDenied);

        foreach (var root in (string[])[real, link])
        {
            var found = BrowserProcesses.RunningFrom(root).SingleOrDefault(entry => entry.ProcessId == process.Id);

            // With its path as a person knows it, and without a creation time, which nobody may read.
            await Assert.That(found).IsNotNull();
            await Assert.That(found!.ImagePath).IsEqualTo(planted, StringComparison.OrdinalIgnoreCase);
            await Assert.That(found.CreatedFileTime).IsEqualTo(0);
        }

        // Nothing runs out of the folder beside it, whose name begins with this one's.
        var beside = real + "-backup";
        _ = Directory.CreateDirectory(beside);

        await Assert.That(BrowserProcesses.RunningFrom(beside)).IsEmpty();
    }

    /// <summary>
    /// Every process of this PC that cannot be opened gets an answer from the kernel. Without that, a
    /// folder nothing runs from would look as if it were in use, and no old browser would ever go.
    /// </summary>
    [Test]
    public async Task NoProcessOfThisPcLooksAsIfItRunsFromAnEmptyFolder()
    {
        using var scratch = await ScratchDirectory.CreateAsync("running-nothing");

        await Assert.That(BrowserProcesses.RunningFrom(scratch.Path)).IsEmpty();

        // The control: the kernel does name programs, this one's among them.
        await Assert.That(BrowserProcesses.KernelPathOf(Environment.ProcessId)!).EndsWith(
            Path.GetFileName(Environment.ProcessPath)!,
            StringComparison.OrdinalIgnoreCase);
    }

    [Test]
    public async Task AProcessTheKernelWouldNotNameEitherCountsAsRunningFromTheFolder()
    {
        var folder = new BrowserProcesses.FolderToTheKernel(@"C:\browsers\chromium-1\", @"\Device\HarddiskVolume3\browsers\chromium-1\");

        await Assert.That(BrowserProcesses.UnreadProgramIn(folder, program: null)).IsEqualTo(RunningImage.UnknownProgram);
        await Assert.That(BrowserProcesses.UnreadProgramIn(folder, @"\Device\HarddiskVolume3\Browsers\chromium-1\chrome.exe")).IsEqualTo(@"C:\browsers\chromium-1\chrome.exe");

        // Another folder, the same folder on another volume, a process with no file, and one that has gone.
        await Assert.That(BrowserProcesses.UnreadProgramIn(folder, @"\Device\HarddiskVolume3\browsers\chromium-10\chrome.exe")).IsNull();
        await Assert.That(BrowserProcesses.UnreadProgramIn(folder, @"\Device\HarddiskVolume4\browsers\chromium-1\chrome.exe")).IsNull();
        await Assert.That(BrowserProcesses.UnreadProgramIn(folder, "Registry")).IsNull();
        await Assert.That(BrowserProcesses.UnreadProgramIn(folder, string.Empty)).IsNull();

        // Nothing runs from a folder that is not there.
        await Assert.That(BrowserProcesses.UnreadProgramIn(folder: null, program: null)).IsNull();
    }

    /// <summary>
    /// A look for one program opens only the processes that run a file of its name, and takes only the one that runs
    /// that very file.
    /// </summary>
    /// <remarks>
    /// Windows gives the full path of a program to one caller at a time on the whole PC. A look that asks it of every
    /// process takes seconds beside thirty others, and the hook of an uninstall can run out of time over it.
    /// </remarks>
    [Test]
    public async Task ALookForOneProgramOpensOnlyTheProcessesThatRunAFileOfItsName()
    {
        using var scratch = await ScratchDirectory.CreateAsync("running-by-name");
        using var scope = new JobObjectScope();

        var name = $"look-{Guid.NewGuid():N}.exe";
        var wanted = Path.Combine(scratch.Path, "wanted", name);
        var process = await PlantedProcess.StartAtAsync(scope, wanted);
        var namesake = await PlantedProcess.StartAtAsync(scope, Path.Combine(scratch.Path, "other", name.ToUpperInvariant()));
        var opened = new List<int>();

        var held = BrowserProcesses.HoldRunning(wanted, processId =>
        {
            opened.Add(processId);
            return BrowserProcesses.HoldConnected(processId);
        });

        try
        {
            await Assert.That(held.Select(static run => run.ProcessId)).IsEquivalentTo([process.Id]);
            await Assert.That(opened).Contains(process.Id);
            await Assert.That(opened).Contains(namesake.Id);
            await Assert.That(opened).DoesNotContain(Environment.ProcessId).Because("this process runs a file of another name");
        }
        finally
        {
            foreach (var run in held)
            {
                run.Dispose();
            }
        }
    }

    /// <summary>
    /// A folder that is there and that Windows will not name could have a program running from it that this account may not
    /// look at. An empty answer would let it be deleted.
    /// </summary>
    [Test]
    public async Task AFolderThatWindowsWillNotNameIsNotCalledUnused()
    {
        using var scratch = await ScratchDirectory.CreateAsync("running-unnamed");

        int[] elsewhere = [Environment.ProcessId];
        var gone = Path.Combine(scratch.Path, "gone");

        await Assert.That(BrowserProcesses.RunningAmong(elsewhere, scratch.Path)).IsEmpty();

        var unknown = await Assert.That(() => BrowserProcesses.RunningAmong(elsewhere, scratch.Path, static _ => null)).Throws<Win32Exception>();

        await Assert.That(unknown!.Message).Contains($"Windows would not say which folder '{scratch.Path}' is");
        await Assert.That(BrowserProcesses.RunningAmong(elsewhere, gone, static _ => null)).IsEmpty();
    }

    [Test]
    public async Task AProcessThatHasEndedRunsFromNoFolderWhileSomebodyHoldsIt()
    {
        using var scratch = await ScratchDirectory.CreateAsync("running-ended");
        using var scope = new JobObjectScope();

        var (process, _) = await PlantedProcess.StartInAsync(scope, scratch.Path, scratch.Path);
        var created = ProcessIdentity.CreationTimeOf(process.Id);

        await Assert.That(BrowserProcesses.RunningAmong([process.Id], scratch.Path).Count).IsEqualTo(1);

        ProcessIdentity.Terminate(process.Id, created);

        await Assert.That(await process.WaitForExitAsync(TestDefaults.ProcessHang)).IsTrue();

        // The scope still holds it, so its pid opens and the kernel still knows its program. Windows lists it no
        // more, so it is asked for by its pid, as one that ends right after the list was made.
        await Assert.That(ProcessIdentity.OpenProcessErrorFor(process.Id)).IsEqualTo(0);
        await Assert.That(BrowserProcesses.RunningAmong([process.Id], scratch.Path)).IsEmpty();
    }
}
