param([Parameter(Mandatory=$true)][int]$AppId, [string]$Selection, [switch]$Cancel)
$ErrorActionPreference = 'Stop'
if (!$Cancel -and [string]::IsNullOrWhiteSpace($Selection)) { throw 'Selection is required unless cancelling.' }
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class NativePickerWindow {
    private delegate bool EnumCallback(IntPtr hwnd, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maximum);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SetWindowText(IntPtr hwnd, string text);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    public static IntPtr Find(int processId) {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) => {
            uint owner;
            GetWindowThreadProcessId(hwnd, out owner);
            var name = new StringBuilder(128);
            GetClassName(hwnd, name, name.Capacity);
            if (owner == processId && IsWindowVisible(hwnd) && name.ToString() == "#32770") { found = hwnd; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
'@
$descendants = [System.Windows.Automation.TreeScope]::Descendants
$dialog = $null
$edit = $null
$button = $null
for ($i=0; $i -lt 80 -and !$button; $i++) {
    $handle = [NativePickerWindow]::Find($AppId)
    if ($handle -ne [IntPtr]::Zero) {
        $candidate = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
        $dialog = $candidate
        $elements = $dialog.FindAll($descendants, [System.Windows.Automation.Condition]::TrueCondition)
        $edit = $elements | Where-Object { $_.Current.ClassName -eq 'Edit' -and $_.Current.AutomationId -in @('1148', '1152') } | Select-Object -First 1
        $buttonId = if ($Cancel) { '2' } else { '1' }
        $button = $elements | Where-Object { $_.Current.ClassName -eq 'Button' -and $_.Current.AutomationId -eq $buttonId } | Select-Object -First 1
        if (!$Cancel -and !$edit) { $button = $null }
    }
    if (!$button) { Start-Sleep -Milliseconds 250 }
}
if (!$dialog -or !$button -or (!$Cancel -and !$edit)) { throw "Native folder dialog controls not available in this Windows desktop session" }
if (!$Cancel) {
    $editHandle = [IntPtr]$edit.Current.NativeWindowHandle
    if (![NativePickerWindow]::SetWindowText($editHandle, '')) { throw "Could not clear native folder field" }
    foreach ($character in $Selection.ToCharArray()) {
        if (![NativePickerWindow]::PostMessage($editHandle, 0x0102, [IntPtr][int]$character, [IntPtr]::Zero)) { throw "Could not type native folder path" }
    }
}
if (![NativePickerWindow]::PostMessage([IntPtr]$button.Current.NativeWindowHandle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)) { throw "Could not invoke native folder selection" }
