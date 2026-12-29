// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using System.Diagnostics;
using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>The harness's read of who started a process, for a process that has gone.</summary>
internal sealed class ParentProcessTests
{
    /// <remarks>
    /// Between listing the processes and reading each one's parent, any of them can exit. The child
    /// here is waited for until no handle holds it, because until then Windows still opens it and
    /// answers its parent.
    /// </remarks>
    [Test]
    public async Task AProcessThatHasExitedReadsAsGoneAndOneThatRunsReadsAsItsParent()
    {
        int gonePid;

        using (var transient = Process.Start(new ProcessStartInfo(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            "/c exit")
        {
            UseShellExecute = false,

            CreateNoWindow = true,
        })!)
        {
            gonePid = transient.Id;
            await transient.WaitForExitAsync();
        }

        var deadline = Stopwatch.StartNew();

        while (ProcessIdentity.OpenProcessErrorFor(gonePid) is 0 && deadline.Elapsed < TestDefaults.ProcessHang)
        {
            await Task.Delay(25);
        }

        await Assert.That(ParentProcess.IdOfUnlessGone(gonePid)).IsNull()
            .Because("a process that has exited and been let go of has no parent left to read");

        await Assert.That(ParentProcess.IdOfUnlessGone(Environment.ProcessId)).IsEqualTo(ParentProcess.IdOf(Environment.ProcessId))
            .Because("a read that answers gone for everything proves nothing about the process that has gone");
    }
}
