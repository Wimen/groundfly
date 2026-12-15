# Isolated WinForms process for the Windows UI Automation test. No network or user files.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$form = New-Object System.Windows.Forms.Form
$form.Text = 'Groundfly UIA test'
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
$edit = Add-TestControl 'TextBox' 'New note' 25 140
$edit.Add_TextChanged({ $form.Text = $edit.Text })
$secret = Add-TestControl 'TextBox' 'Private' 260 140
$secret.UseSystemPasswordChar = $true
$dupA = Add-TestControl 'Button' 'Duplicate' 25 205
$dupB = Add-TestControl 'Button' 'Duplicate' 260 205
$form.Add_Shown({
    [Console]::WriteLine($form.Handle.ToInt64())
    [Console]::Out.Flush()
})
[System.Windows.Forms.Application]::Run($form)
