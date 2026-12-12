param([string]$RuntimeVersion = '9.0.23')
$ErrorActionPreference = 'Stop'
$output = Join-Path (Split-Path $PSScriptRoot) 'dist\release'
$project = Join-Path (Split-Path $PSScriptRoot) 'SharePrototype.csproj'
dotnet publish $project -c Release -r win-x64 --self-contained true -o $output `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true "-p:RuntimeFrameworkVersion=$RuntimeVersion"
if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }
$exe = Join-Path $output 'VirtualShare-win-x64.exe'
Copy-Item -LiteralPath (Join-Path $output 'SharePrototype.exe') -Destination $exe
$test = Start-Process -FilePath $exe -ArgumentList '--self-test' -WindowStyle Hidden -Wait -PassThru
if ($test.ExitCode -ne 0) { throw 'Self-tests failed. See dist\release\checks.' }
$digest = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
"$digest  VirtualShare-win-x64.exe" | Set-Content -LiteralPath "$exe.sha256" -Encoding Ascii
Write-Output "Release ready at $exe"
