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
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --speech-vision
    if ($LASTEXITCODE -ne 0) { $failed.Add("Spoken visual guidance and stale-button swap") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --speech-move
    if ($LASTEXITCODE -ne 0) { $failed.Add("Window changes during continuous speech") }
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --speech-switch
    if ($LASTEXITCODE -ne 0) { $failed.Add("A different control becomes blue while speaking") }
    $out = Join-Path $repo "artifacts/smoke"
    New-Item -Path $out -ItemType Directory -Force | Out-Null
    dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --chart-workspace
    if ($LASTEXITCODE -ne 0) { $failed.Add("Chart data entry and optional Excel link") }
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
    # Launch the exact packaged executable with no test switches first.
    $launcher = Start-Process -FilePath $app -PassThru -WorkingDirectory $out
    try {
        for ($i = 0; $i -lt 200; $i++) {
            $launcher.Refresh()
            if ($launcher.HasExited) { throw "Launcher exited early" }
            if ($launcher.MainWindowHandle -ne 0 -and $launcher.MainWindowTitle -eq "Groundfly") { break }
            Start-Sleep -Milliseconds 100
        }
        if ($launcher.MainWindowHandle -eq 0 -or $launcher.MainWindowTitle -ne "Groundfly") { throw "Launcher not visible" }
        if (-not $launcher.CloseMainWindow() -or -not $launcher.WaitForExit(7000)) { throw "Launcher did not close normally" }
        if ($launcher.ExitCode -ne 0) { throw "Launcher exited with an error" }
        Write-Host "PASS / packaged launcher opened and closed normally"
    } finally {
        if (-not $launcher.HasExited) { $launcher.Kill() }
        $launcher.Dispose()
    }
    $env:GROUNDFLY_PACKAGED_TEST = $app
    try {
        dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --day
        if ($LASTEXITCODE -ne 0) { $failed.Add("Day tasks and early pointing") }
        dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --guide
        if ($LASTEXITCODE -ne 0) { $failed.Add("Read-only guidance") }
        if ($env:GITHUB_ACTIONS -eq "true") {
            dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --tour
            if ($LASTEXITCODE -ne 0) { $failed.Add("Packaged one-click demonstration") }
            dotnet run --project tests/Groundfly.Windows.Tests -c Release --no-build -- --floating
            if ($LASTEXITCODE -ne 0) { $failed.Add("Floating companion and Notepad") }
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
