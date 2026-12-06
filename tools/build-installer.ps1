# Builds dist\mzry-setup.exe: publishes the app, adds the uninstaller, packs payload.zip, builds the setup.
$ErrorActionPreference = "Stop"
$root = (Resolve-Path "$PSScriptRoot\..").Path

& "$PSScriptRoot\publish.ps1"
if ($LASTEXITCODE -ne 0) { throw "publish failed" }

dotnet build "$root\installer\Uninstall\Uninstall.csproj" -c Release -o "$root\installer\Uninstall\out" | Select-String " error |Build succeeded"
if ($LASTEXITCODE -ne 0) { throw "uninstaller build failed" }
Copy-Item "$root\installer\Uninstall\out\mzry-uninstall.exe" "$root\dist\app\" -Force

# Manifest (relative path, size, SHA-256) that the installer verifies every extracted file against.
$app = "$root\dist\app"
Get-ChildItem $app -Recurse -File | ForEach-Object {
  "{0}`t{1}`t{2}" -f $_.FullName.Substring($app.Length + 1), $_.Length, (Get-FileHash $_.FullName -Algorithm SHA256).Hash
} | Set-Content -Encoding ascii "$root\installer\Setup\manifest.txt"

$zip = "$root\installer\Setup\payload.zip"
Remove-Item $zip -ErrorAction SilentlyContinue
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory("$root\dist\app", $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

dotnet build "$root\installer\Setup\Setup.csproj" -c Release -o "$root\installer\Setup\out" | Select-String " error |Build succeeded"
if ($LASTEXITCODE -ne 0) { throw "setup build failed" }
Copy-Item "$root\installer\Setup\out\mzry-setup.exe" "$root\dist\mzry-setup.exe" -Force
"mzry-setup.exe: {0:N1} MB" -f ((Get-Item "$root\dist\mzry-setup.exe").Length / 1MB)
