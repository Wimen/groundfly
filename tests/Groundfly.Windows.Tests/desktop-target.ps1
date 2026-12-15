# Isolated WinForms process for the Windows UI Automation test. No network or user files.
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
    [Console]::Out.Flush()
})
[System.Windows.Forms.Application]::Run($form)
