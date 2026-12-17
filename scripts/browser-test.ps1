param([switch]$Build, [switch]$Short, [switch]$Qwen, [switch]$Conversation, [switch]$Handoff, [switch]$Match)
$ErrorActionPreference = "Stop"
if ($env:RUNNER_ENVIRONMENT -ne "github-hosted" -or $env:GITHUB_ACTIONS -ne "true") {
    throw "Use the disposable hosted Windows desktop for input tests."
}
if ($Build) {
    if ($env:DASHSCOPE_API_KEY -or $env:MOSS_API_KEY) { throw "Build without credentials." }
    dotnet build Groundfly.slnx -c Release
    if ($LASTEXITCODE) { throw "Build failed." }
    dotnet tests/Groundfly.Tests/bin/Release/net10.0/Groundfly.Tests.dll
    if ($LASTEXITCODE) { throw "Offline checks failed." }
    python -m pip install --disable-pip-version-check --only-binary=:all: playwright==1.62.0
    if ($LASTEXITCODE) { throw "Playwright unavailable." }
    return
}
$flags = @("--channel", "msedge", "--driver", "tests/Groundfly.Windows.Tests/bin/Release/net10.0-windows/Groundfly.Windows.Tests.dll")
if ($Short) { $flags += "--short" }
if ($Qwen) { $flags += "--qwen" }
if ($Conversation) { $flags += "--conversation" }
if ($Handoff) { $flags += "--handoff" }
if ($Match) { $flags += "--match" }
python tests/browser/gomoku.py @flags
if ($LASTEXITCODE) { throw "Browser acceptance check failed." }
