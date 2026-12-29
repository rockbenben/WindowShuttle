#Requires -Version 7.4
# Package the installer and the four single-file profiles with a shared release manifest.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^v\d+\.\d+\.\d+$')][string]$Tag,
    [string]$PublishRoot = "$PSScriptRoot/../src/WindowShuttle.App/bin/Release",
    [Parameter(Mandatory)][string]$Installer,
    [string]$OutputDirectory = '.',
    [switch]$RequireSigning
)
$ErrorActionPreference = 'Stop'
$PublishRoot = (Resolve-Path -LiteralPath $PublishRoot).ProviderPath
$Installer = (Resolve-Path -LiteralPath $Installer).ProviderPath
if (-not (Test-Path -LiteralPath $Installer -PathType Leaf)) { throw "Missing installer: $Installer" }
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$outputRoot = (Resolve-Path -LiteralPath $OutputDirectory).ProviderPath

$expectedVersion = $Tag.Substring(1)
$profiles = foreach ($arch in 'x64', 'arm64') {
    foreach ($form in '', '-needs-dotnet10') {
        $directory = Join-Path $PublishRoot "publish-$arch$form"
        $exe = Join-Path $directory 'WindowShuttle.exe'
        $files = @(Get-ChildItem -LiteralPath $directory -Recurse -Force -File)
        if ($files.Count -ne 1 -or $files[0].FullName -ne $exe) { throw "Expected only WindowShuttle.exe in $directory" }
        $stream = [IO.File]::OpenRead($exe)
        try {
            $reader = [IO.BinaryReader]::new($stream)
            if ($reader.ReadUInt16() -ne 0x5a4d) { throw "Invalid PE: $exe" }
            $stream.Position = 0x3c
            $offset = $reader.ReadInt32()
            $stream.Position = $offset
            if ($reader.ReadUInt32() -ne 0x4550) { throw "Invalid PE signature: $exe" }
            $machine = if ($arch -eq 'x64') { 0x8664 } else { 0xaa64 }
            if ($reader.ReadUInt16() -ne $machine) { throw "Expected $arch PE: $exe" }
        } finally { $stream.Dispose() }
        # A successful smoke does not prove that a stale publish directory contains this release.
        $productVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductVersion
        if (($productVersion -split '\+', 2)[0] -cne $expectedVersion) {
            throw "Expected product version $expectedVersion in $exe, got '$productVersion'"
        }
        @{ Arch = $arch; Form = $form; Exe = $exe }
    }
}

$executables = @($Installer) + $profiles.Exe
$signatures = @(Get-AuthenticodeSignature -LiteralPath $executables)
$signedCount = @($signatures | Where-Object Status -eq Valid).Count
if ($RequireSigning -and $signedCount -ne $executables.Count) { throw 'Configured signing did not produce valid signatures for every executable' }
$signing = if ($signedCount -eq $executables.Count) {
    'All five executables have verified Authenticode signatures. / 五个可执行文件均已验证 Authenticode 签名。'
} else {
    'Some or all executables are unsigned. If SmartScreen appears, choose **More info → Run anyway**. / 部分或全部可执行文件未经代码签名。若出现 SmartScreen 提示，请选择**更多信息 → 仍要运行**。'
}

$installerAsset = Join-Path $outputRoot "WindowShuttle-$Tag-setup.exe"
if ($installerAsset -ne $Installer) { Copy-Item -LiteralPath $Installer -Destination $installerAsset -Force }
$assets = @($installerAsset)
$nativeArch = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant()
foreach ($profile in $profiles) {
    $zip = Join-Path $outputRoot "WindowShuttle-$Tag-win-$($profile.Arch)$($profile.Form).zip"
    Compress-Archive -LiteralPath $profile.Exe -DestinationPath $zip -Force
    $sandbox = [IO.Directory]::CreateTempSubdirectory('windowshuttle-package-').FullName
    try {
        Expand-Archive -LiteralPath $zip -DestinationPath $sandbox
        $unpackedExe = Join-Path $sandbox 'WindowShuttle.exe'
        if ((Get-FileHash -LiteralPath $profile.Exe).Hash -ne (Get-FileHash -LiteralPath $unpackedExe).Hash) { throw "ZIP content mismatch: $zip" }
        if ($profile.Arch -eq $nativeArch) {
            & "$PSScriptRoot/test-release-smoke.ps1" -Executable $unpackedExe
        }
        $assets += $zip
    } finally {
        $resolved = [IO.Path]::GetFullPath($sandbox)
        if ([IO.Path]::GetDirectoryName($resolved) -ne [IO.Path]::GetTempPath().TrimEnd('\')) { throw 'Unexpected package cleanup directory' }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}

$checksums = Join-Path $outputRoot 'SHA256SUMS.txt'
# The explicit inventory excludes stale packages and the checksum file itself.
$lines = $assets | Get-FileHash -Algorithm SHA256 | ForEach-Object { '{0}  {1}' -f $_.Hash.ToLowerInvariant(), (Split-Path $_.Path -Leaf) }
[IO.File]::WriteAllText($checksums, ($lines -join [char]10) + [char]10)
if ($env:GITHUB_OUTPUT) {
    $files = (@($assets) + $checksums) | ForEach-Object { $_.Replace('\', '/') }
    [IO.File]::AppendAllText($env:GITHUB_OUTPUT, ((@('files<<END_ASSETS') + $files + 'END_ASSETS') -join [char]10) + [char]10)
    "signing=$signing" >> $env:GITHUB_OUTPUT
}
Write-Host "Packaged $($assets.Count) assets. Checksums: $checksums"
