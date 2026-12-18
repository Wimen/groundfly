# Run only on a disposable Windows validation worker using the test-only command bar.
# Use an existing LibreOffice installation. This script never installs Office.
$ErrorActionPreference = "Stop"
if (!$IsWindows -or $env:RUNNER_ENVIRONMENT -ne "github-hosted" -or $env:GITHUB_ACTIONS -ne "true" -or
    $env:GITHUB_WORKFLOW -ne "Windows validation" -or $env:GITHUB_REPOSITORY -ne "Wimen/groundfly" -or
    $env:DASHSCOPE_API_KEY -or $env:MOSS_API_KEY -or $env:GROUNDFLY_PROVIDER) {
    throw "Expected an isolated offline Windows validation job."
}
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    if (Get-Process -Name "soffice", "soffice.bin", "Groundfly" -ErrorAction SilentlyContinue) {
        throw "Office integration needs an idle, disposable desktop."
    }
    dotnet build tests/Groundfly.Windows.Tests -c Release
    if ($LASTEXITCODE -ne 0) { throw "Windows test build failed." }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --fixture-office
    if ($LASTEXITCODE -ne 0) { throw "LibreOffice fixture verification failed." }
} finally {
    Pop-Location
}
