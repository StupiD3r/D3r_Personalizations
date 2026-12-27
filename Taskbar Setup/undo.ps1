# Puts the taskbar back to how it was on 2026-12-27. Does not restart Explorer.
$cv = 'HKCU:\Software\Microsoft\Windows\CurrentVersion'
Remove-ItemProperty "$cv\Run" -Name CenterTaskbar -ErrorAction SilentlyContinue
Remove-ItemProperty "$cv\Run" -Name TaskbarPanels -ErrorAction SilentlyContinue
Start-Process "$PSScriptRoot\TaskbarPanels\TaskbarPanels.exe" '--off' -Wait
Get-Process CenterTaskbar -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 1
# Original values: TaskbarSmallIcons was not set, SearchboxTaskbarMode was 2 (full search box).
Remove-ItemProperty "$cv\Explorer\Advanced" -Name TaskbarSmallIcons -ErrorAction SilentlyContinue
Set-ItemProperty "$cv\Search" -Name SearchboxTaskbarMode -Value 2 -Type DWord
# Original theme: dark taskbar, transparency on.
Set-ItemProperty "$cv\Themes\Personalize" -Name SystemUsesLightTheme -Value 0 -Type DWord
Set-ItemProperty "$cv\Themes\Personalize" -Name EnableTransparency -Value 1 -Type DWord
# Original colours: none on the taskbar, and the earlier Windows accent colour.
Set-ItemProperty "$cv\Themes\Personalize" -Name ColorPrevalence -Value 0 -Type DWord
reg.exe import "$PSScriptRoot\backup-color-accent.reg" 2>$null
Add-Type -Namespace W -Name U -MemberDefinition @'
[DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr h,uint m,IntPtr w,string l,uint f,uint t,out IntPtr r);
[DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p,IntPtr a,string c,string n);
[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h,IntPtr a,int x,int y,int cx,int cy,uint f);
'@
$r = [IntPtr]::Zero
[void][W.U]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [IntPtr]::Zero, 'TraySettings', 2, 2000, [ref]$r)
[void][W.U]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [IntPtr]::Zero, 'ImmersiveColorSet', 2, 2000, [ref]$r)
Start-Sleep 1
# Slide the app icons back to the left.
$h = [IntPtr]::Zero
foreach ($c in 'Shell_TrayWnd','ReBarWindow32','MSTaskSwWClass','MSTaskListWClass') { $h = [W.U]::FindWindowEx($h, [IntPtr]::Zero, $c, [NullString]::Value); if ($h -eq [IntPtr]::Zero) { break } }
if ($h -ne [IntPtr]::Zero) { [void][W.U]::SetWindowPos($h, [IntPtr]::Zero, 0, 0, 0, 0, 0x4015) }
