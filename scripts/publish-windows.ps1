# Builds the Windows release folder: the service/command line program and the
# desktop app side by side, each as a single self-contained file.
#   scripts\publish-windows.ps1            -> artifacts\app-win-x64
param([string] $Out = "artifacts\app-win-x64")

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$target = Join-Path $root $Out
$common = @("-c", "Release", "-r", "win-x64", "--self-contained",
    "-p:PublishSingleFile=true", "-p:DebugType=none", "-o", $target, "-nologo", "-v", "q")

dotnet publish (Join-Path $root "src\AloneVpn\AloneVpn.csproj") @common
if ($LASTEXITCODE -ne 0) { throw "publishing alonevpn failed" }

# The app's native rendering libraries are packed into the executable as well.
dotnet publish (Join-Path $root "src\AloneVpn.App\AloneVpn.App.csproj") @common "-p:IncludeNativeLibrariesForSelfExtract=true"
if ($LASTEXITCODE -ne 0) { throw "publishing the desktop app failed" }

Remove-Item (Join-Path $target "*.pdb") -Force -ErrorAction SilentlyContinue
Get-ChildItem $target | Select-Object Name, @{ n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } }
