# Builds the Windows setup program: publishes both executables into a clean
# folder and compiles installer\AloneVpn.iss with Inno Setup.
#   scripts\build-setup.ps1        -> artifacts\setup\AloneVpn-Setup-<version>.exe
# Needs Inno Setup 6.1 or later (winget install JRSoftware.InnoSetup).
#   -SkipRuntimeCheck  build even when a newer .NET runtime patch has been published
param([switch] $SkipRuntimeCheck)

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

# The setup carries its own copy of the .NET runtime, so it must not be built
# with a patch that Microsoft has already replaced (see Directory.Build.props).
[xml] $props = Get-Content (Join-Path $root "Directory.Build.props")
$pinned = ($props.Project.PropertyGroup | Where-Object { $_.RuntimeFrameworkVersion } | Select-Object -First 1).RuntimeFrameworkVersion
if (-not $pinned) { throw "no <RuntimeFrameworkVersion> in Directory.Build.props" }
if (-not $SkipRuntimeCheck) {
    $channel = ($pinned -split '\.')[0..1] -join '.'
    try {
        $latest = (Invoke-RestMethod "https://raw.githubusercontent.com/dotnet/core/main/release-notes/$channel/releases.json" -TimeoutSec 20)."latest-runtime"
    }
    catch {
        throw "could not find out the latest .NET $channel runtime ($($_.Exception.Message)). Check the connection, or pass -SkipRuntimeCheck to build with $pinned anyway."
    }
    if ($latest -ne $pinned) {
        throw ".NET $latest is out, but Directory.Build.props still names $pinned. Change it to $latest, run the tests, then build again (or pass -SkipRuntimeCheck)."
    }
}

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
