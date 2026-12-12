$ErrorActionPreference = 'Stop'
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$out = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Force $out | Out-Null

$sources = Get-ChildItem (Join-Path $PSScriptRoot 'src') -Filter *.cs | ForEach-Object FullName
& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /utf8output /codepage:65001 `
    "/out:$out\Canario.exe" "/win32manifest:$PSScriptRoot\app.manifest" `
    "/resource:$PSScriptRoot\src\MainWindow.xaml,MainWindow.xaml" `
    "/lib:$fw,$fw\WPF" /r:System.dll /r:System.Core.dll /r:System.Xml.dll /r:System.Xaml.dll `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:WindowsBase.dll /r:PresentationCore.dll /r:PresentationFramework.dll `
    $sources
if ($LASTEXITCODE -ne 0) { throw "a compilacao falhou" }
"compilado: $out\Canario.exe"
