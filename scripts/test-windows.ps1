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
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --desktop
    if ($LASTEXITCODE -ne 0) { throw "Desktop integration failed" }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --practice
    if ($LASTEXITCODE -ne 0) { throw "Practice voice replay failed" }
    $out = Join-Path $repo "artifacts/smoke"
    New-Item -Path $out -ItemType Directory -Force | Out-Null
    $app = Join-Path $repo "src/Groundfly.Windows/bin/Release/net10.0-windows/Groundfly.exe"
    $proc = Start-Process -FilePath $app -ArgumentList "--smoke-test" -PassThru -WorkingDirectory $out
    if (-not $proc.WaitForExit(45000)) {
        $proc.Kill()
        throw "WPF smoke test timed out"
    }
    $proc.Refresh()
    Get-Content (Join-Path $out "smoke-result.txt")
    if ($proc.ExitCode -ne 0) { throw "WPF smoke test failed" }
    dotnet publish src/Groundfly.Windows -c Release -r win-x64 --self-contained true -o artifacts/app
    if ($LASTEXITCODE -ne 0) { throw "Windows publish failed" }
} finally {
    Pop-Location
}
