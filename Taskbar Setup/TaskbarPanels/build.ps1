# Stops TaskbarPanels, rebuilds it with the compiler included in Windows, and starts it again.
$exe = "$PSScriptRoot\TaskbarPanels.exe"
if (Test-Path $exe) { Start-Process $exe '--off' -Wait }
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize /r:Accessibility.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$exe" "$PSScriptRoot\TaskbarPanels.cs" "$PSScriptRoot\WallpaperColor.cs"
if ($LASTEXITCODE) { throw 'Build failed' }
explorer.exe $exe
