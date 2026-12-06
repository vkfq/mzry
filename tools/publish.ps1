# Builds the release app folder: self-contained .NET 8 + ReadyToRun (fast startup, no runtime install needed).
$root = Resolve-Path "$PSScriptRoot\.."
# Only stop copies running from this repo (dist/bin), never the installed browser the user may be using.
Get-Process mzry -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith("$root", [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force
Remove-Item "$root\dist\app" -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish "$root\src\mzry\mzry.csproj" -c Release -r win-x64 --self-contained true `
  -p:PublishReadyToRun=true -p:DebugType=none -p:GenerateDocumentationFile=false -o "$root\dist\app"
if ($LASTEXITCODE -ne 0) { exit 1 }
"{0:N1} MB in {1} files" -f ((Get-ChildItem "$root\dist\app" -Recurse | Measure-Object Length -Sum).Sum / 1MB), (Get-ChildItem "$root\dist\app" -Recurse -File).Count
