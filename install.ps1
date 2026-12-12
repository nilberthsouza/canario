$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'dist\Canario.exe'
$target = Join-Path $env:LOCALAPPDATA 'Programs\Canario'
$exe = Join-Path $target 'Canario.exe'

# Ask a running copy to close before replacing it.
if (Get-Process Canario -ErrorAction SilentlyContinue) {
    & $exe --quit
    Get-Process Canario -ErrorAction SilentlyContinue | Wait-Process -Timeout 15
}

New-Item -ItemType Directory -Force $target, (Join-Path $target 'fonte\src') | Out-Null
Copy-Item $source $exe -Force
Copy-Item (Join-Path $PSScriptRoot 'src\*') (Join-Path $target 'fonte\src') -Force
Copy-Item (Join-Path $PSScriptRoot '*.ps1'), (Join-Path $PSScriptRoot 'app.manifest'), (Join-Path $PSScriptRoot 'README.md') (Join-Path $target 'fonte') -Force

$link = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'Canario.lnk'))
$link.TargetPath = $exe
$link.WorkingDirectory = $target
$link.Description = 'Controle do fone QCY H3'
$link.Save()

Start-Process $exe
Start-Sleep -Seconds 8
"instalado em $target"
"processo: $((Get-Process Canario -ErrorAction SilentlyContinue).Id)"
"inicializacao: $((Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').Canario)"
Get-Content (Join-Path $env:APPDATA 'Canario\config.txt') -ErrorAction SilentlyContinue
Get-Content (Join-Path $env:APPDATA 'Canario\log.txt') -Tail 5 -ErrorAction SilentlyContinue
