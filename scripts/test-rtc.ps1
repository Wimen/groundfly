#Requires -Version 7.4
# Requires the .NET 10 SDK, a populated NuGet cache, Python 3, Playwright
# with Chromium installed, and Edge on Windows. No downloads or keys by default.
# -RelayPort uses a local TCP TURN server and RTC_TEST_RELAY for loopback only.
# -QwenContinuation permits one billable 30-second probe after all local checks.
[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateRange(1024, 65535)][int]$RelayPort,
    [switch]$QwenContinuation
)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetDirectoryName($PSScriptRoot)
$python = if ($IsWindows) { 'python' } else { 'python3' }

function Invoke-RtcCheck([string]$Label, [string]$Program, [string[]]$Arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new($Program)
    $start.WorkingDirectory = $root
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($arg in $Arguments) { $start.ArgumentList.Add($arg) }

    # No inherited provider credentials, debug tracing or CI secrets. The
    # Python live probe removes its two settings before starting Playwright.
    $start.Environment.Clear()
    $names = @('PATH','HOME','USERPROFILE','LOCALAPPDATA','APPDATA','PROGRAMDATA','PROGRAMFILES',
        'PROGRAMFILES(X86)','SYSTEMROOT','WINDIR','SYSTEMDRIVE','PATHEXT','COMSPEC','TEMP','TMP',
        'TMPDIR','LANG','LC_ALL','XDG_CACHE_HOME','PLAYWRIGHT_BROWSERS_PATH','DOTNET_ROOT',
        'DOTNET_ROOT_X64','DOTNET_CLI_HOME','NUGET_PACKAGES')
    $live = $QwenContinuation -and $Arguments -contains '--qwen-continuation'
    if ($live) { $names += 'DASHSCOPE_API_KEY', 'DASHSCOPE_BASE_URL' }
    if ($Arguments -contains '--relay-port') { $names += 'RTC_TEST_RELAY' }
    foreach ($name in $names) {
        $value = [Environment]::GetEnvironmentVariable($name)
        if ($value) { $start.Environment[$name] = $value }
    }
    $start.Environment['DOTNET_CLI_TELEMETRY_OPTOUT'] = '1'
    $start.Environment['DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE'] = '1'

    $child = [Diagnostics.Process]::Start($start)
    try {
        $output = $child.StandardOutput.ReadToEndAsync()
        $null = $child.StandardError.ReadToEndAsync()
        $timeout = if ($live) { 60000 } else { 180000 }
        if (!$child.WaitForExit($timeout)) { throw "$Label timed out." }
        # Never forward native errors, endpoint strings or raw provider output.
        if ($child.ExitCode -ne 0) { throw "$Label failed (exit $($child.ExitCode))." }
        if ($live) {
            $result = $null
            try {
                $result = [Text.Json.JsonDocument]::Parse($output.GetAwaiter().GetResult())
                $reading = $result.RootElement.GetProperty('pass').GetBoolean() -and
                    $result.RootElement.GetProperty('freshVideo').GetBoolean()
                $tool = $result.RootElement.GetProperty('desktopFollowUp').GetBoolean()
            } catch { throw 'Invalid Qwen continuation report.' }
            finally { if ($result) { $result.Dispose() } }
            if (!$reading) { throw 'Qwen did not verify the fresh video.' }
            if (!$tool) { throw 'Qwen read the new label but did not complete a second tool call.' }
        }
        "PASS / $Label"
    } finally {
        if (!$child.HasExited) { $child.Kill($true) }
        $child.Dispose()
    }
}

if ($RelayPort -and !$env:RTC_TEST_RELAY) { throw 'Set RTC_TEST_RELAY for the local relay.' }
if ($QwenContinuation -and (!$env:DASHSCOPE_API_KEY -or !$env:DASHSCOPE_BASE_URL)) {
    throw 'The live probe requires DASHSCOPE_API_KEY and a dedicated Beijing DASHSCOPE_BASE_URL.'
}

Invoke-RtcCheck 'Core Release build' dotnet @('build','tests/Groundfly.Tests','-c','Release',
    '--source','.','-p:NuGetAudit=false','--disable-build-servers')
Invoke-RtcCheck 'Chromium accessibility' $python @('-B','tests/browser/accessibility.py')
foreach ($scenario in 'media','native','native-task','native-return','continuation') {
    $options = @('-B','tests/browser/webrtc.py')
    if ($scenario -ne 'media') { $options += "--$scenario" }
    if ($RelayPort) { $options += '--relay-port', [string]$RelayPort }
    Invoke-RtcCheck "Local WebRTC $scenario" $python $options
}
if ($QwenContinuation) {
    Invoke-RtcCheck 'Qwen fresh video and second tool call' $python @('-B','tests/browser/webrtc.py','--qwen-continuation')
}
