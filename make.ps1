#!/usr/bin/env pwsh
# Keep in sync with make.sh: every action, environment variable and argument rule must match.
# Only platform-specific details (shell syntax, interpreter name) may differ.

[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$Action = '',

    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$Arguments = @()
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = $PSScriptRoot
$solution = Join-Path $repoRoot 'libaibell.slnx'
$configuration = if ($env:CONFIGURATION) { $env:CONFIGURATION } else { 'Debug' }

function Show-Usage {
    Write-Host 'Usage: ./make.ps1 {build|test|coverage|format|clean|docs} [arguments]'
    Write-Host 'Set CONFIGURATION=Release to override the default Debug configuration.'
    Write-Host 'coverage measures the codecs on Linux x64 with CONFIGURATION=Debug and checks tests/coverage-baseline.json.'
    Write-Host 'docs builds the documentation site into docs/_site with docfx; add --serve to browse it on http://localhost:8080.'
}

function Test-LinuxX64 {
    # Windows PowerShell 5.1 (.NET Framework) has no RuntimeInformation.OSArchitecture and always runs on Windows.
    if ($PSVersionTable.PSVersion.Major -lt 6) { return $false }
    $info = [System.Runtime.InteropServices.RuntimeInformation]
    return $info::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Linux) -and $info::OSArchitecture -eq 'X64'
}

# Runs a native command and stops the script with its exit code on failure (the equivalent of set -e).
function Invoke-Native {
    param([string]$Command, [string[]]$CommandArguments)
    & $Command @CommandArguments
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

switch ($Action) {
    'build' {
        Invoke-Native dotnet (@('build', $solution, '--configuration', $configuration, '--maxcpucount:1') + $Arguments)
    }
    'test' {
        Invoke-Native dotnet (@('test', $solution, '--configuration', $configuration, '--maxcpucount:1') + $Arguments)
    }
    'coverage' {
        if (-not (Test-LinuxX64) -or $configuration -ne 'Debug') {
            [Console]::Error.WriteLine('The coverage baseline uses Linux x64 and CONFIGURATION=Debug.')
            exit 2
        }
        Set-Location $repoRoot
        Invoke-Native dotnet @('tool', 'restore')
        Invoke-Native dotnet (@('build', $solution, '--configuration', 'Debug', '--maxcpucount:1') + $Arguments)
        $env:DOTNET_COVERAGE_TELEMETRY_OPTOUT = '1'
        Invoke-Native dotnet @('tool', 'run', 'dotnet-coverage', '--', 'collect', '--settings', 'tests/coverage.settings.xml',
            '--output-format', 'cobertura', '--output', 'artifacts/coverage/codecs.cobertura.xml', '--nologo',
            (Join-Path $repoRoot 'make.ps1'), 'test', '--no-build', '--no-restore')
        Invoke-Native dotnet @('run', '--project', 'tools/CoverageGate', '--configuration', 'Debug', '--', 'artifacts/coverage/codecs.cobertura.xml')
    }
    'format' {
        Invoke-Native dotnet (@('format', 'whitespace', $solution) + $Arguments)
    }
    'clean' {
        Invoke-Native dotnet (@('clean', $solution, '--configuration', $configuration, '--maxcpucount:1') + $Arguments)
        $artifactsDir = Join-Path $repoRoot 'artifacts'
        if ($artifactsDir -ne (Join-Path $repoRoot 'artifacts')) {
            [Console]::Error.WriteLine("Refusing to clean unexpected path: $artifactsDir")
            exit 1
        }
        if (Test-Path -LiteralPath $artifactsDir) { Remove-Item -LiteralPath $artifactsDir -Recurse -Force }
    }
    'docs' {
        Set-Location $repoRoot
        Invoke-Native dotnet @('tool', 'restore')
        Invoke-Native dotnet (@('tool', 'run', 'docfx', '--', 'docs/docfx.json') + $Arguments)
    }
    default {
        Show-Usage
        exit 2
    }
}
