# Optional Windows-only probe. Has no capture source other than its own fixture.
$ErrorActionPreference = "Stop"
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT -or ![Environment]::Is64BitProcess) {
    throw "This probe needs a Windows x64 interactive session."
}
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    $project = "tests/Groundfly.Capture.Probe"
    dotnet build $project -c Release
    if ($LASTEXITCODE -ne 0) { throw "Probe build failed" }
    $report = dotnet run --project $project -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw "Window capture validation failed" }
    $json = $report | ConvertFrom-Json | ConvertTo-Json -Depth 5
    New-Item -Path "artifacts/capture-probe" -ItemType Directory -Force | Out-Null
    $json | Set-Content -Path "artifacts/capture-probe/report.json" -Encoding utf8
    Write-Host $json
    if (($json | ConvertFrom-Json).wgc.frameAgeStatus -ne "valid") {
        Write-Warning "Source timestamp check failed. WGC frame age is unavailable for this run."
    }
} finally {
    Pop-Location
}
