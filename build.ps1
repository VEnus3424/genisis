# Compila o Genisis.exe com o compilador C# que ja vem no Windows (.NET Framework 4.x).
# Arquivos ao lado do exe: ffmpeg.exe, ffprobe.exe, fonts\ (Space Grotesk), assets\ (logo), clipador.ini.
$ErrorActionPreference = "Stop"
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$root = $PSScriptRoot
$icon = @()
if (Test-Path "$root\assets\genisis.ico") { $icon = @("/win32icon:$root\assets\genisis.ico") }
& $csc /nologo /target:winexe /optimize+ /platform:x64 /codepage:65001 /out:"$root\Genisis.exe" @icon `
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.VisualBasic.dll `
  "$root\src\*.cs"
if ($LASTEXITCODE -ne 0) { throw "Falha na compilacao" }
"OK: $root\Genisis.exe"