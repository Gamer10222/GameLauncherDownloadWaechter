# Baut GameLauncher-DownloadWaechter.exe mit dem C#-Compiler, der in Windows enthalten ist.
# Aufruf: powershell -ExecutionPolicy Bypass -File .\Build.ps1
$ErrorActionPreference = 'Stop'
$net = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319"
$bin = Join-Path (Split-Path $PSScriptRoot) 'bin'
$exe = "$bin\GameLauncher-DownloadWaechter.exe"
[void][IO.Directory]::CreateDirectory($bin)

# Symbol zeichnen: Pfeil nach unten auf Ablage
Add-Type -AssemblyName System.Drawing
$bilder = foreach ($g in 16, 24, 32, 48, 256) {
    $b = New-Object Drawing.Bitmap $g, $g
    $z = [Drawing.Graphics]::FromImage($b); $z.SmoothingMode = 'AntiAlias'
    $f = $g / 32.0; $r = 14 * $f
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $p.AddArc(0, 0, $r, $r, 180, 90); $p.AddArc($g - $r - 0.5, 0, $r, $r, 270, 90)
    $p.AddArc($g - $r - 0.5, $g - $r - 0.5, $r, $r, 0, 90); $p.AddArc(0, $g - $r - 0.5, $r, $r, 90, 90); $p.CloseFigure()
    $z.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(34, 52, 77))), $p)
    $s = New-Object Drawing.Pen ([Drawing.Color]::FromArgb(125, 180, 255)), (3.2 * $f)
    $s.StartCap = 'Round'; $s.EndCap = 'Round'; $s.LineJoin = 'Round'
    $z.DrawLine($s, 16 * $f, 7 * $f, 16 * $f, 18 * $f)
    $z.DrawLines($s, [Drawing.PointF[]]@((New-Object Drawing.PointF (10.5 * $f), (13 * $f)), (New-Object Drawing.PointF (16 * $f), (18.5 * $f)), (New-Object Drawing.PointF (21.5 * $f), (13 * $f))))
    $z.DrawLine($s, 9 * $f, 25 * $f, 23 * $f, 25 * $f)
    $z.Dispose()
    $m = New-Object IO.MemoryStream; $b.Save($m, [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
    , @($g, $m.ToArray())
}
$w = New-Object IO.BinaryWriter ([IO.File]::Create("$PSScriptRoot\App.ico"))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$bilder.Count)
$pos = 6 + 16 * $bilder.Count
foreach ($b in $bilder) {
    $k = [byte]($b[0] % 256)
    $w.Write($k); $w.Write($k); $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$b[1].Length); $w.Write([uint32]$pos); $pos += $b[1].Length
}
foreach ($b in $bilder) { $w.Write([byte[]]$b[1]) }
$w.Close()

@'
<?xml version="1.0" encoding="utf-8" standalone="yes"?>
<assembly xmlns="urn:schemas-microsoft-com:asm.v1" manifestVersion="1.0">
  <trustInfo xmlns="urn:schemas-microsoft-com:asm.v3"><security><requestedPrivileges><requestedExecutionLevel level="asInvoker" uiAccess="false"/></requestedPrivileges></security></trustInfo>
  <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1"><application><supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}"/></application></compatibility>
  <application xmlns="urn:schemas-microsoft-com:asm.v3"><windowsSettings><dpiAware xmlns="http://schemas.microsoft.com/SMI/2005/WindowsSettings">true</dpiAware></windowsSettings></application>
</assembly>
'@ | Set-Content "$PSScriptRoot\App.manifest" -Encoding UTF8

$argumente = @('/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/codepage:65001', "/out:$exe",
    "/win32icon:$PSScriptRoot\App.ico", "/win32manifest:$PSScriptRoot\App.manifest",
    "/resource:$PSScriptRoot\Fenster.xaml,Fenster.xaml", "/resource:$PSScriptRoot\App.ico,App.ico",
    "/lib:$net\WPF", '/r:PresentationFramework.dll', '/r:PresentationCore.dll', '/r:WindowsBase.dll', '/r:System.Xaml.dll',
    '/r:UIAutomationTypes.dll', '/r:System.dll', '/r:System.Core.dll', '/r:Microsoft.CSharp.dll', '/r:System.Management.dll', '/r:System.Web.Extensions.dll',
    "$PSScriptRoot\Sprache.cs", "$PSScriptRoot\Fortschritt.cs", "$PSScriptRoot\Kern.cs", "$PSScriptRoot\Programm.cs")
& "$net\csc.exe" $argumente
if ($LASTEXITCODE -ne 0) { throw "Kompilieren fehlgeschlagen ($LASTEXITCODE)" }
Get-Item $exe | Select-Object Name, Length
