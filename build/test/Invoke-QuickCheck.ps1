# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    A first answer about a change within a few minutes. It is no gate.

.DESCRIPTION
    Compiles the tests, runs every test that needs nothing but that, and names the
    groups of tests that your change also asks for. With -Owed it runs those too.

    It reads your change from git: what is not committed, and what is committed and not
    on the main branch yet. The table below says which folder asks for which group. A
    path that no line knows asks for all of them.

    It takes no installer lock, packs no installer, and builds into folders of its own, so
    it can run while a gate runs in the same checkout. With -Owed it may publish the program
    that such a gate is testing, so wait with that. The tests with a real installer and
    real AI apps are never run here.

    Three analyzer rules are left out of this build: CA2000, CA5390 and CA5403. They take
    two thirds of the time that all of them take. Every other build has them.

    Whatever it says, it proves only what it ran. A push and a release need the full run
    from both shells; internals/testing.md has both.

.PARAMETER Owed
    Runs the groups that the change asks for as well, and publishes the program first
    when they need it. Only the tests with a real installer are left.

.PARAMETER Since
    The commit that the change starts from. Without it: where this branch left
    origin/master.

.PARAMETER Plan
    Says which groups the change asks for, and compiles and runs nothing.

.PARAMETER Paths
    Judges these paths, with a semicolon between them, and not git's.

.EXAMPLE
    pwsh -NoProfile -File build/test/Invoke-QuickCheck.ps1
    pwsh -NoProfile -File build/test/Invoke-QuickCheck.ps1 -Owed
#>
[CmdletBinding()]
param(
    [switch] $Owed,
    [string] $Since,
    [switch] $Plan,
    [string] $Paths
)

$ErrorActionPreference = 'Stop'
$PSStyle.OutputRendering = 'PlainText'

$root = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..' '..'))
$suite = Join-Path $root 'tests' 'BrowserAI.Tests'

# The groups that carry a mark, in the order they are named. Harness/SuiteRings.cs says
# what each is. 'Long' needs nothing and takes long, so only a full run has it.
$rings = @('Program', 'Browser', 'Scripts', 'Installed', 'Long')
$everything = @('Program', 'Browser', 'Scripts', 'Installed')

# What a changed path asks for. The first line that fits counts.
$table = @(
    # Pages, except the one that the program and the release scripts read.
    @{ Path = '^CHANGELOG\.md$'; Asks = @('Scripts') }
    @{ Path = '\.md$'; Asks = @() }

    # What every program is made from.
    @{ Path = '(\.csproj|\.props|\.targets|packages\.lock\.json|\.slnx|\.editorconfig)$'; Asks = $everything }
    @{ Path = '^(global\.json|nuget\.config|third-party/|upstream/|tool-verdicts\.json$)'; Asks = $everything }

    @{ Path = '^src/BrowserAI\.Page/(Start|Interop)/'; Asks = @('Program', 'Installed') }
    @{ Path = '^src/BrowserAI\.Page/'; Asks = @('Program', 'Browser') }
    @{ Path = '^src/BrowserAI\.Core/(Registration|Updates|Hosting)/'; Asks = @('Program', 'Installed') }
    # Only a relay of an installed program asks Windows for the task in here.
    @{ Path = '^src/BrowserAI/Relay/BackgroundFinder\.cs$'; Asks = @('Program', 'Browser', 'Installed') }
    @{ Path = '^src/BrowserAI/(Sessions|Proxy|Protocol|Relay|Background|Storage|Clients|Runtime)/'; Asks = @('Program', 'Browser') }
    @{ Path = '^src/'; Asks = @('Program', 'Browser', 'Installed') }

    @{ Path = '^(build|\.claude)/'; Asks = @('Scripts') }

    # What the tests share may be used by any test. For a file with tests, and for a shared file
    # that only tests use, Get-Owed reads who uses it.
    @{ Path = '^tests/BrowserAI\.Tests/[^/]+\.cs$'; Asks = @() }
    @{ Path = '^tests/'; Asks = $everything }
)

function Invoke-Git([string[]] $Arguments) {
    $lines = @(& git -C $root @Arguments 2>$null)
    if ($LASTEXITCODE -ne 0) { return $null }
    # The comma keeps one line a list of one, and not a text.
    return , @($lines | Where-Object { $_ })
}

function Get-ChangedPath {
    $paths = [System.Collections.Generic.List[string]]::new()
    $status = Invoke-Git @('-c', 'core.quotepath=false', 'status', '--porcelain', '--untracked-files=all', '--no-renames')
    if ($null -eq $status) { throw "git could not say what changed in $root." }
    foreach ($line in $status) { $paths.Add($line.Substring(3).Trim('"')) }

    $from = $Since
    if (-not $from) {
        $base = Invoke-Git @('merge-base', 'HEAD', 'origin/master')
        if ($null -eq $base) {
            Write-Host 'There is no origin/master to compare with, so only what is not committed counts. Give -Since to name a commit.'
            return @($paths | Sort-Object -Unique)
        }
        $from = $base[0]
    }

    $committed = Invoke-Git @('-c', 'core.quotepath=false', 'diff', '--name-only', '--no-renames', $from, 'HEAD')
    if ($null -eq $committed) { throw "git could not compare '$from' with HEAD." }
    foreach ($line in $committed) { $paths.Add($line) }
    return @($paths | Sort-Object -Unique)
}

# The test files and the files they share, read once: the class each belongs to, its code
# without the comments, and the groups that its tests are in.
function Get-TestFile {
    if ($null -eq $script:testFiles) {
        $script:testFiles = @(foreach ($file in Get-ChildItem -LiteralPath $suite, (Join-Path $suite 'Harness') -Filter '*.cs' -File) {
            $text = [System.IO.File]::ReadAllText($file.FullName)
            $path = [System.IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')
            @{
                Path = $path
                Shared = $path -like '*/Harness/*'
                Class = $file.BaseName.Split('.')[0]
                Code = [regex]::Replace($text, '(?m)^\s*//.*$', '')
                Rings = @([regex]::Matches($text, '\[Property\("Ring", "(\w+)"\)\]') | ForEach-Object { $_.Groups[1].Value })
            }
        })
    }
    return $script:testFiles
}

# The groups that a change asks for, each with the first path that asks.
function Get-Owed([string[]] $Changed) {
    $asked = [ordered]@{}
    foreach ($path in $Changed) {
        $path = $path.Replace('\', '/')
        $asks = $null
        foreach ($line in $table) {
            if ($path -match $line.Path) { $asks = $line.Asks; break }
        }
        if ($null -eq $asks) { $asks = $everything }

        # A test class asks for the groups its own tests are in, and for those of every class
        # that uses something of it: a sample or a helper in one file can serve the tests of another.
        if ($path -match '^tests/BrowserAI\.Tests/([^/.]+)[^/]*\.cs$') {
            $class = $Matches[1]
            $use = '\b' + [regex]::Escape($class) + '\.(?!cs\b)\w'
            $asks = @(Get-TestFile | Where-Object { -not $_.Shared -and ($_.Class -eq $class -or $_.Code -cmatch $use) } | ForEach-Object { $_.Rings } | Sort-Object -Unique)
        }

        # A shared file asks for the groups of the tests that name one of its types, as long as
        # no other shared file does.
        if ($path -like 'tests/BrowserAI.Tests/Harness/*.cs') {
            $shared = Get-TestFile | Where-Object { $_.Path -eq $path }
            $types = [regex]::Matches($shared.Code, '\b(?:class|struct|interface|enum|record(?! (?:class|struct)))\s+(\w+)') | ForEach-Object { $_.Groups[1].Value }
            $use = '\b(?:' + ($types -join '|') + ')\b(?!\.cs\b)'
            $users = @(Get-TestFile | Where-Object { $types -and $_.Path -ne $path -and $_.Code -cmatch $use })
            if ($users -and -not ($users | Where-Object { $_.Shared })) { $asks = @($users | ForEach-Object { $_.Rings } | Sort-Object -Unique) }
        }

        foreach ($ring in $asks) {
            if (-not $asked.Contains($ring)) { $asked[$ring] = $path }
        }
    }
    return $asked
}

$changed = if ($PSBoundParameters.ContainsKey('Paths')) { @($Paths -split ';' | Where-Object { $_ }) } else { @(Get-ChangedPath) }
$asked = Get-Owed $changed
$now = @($rings | Where-Object { $Owed -and $asked.Contains($_) -and $_ -notin 'Installed', 'Long' })
$left = @($rings | Where-Object { $_ -notin $now -and $asked.Contains($_) })

Write-Host "Changed: $($changed.Count) files."
foreach ($ring in $rings) {
    if ($asked.Contains($ring)) { Write-Host "  asks for $($ring): $($asked[$ring])" }
}
Write-Host "Runs: Quick$(if ($now) { ', ' + ($now -join ', ') })."

function Write-End {
    if ($left) {
        Write-Host "Still owed by this change: $($left -join ', '). $(if ($Owed) { 'The full run has them.' } else { 'Run this script with -Owed, or the full run.' })"
    }
    Write-Host 'This proves only what it ran. A push needs the full run from both shells: internals/testing.md.'
}

if ($Plan) {
    Write-End
    exit 0
}

if ($env:BROWSERAI_RELEASE_RUN) {
    Write-Error 'BROWSERAI_RELEASE_RUN is set, and a quick check leaves out what a release has to prove. Unset it, or start build/release/Invoke-ReleaseGate.ps1.' -ErrorAction Continue
    exit 1
}

$logs = Join-Path $root '.work' 'suite'
$null = New-Item -ItemType Directory -Force -Path $logs

# Held until this script ends. A second quick check in the same checkout would empty the
# folder that the tests of the first one work in.
try { $only = [System.IO.File]::Open((Join-Path $logs 'quick-check.lock'), 'OpenOrCreate', 'ReadWrite', 'None') }
catch [System.IO.IOException] {
    Write-Host 'Another quick check runs in this checkout. Wait for it.'
    exit 1
}
$clock = [System.Diagnostics.Stopwatch]::StartNew()

# Runs a command with its output in a file, and waits for that command alone. Through a
# pipe it would wait for every program that a test left behind.
function Invoke-Logged([string] $File, [string[]] $Arguments, [string] $Log, [hashtable] $Environment = @{}) {
    $start = [System.Diagnostics.ProcessStartInfo]::new((Join-Path $env:SystemRoot 'System32' 'cmd.exe'))
    $command = (@($File) + $Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $start.Arguments = '/d /s /c "' + $command + ' > "' + $Log + '" 2>&1"'
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $root
    foreach ($name in $Environment.Keys) { $start.Environment[$name] = $Environment[$name] }
    $run = [System.Diagnostics.Process]::Start($start)
    $run.WaitForExit()
    return $run.ExitCode
}

$published = Join-Path $root 'src' 'BrowserAI' 'bin' 'Release' 'net11.0-windows' 'win-x64'

# Every file that a publish is made from, by the patterns in the program's own project. A
# second list here would call a program fresh as soon as it lacked a line of the first.
function Get-PublishInput {
    $project = [xml] [System.IO.File]::ReadAllText((Join-Path $root 'src' 'BrowserAI' 'BrowserAI.csproj'))
    foreach ($item in $project.SelectNodes('//PublishInput')) {
        $leftOut = @($item.GetAttribute('Exclude') -split ';' | Where-Object { $_ } | ForEach-Object { ConvertTo-Expression $_ }) -join '|'
        foreach ($pattern in @($item.GetAttribute('Include') -split ';' | Where-Object { $_ })) {
            $path = $pattern.Replace('$(PublishInputRoot)', '')
            if (-not $path.Contains('*')) { Join-Path $root $path; continue }

            $folder = Join-Path $root ($path.Substring(0, $path.IndexOf('*')) -replace '[^\\]*$', '')
            if (-not [System.IO.Directory]::Exists($folder)) { continue }
            $depth = if ($path.Contains('**')) { [System.IO.SearchOption]::AllDirectories } else { [System.IO.SearchOption]::TopDirectoryOnly }
            $wanted = ConvertTo-Expression $pattern
            foreach ($file in [System.IO.Directory]::EnumerateFiles($folder, '*', $depth)) {
                $file = [System.IO.Path]::GetFullPath($file)
                $relative = $file.Substring($root.Length).TrimStart('\')
                if ($relative -match $wanted -and -not ($leftOut -and $relative -match $leftOut)) { $file }
            }
        }
    }
}

# A pattern of MSBuild as a regular expression for a path from the root.
function ConvertTo-Expression([string] $Pattern) {
    $text = [regex]::Escape($Pattern.Replace('$(PublishInputRoot)', ''))
    return '^' + $text.Replace('\*\*\\', '(.*\\)?').Replace('\*\*', '.*').Replace('\*', '[^\\]*') + '$'
}

# Whether the published program is whole and was made from the files as they are now. The
# publish wrote down what it read; Harness/PublishedSlice.cs compares the same.
function Test-Publish {
    $record = Join-Path $published 'publish-inputs.txt'
    # The payload's marker too: a publish that was made before there was a payload has none,
    # and its record does not say so.
    foreach ($needed in $record, (Join-Path $published 'publish' 'BrowserAI.exe'), (Join-Path $published 'publish' 'payload' 'payload.json')) {
        if (-not [System.IO.File]::Exists($needed)) { return $false }
    }

    $known = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($line in [System.IO.File]::ReadAllLines($record)) {
        if (-not $line) { continue }
        $cut = $line.IndexOf(' ')
        if ($cut -lt 1) { return $false }
        $file = $line.Substring($cut + 1)
        $null = $known.Add($file)
        if (-not [System.IO.File]::Exists($file)) { return $false }
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $line.Substring(0, $cut)) { return $false }
    }

    foreach ($file in Get-PublishInput) {
        if (-not $known.Contains($file)) { return $false }
    }
    return $true
}

# Whether the groups that run now need the published program. The tests of the scripts look at
# one that is there, and are skipped where they need one and there is none.
function Test-NeedsPublish {
    return $now -contains 'Program' -or $now -contains 'Browser' -or
        ($now -contains 'Scripts' -and [System.IO.Directory]::Exists((Join-Path $published 'publish')))
}

# Whatever ends it, the lock goes: a person can call this script in a shell that stays open.
try {
    # A configuration of its own, because MSBuild does not compile again when only the rules
    # changed: after a build here, the next ordinary one would pass without the three.
    $configuration = 'Quick'
    $buildLog = Join-Path $logs 'quick-build.log'

    # Nothing of a commit goes into the programs, or each commit would compile all of them
    # again. The version has the number of commits in it, so all since the last tag get one.
    # The commit's hash is for a debugger that looks up the source online.
    $version = @()
    $tag = Invoke-Git @('describe', '--tags', '--abbrev=0', '--match', 'v*')
    if ($tag) { $version = @("-p:MinVerVersionOverride=$($tag[0].Substring(1))-alpha.0") }
    Write-Host 'Compiling the tests ...'
    $code = Invoke-Logged 'dotnet' (@('build', (Join-Path $suite 'BrowserAI.Tests.csproj'), '-c', $configuration, '-nologo', '-v:minimal', '-p:NoWarn=1701%3B1702%3BCA2000%3BCA5390%3BCA5403', '-p:EnableSourceLink=false') + $version) $buildLog
    if ($code -ne 0) {
        Select-String -LiteralPath $buildLog -Pattern ': error ' | ForEach-Object { $_.Line.Trim() } | Sort-Object -Unique | Select-Object -First 40 | Write-Host
        Write-Host "NOT COMPILED after $([int]$clock.Elapsed.TotalSeconds) s. The whole output: $buildLog"
        exit 1
    }
    Write-Host "Compiled after $([int]$clock.Elapsed.TotalSeconds) s."

    if ((Test-NeedsPublish) -and -not (Test-Publish)) {
        # Without a payload the publish would have none either, and every test of the program would fail.
        if (-not (Test-Path -LiteralPath (Join-Path $root 'payload' 'payload.json'))) {
            Write-Host 'NOT PUBLISHED: there is no payload, and a program that is published without one starts no browser. Make it first: pwsh -File build/payload/Build-Payload.ps1 -FromLock'
            exit 1
        }
        $publishLog = Join-Path $logs 'quick-publish.log'
        Write-Host 'Publishing the program ...'
        $code = Invoke-Logged 'dotnet' @('publish', (Join-Path $root 'src' 'BrowserAI' 'BrowserAI.csproj'), '-c', 'Release', '-r', 'win-x64', '--self-contained', '-nologo', '-v:minimal') $publishLog
        if ($code -ne 0) {
            Write-Host "NOT PUBLISHED after $([int]$clock.Elapsed.TotalSeconds) s. The whole output: $publishLog"
            exit 1
        }
        Write-Host "Published after $([int]$clock.Elapsed.TotalSeconds) s."
    }

    # Every test but those of the groups that do not run now. So a test that forgets its
    # mark runs here, and the harness then says which mark it needs. The groups go to the test
    # program by themselves as well, and it fails when the filter gave it other tests than those.
    $without = @($rings | Where-Object { $_ -notin $now } | ForEach-Object { "(Ring!=$_)" }) -join '&'
    $testLog = Join-Path $logs 'quick-check.log'
    Write-Host 'Running the tests ...'
    $code = Invoke-Logged (Join-Path $suite 'bin' $configuration 'net11.0-windows' 'BrowserAI.Tests.exe') @('--disable-logo', '--progress', 'off', '--treenode-filter', "/*/*/*/*[$without]") $testLog @{ BROWSERAI_QUICK_CHECK = @('Quick') + $now -join ',' }

    $lines = [System.IO.File]::ReadAllLines($testLog)
    for ($at = 0; $at -lt $lines.Count; $at++) {
        if ($lines[$at] -match '^failed ') { $lines[$at..([Math]::Min($at + 4, $lines.Count - 1))] | Write-Host }
    }
    $lines | Where-Object { $_ -match '^\s*(total|failed|succeeded|skipped|duration):' } | Write-Host

    $word = if ($code -eq 0) { 'GREEN' } else { "RED (exit $code)" }
    Write-Host "$word after $([int]$clock.Elapsed.TotalSeconds) s. The whole output: $testLog"
    Write-End
    exit $(if ($code -eq 0) { 0 } else { 1 })
}
finally {
    $only.Dispose()
}
