// SPDX-FileCopyrightText: 2026 Jori Huisman
// SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

using BrowserAI.Tests.Harness;

namespace BrowserAI.Tests;

/// <summary>
/// The PowerShell that the tests of scripts share: a script gives in it what it gives under
/// <c>pwsh -File</c>, sees nothing of the scripts before it, and never passes for one that ran when the
/// PowerShell has ended.
/// </summary>
internal sealed class ScriptShellTests
{
    /// <summary>
    /// The exit code, the output and the error of a script that writes in every way the build scripts do
    /// are those of <c>pwsh -File</c>.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task AScriptGivesInTheSharedPowerShellWhatItGivesUnderPwshFile()
    {
        using var scratch = await ScratchDirectory.CreateAsync("script-shell-same");

        var writes = await WriteAsync(scratch, "writes.ps1", """
            param([string] $Name, [switch] $Loud, [int] $Times)
            Set-StrictMode -Version Latest
            $ErrorActionPreference = 'Stop'
            $PSStyle.OutputRendering = 'PlainText'
            $ErrorView = 'NormalView'
            Write-Host "host: $Name, $Loud, $($Times + 1)"
            "object: $PSCommandPath in $PWD"
            Write-Warning 'a warning'
            & $env:ComSpec /c 'echo program& exit 7'
            Write-Error "the last program ended with $LASTEXITCODE"
            """);

        string[] arguments = ["-Name", "two words", "-Loud", "-Times", "2"];

        var alone = await ChildRunner.RunAsync(
            "pwsh",
            ["-NoProfile", "-NonInteractive", "-File", writes, .. arguments],
            RepositoryLayout.Root.FullName,
            TestDefaults.ProcessHang);
        var shared = await ScriptShell.RunAsync(writes, arguments);

        // The control: the script got as far as its error.
        await Assert.That(alone.StandardError).Contains("the last program ended with 7");

        await Assert.That((int?)shared.ExitCode).IsEqualTo(alone.ExitCode);
        await Assert.That(shared.StandardOutput).IsEqualTo(alone.StandardOutput);
        await Assert.That(shared.StandardError).Contains("the last program ended with 7").Because(shared.Said);

        var exitsWith3 = await ScriptShell.RunAsync(await WriteAsync(scratch, "exits.ps1", "exit 3"));
        var endsAfterAFailure = await ScriptShell.RunAsync(await WriteAsync(scratch, "ends.ps1", "& $env:ComSpec /c 'exit 7'"));

        // Under pwsh -File the exit code of a program is not that of the script that ran it.
        await Assert.That(exitsWith3.ExitCode).IsEqualTo(3).Because(exitsWith3.Said);
        await Assert.That(endsAfterAFailure.ExitCode).IsEqualTo(0).Because(endsAfterAFailure.Said);
    }

    /// <summary>A variable, a function and a setting that one script leaves behind are gone for the next.</summary>
    [Test]
    public async Task AScriptInTheSharedPowerShellSeesNothingThatAnotherOneLeftBehind()
    {
        using var scratch = await ScratchDirectory.CreateAsync("script-shell-apart");

        var looks = "\"$(Test-Path variable:leftBehind), $(Test-Path function:Get-LeftBehind), $ErrorActionPreference, $(Split-Path -Leaf $PWD)\"";
        var leaves = await WriteAsync(scratch, "leaves.ps1", $$"""
            $leftBehind = 1
            function Get-LeftBehind { }
            $ErrorActionPreference = 'Stop'
            Set-Location $PSScriptRoot
            {{looks}}
            """);

        var first = await ScriptShell.RunAsync(leaves);
        var second = await ScriptShell.RunAsync(await WriteAsync(scratch, "looks.ps1", looks));

        // The control: the script that leaves them does see them.
        await Assert.That(first.StandardOutput.Trim()).IsEqualTo($"True, True, Stop, {Path.GetFileName(scratch.Path)}").Because(first.Said);
        await Assert.That(second.StandardOutput.Trim()).IsEqualTo($"False, False, Continue, {RepositoryLayout.Root.Name}").Because(second.Said);
    }

    /// <summary>
    /// A script that ends the PowerShell fails itself, the run beside it and every later run, each with a
    /// message that names its own script and says how the PowerShell ended.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task APowerShellThatEndsEarlyFailsEveryRunThatWaitsForItAndEveryLaterOne()
    {
        using var scratch = await ScratchDirectory.CreateAsync("script-shell-ended");
        await using var shell = await ScriptShell.StartAsync();

        var waits = await WriteAsync(scratch, "waits.ps1", "while ($true) { Start-Sleep -Seconds 1 }");
        var ends = await WriteAsync(scratch, "ends-it.ps1", "[Environment]::Exit(9)");
        var after = await WriteAsync(scratch, "after.ps1", "'ran'");

        var waiting = shell.AnswerAsync(waits);
        var ending = shell.AnswerAsync(ends);

        await SaysItEndedAsync(ending, ends);
        await SaysItEndedAsync(waiting, waits);
        await SaysItEndedAsync(shell.AnswerAsync(after), after);
    }

    /// <summary>
    /// A PowerShell that is there and reads nothing costs a run its patience and no more, also the run that
    /// waits for its turn to write. After that no run writes behind a line that may have gone in part.
    /// </summary>
    [Test]
    [Property("Ring", "Scripts")]
    public async Task ARunGivesUpOnAPowerShellThatHasStoppedReading()
    {
        using var scratch = await ScratchDirectory.CreateAsync("script-shell-deaf");

        // It writes answers to nobody, so that it finds the end of the pipe.
        var deaf = await WriteAsync(scratch, "deaf.ps1", """
            param([string] $Pipe)
            $ErrorActionPreference = 'Stop'
            $stream = [System.IO.Pipes.NamedPipeClientStream]::new('.', $Pipe, 'InOut', 'Asynchronous')
            $stream.Connect()
            $answers = [System.IO.StreamWriter]::new($stream)
            while ($true) { $answers.WriteLine('{"id":0}'); $answers.Flush(); Start-Sleep -Milliseconds 100 }
            """);

        await using var shell = await ScriptShell.StartAsync(deaf, patience: TimeSpan.FromSeconds(1));

        var first = shell.AnswerAsync(Path.Combine(scratch.Path, "first.ps1"));
        var second = shell.AnswerAsync(Path.Combine(scratch.Path, "second.ps1"));

        var slow = await Assert.ThrowsAsync<TimeoutException>(() => first.WaitAsync(TestDefaults.InProcessHang));

        await Assert.That(slow!.Message).Contains("gave no answer for ").And.Contains("first.ps1");

        // This one waited for its turn. It ran out of patience too, or found the pipe closed by then.
        var behind = await Assert.That(() => second.WaitAsync(TestDefaults.InProcessHang)).Throws<Exception>();

        await Assert.That(behind!.Message).Contains("second.ps1");
    }

    private static async Task SaysItEndedAsync(Task<ScriptRun> run, string script)
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => run);

        await Assert.That(failure!.Message).Contains($"ended early, so there is no answer for '{script}'");
        await Assert.That(failure.Message).Contains("exit code 9");
    }

    private static async Task<string> WriteAsync(ScratchDirectory scratch, string name, string text)
    {
        var file = Path.Combine(scratch.Path, name);
        await File.WriteAllTextAsync(file, text);

        return file;
    }
}
