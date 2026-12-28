# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr
#
# What level the Task Scheduler starts a program at for each task priority: registers one
# scratch task per priority, runs it on demand, reads what its program says of itself and
# deletes the task. The program is pythonw.exe, which has no window.
#   pwsh -NoProfile -File task_priority.ps1 -PythonW <path to pythonw.exe> -Out <folder>
param([Parameter(Mandatory)][string]$PythonW, [Parameter(Mandatory)][string]$Out, [int[]]$Priorities = @(5, 6, 7, 8))
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$probe = Join-Path $PSScriptRoot 'win_priority.py'
foreach ($priority in $Priorities) {
    $name = "BrowserAI-priority-rig-$([guid]::NewGuid().ToString('N'))"
    $file = Join-Path $Out "task-$priority.json"
    Remove-Item "$file.done" -ErrorAction SilentlyContinue
    $xml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <Principals><Principal id="Author"><UserId>$sid</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><Priority>$priority</Priority></Settings>
  <Actions Context="Author"><Exec><Command>$PythonW</Command><Arguments>-I "$probe" shell "$file"</Arguments></Exec></Actions>
</Task>
"@
    $null = Register-ScheduledTask -TaskName $name -Xml $xml
    try {
        Start-ScheduledTask -TaskName $name
        $until = (Get-Date).AddSeconds(60)
        while (-not (Test-Path "$file.done") -and (Get-Date) -lt $until) { Start-Sleep -Milliseconds 100 }
        "priority ${priority}: $(Get-Content $file -Raw)"
    }
    finally { Unregister-ScheduledTask -TaskName $name -Confirm:$false }
}
"tasks left: $(@(Get-ScheduledTask -TaskName 'BrowserAI-priority-rig-*' -ErrorAction SilentlyContinue).Count)"
