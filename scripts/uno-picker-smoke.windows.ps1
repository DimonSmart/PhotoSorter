param([Parameter(Mandatory=$true)][int]$AppId, [Parameter(Mandatory=$true)][string]$Selection)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::RootElement
$children = [System.Windows.Automation.TreeScope]::Children
$descendants = [System.Windows.Automation.TreeScope]::Descendants
$trueCondition = [System.Windows.Automation.Condition]::TrueCondition
$dialog = $null
$edit = $null
$button = $null
for ($i=0; $i -lt 80 -and !$button; $i++) {
    foreach ($candidate in $root.FindAll($children, $trueCondition)) {
        if ($candidate.Current.ProcessId -ne $AppId -or $candidate.Current.ClassName -ne '#32770') { continue }
        $dialog = $candidate
        $edits = $dialog.FindAll($descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)))
        $edit = $edits | Where-Object { $_.Current.AutomationId -eq '1148' -or $_.Current.Name -match 'Folder|File name' } | Select-Object -First 1
        if (!$edit) { $edit = $edits | Where-Object { $_.Current.IsEnabled -and $_.Current.IsKeyboardFocusable } | Select-Object -First 1 }
        $buttons = $dialog.FindAll($descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
        $button = $buttons | Where-Object { $_.Current.AutomationId -eq '1' -or $_.Current.Name -eq 'Select Folder' } | Select-Object -First 1
        if (!$edit) { $button = $null }
        if ($button) { break }
    }
    if (!$button) { Start-Sleep -Milliseconds 250 }
}
if (!$dialog -or !$edit -or !$button) { throw "Native folder dialog controls not available in this Windows desktop session" }
$edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($Selection)
$button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
