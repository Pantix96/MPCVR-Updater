# Baut MPCVR-Updater.exe mit dem in Windows enthaltenen C#-Compiler (.NET Framework 4.8) und führt den Selbsttest aus.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$refs = 'System.Web.Extensions.dll', 'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll', 'System.Windows.Forms.dll',
    'System.Xml.dll', 'System.Drawing.dll', 'System.Core.dll', 'Microsoft.CSharp.dll' | ForEach-Object { "/r:`"$net\$_`"" }

& "$net\csc.exe" /nologo /target:winexe /platform:x64 /highentropyva+ /optimize+ /codepage:65001 $refs /out:MPCVR-Updater.exe src\*.cs
if ($LASTEXITCODE) { throw "Compiler-Code $LASTEXITCODE" }

# Eine Fenster-exe muss mit -Wait gestartet werden, sonst wartet PowerShell nicht auf den Exit-Code.
$err = Join-Path $env:TEMP ('mpcvr-selftest-' + [guid]::NewGuid().ToString('N') + '.txt')
$p = Start-Process .\MPCVR-Updater.exe -ArgumentList '--selftest' -Wait -PassThru -NoNewWindow -RedirectStandardError $err
$text = Get-Content $err -Raw -ErrorAction SilentlyContinue
Remove-Item $err -ErrorAction SilentlyContinue
if ($p.ExitCode) { throw "Selbsttest: $($p.ExitCode) Fehler`n$text" }
Write-Host 'Gebaut und Selbsttest bestanden: MPCVR-Updater.exe'
