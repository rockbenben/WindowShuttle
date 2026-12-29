#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^v\d+\.\d+\.\d+$')][string]$Tag,
    [string]$PublishRoot = "$PSScriptRoot/../src/WindowShuttle.App/bin/Release",
    [Parameter(Mandatory)][string]$Installer
)
$ErrorActionPreference = 'Stop'
# Test against the real published binaries, not a fabricated PE lacking version metadata.
$wrongTag = if ($Tag -ceq 'v0.0.0') { 'v0.0.1' } else { 'v0.0.0' }
$root = [IO.Directory]::CreateTempSubdirectory('windowshuttle-version-check-').FullName
$previousOutput = $env:GITHUB_OUTPUT
try {
    $env:GITHUB_OUTPUT = $null
    $rejected = $false
    try {
        & "$PSScriptRoot/package-release.ps1" -Tag $wrongTag -PublishRoot $PublishRoot -Installer $Installer -OutputDirectory $root
    } catch {
        if ($_.Exception.Message -notlike "Expected product version $($wrongTag.Substring(1)) in *") { throw }
        $rejected = $true
    }
    if (!$rejected -or @(Get-ChildItem -LiteralPath $root -Force).Count) {
        throw 'A mismatched release must fail before writing any assets'
    }
    Write-Host 'PASS: version mismatch rejected before packaging'
} finally {
    $env:GITHUB_OUTPUT = $previousOutput
    $resolved = [IO.Path]::GetFullPath($root)
    if ([IO.Path]::GetDirectoryName($resolved) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        throw 'Unexpected version check cleanup directory'
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
