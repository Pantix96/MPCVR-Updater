# Prüft --update und den Start von MPC-HC in einem Wegwerf-Ordner mit dem echten neuesten Release (braucht Netz, 9 GitHub-API-Abfragen).
param([string]$Exe = (Join-Path $PSScriptRoot '..\MPCVR-Updater.exe'))
# Der Start-Test stößt die eingerichtete Aufgabe "MPCVR-Plus Update" nicht an: Der Updater startet nur eine Aufgabe, die auf ihn selbst zeigt.
$ErrorActionPreference = 'Stop'
$exe = Resolve-Path $Exe
if (Get-Process mpc-hc64 -ErrorAction SilentlyContinue) { throw 'MPC-HC läuft: der Updater würde verschieben. Erst schließen.' }

$root = Join-Path $env:TEMP ('mpcvr-sandbox-' + [guid]::NewGuid().ToString('N'))
$mpc = Join-Path $root 'MPC-HC'
$dir = Join-Path $mpc 'MPCVR-Updater'
New-Item -ItemType Directory $dir | Out-Null
Copy-Item $exe "$dir\MPCVR-Updater.exe"
Set-Content "$dir\language.txt" 'de'

# Ersatz für mpc-hc64.exe: schreibt seine Argumente, eins pro Zeile, in args.txt
$fake = 'class P { static void Main(string[] a) { System.IO.File.WriteAllLines(System.IO.Path.Combine(System.AppDomain.CurrentDomain.BaseDirectory, "args.txt"), a); } }'
Set-Content "$root\fake.cs" $fake
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:"$mpc\mpc-hc64.exe" "$root\fake.cs"
if ($LASTEXITCODE) { throw 'Ersatz-mpc-hc64.exe nicht gebaut' }

$failed = 0
function Check($ok, $what) { if ($ok) { Write-Host "ok    $what" } else { Write-Host "FEHLER $what"; $script:failed++ } }
function Run-Update { (Start-Process "$dir\MPCVR-Updater.exe" -ArgumentList '--update' -Wait -PassThru).ExitCode }
function LogLines { if (Test-Path "$dir\update.log") { @(Get-Content "$dir\update.log") } else { @() } }

try {
    $rel = Invoke-RestMethod 'https://api.github.com/repos/HumbleUser33/MPCVR-Plus/releases/latest' -Headers @{ 'User-Agent' = 'MPCVR-Updater-Test' }
    $tag = $rel.tag_name
    Write-Host "Neuestes Release: $tag ($($rel.target_commitish))"

    # 1. Leere Installation: alles neu
    Check ((Run-Update) -eq 0) '1. Exit-Code 0'
    Check ((Get-Content "$dir\version.txt" -TotalCount 1) -eq $tag) '1. version.txt = neuestes Release'
    Check ((Test-Path "$mpc\MPCVR\MpcVideoRenderer64.ax") -and (Test-Path "$mpc\MPCVR\dlss\nvngx.dll")) '1. beide Dateien da'
    Check ((LogLines)[-1] -like "*$tag installiert (vorher: )") '1. Log: installiert'
    Check (-not (Test-Path "$dir\work")) '1. Arbeitsordner aufgeräumt'

    # 2. Gleiche Version: nichts tun
    $n = (LogLines).Count
    Check ((Run-Update) -eq 0) '2. Exit-Code 0'
    Check ((LogLines).Count -eq $n) '2. keine neue Logzeile'

    # 3. Fehlende Datei: neu installieren
    Remove-Item "$mpc\MPCVR\dlss\nvngx.dll"
    Check ((Run-Update) -eq 0) '3. Exit-Code 0'
    Check (Test-Path "$mpc\MPCVR\dlss\nvngx.dll") '3. Datei wieder da'
    Check ((LogLines) -like '*fehlende Dateien: dlss\nvngx.dll').Count '3. Log: fehlende Datei'

    # 4. Ältere Version eingetragen: ersetzen und sichern; fremde Dateien bleiben
    Set-Content "$dir\version.txt" 'MPCVR-Plus-0.1'
    Set-Content "$mpc\MPCVR\MpcVideoRenderer64.ax" 'alt'
    New-Item -ItemType Directory "$mpc\MPCVR\nvidia-vfx" | Out-Null
    Set-Content "$mpc\MPCVR\nvidia-vfx\keep.dll" 'x'
    Set-Content "$mpc\MPCVR\dlss\nvngx_dlss.dll" 'x'
    Check ((Run-Update) -eq 0) '4. Exit-Code 0'
    Check ((Get-Content "$dir\backup\MpcVideoRenderer64.ax") -eq 'alt') '4. alte Datei gesichert'
    Check ((Get-Item "$mpc\MPCVR\MpcVideoRenderer64.ax").Length -gt 100000) '4. neue Datei installiert'
    Check ((Test-Path "$mpc\MPCVR\nvidia-vfx\keep.dll") -and (Test-Path "$mpc\MPCVR\dlss\nvngx_dlss.dll")) '4. fremde Dateien unberührt'
    Check ((LogLines)[-1] -like "*$tag installiert (vorher: MPCVR-Plus-0.1)") '4. Log: vorher-Version'

    # 6. Ein MPC-HC-Setup legt seinen eigenen Renderer darüber (gleiche Version eingetragen): erkennen und ersetzen
    Check ((Get-Content "$dir\version.txt").Count -eq 3) '6. version.txt mit Prüfsummen'
    Set-Content "$mpc\MPCVR\MpcVideoRenderer64.ax" 'stock'
    Check ((Run-Update) -eq 0) '6. Exit-Code 0'
    Check ((Get-Item "$mpc\MPCVR\MpcVideoRenderer64.ax").Length -gt 100000) '6. Renderer wieder ersetzt'
    Check ((LogLines) -like '*veränderte Dateien: MpcVideoRenderer64.ax').Count '6. Log: veränderte Datei'

    # 7. Schreibgeschützter Renderer: trotzdem ersetzen, und die schreibgeschützte Sicherung blockiert den nächsten Lauf nicht
    Set-ItemProperty "$mpc\MPCVR\MpcVideoRenderer64.ax" IsReadOnly $true
    Set-Content "$dir\version.txt" 'MPCVR-Plus-0.2'
    Check ((Run-Update) -eq 0) '7. Exit-Code 0 mit schreibgeschütztem Renderer'
    Set-Content "$dir\version.txt" 'MPCVR-Plus-0.3'
    Check ((Run-Update) -eq 0) '7. Exit-Code 0 beim nächsten Lauf'
    Check ((LogLines)[-1] -like "*$tag installiert (vorher: MPCVR-Plus-0.3)") '7. Log: installiert'

    # 8. Englisch gewählt: Log auf Englisch
    Set-Content "$dir\language.txt" 'en'
    Remove-Item "$mpc\MPCVR\dlss\nvngx.dll"
    Check ((Run-Update) -eq 0) '8. Exit-Code 0'
    Check ((LogLines) -like '*missing files: dlss\nvngx.dll').Count '8. Log: missing files'
    Check ((LogLines)[-1] -like "*$tag installed (before: $tag)") '8. Log: installed'

    # 5. MPC-HC starten: Argumente kommen unverändert an
    $args5 = @('C:\Filme\a b.mkv', '/play', 'x"y')
    $quoted = '"C:\Filme\a b.mkv" /play "x\"y"'
    $t = Get-Date
    $p = Start-Process "$dir\MPCVR-Updater.exe" -ArgumentList $quoted -Wait -PassThru
    $sec = ((Get-Date) - $t).TotalSeconds
    for ($i = 0; $i -lt 50 -and -not (Test-Path "$mpc\args.txt"); $i++) { Start-Sleep -Milliseconds 100 }
    Check ($p.ExitCode -eq 0) '5. Exit-Code 0'
    Check ((Compare-Object $args5 @(Get-Content "$mpc\args.txt") -SyncWindow 0) -eq $null) "5. Argumente: $(@(Get-Content "$mpc\args.txt") -join ' | ')"
    Check ($sec -lt 32) "5. Start nach $([int]$sec) s"
}
finally {
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
}
if ($failed) { throw "$failed Prüfungen fehlgeschlagen" }
Write-Host 'Alle Prüfungen bestanden.'
