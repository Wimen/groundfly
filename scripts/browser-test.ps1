[CmdletBinding()]
param([switch]$Build)
$ErrorActionPreference = "Stop"
if ($env:RUNNER_ENVIRONMENT -ne "github-hosted" -or $env:GITHUB_ACTIONS -ne "true" -or
    $env:GITHUB_WORKFLOW -ne "Windows validation" -or $env:GITHUB_REPOSITORY -ne "Wimen/groundfly") {
    throw "Use the disposable hosted Windows desktop for input tests."
}
if ($env:DASHSCOPE_API_KEY -or $env:MOSS_API_KEY) { throw "Run without provider credentials." }
if ($Build) {
    dotnet build Groundfly.slnx -c Release
    if ($LASTEXITCODE) { throw "Build failed." }
    dotnet tests/Groundfly.Tests/bin/Release/net10.0/Groundfly.Tests.dll
    if ($LASTEXITCODE) { throw "Offline checks failed." }
    return
}

$driver = "tests/Groundfly.Windows.Tests/bin/Release/net10.0-windows/Groundfly.Windows.Tests.dll"
foreach ($scenario in "--dispatch-checks", "--launch", "--new-tab", "--search-results", "--canvas-handback", "--collaboration-notepad") {
    dotnet $driver $scenario
    if ($LASTEXITCODE) { throw "Windows check failed for $scenario." }
}
