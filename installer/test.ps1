#Requires -Version 5.1
[CmdletBinding()]
param([ValidatePattern('^[a-f0-9]{32}$')][string]$ProbeId)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:CI -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or
    $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_REPOSITORY -ne 'Wimen/groundfly' -or
    $env:GITHUB_WORKFLOW -ne 'Windows validation' -or ![Environment]::Is64BitProcess -or
    $env:DASHSCOPE_API_KEY -or $env:MOSS_API_KEY) {
    throw 'Only the isolated, credential-free Groundfly Windows validation job may run this test.'
}

$firstVoice = $env:GROUNDFLY_FIRST_VOICE -eq '1'
if ($firstVoice -and ($env:GROUNDFLY_TEST_WIZARD -ne '1' -or $env:DASHSCOPE_BASE_URL -or
    $env:GROUNDFLY_PROVIDER -or $env:GROUNDFLY_MODEL -or $env:GROUNDFLY_REGION)) {
    throw 'First voice needs the interactive wizard and a clean provider environment.'
}

if (!$ProbeId) {
    Add-Type -Path (Join-Path $PSScriptRoot 'StandardUser.cs')
    $id = [guid]::NewGuid()
    $report = Join-Path ([IO.Path]::GetTempPath()) "groundfly-$($id.ToString('N')).log"
    try {
        $code = [GroundflyInstallerProbe]::Run($PSCommandPath, $id)
        if ($code -ne 0 -or !(Test-Path -LiteralPath $report)) { throw "Installer probe failed ($code)." }
    } finally {
        if (Test-Path -LiteralPath $report) {
            Get-Content -LiteralPath $report
            [IO.File]::Delete($report)
        }
    }
    return
}

$report = Join-Path ([IO.Path]::GetTempPath()) "groundfly-$ProbeId.log"
function Write-ProbeResult([string]$Message) {
    [IO.File]::AppendAllText($report, $Message + [Environment]::NewLine)
}

function Start-ProbeProcess([string]$File, [string]$Arguments = '') {
    $info = [Diagnostics.ProcessStartInfo]::new($File, $Arguments)
    $info.UseShellExecute = $false
    $info.WorkingDirectory = Split-Path $File -Parent
    return [Diagnostics.Process]::Start($info)
}

function Invoke-ProbeSetup([string]$File, [string]$Options = '') {
    $process = Start-ProbeProcess $File "/VERYSILENT /NORESTART /SUPPRESSMSGBOXES $Options"
    try {
        if (!$process.WaitForExit(45000)) {
            $process.Kill()
            throw 'Installer or uninstaller timed out.'
        }
        if ($process.ExitCode) { throw "Unexpected setup exit code $($process.ExitCode)." }
    } finally { $process.Dispose() }
}

function Find-ProbeControl([Diagnostics.Process]$Owner, [string]$Id) {
    $ownerFilter = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $Owner.Id)
    $filter = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
        [System.Windows.Automation.TreeScope]::Children, $ownerFilter)
    foreach ($window in $windows) {
        try {
            if ($window.Current.IsOffscreen) { continue }
            $item = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $filter)
            if ($item -and $item.Current.ProcessId -eq $Owner.Id -and $item.Current.IsEnabled -and
                !$item.Current.IsOffscreen -and !$item.Current.BoundingRectangle.IsEmpty) { return $item }
        } catch [System.Windows.Automation.ElementNotAvailableException] {}
    }
}

function Wait-ProbeControl([Diagnostics.Process]$Owner, [string]$Id, [switch]$Absent) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (!$Owner.HasExited -and $timer.ElapsedMilliseconds -lt 20000) {
        $item = Find-ProbeControl $Owner $Id
        if ($Absent) {
            if (!$item) { return }
        } elseif ($item) { return $item }
        [Threading.Thread]::Sleep(80)
    }
    throw "Installed app did not reach the expected state for $Id."
}

function Test-ProbeDock([string]$File, [switch]$AlreadyOpened) {
    if ($AlreadyOpened) {
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            [Threading.Thread]::Sleep(120)
            $live = @([Diagnostics.Process]::GetProcessesByName('Groundfly') | Where-Object { !$_.HasExited })
        } while ($live.Count -eq 0 -and $timer.ElapsedMilliseconds -lt 10000)
        if ($live.Count -ne 1 -or $live[0].MainModule.FileName -ne $File) {
            throw 'The Finish button did not open the installed application exactly once.'
        }
        $app = $live[0]
    } else { $app = Start-ProbeProcess $File }
    try {
        $null = Wait-ProbeControl $app 'OpenBar'
        $null = Wait-ProbeControl $app 'ConfigDock'
        if ($firstVoice -and !$guideHash) {
            if ([GroundflyInstallerProbe]::FileSha256($File) -ne
                [GroundflyInstallerProbe]::FileSha256((Join-Path $source 'Groundfly.exe'))) {
                throw 'The installed application differs from the requested build.'
            }
            . (Join-Path $PSScriptRoot 'FirstVoice.ps1')
            Test-FirstVoice $app
        } else {
            # A previous portable run might already have acknowledged the guide.
            $close = Find-ProbeControl $app 'CloseQuickStart'
            if (!$close -and ![IO.File]::Exists($guide)) {
                $close = Wait-ProbeControl $app 'CloseQuickStart'
            }
            if ($close) {
                $close.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                Wait-ProbeControl $app 'QuickStartTitle' -Absent
                Wait-ProbeControl $app 'CloseQuickStart' -Absent
                Write-ProbeResult 'PASS / first-run guide dismissed before dock hover'
            }
        }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            $wing = Wait-ProbeControl $app 'OpenBar'
            $box = $wing.Current.BoundingRectangle
            $x = [int][Math]::Floor($box.Left + $box.Width / 2)
            $y = [int][Math]::Floor($box.Top + $box.Height / 2)
            $point = [GroundflyInstallerProbe]::HoverWing($app.Id, $x, $y)
            if ($point -eq 'hovered') { break }
            if ($app.HasExited) { throw 'The installed app quit during first launch.' }
            [Threading.Thread]::Sleep(60)
        } while ($timer.ElapsedMilliseconds -lt 3200)
        Write-ProbeResult "Dock access / $point"
        if ($point -ne 'hovered') {
            # A restricted user on a hosted desktop can lack cursor access.
            # The same exit control must also work via accessibility focus.
            if (!$wing.Current.IsKeyboardFocusable) { throw 'The wing cannot take accessibility focus.' }
            $wing.SetFocus()
            Write-ProbeResult 'Dock access / requested keyboard focus via UI Automation'
        }
        $exit = Wait-ProbeControl $app 'ExitDock'
        $watcher = [GroundflyInstallerProbe+AppMonitor]::new($app.Id)
        try {
            Write-ProbeResult "Dock access / installed process $($app.Id)"
            $exit.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            $exitCode = $watcher.WaitForExit()
            if ($exitCode -ne 0) { throw "Exit returned code $exitCode for the installed app." }
            Write-ProbeResult "Dock access / Windows confirmed exit code $exitCode"
        } finally { $watcher.Dispose() }
    } finally {
        if (!$app.HasExited) { $app.Kill(); $null = $app.WaitForExit(3000) }
        $app.Dispose()
    }
    Write-ProbeResult 'PASS / installed app opened the wing, exposed configuration and exited via the dock control'
    # UI Automation may hold a reference to a finished process. Require both
    # a signaled handle and a zero exit code above, then watch for a relaunch.
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ($watch.ElapsedMilliseconds -lt 3000) {
        Assert-ProbeIdle
        [Threading.Thread]::Sleep(150)
    }
    Write-ProbeResult 'PASS / no live app or installer returned after exit'
}

function Assert-ProbeIdle {
    foreach ($name in @('Groundfly','Groundfly-Setup')) {
        $active = [Diagnostics.Process]::GetProcessesByName($name)
        try {
            foreach ($process in $active) {
                if (!$process.HasExited) { throw "Unexpected running $name process $($process.Id)." }
            }
        } finally {
            foreach ($process in $active) { $process.Dispose() }
        }
    }
}

function Assert-ProbeScope {
    foreach ($path in $machinePaths) {
        if (Test-Path -LiteralPath $path) { throw 'Unexpected machine-wide installation or startup shortcut.' }
    }
    foreach ($key in @('HKCU:\Software\Microsoft\Windows\CurrentVersion\Run',
                       'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run')) {
        if (!(Test-Path -LiteralPath $key)) { continue }
        $run = Get-Item -LiteralPath $key
        foreach ($name in $run.GetValueNames()) {
            if ($name -like '*Groundfly*' -or $run.GetValue($name) -like '*Groundfly.exe*') {
                throw 'Unexpected Groundfly login entry.'
            }
        }
    }
}

function Assert-ProbeShortcut([string]$Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw 'Missing shortcut.' }
    $shortcut = $shell.CreateShortcut($Path)
    if ($shortcut.TargetPath -ne $exe -or $shortcut.Arguments -or
        $shortcut.WorkingDirectory.TrimEnd('\') -ne $destination) { throw 'Incorrect shortcut target or arguments.' }
}

function Assert-ProbeInstallation {
    Assert-ProbeIdle
    Assert-ProbeScope
    Assert-ProbeData
    Assert-ProbeShortcut $menu
    $record = Get-ItemProperty -LiteralPath $registration
    if ($record.DisplayName -notlike 'Groundfly*' -or $record.DisplayVersion -ne $version -or
        $record.InstallLocation.TrimEnd('\') -ne $destination -or
        $record.UninstallString.Trim('"') -ne $uninstaller -or !(Test-Path -LiteralPath $uninstaller)) {
        throw 'The current-user Installed apps entry is incorrect.'
    }
    foreach ($name in @('Groundfly.exe', 'NOTICES.txt', 'SHA256SUMS.txt')) {
        if ([GroundflyInstallerProbe]::FileSha256((Join-Path $source $name)) -ne
            [GroundflyInstallerProbe]::FileSha256((Join-Path $destination $name))) {
            throw "Installed $name differs from the portable distribution."
        }
    }
    foreach ($name in @('inno-setup-license.txt','chinese-translation-license.txt')) {
        if ([GroundflyInstallerProbe]::FileSha256((Join-Path $PSScriptRoot "third-party\$name")) -ne
            [GroundflyInstallerProbe]::FileSha256((Join-Path $destination "licenses\$name"))) {
            throw "Missing or altered installer notice $name."
        }
    }
}

function Assert-ProbeData {
    if ([IO.File]::ReadAllText($sentinel) -cne $ProbeId) { throw 'Setup changed user data.' }
    if ($guideHash -and [GroundflyInstallerProbe]::FileSha256($guide) -ne $guideHash) {
        throw 'Setup changed the first-use preference.'
    }
}

function Invoke-ProbeUpdate([string]$Options = '') {
    # Only on the clean test account. No application is running. Use a
    # temporary opaque marker at the exact profile path, never real keys.
    $profilePath = Join-Path $data 'profile.dat'
    $bytes = [Text.Encoding]::ASCII.GetBytes($ProbeId)
    $marker = [IO.File]::Open($profilePath, 'CreateNew', 'Write', 'None')
    try {
        try { $marker.Write($bytes, 0, $bytes.Length) } finally { $marker.Dispose() }
        Invoke-ProbeSetup $setup $Options
        Assert-ProbeInstallation
        if ([IO.File]::ReadAllText($profilePath) -cne $ProbeId) { throw 'Updating changed the profile.' }
    } finally {
        if ([IO.File]::Exists($profilePath) -and [IO.File]::ReadAllText($profilePath) -ceq $ProbeId) {
            [IO.File]::Delete($profilePath)
        }
    }
}

function Uninstall-ProbeApplication {
    Invoke-ProbeSetup $uninstaller
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($owned | Where-Object { Test-Path -LiteralPath $_ }) {
        if ($timer.ElapsedMilliseconds -gt 8000) { throw 'Uninstall left program files, shortcuts or registry entries.' }
        [Threading.Thread]::Sleep(120)
    }
    Assert-ProbeIdle
    Assert-ProbeScope
    Assert-ProbeData
}

try {
    Add-Type -Path (Join-Path $PSScriptRoot 'StandardUser.cs')
    if ($PSVersionTable.PSEdition -ne 'Desktop' -or ![GroundflyInstallerProbe]::IsStandardUser()) {
        throw 'Refusing to install without a non-administrator, medium-integrity test process.'
    }
    Write-ProbeResult 'PASS / non-administrator token at medium integrity'
    Add-Type -AssemblyName WindowsBase,UIAutomationTypes,UIAutomationClient
    $shell = New-Object -ComObject WScript.Shell
    $repo = Split-Path $PSScriptRoot -Parent
    $source = Join-Path $repo 'artifacts\app'
    $setup = Join-Path $repo 'artifacts\installer\Groundfly-Setup.exe'
    $manifest = Get-Content -LiteralPath (Join-Path $repo 'artifacts\installer\SHA256SUMS.txt') -Raw
    if ($manifest.Trim() -ne "$([GroundflyInstallerProbe]::FileSha256($setup))  Groundfly-Setup.exe") {
        throw 'Installer SHA-256 mismatch.'
    }
    $appInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $source 'Groundfly.exe'))
    $version = ($appInfo.ProductVersion -split '\+')[0]
    $setupInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($setup)
    if ($setupInfo.ProductVersion.Trim() -cne $version -or $appInfo.FileVersion -cne "$version.0") {
        throw 'Installer and portable app versions disagree.'
    }
    $local = [Environment]::GetFolderPath('LocalApplicationData')
    $destination = Join-Path $local 'Programs\Groundfly'
    $data = Join-Path $local 'Groundfly'
    $sentinel = Join-Path $data "installer-test-$ProbeId.dat"
    $guide = Join-Path $data 'quick-start.dat'
    $guideHash = $null
    $exe = Join-Path $destination 'Groundfly.exe'
    $uninstaller = Join-Path $destination 'unins000.exe'
    $menu = Join-Path ([Environment]::GetFolderPath('Programs','DoNotVerify')) 'Groundfly.lnk'
    $desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory','DoNotVerify')) 'Groundfly.lnk'
    $key = 'Microsoft\Windows\CurrentVersion\Uninstall\Wimen.Groundfly_is1'
    $registration = "HKCU:\Software\$key"
    $machinePaths = @("HKLM:\Software\$key", "HKLM:\Software\WOW6432Node\$key")
    foreach ($folder in @('CommonDesktopDirectory','CommonPrograms','Startup','CommonStartup')) {
        $machinePaths += Join-Path ([Environment]::GetFolderPath($folder,'DoNotVerify')) 'Groundfly.lnk'
    }
    $owned = @($destination, $menu, $desktop, $registration)
    Assert-ProbeIdle
    Assert-ProbeScope
    foreach ($path in $owned + @($sentinel,(Join-Path $data 'profile.dat'))) {
        if (Test-Path -LiteralPath $path) { throw 'Refusing to modify an existing installation or profile.' }
    }

    if ($firstVoice -and (Test-Path -LiteralPath $data) -and (
        ((Get-Item -LiteralPath $data -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        [IO.Directory]::GetFileSystemEntries($data).Length -ne 0)) {
        throw 'First voice requires an empty, local test profile.'
    }
    $newGuide = !(Test-Path -LiteralPath $guide)
    [IO.Directory]::CreateDirectory($data) | Out-Null
    [IO.File]::WriteAllText($sentinel, $ProbeId)
    $verifiedInstall = $false
    try {
        $previous = Join-Path $repo 'artifacts\original\Groundfly-Setup.exe'
        if ($version -ne '0.1.0' -or [GroundflyInstallerProbe]::FileSha256($previous) -ne
            '87f822aea9a24a00bff5f6decd2113bcffc9753a2f6949af5cba15c38394ba3a') { throw 'Unverified original installer.' }
        Invoke-ProbeSetup $previous
        Assert-ProbeIdle
        Assert-ProbeScope
        Assert-ProbeShortcut $menu
        if ((Get-ItemProperty -LiteralPath $registration).DisplayVersion -cne '0.1.0' -or
            [GroundflyInstallerProbe]::FileSha256($exe) -ne
            '0af71222a46775267619ed618f2e94ff366b3e2b2a0412fc2968cc3d9a15fbf3') {
            throw 'Unexpected original Groundfly installation.'
        }
        $verifiedInstall = $true
        Write-ProbeResult 'PASS / original published 034f432 installer and installed binary verified'
        Invoke-ProbeUpdate
        Write-ProbeResult 'PASS / same-version upgrade replaced the app and preserved the profile marker'
        Test-ProbeDock $exe
        $guideHash = [GroundflyInstallerProbe]::FileSha256($guide)
        Assert-ProbeInstallation
        $verifiedInstall = $true
        if (Test-Path -LiteralPath $desktop) { throw 'The desktop shortcut must be opt-in.' }
        Write-ProbeResult 'PASS / default per-user install, payload hashes, Start menu, no login or desktop shortcut'
        Invoke-ProbeUpdate '/TASKS="desktopicon"'
        Assert-ProbeShortcut $desktop
        Write-ProbeResult 'PASS / in-place reinstall with the optional desktop shortcut'
        Test-ProbeDock $exe
        Assert-ProbeIdle
        $verifiedInstall = $false
        Uninstall-ProbeApplication
        Write-ProbeResult 'PASS / silent uninstall retained user data and removed the app and its shortcuts'

        # Optional release rehearsal. Normal validation must keep working
        # after the 0.1.0 artifact expires. Never execute an unpinned file.
        $previous = Join-Path $repo 'artifacts\previous\Groundfly-Setup.exe'
        if ([IO.File]::Exists($previous)) {
            if ([version]$version -le [version]'0.1.0' -or [GroundflyInstallerProbe]::FileSha256($previous) -ne
                'c22a5f78da7d438c88f3bd750c021117f419f8b5a2c25983fad8b9899645f593') {
                throw 'Expected the verified 2a5524a installer as the upgrade source.'
            }
            Invoke-ProbeSetup $previous '/TASKS="desktopicon"'
            Assert-ProbeIdle
            Assert-ProbeScope
            Assert-ProbeShortcut $menu
            Assert-ProbeShortcut $desktop
            if ((Get-ItemProperty -LiteralPath $registration).DisplayVersion -cne '0.1.0' -or
                [GroundflyInstallerProbe]::FileSha256($exe) -ne
                '241cac4268b7a97f022b92069748c68c538f25bd46f29e176ff423db4c9b9b3f') {
                throw 'Unexpected previous Groundfly installation.'
            }
            $verifiedInstall = $true
            Invoke-ProbeUpdate
            Assert-ProbeShortcut $desktop
            Test-ProbeDock $exe
            $verifiedInstall = $false
            Uninstall-ProbeApplication
            Write-ProbeResult "PASS / 0.1.0 to $version upgrade, preserved user profile and shortcuts, launch and uninstall"
        }
    } finally {
        if ($verifiedInstall) {
            try { Invoke-ProbeSetup $uninstaller }
            catch { Write-ProbeResult 'Cleanup of the verified test installation failed.' }
        }
        [IO.File]::Delete($sentinel)
        # Keep previous preferences. Only remove this probe's own verified
        # marker, after all install, update and uninstall checks have run.
        if ($newGuide -and $guideHash -and [IO.File]::Exists($guide) -and
            [GroundflyInstallerProbe]::FileSha256($guide) -ceq $guideHash) {
            [IO.File]::Delete($guide)
        }
    }
} catch {
    Write-ProbeResult "FAIL / installer probe line $($_.InvocationInfo.ScriptLineNumber), $($_.Exception.Message)"
    throw
}
