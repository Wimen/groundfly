$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    dotnet build Groundfly.slnx -c Release
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed" }
    dotnet run --project tests/Groundfly.Tests -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw "Core checks failed" }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --offline
    if ($LASTEXITCODE -ne 0) { throw "Offline voice replay failed" }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --correction
    if ($LASTEXITCODE -ne 0) { throw "Multi-turn correction failed" }
    $failed = [System.Collections.Generic.List[string]]::new()
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --desktop
    if ($LASTEXITCODE -ne 0) { $failed.Add("Desktop integration") }
    $out = Join-Path $repo "artifacts/smoke"
    New-Item -Path $out -ItemType Directory -Force | Out-Null
    dotnet publish src/Groundfly.Windows -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o artifacts/app
    if ($LASTEXITCODE -ne 0) { throw "Windows publish failed" }
    $app = Join-Path $repo "artifacts/app/Groundfly.exe"
    $sum = (Get-FileHash $app -Algorithm SHA256).Hash.ToLowerInvariant()
    "$sum  Groundfly.exe" | Set-Content "artifacts/app/SHA256SUMS.txt" -Encoding ascii
    Copy-Item "docs/START.txt" "artifacts/app/START.txt"
    Write-Host "Windows x64 executable SHA256 $sum"
    $env:GROUNDFLY_PACKAGED_TEST = $app
    try {
        dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --practice
        if ($LASTEXITCODE -ne 0) { $failed.Add("Practice voice replay") }
    } finally { $env:GROUNDFLY_PACKAGED_TEST = $null }
    $proc = Start-Process -FilePath $app -ArgumentList "--smoke-test" -PassThru -WorkingDirectory $out
    if (-not $proc.WaitForExit(45000)) {
        $proc.Kill()
        throw "WPF smoke test timed out"
    }
    $proc.Refresh()
    Get-Content (Join-Path $out "smoke-result.txt")
    if ($proc.ExitCode -ne 0) { throw "WPF smoke test failed" }
    if ($env:GITHUB_ACTIONS -eq "true") {
        dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --notepad
        if ($LASTEXITCODE -ne 0) { $failed.Add("Notepad integration") }
    }
    if ($failed.Count) { throw "Failed suites: $($failed -join ', ')" }
    if ((Get-FileHash $app -Algorithm SHA256).Hash.ToLowerInvariant() -ne $sum) { throw "Published binary changed" }
} finally {
    Pop-Location
}
