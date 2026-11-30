# Builds the Windows setup program: publishes both executables into a clean
# folder and compiles installer\AloneVpn.iss with Inno Setup.
#   scripts\build-setup.ps1        -> artifacts\setup\AloneVpn-Setup-<version>.exe
# Needs Inno Setup 6.1 or later (winget install JRSoftware.InnoSetup).

$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup was not found; install it with: winget install JRSoftware.InnoSetup" }

# The version is the one the programs themselves carry.
[xml] $project = Get-Content (Join-Path $root "src\AloneVpn\AloneVpn.csproj")
$version = ($project.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw "no <Version> in src\AloneVpn\AloneVpn.csproj" }

# A folder of its own, so that nothing left over from running the programs
# out of artifacts\app-win-x64 can end up in the setup or block the build.
$stage = Join-Path $root "artifacts\setup-stage"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
& (Join-Path $PSScriptRoot "publish-windows.ps1") -Out "artifacts\setup-stage" | Out-Null

& $iscc "/DAppVersion=$version" "/DSourceDir=$stage" "/Q" (Join-Path $root "installer\AloneVpn.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE" }

$setup = Join-Path $root "artifacts\setup\AloneVpn-Setup-$version.exe"
Get-Item $setup | Select-Object Name, @{ n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } },
    @{ n = "SHA256"; e = { (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower() } }
