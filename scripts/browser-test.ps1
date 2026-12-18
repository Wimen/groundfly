param([switch]$Build, [switch]$Short, [switch]$Qwen, [switch]$Conversation, [switch]$Handoff, [switch]$Match, [switch]$TypedFixture, [switch]$TaskVoice, [switch]$Vision, [switch]$Existing)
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
if ($Match -and !$TypedFixture) {
    $arguments = @("--driver", "tests/Groundfly.Windows.Tests/bin/Release/net10.0-windows/Groundfly.Windows.Tests.dll")
    if ($Qwen) { $arguments += "--qwen" }
    if ($TaskVoice) { $arguments += "--voice" }
    if ($Vision) { $arguments += "--vision" }
    if ($Existing) { $arguments += "--existing" }
    python tests/browser/collaboration.py @arguments
    if ($LASTEXITCODE) { throw "Board collaboration failed." }
    if (!$TaskVoice -and !$Existing -and !$Qwen -and $env:GITHUB_WORKFLOW -eq "Windows validation") {
        python tests/browser/collaboration.py @arguments --cancel
        if ($LASTEXITCODE) { throw "Board cancellation failed." }
    }
    return
}
$flags = @("--channel", "msedge", "--driver", "tests/Groundfly.Windows.Tests/bin/Release/net10.0-windows/Groundfly.Windows.Tests.dll")
if ($Short) { $flags += "--short" }
if ($Qwen) { $flags += "--qwen" }
if ($Conversation) { $flags += "--conversation" }
if ($Handoff) { $flags += "--handoff" }
if ($TypedFixture) {
    if (!$Match -or $Qwen -or $TaskVoice -or $Vision -or $Existing -or $Conversation -or $Handoff -or $Short) {
        throw "The typed fixture requires a dedicated offline match."
    }
    $flags += "--typed-fixture"
}
python tests/browser/gomoku.py @flags
if ($LASTEXITCODE) { throw "Browser acceptance check failed." }
