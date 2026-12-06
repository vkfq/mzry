# Dev-only: stop running mzry, build Debug, launch with bench log.
Get-Process mzry -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 600
$b = dotnet build "$PSScriptRoot\..\src\mzry\mzry.csproj" -c Debug 2>&1 | Select-String " error |Build succeeded" | Sort-Object -Unique
$b
if (-not ($b -match "Build succeeded")) { exit 1 }
$env:MZRY_BENCH_LOG = "$env:TEMP\mzry-bench.log"; Remove-Item $env:MZRY_BENCH_LOG -ErrorAction SilentlyContinue
$exe = "$PSScriptRoot\..\src\mzry\bin\Debug\net8.0-windows\win-x64\mzry.exe"
if ($args.Count -gt 0) { Start-Process $exe -ArgumentList $args } else { Start-Process $exe }
Start-Sleep 4
Get-Content $env:MZRY_BENCH_LOG -ErrorAction SilentlyContinue
