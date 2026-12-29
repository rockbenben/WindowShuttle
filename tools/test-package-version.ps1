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
    $output = Join-Path $root 'output'
    $script = "$PSScriptRoot/package-release.ps1"
    $arguments = @{ Tag=$Tag; PublishRoot=$PublishRoot; Installer=$Installer; OutputDirectory=$output }
    function ExpectFailure([string]$Message) {
        try { & $script @arguments }
        catch {
            if ($_.Exception.Message -notlike "*$Message*") { throw }
            Write-Host "PASS: $Message"
            return
        }
        throw "Expected failure: $Message"
    }
    $arguments.Tag = $wrongTag
    ExpectFailure "Expected product version $($wrongTag.Substring(1)) in *"
    $arguments.Tag = $Tag

    $renamed = Join-Path $root 'installer.msi'
    Copy-Item -LiteralPath $Installer -Destination $renamed
    $arguments.Installer = $renamed
    ExpectFailure 'Installer extension must be .exe'

    # Correct installer metadata cannot hide a stale application profile.
    $staleRoot = Join-Path $root 'stale'
    $staleDirectory = Join-Path $staleRoot 'publish-x64'
    New-Item -ItemType Directory -Path $staleDirectory -Force | Out-Null
    $staleExe = Join-Path $staleDirectory 'WindowShuttle.exe'
    Copy-Item -LiteralPath (Join-Path $PSHOME 'pwsh.exe') -Destination $staleExe
    $arguments.Installer = $Installer
    $arguments.PublishRoot = $staleRoot
    ExpectFailure "Expected product version $($Tag.Substring(1)) in $staleExe"
    $arguments.PublishRoot = $PublishRoot
    if (Test-Path -LiteralPath $output) { throw 'A mismatched release wrote assets' }

    # Positive control: validate and promote the same-path installer, then
    # intentionally stop before compression or executing any smoke binaries.
    function Compress-Archive { throw 'Fixture archive reached' }
    New-Item -ItemType Directory -Path $output -Force | Out-Null
    $asset = Join-Path $output "WindowShuttle-$Tag-setup.exe"
    Copy-Item -LiteralPath $Installer -Destination $asset
    $hash = (Get-FileHash -LiteralPath $asset).Hash
    $arguments.Installer = $asset
    ExpectFailure 'Fixture archive reached'
    if ((Get-FileHash -LiteralPath $asset).Hash -ne $hash -or @(Get-ChildItem -LiteralPath $output -Filter '.installer-*' -Force).Count) {
        throw 'Validated in-place installer snapshot was not preserved or cleaned up'
    }
} finally {
    $env:GITHUB_OUTPUT = $previousOutput
    $resolved = [IO.Path]::GetFullPath($root)
    if ([IO.Path]::GetDirectoryName($resolved) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        throw 'Unexpected version check cleanup directory'
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
