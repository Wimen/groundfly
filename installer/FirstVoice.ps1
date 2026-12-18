# Loaded only by the disposable, credential-free Windows installer probe.
# Retain the UTF-8 BOM for Windows PowerShell 5.1.
function Test-FirstVoice([Diagnostics.Process]$App) {
    if ($env:GROUNDFLY_FIRST_VOICE -ne '1' -or $env:GROUNDFLY_TEST_WIZARD -ne '1' -or
        $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_WORKFLOW -ne 'Windows validation' -or
        $env:DASHSCOPE_API_KEY -or $env:MOSS_API_KEY -or ![GroundflyInstallerProbe]::IsStandardUser() -or
        [GroundflyInstallerProbe]::AccessLevel($App.Id) -ne 'medium') {
        throw 'Expected the standard-user app opened by Finish on a clean Windows runner.'
    }

    # Restrict the probe to setup, the wing and the two cancellation paths.
    # No microphone grant, Settings launch, SendKeys or clipboard access.
    function Invoke-VoiceControl([ValidateSet('QuickVoice','OpenBar','SaveSetup',
        'Decline','DismissMicrophoneHelp')][string]$Id) {
        $control = Wait-ProbeControl $App $Id
        $control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    }

    function Assert-NoVoiceData {
        foreach ($name in @('profile.dat','desktop-voice.dat')) {
            if (Test-Path -LiteralPath (Join-Path $data $name)) {
                throw 'Unexpected credentials or a voice grant on disk.'
            }
        }
    }

    Assert-NoVoiceData
    $examples = (Wait-ProbeControl $App 'QuickExamples').Current.Name
    if ((Wait-ProbeControl $App 'QuickVoice').Current.Name -cne '配置语音' -or
        !$examples.Contains('打开浏览器') -or !$examples.Contains('把系统字体放大') -or
        (Find-ProbeControl $App 'Command') -or (Find-ProbeControl $App 'QuickText')) {
        throw 'Expected Quick Start with spoken examples and a single setup action.'
    }
    Invoke-VoiceControl 'QuickVoice'
    $test = Wait-ProbeControl $App 'TestConnection'
    if ($test.Current.Name -cne '测试连接' -or !$test.Current.IsEnabled -or $test.Current.IsOffscreen -or
        $test.Current.BoundingRectangle.Height -le 0) { throw 'The upgraded app is missing the test button.' }
    Write-ProbeResult 'PASS / visible and enabled Test Connection button on the upgraded installed app'
    $key = Wait-ProbeControl $App 'Key'
    $address = Wait-ProbeControl $App 'Base'
    $remember = Wait-ProbeControl $App 'Remember'
    $consent = $remember.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if (!$key.Current.IsPassword -or $address.Current.IsPassword -or
        $consent.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::Off -or
        (Find-ProbeControl $App 'OpenBar') -or (Find-ProbeControl $App 'Command')) {
        throw 'Expected a masked key, API Host and optional storage.'
    }

    # Write two synthetic values through WPF. Never query the password value.
    $key.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('sk-groundfly-offline')
    $address.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('llm-example.cn-beijing.maas.aliyuncs.com')
    Invoke-VoiceControl 'SaveSetup'
    $wing = Wait-ProbeControl $App 'OpenBar'
    if ($wing.Current.Name -cne '开始语音协作' -or (Find-ProbeControl $App 'Key') -or
        (Find-ProbeControl $App 'ShareOnce') -or (Find-ProbeControl $App 'MicrophoneIssue')) {
        throw 'Completing setup must return to standby without opening the microphone.'
    }
    Assert-NoVoiceData
    Write-ProbeResult 'PASS / Finish opened voice setup, synthetic session-only settings returned to standby'

    Invoke-VoiceControl 'OpenBar'
    $outcome = $null
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (!$App.HasExited -and $timer.ElapsedMilliseconds -lt 16000) {
        if ((Find-ProbeControl $App 'Command') -or (Find-ProbeControl $App 'Snapshot')) {
            throw 'Unexpected keyboard composer or desktop preview before permission.'
        }
        if (Find-ProbeControl $App 'Decline') {
            if ((Wait-ProbeControl $App 'Scope').Current.Name -cnotin @('查看整个桌面','查看整个桌面，含扩展屏') -or
                (Find-ProbeControl $App 'MicrophoneIssue')) {
                throw 'Desktop collaboration consent was missing or ambiguous.'
            }
            Invoke-VoiceControl 'Decline'
            $outcome = 'declined desktop collaboration'
            break
        }
        if (Find-ProbeControl $App 'DismissMicrophoneHelp') {
            $null = Wait-ProbeControl $App 'MicrophoneIssue'
            if (Find-ProbeControl $App 'ShareOnce') { throw 'Microphone help must precede the grant.' }
            Invoke-VoiceControl 'DismissMicrophoneHelp'
            $outcome = 'dismissed microphone help'
            break
        }
        [Threading.Thread]::Sleep(80)
    }
    if ($App.HasExited -or !$outcome) { throw 'The wing did not reach microphone help or permission.' }
    $null = Wait-ProbeControl $App 'OpenBar'
    if ((Find-ProbeControl $App 'Command') -or (Find-ProbeControl $App 'Decline') -or
        (Find-ProbeControl $App 'DismissMicrophoneHelp')) {
        throw 'Dismissing first-use permission left a prompt or composer open.'
    }
    Assert-NoVoiceData
    Write-ProbeResult "PASS / $outcome and returned to the wing without a stored key or grant"
}
