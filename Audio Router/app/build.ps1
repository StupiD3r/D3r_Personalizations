# Builds "Audio Router.exe" with the compiler that ships with Windows. -TestOutput <folder> also builds the tests there.
param([string]$TestOutput, [string]$AppPath = "$PSScriptRoot\..\Audio Router.exe")
$ErrorActionPreference = 'Stop'
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$src = "$PSScriptRoot\src"

# Icon: a filled socket between two empty ones, shared with the browser extension.
Add-Type -AssemblyName System.Drawing
function New-IconPng([int]$size) {
    $bmp = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform($size / 32, $size / 32)
    $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#1E211F'))), 0, 0, 32, 32)
    $g.DrawEllipse((New-Object Drawing.Pen ([Drawing.ColorTranslator]::FromHtml('#F0B73A')), 3), 6, 6, 20, 20)
    $g.FillEllipse((New-Object Drawing.SolidBrush ([Drawing.ColorTranslator]::FromHtml('#F0B73A'))), 11, 11, 10, 10)
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    , $ms.ToArray()
}
$png = New-IconPng 256
$out = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]1)
$w.Write([byte]0); $w.Write([byte]0); $w.Write([byte]0); $w.Write([byte]0)
$w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$png.Length); $w.Write([uint32]22); $w.Write([byte[]]$png)
[IO.File]::WriteAllBytes("$src\app.ico", $out.ToArray())
$ext = "$PSScriptRoot\..\tab-extension"
foreach ($s in 16, 48, 128) { [IO.File]::WriteAllBytes("$ext\icon$s.png", (New-IconPng $s)) }

$refs = @("/lib:$net\WPF", '/r:PresentationFramework.dll', '/r:PresentationCore.dll', '/r:WindowsBase.dll', '/r:System.Xaml.dll', '/r:System.Drawing.dll',
          '/r:UIAutomationTypes.dll', '/r:System.Windows.Forms.dll', "/resource:$src\Window.xaml,Window.xaml", "/resource:$ext\icon48.png,icon.png")
& "$net\csc.exe" /nologo /optimize /platform:x64 /target:winexe "/win32icon:$src\app.ico" $refs "/out:$AppPath" "$src\Engine.cs" "$src\MainWindow.cs" "$src\Tray.cs" "$src\Panel.cs" "$src\Program.cs"
if ($LASTEXITCODE) { throw 'Build failed' }
if ($TestOutput) {
    & "$net\csc.exe" /nologo /platform:x64 "/out:$TestOutput\EngineTest.exe" "$src\Engine.cs" "$PSScriptRoot\tests\EngineTest.cs"
    if ($LASTEXITCODE) { throw 'EngineTest build failed' }
    & "$net\csc.exe" /nologo /platform:x64 $refs "/out:$TestOutput\RenderTest.exe" "$src\Engine.cs" "$src\MainWindow.cs" "$PSScriptRoot\tests\RenderTest.cs"
    if ($LASTEXITCODE) { throw 'RenderTest build failed' }
}
