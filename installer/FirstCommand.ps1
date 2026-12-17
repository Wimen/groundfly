# This file is loaded by the isolated, key-free installer test. Keep the UTF-8
# BOM so Windows PowerShell 5.1 sees the same UI strings as the installed app.
function Get-ProbeTextScale {
    $saved = [Microsoft.Win32.Registry]::GetValue(
        'HKEY_CURRENT_USER\Software\Microsoft\Accessibility', 'TextScaleFactor', $null)
    if ($null -eq $saved) { return 100 }
    return [int]$saved
}

function Send-ProbeCommand([Diagnostics.Process]$App, [string]$Request) {
    $wing = Wait-ProbeControl $App 'OpenBar'
    $wing.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $field = Wait-ProbeControl $App 'Command'
    if ($field.Current.IsPassword) { throw 'Unexpected command control.' }
    $field.SetFocus()
    $inputValue = $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    if ($inputValue.Current.IsReadOnly -or $inputValue.Current.Value) { throw 'Expected a blank command bar.' }
    $inputValue.SetValue($Request)
    [Threading.Thread]::Sleep(200)
    $send = Wait-ProbeControl $App 'Voice'
    if ($send.Current.Name -cne '提交指令' -or $inputValue.Current.Value -cne $Request) {
        throw 'The typed request did not switch the microphone to Send.'
    }
    $send.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
}

function Test-FirstCommand([Diagnostics.Process]$App) {
    if ($env:GITHUB_WORKFLOW -ne 'Windows validation' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
        $env:DASHSCOPE_API_KEY -or $env:MOSS_API_KEY -or ![GroundflyInstallerProbe]::IsStandardUser() -or
        (Get-ProbeTextScale) -ne 100) { throw 'A clean Windows test account with default text scale is required.' }
    Write-ProbeResult 'First use / beginning in the application started by Finish'
    if ([Diagnostics.Process]::GetProcessesByName('notepad').Length -ne 0) {
        throw 'Expected an isolated desktop with no Notepad windows.'
    }
    Send-ProbeCommand $App '打开记事本'
    $null = Wait-ProbeControl $App 'OpenBar'
    $notes = [Diagnostics.Process]::GetProcessesByName('notepad')
    if ($notes.Length -ne 1) { throw 'Expected one new Notepad window from the first request.' }
    $note = $notes[0]
    try {
        if ($note.MainModule.FileName -ne (Join-Path ([Environment]::SystemDirectory) 'notepad.exe') -or
            ![GroundflyInstallerProbe]::InFront($note.Id) -or
            [GroundflyInstallerProbe]::AccessLevel($note.Id) -ne 'medium') {
            throw 'Expected a standard Notepad in the foreground.'
        }
        Write-ProbeResult 'PASS / first request opened one real Notepad in front, still at medium integrity'
        $monitor = [GroundflyInstallerProbe+AppMonitor]::new($note.Id)
        try {
            if (!$note.CloseMainWindow() -or $monitor.WaitForExit() -ne 0) { throw 'The empty Notepad did not close.' }
        } finally { $monitor.Dispose() }
    } finally { $note.Dispose() }
    Send-ProbeCommand $App '把系统字体放大'
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $frontAt = $null
    do {
        [Threading.Thread]::Sleep(100)
        if ($App.HasExited -or $watch.ElapsedMilliseconds -gt 18000) {
            throw 'The installed application did not present text-size instructions.'
        }
        if ($null -eq $frontAt -and [GroundflyInstallerProbe]::SettingsFront() -ne [IntPtr]::Zero) {
            $frontAt = $watch.ElapsedMilliseconds
            Write-ProbeResult "Settings frame in front after $frontAt ms"
        }
        $title = Find-ProbeControl $App 'TaskTitle'
        if ($title -and $title.Current.Name -ceq '请手动调整文字大小') { break }
        if (Find-ProbeControl $App 'TaskApply') { break }
    } while ($true)
    $shown=$watch.ElapsedMilliseconds
    # Observe the host independently. Missing controls on an ordinary
    # Settings window must never be counted as successful automation.
    $settings = [GroundflyInstallerProbe]::SettingsFront()
    if ($settings -eq [IntPtr]::Zero) { throw 'Settings is not in front.' }
    $root = [System.Windows.Automation.AutomationElement]::FromHandle($settings)
    $filter = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,
        'SystemSettings_EaseOfAccess_Experience_TextScalingDesktop_Slider')
    $level = [GroundflyInstallerProbe]::AccessLevel($root.Current.ProcessId)
    $slider = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $filter)
    [Threading.Thread]::Sleep(750)
    $title = Find-ProbeControl $App 'TaskTitle'
    $detail = Find-ProbeControl $App 'TaskDetail'
    $apply = Find-ProbeControl $App 'TaskApply'
    if (!$title -or !$detail -or (Find-ProbeControl $App 'TaskRestore') -or
        [GroundflyInstallerProbe]::SettingsFront() -ne $settings -or (Get-ProbeTextScale) -ne 100) {
        throw 'The first request disappeared, left Settings or changed the scale without approval.'
    }
    if ($level -eq 'high' -and !$slider) {
        if ($apply -or $title.Current.Name -cne '请手动调整文字大小' -or
            $detail.Current.Name -cne '向右拖动「文字大小」滑块，再点「应用」') {
            throw 'Expected persistent manual guidance without an Apply button.'
        }
        Write-ProbeResult "PASS / Settings runs higher, slider unavailable, manual guidance after $shown ms, scale unchanged"
    } elseif ($level -eq 'medium' -and $slider) {
        $value = $slider.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern)
        if (!$apply -or $title.Current.Name -cne 'Windows 文字大小' -or $value.Current.Value -ne 100 -or
            $detail.Current.Name.Replace(' ', '') -cne '100%→110%' -or $apply.Current.Name -cne '应用文字大小') {
            throw 'Expected a visible, uncommitted proposal in the installed application.'
        }
        Write-ProbeResult "PASS / accessible Settings, 100 to 110 percent preview after $shown ms, scale unchanged"
    } else { throw 'Could not establish access to Settings on this desktop.' }
    $window = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($title)
    $button = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, '结束协作')
    $leave = $null
    while ($window -and $window.Current.ProcessId -eq $App.Id) {
        $leave = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $button)
        if ($leave) { break }
        $window = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($window)
    }
    if (!$leave -or $leave.Current.ProcessId -ne $App.Id -or $leave.Current.IsOffscreen -or
        $leave.Current.ControlType -ne [System.Windows.Automation.ControlType]::Button) {
        throw 'No visible task exit on the installed app.'
    }
    $leave.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $null = Wait-ProbeControl $App 'OpenBar'
    if ((Get-ProbeTextScale) -ne 100) { throw 'Closing the bar changed Windows text size.' }
    Write-ProbeResult 'PASS / dismissed the task and returned to the wing'
}
