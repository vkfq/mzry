# Dev-only UI test harness: focuses the mzry window, sends keys/clicks via SendInput, captures screenshots.
param([string]$Cmd = "shot", [string]$Arg = "", [string]$Out = "$env:TEMP\mzry-shot.png")
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class W {
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(int f, int x, int y, int d, IntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, int flags, IntPtr extra);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("user32.dll")] public static extern bool AttachThreadInput(int a, int b, bool attach);
  [DllImport("kernel32.dll")] public static extern int GetCurrentThreadId();
  [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
  public struct RECT { public int L, T, R, B; }
}
"@
[W]::SetProcessDPIAware() | Out-Null
$p = Get-Process mzry -ErrorAction Stop | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
$h = $p.MainWindowHandle
$fgPid = 0; [W]::GetWindowThreadProcessId([W]::GetForegroundWindow(), [ref]$fgPid) | Out-Null
if ($fgPid -ne $p.Id) {
  # Foreground lock: attach to the foreground thread's input queue so SetForegroundWindow is honoured.
  $fgThread = [W]::GetWindowThreadProcessId([W]::GetForegroundWindow(), [ref]$fgPid); $me = [W]::GetCurrentThreadId()
  [W]::AttachThreadInput($me, $fgThread, $true) | Out-Null
  [W]::BringWindowToTop($h) | Out-Null; [W]::SetForegroundWindow($h) | Out-Null
  [W]::AttachThreadInput($me, $fgThread, $false) | Out-Null
  Start-Sleep -Milliseconds 200
  [W]::GetWindowThreadProcessId([W]::GetForegroundWindow(), [ref]$fgPid) | Out-Null
}
# Never send input or capture when another app is in front: keys would land in the user's app.
if ($fgPid -ne $p.Id -and $Cmd -ne "rect") { Write-Error "mzry is not in the foreground; nothing sent"; exit 3 }
$r = New-Object W+RECT; [W]::GetWindowRect($h, [ref]$r) | Out-Null
function Key([string[]]$vks, [int]$hold = 0) {
  $codes = $vks | ForEach-Object { [byte][System.Windows.Forms.Keys]$_ }
  foreach ($c in $codes) { [W]::keybd_event($c, 0, 0, [IntPtr]::Zero); Start-Sleep -Milliseconds 15 }
  if ($hold -gt 0) { Start-Sleep -Milliseconds $hold }
  [array]::Reverse($codes); foreach ($c in $codes) { [W]::keybd_event($c, 0, 2, [IntPtr]::Zero); Start-Sleep -Milliseconds 15 }
}
switch ($Cmd) {
  "key"   { Key ($Arg -split '\+') }
  "hold"  { $parts = $Arg -split ':'; Key ($parts[0] -split '\+') ([int]$parts[1]) }
  "repeat" { # Ctrl held + key auto-repeat: repeated key-down messages like a physically held key (~30/s)
            $parts = $Arg -split ':'; $mod = [byte][System.Windows.Forms.Keys]($parts[0]); $k = [byte][System.Windows.Forms.Keys]($parts[1]); $n = [int]$parts[2]
            [W]::keybd_event($mod, 0, 0, [IntPtr]::Zero)
            for ($i = 0; $i -lt $n; $i++) { [W]::keybd_event($k, 0, 0, [IntPtr]::Zero); Start-Sleep -Milliseconds 33 }
            [W]::keybd_event($k, 0, 2, [IntPtr]::Zero); [W]::keybd_event($mod, 0, 2, [IntPtr]::Zero) }
  "type"  { [System.Windows.Forms.SendKeys]::SendWait($Arg) }
  "click" { $xy = $Arg -split ','; [W]::SetCursorPos($r.L + [int]$xy[0], $r.T + [int]$xy[1]); Start-Sleep -Milliseconds 60
            $btn = if ($xy.Count -gt 2) { $xy[2] } else { 'l' }
            switch ($btn) { 'l' { [W]::mouse_event(2,0,0,0,[IntPtr]::Zero); [W]::mouse_event(4,0,0,0,[IntPtr]::Zero) }
                            'r' { [W]::mouse_event(8,0,0,0,[IntPtr]::Zero); [W]::mouse_event(16,0,0,0,[IntPtr]::Zero) }
                            'x1' { [W]::mouse_event(0x80,0,0,1,[IntPtr]::Zero); [W]::mouse_event(0x100,0,0,1,[IntPtr]::Zero) }
                            'x2' { [W]::mouse_event(0x80,0,0,2,[IntPtr]::Zero); [W]::mouse_event(0x100,0,0,2,[IntPtr]::Zero) }
                            'cl' { [W]::keybd_event(0x11,0,0,[IntPtr]::Zero); [W]::mouse_event(2,0,0,0,[IntPtr]::Zero); [W]::mouse_event(4,0,0,0,[IntPtr]::Zero); [W]::keybd_event(0x11,0,2,[IntPtr]::Zero) }
                            'm' { [W]::mouse_event(32,0,0,0,[IntPtr]::Zero); [W]::mouse_event(64,0,0,0,[IntPtr]::Zero) } } }
  "move"  { $xy = $Arg -split ','; [W]::SetCursorPos($r.L + [int]$xy[0], $r.T + [int]$xy[1]) }
  "drag"  { $a = $Arg -split ','; [W]::SetCursorPos($r.L + [int]$a[0], $r.T + [int]$a[1]); [W]::mouse_event(2,0,0,0,[IntPtr]::Zero)
            for ($i = 1; $i -le 20; $i++) { [W]::SetCursorPos($r.L + [int]$a[0] + ([int]$a[2]-[int]$a[0])*$i/20, $r.T + [int]$a[1]); Start-Sleep -Milliseconds 16 }
            Start-Sleep -Milliseconds 100; [W]::mouse_event(4,0,0,0,[IntPtr]::Zero) }
  "rect"  { "$($r.L),$($r.T),$($r.R),$($r.B)" }
}
if ($Cmd -eq "shot" -or $Out -ne "$env:TEMP\mzry-shot.png") {
  Start-Sleep -Milliseconds 450
  [W]::GetWindowRect($h, [ref]$r) | Out-Null
  $w = $r.R - $r.L; $hh = $r.B - $r.T
  $bmp = New-Object System.Drawing.Bitmap $w, $hh
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($r.L, $r.T, 0, 0, $bmp.Size)
  $bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose()
  "saved $Out ($w x $hh)"
}
