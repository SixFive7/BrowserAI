# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Runs many scripts for the tests in one PowerShell, and answers for each of them.

.DESCRIPTION
    Harness/ScriptShell.cs starts this once and speaks to it over a named pipe, in lines
    of JSON: a request, and later its answer. The end of the pipe ends it. It is not
    standard input, because a program that a script starts inherits that one, and would
    hang on it while this script waits there for the next request.

    Each script runs in a session of its own, in the outermost scope, as `pwsh -File`
    runs it. So no script sees a variable, a function or a setting of another one, and
    $LASTEXITCODE and the exit code mean the same. What all of them share is the process:
    a script that changes an environment variable, or that needs a process id of its own,
    does not belong here.

    A request has an `id`, the `script`, the `folder` it starts in, and its `parameters` by
    name. The first line back has the `id` and `begins`, when one of the four places here is
    free. The answer has the `id`, the `exit` code, and the `output` and `error` as text.
    Without an exit code the script did not run, and `error` says why.

.PARAMETER Pipe
    The name of the pipe.
#>
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $Pipe)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$answer = {
    param([string] $Line, [System.IO.TextWriter] $Answers)

    Set-StrictMode -Version Latest
    $ErrorActionPreference = 'Stop'

    $id = 0
    $exit = $null
    $output = [System.Text.StringBuilder]::new()
    $errors = [System.Text.StringBuilder]::new()

    # An error as PowerShell shows it, by the script's own $ErrorView, and on lines wide
    # enough that no sentence is broken.
    function Add-Error([System.Management.Automation.Runspaces.Runspace] $Session, [object] $Record) {
        $writer = [powershell]::Create($Session)
        $null = $writer.AddCommand('Out-String').AddParameter('InputObject', $Record).AddParameter('Width', 4096)
        $writer.Invoke() | ForEach-Object { $null = $errors.Append([string] $_) }
        $writer.Dispose()
    }

    try {
        $request = ConvertFrom-Json -InputObject $Line -AsHashtable
        $id = $request.id
        $Answers.WriteLine((ConvertTo-Json -Compress -InputObject @{ id = $id; begins = $true }))
        $session = [runspacefactory]::CreateRunspace()

        try {
            $session.Open()
            $null = $session.SessionStateProxy.Path.SetLocation($request.folder)

            # $? tells a script that ended by `exit` from one that ended with a program's exit
            # code left in $LASTEXITCODE.
            $shell = [powershell]::Create($session)
            $null = $shell.AddScript(
                'param($ScriptShellPath, $ScriptShellNamed)
                . $ScriptShellPath @ScriptShellNamed 3>&1 6>&1
                $global:ScriptShellExit = if ($?) { 0 } elseif ($LASTEXITCODE) { $LASTEXITCODE } else { 1 }',
                $false).AddArgument($request.script).AddArgument($request.parameters)

            $said = [System.Management.Automation.PSDataCollection[psobject]]::new()
            $stopped = $null

            try { $shell.Invoke($null, $said) }
            catch { $stopped = $_.Exception.InnerException }

            foreach ($item in $said) {
                $prefix = if ($item -is [System.Management.Automation.WarningRecord]) { 'WARNING: ' } else { '' }
                $null = $output.AppendLine($prefix + [string] $item)
            }

            foreach ($record in $shell.Streams.Error) { Add-Error $session $record }

            # An error that stopped the script is exit code 1, as it is for `pwsh -File`.
            if ($null -ne $stopped) {
                Add-Error $session $(if ($stopped -is [System.Management.Automation.IContainsErrorRecord]) { $stopped.ErrorRecord } else { $stopped })
                $exit = 1
            }
            else {
                $exit = $session.SessionStateProxy.GetVariable('ScriptShellExit')
            }

            $shell.Dispose()
        }
        finally {
            $session.Dispose()
        }
    }
    catch {
        $exit = $null
        $null = $errors.Append("The shared PowerShell could not run it: $_")
    }

    $said = [ordered]@{ id = $id; exit = $exit; output = $output.ToString(); error = $errors.ToString() }
    $Answers.WriteLine((ConvertTo-Json -Compress -InputObject $said))
}

$stream = [System.IO.Pipes.NamedPipeClientStream]::new('.', $Pipe, 'InOut', 'Asynchronous')
$stream.Connect()
$requests = [System.IO.StreamReader]::new($stream)
$writer = [System.IO.StreamWriter]::new($stream)
$writer.AutoFlush = $true
$answers = [System.IO.TextWriter]::Synchronized($writer)

# Four scripts at a time, so that a slow one does not keep the others waiting.
$sessions = [runspacefactory]::CreateRunspacePool(1, 4)
$sessions.Open()

while ($null -ne ($line = $requests.ReadLine())) {
    $run = [powershell]::Create()
    $run.RunspacePool = $sessions
    $null = $run.AddScript($answer).AddArgument($line).AddArgument($answers).BeginInvoke()
}

# Nobody waits for an answer after the end of the pipe, so what still runs is left.
[Environment]::Exit(0)
