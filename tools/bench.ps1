# mzry benchmark harness — reproducible runs of the 10 scenarios from the spec.
# Measures the WHOLE process tree: mzry.exe + every msedgewebview2.exe descendant.
# Usage: powershell -ExecutionPolicy Bypass -File tools\bench.ps1 [-Exe dist\app\mzry.exe]
param([string]$Exe = "$PSScriptRoot\..\dist\app\mzry.exe", [string]$OutDir = "$PSScriptRoot\..\bench")
$ErrorActionPreference = "Stop"
$Exe = (Resolve-Path $Exe).Path
New-Item -ItemType Directory -Force $OutDir | Out-Null
$log = Join-Path $env:TEMP "mzry-bench-run.log"
$ui = "$PSScriptRoot\ui.ps1"
$cores = [Environment]::ProcessorCount
$results = [ordered]@{}

$light = @("https://en.wikipedia.org/wiki/Web_browser", "https://github.com/", "https://news.ycombinator.com/", "https://developer.mozilla.org/",
           "https://www.python.org/", "https://www.rust-lang.org/", "https://go.dev/", "https://www.w3.org/", "https://example.com/", "https://archive.org/")
$heavy = @("https://www.youtube.com/", "https://edition.cnn.com/", "https://www.reddit.com/", "https://www.amazon.com/", "https://www.nytimes.com/")

function Stop-Mzry { Get-Process mzry -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 1500
  Get-Process msedgewebview2 -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "*EdgeWebView*" } | Out-Null }

function Start-Mzry([string[]]$urls) {
  Stop-Mzry
  Remove-Item $log -ErrorAction SilentlyContinue
  $env:MZRY_BENCH_LOG = $log
  if ($urls.Count -gt 0) { Start-Process $Exe -ArgumentList $urls | Out-Null } else { Start-Process $Exe | Out-Null }
  for ($i = 0; $i -lt 100; $i++) { Start-Sleep -Milliseconds 100; if ((Test-Path $log) -and (Select-String -Path $log -Pattern "startup_ms" -Quiet)) { break } }
  [int]((Select-String -Path $log -Pattern "startup_ms=(\d+)").Matches[0].Groups[1].Value)
}

function Get-Tree {
  $root = Get-Process mzry -ErrorAction SilentlyContinue | Select-Object -First 1
  if (-not $root) { return @() }
  $all = Get-CimInstance Win32_Process | Select-Object ProcessId, ParentProcessId
  $ids = New-Object System.Collections.Generic.HashSet[int]; [void]$ids.Add($root.Id)
  do { $added = $false; foreach ($p in $all) { if ($ids.Contains([int]$p.ParentProcessId) -and $ids.Add([int]$p.ProcessId)) { $added = $true } } } while ($added)
  @($ids | ForEach-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue } | Where-Object { $_ })
}

function Measure-Tree([int]$seconds) {
  $t0 = Get-Tree; $cpu0 = @{}; foreach ($p in $t0) { try { $cpu0[$p.Id] = $p.TotalProcessorTime.TotalMilliseconds } catch {} }
  $sw = [Diagnostics.Stopwatch]::StartNew(); Start-Sleep -Seconds $seconds; $wall = $sw.Elapsed.TotalMilliseconds
  $t1 = Get-Tree; $cpuDelta = 0
  foreach ($p in $t1) { try { $c = $p.TotalProcessorTime.TotalMilliseconds; if ($cpu0.ContainsKey($p.Id)) { $cpuDelta += $c - $cpu0[$p.Id] } else { $cpuDelta += $c } } catch {} }
  $mz = $t1 | Where-Object { $_.ProcessName -eq "mzry" }
  [ordered]@{
    processes = $t1.Count
    private_mb = [math]::Round((($t1 | Measure-Object PrivateMemorySize64 -Sum).Sum) / 1MB, 1)
    working_set_mb = [math]::Round((($t1 | Measure-Object WorkingSet64 -Sum).Sum) / 1MB, 1)
    mzry_exe_private_mb = [math]::Round(($mz | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB, 1)
    cpu_percent_of_machine = [math]::Round(100 * $cpuDelta / ($wall * $cores), 2)
    cpu_percent_of_one_core = [math]::Round(100 * $cpuDelta / $wall, 2)
  }
}

function Flush([string]$label) { Start-Process $Exe -ArgumentList "--bench-flush=$label" -Wait; Start-Sleep -Milliseconds 300
  (Select-String -Path $log -Pattern "^\[$label\]" | Select-Object -Last 1).Line }
function UI([string]$cmd, [string]$arg = "") { & powershell -NoProfile -ExecutionPolicy Bypass -File $ui $cmd $arg | Out-Null }

Write-Host "1) cold start (first launch after publish/boot; OS file cache state noted in README)"
$results.cold_start_ms = Start-Mzry @()
Write-Host "   $($results.cold_start_ms) ms"

Write-Host "2) warm start x5"
$warm = @(); for ($i = 0; $i -lt 5; $i++) { $warm += Start-Mzry @() }
$results.warm_start_ms = [ordered]@{ runs = $warm; median = ($warm | Sort-Object)[2] }
Write-Host "   $($warm -join ', ') ms"

Write-Host "6) sustained idle CPU, empty window (search pop-up dismissed)"
Start-Mzry @() | Out-Null; Start-Sleep 3; UI key "Escape"; Start-Sleep 5
$results.idle_empty_30s = Measure-Tree 30

foreach ($n in 1, 5, 10) {
  Write-Host "3-5) idle with $n tab(s)"
  Start-Mzry ($light[0..($n - 1)]) | Out-Null
  Start-Sleep 25   # let pages finish loading and settle
  $results["idle_${n}_tabs"] = Measure-Tree 20
  Write-Host ("   {0}" -f ($results["idle_${n}_tabs"] | ConvertTo-Json -Compress))
}

Write-Host "7) active browsing memory, heavy sites (5 tabs) + UI latency while they load"
Start-Mzry $heavy | Out-Null
Start-Sleep 2
$results.ui_while_loading_heavy = Flush "loading"
Start-Sleep 25
$results.heavy_5_tabs_loaded = Measure-Tree 10
Write-Host ("   {0}" -f ($results.heavy_5_tabs_loaded | ConvertTo-Json -Compress))

Write-Host "8) rapid Ctrl+W through 10 tabs (key auto-repeat at ~30/s)"
Start-Mzry $light | Out-Null; Start-Sleep 15
Flush "pre" | Out-Null
UI repeat "ControlKey:W:14"; Start-Sleep 1.5
$results.ctrlw_ui = Flush "ctrlw"
$closes = Select-String -Path $log -Pattern "t=(\d+) tab_closed remaining=(\d+)" | ForEach-Object { [int]$_.Matches[0].Groups[1].Value }
$results.ctrlw_tabs_closed = $closes.Count
$results.ctrlw_span_ms = if ($closes.Count -gt 1) { $closes[-1] - $closes[0] } else { 0 }
$results.ctrlw_window_alive = [bool](Get-Process mzry -ErrorAction SilentlyContinue)
Start-Sleep 2
$results.after_ctrlw_tree = Measure-Tree 3

Write-Host "9) animation smoothness: search pop-up, panels, tab open/close"
Start-Mzry @("https://example.com/") | Out-Null; Start-Sleep 4; UI key "Escape"; Start-Sleep 1
Flush "pre2" | Out-Null
for ($i = 0; $i -lt 3; $i++) {
  UI key "ControlKey+T"; Start-Sleep -Milliseconds 700; UI key "Escape"; Start-Sleep -Milliseconds 500
  UI key "ControlKey+I"; Start-Sleep -Milliseconds 600; UI key "Escape"; Start-Sleep -Milliseconds 400
  UI key "ControlKey+H"; Start-Sleep -Milliseconds 600; UI key "Escape"; Start-Sleep -Milliseconds 400
}
$results.animation_frames = Flush "anim"

Write-Host "10) multiple windows: 3 windows x 3 tabs"
Start-Mzry $light[0..2] | Out-Null; Start-Sleep 3
Start-Process $Exe -ArgumentList $light[3..5]; Start-Sleep 3
Start-Process $Exe -ArgumentList $light[6..8]; Start-Sleep 20
$results.multi_window_3x3 = Measure-Tree 15
$results.multi_window_count = @((Get-Process mzry).Count)

Stop-Mzry
$results.machine = [ordered]@{ os = (Get-CimInstance Win32_OperatingSystem).Caption + " " + [Environment]::OSVersion.Version; cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name; logical_cores = $cores;
  ram_gb = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1);
  webview2 = (Get-ItemProperty "HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}" -ErrorAction SilentlyContinue).pv; date = (Get-Date).ToString("s") }
$json = $results | ConvertTo-Json -Depth 5
$json | Set-Content -Encoding utf8 (Join-Path $OutDir "results.json")
$json
