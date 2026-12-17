# Isolated WinForms process for the Windows UI Automation test. No network or user files.
param([switch]$SpeechVision, [string]$SwapEvent, [switch]$MoveDuringSpeech, [switch]$SwitchTarget, [switch]$PositionOnly)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$form = New-Object System.Windows.Forms.Form
$form.Text = 'Groundfly UIA test'
$form.Font = New-Object System.Drawing.Font('Segoe UI',12)
$form.BackColor = [System.Drawing.Color]::White
$form.StartPosition = 'Manual'
$form.SetBounds(50, 50, 790, 520)
function Add-TestControl($type, $label, $left, $top) {
    $control = New-Object "System.Windows.Forms.$type"
    $control.AccessibleName = $label
    $control.SetBounds($left, $top, 220, 42)
    if ($type -ne 'TextBox') { $control.Text = $label }
    $form.Controls.Add($control)
    return $control
}
$testButton = Add-TestControl 'Button' 'Preview' 25 20
$testButton.Add_Click({ $form.Text = 'Clicked' })
$check = Add-TestControl 'CheckBox' 'Gridlines' 25 80
$check.Add_CheckedChanged({ if ($check.Checked) { $form.Text = 'Gridlines enabled' } else { $form.Text = 'Gridlines disabled' } })
$label = Add-TestControl 'Label' 'New note' 25 135
$label.Height = 28
$edit = Add-TestControl 'TextBox' 'New note' 25 165
$edit.Add_TextChanged({ $form.Text = $edit.Text })
$privateLabel = Add-TestControl 'Label' 'Private' 260 135
$privateLabel.Height = 28
$secret = Add-TestControl 'TextBox' 'Private' 260 165
$secret.UseSystemPasswordChar = $true
$dupA = Add-TestControl 'Button' 'Duplicate' 25 205
$dupB = Add-TestControl 'Button' 'Duplicate' 260 205
$reset = Add-TestControl 'Button' 'Reset' 25 265
$reset.Add_Click({ $check.Checked = $false; $edit.Clear(); $form.Text = 'Groundfly UIA test' })
$expected = "NOTE " + (Get-Random -Minimum 1100 -Maximum 9900)
$blue = Add-TestControl 'Button' $expected 500 25
$blue.UseVisualStyleBackColor = $false
$blue.FlatStyle = 'Flat'
$blue.Font = New-Object System.Drawing.Font('Segoe UI',16)
$blue.Height = 66
$blue.BackColor = [System.Drawing.Color]::FromArgb(22, 84, 202)
$blue.ForeColor = [System.Drawing.Color]::White
$blue.Add_Click({ $form.Text = 'Blue button selected' })
if ($SpeechVision) {
    # Same typography and label format. Only the picture identifies which
    # value is blue. Vary the row so neither location can be memorized.
    do { $other = "NOTE " + (Get-Random -Minimum 1100 -Maximum 9900) } while ($other -eq $expected)
    $blue.Top = Get-Random -InputObject @(110, 280)
    $gray = Add-TestControl 'Button' $other 500 (390 - $blue.Top)
    $gray.UseVisualStyleBackColor = $false
    $gray.FlatStyle = 'Flat'
    $gray.Font = $blue.Font
    $gray.Height = $blue.Height
    $gray.BackColor = [System.Drawing.Color]::FromArgb(70, 70, 70)
    $gray.ForeColor = [System.Drawing.Color]::White
    foreach ($control in $form.Controls) {
        $control.Add_Click({ $form.Text = 'Unexpected activation' })
    }
    # A one-shot event moves just the two controls. The original offline
    # stale-click test retains the label and moves only after its preview.
    if ($SwapEvent) {
        $swap = [System.Threading.EventWaitHandle]::OpenExisting($SwapEvent)
        $timer = New-Object System.Windows.Forms.Timer
        $timer.Interval = 25
        $timer.Add_Tick({
            if (!$swap.WaitOne(0)) { return }
            $timer.Stop()
            if ($SwitchTarget) {
                # Leave the original label and button intact as a decoy. The
                # blue target becomes a different control at the other row.
                $gray.BackColor = $blue.BackColor
                $blue.BackColor = [System.Drawing.Color]::FromArgb(70, 70, 70)
                $active = $gray
            } else {
                $old = $blue.Location
                $blue.Location = $gray.Location
                $gray.Location = $old
                $active = $blue
            }
            if ($PositionOnly) {
                # Only the locations change. Return the label to the test
                # driver without touching the UIA identities or visible text.
                $next = $expected
            } elseif ($MoveDuringSpeech) {
                # A correct label from the earlier image must not be enough
                # for local name resolution to hide a missed screen update.
                do { $next = "NOTE " + (Get-Random -Minimum 1100 -Maximum 9900) } while ($next -eq $expected -or $next -eq $other)
                $active.Text = $next
                $active.AccessibleName = $next
            }
            $form.Refresh()
            if ($MoveDuringSpeech) { [Console]::WriteLine($next) }
            else { [Console]::WriteLine('Swapped') }
            [Console]::Out.Flush()
        })
        $timer.Start()
    }
}
$form.KeyPreview = $true
$form.Add_KeyDown({
    if ($_.KeyCode -eq [System.Windows.Forms.Keys]::End) { $form.Text = 'End key received' }
    if ($_.KeyCode -eq [System.Windows.Forms.Keys]::PageDown) { $form.Text = 'Page down received' }
})
foreach ($control in $form.Controls) {
    $control.Add_PreviewKeyDown({
        if ($_.KeyValue -eq 34) { $form.Text = 'Page down received' }
    })
}
$form.Add_Shown({
    [Console]::WriteLine($form.Handle.ToInt64())
    [Console]::WriteLine($expected)
    if ($SpeechVision) { [Console]::WriteLine($other) }
    [Console]::Out.Flush()
})
[System.Windows.Forms.Application]::Run($form)
