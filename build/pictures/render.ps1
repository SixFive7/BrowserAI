# SPDX-FileCopyrightText: 2026 Jori Huisman
# SPDX-License-Identifier: LicenseRef-BrowserAI-FSL-1.1-MIT-5yr

<#
.SYNOPSIS
    Writes BrowserAI's own page to static files, with a made-up state.

.DESCRIPTION
    Compiles Render.cs with the C# compiler that PowerShell 7 carries, against the
    built BrowserAI.Page.dll, BrowserAI.Core.dll and Velopack.dll, and runs it. It
    starts no BrowserAI and opens no window.

.PARAMETER Libraries
    The folder with those three files, as a build of tests/BrowserAI.Tests leaves them.

.PARAMETER Out
    Where the pages go, with their stylesheet and their script.
#>
param(
    [Parameter(Mandatory)][string]$Libraries,
    [Parameter(Mandatory)][string]$Out
)

$ErrorActionPreference = 'Stop'

New-Item -ItemType Directory -Force $Out | Out-Null
$assembly = Join-Path $Out 'BrowserAI.Tests.dll'

# Loads the compiler that Add-Type uses, so that its types can be named below.
Add-Type 'public class Warm {}'

$tree = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Render.cs')))
$references = [Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()

foreach ($file in Get-ChildItem (Join-Path $PSHOME 'ref') *.dll) {
    $references.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($file.FullName))
}

foreach ($name in 'BrowserAI.Page.dll', 'BrowserAI.Core.dll') {
    $references.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile((Join-Path $Libraries $name)))
}

$options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
$compilation = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('BrowserAI.Tests', [Microsoft.CodeAnalysis.SyntaxTree[]]@($tree), $references, $options)
$stream = [IO.File]::Create($assembly)
$result = $compilation.Emit($stream)
$stream.Dispose()

if (-not $result.Success) {
    $result.Diagnostics | Where-Object Severity -EQ 'Error' | Select-Object -First 25 | ForEach-Object { $_.ToString() }
    exit 1
}

foreach ($name in 'Velopack.dll', 'BrowserAI.Core.dll', 'BrowserAI.Page.dll') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $Libraries $name))
}

[Reflection.Assembly]::LoadFrom($assembly).GetType('Render').GetMethod('Go').Invoke($null, @([string]$Out))
