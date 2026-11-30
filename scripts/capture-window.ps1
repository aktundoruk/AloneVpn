# Opens the desktop app, saves a picture of its window and closes it again.
# Used to check the interface after a change:
#   scripts\capture-window.ps1 -Exe artifacts\app-win-x64\AloneVpnApp.exe -Out shot.png -Tab 1
param(
    [Parameter(Mandatory)] [string] $Exe,
    [Parameter(Mandatory)] [string] $Out,
    [int] $Tab = 0,
    [int] $SettleSeconds = 3
)

Add-Type -AssemblyName System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class WindowCapture {
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
}
'@
[WindowCapture]::SetProcessDPIAware() | Out-Null

$env:ALONEVPN_APP_TAB = "$Tab"
$process = Start-Process (Resolve-Path $Exe) -PassThru
try {
    $handle = [IntPtr]::Zero
    for ($i = 0; $i -lt 60 -and $handle -eq [IntPtr]::Zero; $i++) {
        Start-Sleep -Milliseconds 250
        $process.Refresh()
        $handle = $process.MainWindowHandle
    }
    if ($handle -eq [IntPtr]::Zero) { throw "the window did not appear" }

    Start-Sleep -Seconds $SettleSeconds
    $rect = New-Object WindowCapture+RECT
    [WindowCapture]::GetWindowRect($handle, [ref]$rect) | Out-Null
    $bitmap = New-Object System.Drawing.Bitmap(($rect.R - $rect.L), ($rect.B - $rect.T))
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    $hdc = $graphics.GetHdc()
    # 2 = PW_RENDERFULLCONTENT: also captures windows drawn by the GPU compositor
    [WindowCapture]::PrintWindow($handle, $hdc, 2) | Out-Null
    $graphics.ReleaseHdc($hdc)
    $graphics.Dispose()
    $bitmap.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
}
finally {
    $env:ALONEVPN_APP_TAB = $null
    if (-not $process.HasExited) {
        $process.CloseMainWindow() | Out-Null
        if (-not $process.WaitForExit(3000)) { $process.Kill() }
    }
}
