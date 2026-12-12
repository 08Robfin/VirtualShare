param(
    [string]$ObsRoot = (Join-Path $env:ProgramFiles 'obs-studio'),
    [string]$Destination,
    [switch]$FrameworkDependent,
    [switch]$SkipDownloads
)

# This is an explicit, future packaging command. It is never run by the editor.
# No packaging commands have been executed during source-only development.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot
if (-not $Destination) { $Destination = Join-Path $projectRoot ('dist\VirtualShare-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$destinationPath = [IO.Path]::GetFullPath($Destination)
$workspacePath = [IO.Path]::GetFullPath($projectRoot).TrimEnd('\') + '\'
if (-not $destinationPath.StartsWith($workspacePath, [StringComparison]::OrdinalIgnoreCase)) { throw 'Choose a packaging destination inside this workspace.' }
if (Test-Path -LiteralPath $destinationPath) { throw 'The destination already exists. Choose a new directory; this script never deletes an old build.' }
$core = Join-Path $ObsRoot 'bin\64bit\obs.dll'
if (-not (Test-Path -LiteralPath $core)) { throw 'OBS 32.0.1 capture libraries were not found.' }
$engineVersion = (Get-Item -LiteralPath $core).VersionInfo.ProductVersion
if ($engineVersion -notmatch '^32\.0\.1(?:\D|$)') { throw "This package currently targets OBS 32.0.1, found $engineVersion. Verify the native API before packaging another version." }

New-Item -ItemType Directory -Path $destinationPath | Out-Null
$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
& dotnet publish (Join-Path $projectRoot 'SharePrototype.csproj') -c Release -r win-x64 --self-contained $selfContained -o $destinationPath -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw 'Publishing the Windows app failed.' }

$engine = Join-Path $destinationPath 'engine'
$bin = Join-Path $engine 'bin\64bit'
$plugins = Join-Path $engine 'obs-plugins\64bit'
$data = Join-Path $engine 'data'
New-Item -ItemType Directory -Force -Path $bin,$plugins,(Join-Path $data 'obs-plugins') | Out-Null

# Keep native dependencies app-local. Copy library files, not OBS's executable,
# Qt UI, browser runtime, debug symbols, or user profiles. Unused DLLs are not loaded.
Get-ChildItem -LiteralPath (Join-Path $ObsRoot 'bin\64bit') -File -Filter '*.dll' |
    Where-Object { $_.Name -notmatch '^(Qt6|obs-frontend|obs-scripting)' } |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $bin }
Copy-Item -LiteralPath (Join-Path $ObsRoot 'data\libobs') -Destination (Join-Path $data 'libobs') -Recurse
foreach ($module in @('win-capture','win-dshow','obs-text','image-source')) {
    Copy-Item -LiteralPath (Join-Path $ObsRoot "obs-plugins\64bit\$module.dll") -Destination $plugins
    $moduleData = Join-Path $ObsRoot "data\obs-plugins\$module"
    if (Test-Path -LiteralPath $moduleData) { Copy-Item -LiteralPath $moduleData -Destination (Join-Path $data "obs-plugins\$module") -Recurse }
}
# DirectShow and game-capture helpers can be resolved by win-capture at runtime.
# Only copy matching support files when they exist; do not execute them here.
Get-ChildItem -LiteralPath (Join-Path $ObsRoot 'obs-plugins\64bit') -File |
    Where-Object { $_.Name -match '^(graphics-hook|inject-helper|get-graphics-offsets|libdshowcapture)' -and $_.Extension -in @('.dll','.exe') } |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $plugins }

$driverTarget = Join-Path $destinationPath 'driver\package'
New-Item -ItemType Directory -Force -Path $driverTarget | Out-Null
$driverLocal = Join-Path $projectRoot 'driver\package'
if (Test-Path -LiteralPath (Join-Path $driverLocal 'MttVDD.inf')) {
    foreach ($name in @('MttVDD.inf','MttVDD.cat','MttVDD.dll','vdd_settings.xml')) { Copy-Item -LiteralPath (Join-Path $driverLocal $name) -Destination $driverTarget }
} elseif (-not $SkipDownloads) {
    $zip = Join-Path $destinationPath 'driver\driver.zip'
    Invoke-WebRequest 'https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/download/26.12.3/VirtualDisplayDriver-x64.Driver.Only.zip' -OutFile $zip
    Expand-Archive -LiteralPath $zip -DestinationPath $driverTarget
}

if (-not $SkipDownloads) {
    $dependencies = Join-Path $destinationPath 'dependencies'
    New-Item -ItemType Directory -Force -Path $dependencies | Out-Null
    $runtime = Join-Path $dependencies 'vc_redist.x64.exe'
    Invoke-WebRequest 'https://aka.ms/vs/17/release/vc_redist.x64.exe' -OutFile $runtime
    $signature = Get-AuthenticodeSignature -LiteralPath $runtime
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw 'The Microsoft runtime installer signature is invalid.' }
}

$licenses = Join-Path $destinationPath 'licenses'
New-Item -ItemType Directory -Force -Path $licenses | Out-Null
Copy-Item -LiteralPath (Join-Path $projectRoot 'docs/THIRD-PARTY-NOTICES.md') -Destination $licenses
if (Test-Path -LiteralPath (Join-Path $projectRoot 'driver\LICENSE.txt')) { Copy-Item -LiteralPath (Join-Path $projectRoot 'driver\LICENSE.txt') -Destination (Join-Path $licenses 'VirtualDisplayDriver-MIT.txt') }
if (-not $SkipDownloads) {
    Invoke-WebRequest 'https://raw.githubusercontent.com/obsproject/obs-studio/32.0.1/COPYING' -OutFile (Join-Path $licenses 'OBS-COPYING.txt')
    Invoke-WebRequest 'https://github.com/obsproject/obs-studio/archive/refs/tags/32.0.1.zip' -OutFile (Join-Path $licenses 'OBS-32.0.1-source.zip')
}
$sourceFiles = Get-ChildItem -LiteralPath $projectRoot -File | Where-Object { $_.Extension -in @('.cs','.csproj','.xaml','.manifest','.ps1','.md') -or $_.Name -eq '.gitignore' }
Compress-Archive -LiteralPath ($sourceFiles.FullName + @("src","assets","scripts","docs","licenses","LICENSE").ForEach({Join-Path $projectRoot $_})) -DestinationPath (Join-Path $licenses 'VirtualShare-source.zip')
Copy-Item -LiteralPath (Join-Path $projectRoot 'docs/PACKAGING.md') -Destination $destinationPath
[pscustomobject]@{ App='Virtual Share'; Engine='OBS 32.0.1'; Architecture='x64'; SelfContained=(-not $FrameworkDependent); Driver='26.12.3'; BuiltAt=[DateTimeOffset]::Now; SourceIncluded=$true } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $destinationPath 'package-info.json') -Encoding utf8
Write-Output "Prepared development package: $destinationPath"
Write-Output 'Validate it on a clean Windows machine before distributing it. See PACKAGING.md for the third-party source/license review still required for public release.'

