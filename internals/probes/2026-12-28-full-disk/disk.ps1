# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Makes or detaches the two small virtual disks of this rig, each on an empty folder and without
    a drive letter, so that nothing appears on the screen. Needs administrator rights: start it with
    Start-Process -Verb RunAs -WindowStyle Hidden.

.PARAMETER What
    make: create, attach and format both. end: take both off their folders and detach them.

.PARAMETER Folder
    A folder of its own, under the profile of the person the probe runs as.

.PARAMETER Account
    Who gets full control of the two volumes: the person the probe runs as.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('make', 'end')] [string] $What,
    [Parameter(Mandatory)] [string] $Folder,
    [string] $Account = "$env:USERDOMAIN\$env:USERNAME")

$ErrorActionPreference = 'Stop'
$log = Join-Path $Folder "disk-$What.log"
"start $What $(Get-Date -Format o)" | Set-Content $log

try {
    foreach ($one in @(@{ Name = 'session'; MB = 100 }, @{ Name = 'app'; MB = 1000 })) {
        $image = Join-Path $Folder "$($one.Name).vhdx"
        $mount = Join-Path $Folder "mnt-$($one.Name)"

        if ($What -eq 'make') {
            if (Test-Path -LiteralPath $image) { throw "$image is there already" }

            $null = New-Item -ItemType Directory -Force -Path $mount
            $script = Join-Path $Folder "diskpart-$($one.Name).txt"
            Set-Content -LiteralPath $script -Value "create vdisk file=`"$image`" maximum=$($one.MB) type=expandable"
            & diskpart.exe /s $script | Add-Content $log
            $null = Mount-DiskImage -ImagePath $image -NoDriveLetter -StorageType VHDX
            $disk = Get-DiskImage -ImagePath $image | Get-Disk

            # The disk is about to be formatted: nothing but the new, empty, virtual one will do.
            if ($disk.FriendlyName -notlike '*Virtual*' -or $disk.Size -ne ($one.MB * 1MB) -or $disk.PartitionStyle -ne 'RAW') {
                throw "disk $($disk.Number) is not the new one: $($disk.FriendlyName), $($disk.Size) b, $($disk.PartitionStyle)"
            }

            $null = Initialize-Disk -Number $disk.Number -PartitionStyle MBR
            $part = New-Partition -DiskNumber $disk.Number -UseMaximumSize
            $null = $part | Format-Volume -FileSystem NTFS -Confirm:$false
            Add-PartitionAccessPath -DiskNumber $disk.Number -PartitionNumber $part.PartitionNumber -AccessPath $mount
            & icacls.exe $mount /grant "${Account}:(OI)(CI)F" | Add-Content $log
        }
        elseif ((Test-Path -LiteralPath $image) -and (Get-DiskImage -ImagePath $image).Attached) {
            $disk = Get-DiskImage -ImagePath $image | Get-Disk
            $part = Get-Partition -DiskNumber $disk.Number | Select-Object -First 1
            Remove-PartitionAccessPath -DiskNumber $disk.Number -PartitionNumber $part.PartitionNumber -AccessPath $mount
            $null = Dismount-DiskImage -ImagePath $image
        }

        "$($one.Name): attached $((Get-DiskImage -ImagePath $image).Attached)" | Add-Content $log
    }

    'done' | Add-Content $log
}
catch { "FAILED $($_ | Out-String)" | Add-Content $log }
