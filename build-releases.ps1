$ErrorActionPreference = "Stop"

$proj = Join-Path $PSScriptRoot "src\RTXCS2Tuner\RTXCS2Tuner.csproj"
$outRoot = Join-Path $PSScriptRoot "publish\releases"
$portableDir = Join-Path $outRoot "portable_tmp"
$liteDir = Join-Path $outRoot "lite_tmp"

if (Test-Path $outRoot) { Remove-Item -Recurse -Force $outRoot }
New-Item -ItemType Directory -Force -Path $outRoot | Out-Null

dotnet publish $proj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $portableDir
Copy-Item (Join-Path $portableDir "RTXCS2Tuner.exe") (Join-Path $outRoot "RTXCS2Tuner-Portable.exe") -Force

dotnet publish $proj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o $liteDir
Copy-Item (Join-Path $liteDir "RTXCS2Tuner.exe") (Join-Path $outRoot "RTXCS2Tuner-Lite.exe") -Force

Remove-Item -Recurse -Force $portableDir, $liteDir
Get-ChildItem $outRoot | Select-Object Name, Length
