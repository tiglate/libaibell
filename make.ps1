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
    Write-Host 'Usage: ./make.ps1 {build|test|format|clean} [arguments]'
    Write-Host 'Set CONFIGURATION=Release to override the default Debug configuration.'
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
    default {
        Show-Usage
        exit 2
    }
}
