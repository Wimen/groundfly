#Requires -Version 7.4
# The full suite and installer rehearsal ship the exact same four files.
$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
if ((Get-Location).Path -ne $repo) { throw "Run from the repository root." }
dotnet publish src/Groundfly.Windows -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o artifacts/app
if ($LASTEXITCODE -ne 0) { throw "Windows publish failed" }
$app = Join-Path $repo "artifacts/app/Groundfly.exe"
$sum = (Get-FileHash $app -Algorithm SHA256).Hash.ToLowerInvariant()
"$sum  Groundfly.exe" | Set-Content "artifacts/app/SHA256SUMS.txt" -Encoding ascii
Copy-Item "docs/START.txt" "artifacts/app/START.txt"
$notices = Join-Path $repo "artifacts/app/NOTICES.txt"
Copy-Item "docs/THIRD-PARTY-NOTICES.txt" $notices
$deps = Get-Content "src/Groundfly.Windows/bin/Release/net10.0-windows/win-x64/Groundfly.deps.json" -Raw | ConvertFrom-Json -AsHashtable
$runtime = $deps.libraries.Keys | Where-Object { $_ -like "runtimepack.Microsoft.NETCore.App.Runtime.win-x64/*" }
$runtimeVersion = ($runtime -split "/")[-1]
$assets = Get-Content "src/Groundfly.Windows/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
$noticeSource = $assets.packageFolders.Keys | ForEach-Object {
    Join-Path $_ "microsoft.netcore.app.runtime.win-x64/$runtimeVersion/THIRD-PARTY-NOTICES.TXT"
} | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $noticeSource) { throw "Runtime notices not found" }
Add-Content -Path $notices -Value ""
Get-Content -Raw $noticeSource | Add-Content -Path $notices
Write-Host "Windows x64 executable SHA256 $sum"
$revision = (git rev-parse --verify HEAD)
if ($LASTEXITCODE -ne 0) { throw "Missing source revision" }
./scripts/verify-windows.ps1 -Folder "artifacts/app" -ExpectedSha256 $sum -Commit $revision -AllowUnsignedRelease
