# Adds a folder to the user's own Link as a project, as a user would: the + on the project tabs, then the folder dialog.
# ASCII only: Windows PowerShell 5.1 runs it.
param([Parameter(Mandatory = $true)] [string]$Folder)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Dlg {
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, string l);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
}
"@
$A = [System.Windows.Automation.AutomationElement]
$Tree = [System.Windows.Automation.TreeScope]
$link = Get-Process Link -ErrorAction Stop | Select-Object -First 1
$byProcess = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $link.Id)
function Find-In($root, [string]$id) {
  $root.FindFirst($Tree::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, $id)))
}
function Main-Window { foreach ($w in $A::RootElement.FindAll($Tree::Children, $byProcess)) { if (Find-In $w 'AddProjectButton') { return $w } } }
function Folder-Dialog {
  foreach ($w in $A::RootElement.FindAll($Tree::Descendants, $byProcess)) {
    if ($w.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window -and $w.Current.Name -like 'Open a folder*') { return $w }
  }
}
# Link in the tray is not in the UIA tree: a second Link.exe brings it forward.
$main = Main-Window
if (-not $main) { Start-Process $link.Path; Start-Sleep -Seconds 2; $main = Main-Window }
if (-not $main) { throw 'no Link window' }
(Find-In $main 'AddProjectButton').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
$dialog = $null
for ($i = 0; $i -lt 40 -and -not $dialog; $i++) { Start-Sleep -Milliseconds 250; $dialog = Folder-Dialog }
if (-not $dialog) { throw 'the folder dialog did not open' }
# The dialog's folder box (1152) and Select button (1) show to UIA as bare panes: Win32 messages fill and press them.
[void][Dlg]::SendMessage([IntPtr](Find-In $dialog '1152').Current.NativeWindowHandle, 0x000C, [IntPtr]::Zero, $Folder)  # WM_SETTEXT
Start-Sleep -Milliseconds 300
[void][Dlg]::SendMessage([IntPtr](Find-In $dialog '1').Current.NativeWindowHandle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)  # BM_CLICK
Start-Sleep -Seconds 2
if (Folder-Dialog) { throw 'the folder dialog is still open' }
"project: $((Find-In $main 'ProjectText').Current.Name)"
