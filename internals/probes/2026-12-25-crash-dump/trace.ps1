# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

# Starts or stops one event trace of every process's network use: TCP and UDP from the kernel,
# sockets from Winsock's driver, and name lookups from the DNS client. Needs an elevated process.
# run.py starts it without a window. The file it writes covers the whole machine, so it stays in
# the scratch folder and only the events of the rig's own pids are read out of it.
param([Parameter(Mandatory)] [ValidateSet('start', 'stop')] [string] $Action, [Parameter(Mandatory)] [string] $Name, [Parameter(Mandatory)] [string] $Folder)

$ErrorActionPreference = 'Continue'
$log = Join-Path $Folder "trace-$Action.txt"

if ($Action -eq 'start') {
    $providers = Join-Path $Folder 'providers.txt'
    Set-Content -LiteralPath $providers -Encoding ascii -Value @(
        '{7DD42A49-5329-4832-8DFD-43D979153A88} 0xffffffffffffffff 0xff Microsoft-Windows-Kernel-Network',
        '{E53C6823-7BB8-44BB-90DC-3F86090D48A6} 0xffffffffffffffff 0x4 Microsoft-Windows-Winsock-AFD',
        '{1C95126E-7EEA-49A9-A3FE-A378B03DDB4D} 0xffffffffffffffff 0xff Microsoft-Windows-DNS-Client')
    & logman.exe start $Name -pf $providers -o (Join-Path $Folder 'network.etl') -bs 256 -nb 64 256 -ets *> $log
}
else {
    & logman.exe query $Name -ets *> $log
    # A stop can fail and leave the trace writing for as long as the machine runs, so it is asked for
    # until the list of traces no longer has the name.
    for ($try = 1; $try -le 20; $try++) {
        & logman.exe stop $Name -ets *>> $log
        if (-not ((& logman.exe query -ets) -match [regex]::Escape($Name))) { Add-Content -LiteralPath $log -Value "stopped after $try"; exit 0 }
        Start-Sleep -Milliseconds 500
    }
    Add-Content -LiteralPath $log -Value 'STILL RUNNING'
    exit 1
}

Add-Content -LiteralPath $log -Value "exit $LASTEXITCODE"
exit $LASTEXITCODE
