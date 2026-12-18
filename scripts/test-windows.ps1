$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    $failed = [System.Collections.Generic.List[string]]::new()
    dotnet build Groundfly.slnx -c Release
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed" }
    dotnet run --project tests/Groundfly.Tests -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw "Core checks failed" }
    python -B -m unittest discover -s tests -p 'test_*.py'
    if ($LASTEXITCODE -ne 0) { throw "Measurement or package checks failed" }
    python -B -m doctest scripts/moss_usage.py
    if ($LASTEXITCODE -ne 0) { throw "Usage checks failed" }
    # Check the same native runtime used by voice before the slower desktop
    # scenarios. This creates no media device and sends no SDP to a server.
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --rtc-host
    if ($LASTEXITCODE -ne 0) { $failed.Add("WebView2 startup, offers and isolated profile cleanup") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --accessibility-checks
    if ($LASTEXITCODE -ne 0) { $failed.Add("Foreground Chromium accessibility bridge") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --offline
    if ($LASTEXITCODE -ne 0) { $failed.Add("Offline desktop checks") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --pause
    if ($LASTEXITCODE -ne 0) { $failed.Add("Two-step meeting across a mid-sentence pause") }
    foreach ($scenario in @("redirect-quiet", "redirect-ambient")) {
        dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- "--$scenario"
        if ($LASTEXITCODE -ne 0) { $failed.Add("Hands-free spoken correction ($scenario)") }
    }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --correction
    if ($LASTEXITCODE -ne 0) { $failed.Add("Multi-turn correction") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --desktop
    if ($LASTEXITCODE -ne 0) { $failed.Add("Desktop integration") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --speech-vision
    if ($LASTEXITCODE -ne 0) { $failed.Add("Spoken visual guidance and stale-button swap") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --speech-move
    if ($LASTEXITCODE -ne 0) { $failed.Add("Window changes during continuous speech") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --speech-switch
    if ($LASTEXITCODE -ne 0) { $failed.Add("A different control becomes blue while speaking") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --speech-position
    if ($LASTEXITCODE -ne 0) { $failed.Add("Late motion with unchanged button labels") }
    $out = Join-Path $repo "artifacts/smoke"
    New-Item -Path $out -ItemType Directory -Force | Out-Null
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --chart-workspace
    if ($LASTEXITCODE -ne 0) { $failed.Add("Chart data entry and optional Excel link") }
    . ./scripts/publish-windows.ps1
    # Launch the exact packaged executable with no test switches first.
    # A WPF tool window may have an invisible owner. MainWindowHandle excludes it.
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ResidentWindow {
    delegate bool Visit(IntPtr h,IntPtr arg);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit callback,IntPtr arg);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder text,int length);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,int message,IntPtr w,IntPtr l);
    public static bool CloseDock(int owner) {
        bool posted=false;
        EnumWindows((h,unused)=>{
            int pid;
            if (GetWindowThreadProcessId(h,out pid)==0 || pid!=owner || !IsWindowVisible(h)) return true;
            var title=new StringBuilder(64);
            GetWindowText(h,title,title.Capacity);
            if (title.ToString()!="Groundfly · 悬浮模式") return true;
            posted=PostMessage(h,0x10,IntPtr.Zero,IntPtr.Zero);
            return false;
        },IntPtr.Zero);
        return posted;
    }
}
'@
    $startup = [Diagnostics.Stopwatch]::StartNew()
    $launcher = Start-Process -FilePath $app -PassThru -WorkingDirectory $out
    try {
        $seen = $false
        for ($i = 0; $i -lt 200 -and !$launcher.HasExited; $i++) {
            if ([ResidentWindow]::CloseDock($launcher.Id)) { $seen = $true; break }
            Start-Sleep -Milliseconds 100
        }
        $startup.Stop()
        if ($seen) { Write-Host "Package launch to first visible dock observed $($startup.ElapsedMilliseconds) ms (100 ms polling)" }
        if (!$seen -or !$launcher.WaitForExit(7000) -or $launcher.ExitCode -ne 0) {
            $failed.Add("Normal package start and exit")
        } else { Write-Host "PASS / packaged resident dock opened and closed normally" }
    } finally {
        if (!$launcher.HasExited) { $launcher.Kill() }
        $launcher.Dispose()
    }
    foreach ($arg in @("--smoke-test", "--examples", "--day", "--practice", "--typed-fixture")) {
        $unexpected = Start-Process -FilePath $app -ArgumentList $arg -PassThru -WorkingDirectory $out
        try {
            if (!$unexpected.WaitForExit(7000) -or $unexpected.ExitCode -ne 2) {
                throw "The portable app accepted an internal test option"
            }
        } finally {
            if (!$unexpected.HasExited) { $unexpected.Kill() }
            $unexpected.Dispose()
        }
    }
    Write-Host "PASS / portable build rejected all five test and gallery entry points"
    if ($env:GITHUB_ACTIONS -eq "true") {
        dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --wing-smoke $app
        if ($LASTEXITCODE -ne 0) { $failed.Add("Published wing, voice setup and microphone permissions") }
    }
    Write-Host "Testing the development host beside the Windows test driver"
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --day
    if ($LASTEXITCODE -ne 0) { $failed.Add("Day tasks and early pointing") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --guide
    if ($LASTEXITCODE -ne 0) { $failed.Add("Read-only guidance") }
    if ($env:GITHUB_ACTIONS -eq "true") {
        dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --tour
        if ($LASTEXITCODE -ne 0) { $failed.Add("Windows fixture demonstration") }
        dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --floating
        if ($LASTEXITCODE -ne 0) { $failed.Add("Typed fixture and Notepad") }
        if ($env:RUNNER_ENVIRONMENT -eq "github-hosted" -and $env:GITHUB_WORKFLOW -eq "Windows validation" -and
            !$env:GROUNDFLY_PROVIDER -and !$env:DASHSCOPE_API_KEY -and !$env:MOSS_API_KEY) {
            dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --spoken-tour
            if ($LASTEXITCODE -ne 0) { $failed.Add("Offline spoken meeting demonstration") }
        }
    }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --practice
    if ($LASTEXITCODE -ne 0) { $failed.Add("Practice voice replay") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --dual
    if ($LASTEXITCODE -ne 0) { $failed.Add("Speech plus image decision review") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --redirect
    if ($LASTEXITCODE -ne 0) { $failed.Add("Spoken redirection in the practice window") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --redirect-twice
    if ($LASTEXITCODE -ne 0) { $failed.Add("Two corrections before the only approved edit") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --cancel-plan
    if ($LASTEXITCODE -ne 0) { $failed.Add("Cancel pending plan without disconnecting") }
    $testHost = Join-Path $repo "tests/Groundfly.Windows.Tests/bin/Release/net10.0-windows/Groundfly.exe"
    if (!(Test-Path $testHost -PathType Leaf)) { throw "Missing Windows test host" }
    $proc = Start-Process -FilePath $testHost -ArgumentList "--smoke-test" -PassThru -WorkingDirectory $out
    if (-not $proc.WaitForExit(45000)) {
        $proc.Kill()
        throw "WPF smoke test timed out"
    }
    $proc.Refresh()
    Get-Content (Join-Path $out "smoke-result.txt")
    if ($proc.ExitCode -ne 0) { throw "WPF smoke test failed" }
    if ($env:GITHUB_ACTIONS -eq "true") {
        dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --launch
        if ($LASTEXITCODE -ne 0) { $failed.Add("Desktop to browser, Notepad and verified typing") }
        dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --notepad
        if ($LASTEXITCODE -ne 0) { $failed.Add("Notepad integration") }
        if ($env:RUNNER_ENVIRONMENT -eq "github-hosted" -and $env:GITHUB_WORKFLOW -eq "Windows validation" -and
            $env:GITHUB_REPOSITORY -eq "Wimen/groundfly" -and !$env:DASHSCOPE_API_KEY -and !$env:MOSS_API_KEY) {
            dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --notepad-voice
            if ($LASTEXITCODE -ne 0) { $failed.Add("Direct voice Notepad replay") }
            dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --native-edit
            if ($LASTEXITCODE -ne 0) { $failed.Add("Native editor integration") }
            dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --notepad-draft
            if ($LASTEXITCODE -ne 0) { $failed.Add("Four-turn Notepad replay") }
        }
    }
    if ($failed.Count) { throw "Failed suites: $($failed -join ', ')" }
    if ((Get-FileHash $app -Algorithm SHA256).Hash.ToLowerInvariant() -ne $sum) { throw "Published binary changed" }
} finally {
    Pop-Location
}
