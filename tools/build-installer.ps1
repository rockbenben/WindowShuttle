#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^v\d+\.\d+\.\d+$')][string]$Tag,
    [string]$OutputDirectory = '.',
    [string]$Compiler = "${env:ProgramFiles(x86)}/Inno Setup 6/ISCC.exe"
)
$ErrorActionPreference = 'Stop'
$compilerPath = (Resolve-Path -LiteralPath $Compiler).ProviderPath
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$output = (Resolve-Path -LiteralPath $OutputDirectory).ProviderPath
$name = "WindowShuttle-$Tag-setup"
$installer = Join-Path $output "$name.exe"
Write-Host "Compiling with $compilerPath"
& $compilerPath "/DAppVersion=$($Tag.Substring(1))" "/O$output" "/F$name" "$PSScriptRoot/installer/WindowShuttle.iss"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) { throw "Missing $installer" }
if ($env:GITHUB_OUTPUT) {
    "asset=$($installer.Replace('\', '/'))" >> $env:GITHUB_OUTPUT
}
