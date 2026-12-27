# Applies the floating-panel taskbar, coloured by TaskbarPanels to match the wallpaper. Does not restart Explorer.
$dir = Split-Path $PSScriptRoot
$cv = 'HKCU:\Software\Microsoft\Windows\CurrentVersion'
Set-ItemProperty "$cv\Explorer\Advanced" -Name TaskbarSmallIcons -Value 0 -Type DWord   # full height, so the date shows
Set-ItemProperty "$cv\Search" -Name SearchboxTaskbarMode -Value 0 -Type DWord
Set-ItemProperty "$cv\Themes\Personalize" -Name SystemUsesLightTheme -Value 0 -Type DWord # Windows only colours a dark taskbar
Set-ItemProperty "$cv\Themes\Personalize" -Name ColorPrevalence -Value 1 -Type DWord      # show the colour on taskbar and Start
Set-ItemProperty "$cv\Themes\Personalize" -Name EnableTransparency -Value 0 -Type DWord   # solid panels
Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr h,uint m,IntPtr w,string l,uint f,uint t,out IntPtr r);'
$r = [IntPtr]::Zero
foreach ($area in 'TraySettings', 'ImmersiveColorSet') { [void][W.U]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [IntPtr]::Zero, $area, 2, 2000, [ref]$r) }
# CenterTaskbar loses the taskbar when Explorer restarts, so always start it fresh.
Get-Process CenterTaskbar -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
$apps = "$dir\CenterTaskbar\CenterTaskbar.exe", "$dir\TaskbarPanels\TaskbarPanels.exe"
foreach ($exe in $apps) {
    if (-not (Test-Path $exe)) { "Skipped, not found: $exe"; continue }
    $name = [IO.Path]::GetFileNameWithoutExtension($exe)
    Set-ItemProperty "$cv\Run" -Name $name -Value "`"$exe`"" -Type String
    if (-not (Get-Process $name -ErrorAction SilentlyContinue)) { explorer.exe $exe }
}
