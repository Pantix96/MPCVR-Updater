# MPCVR-Updater

Hält den Videorenderer [MPCVR-Plus](https://github.com/HumbleUser33/MPCVR-Plus) in MPC-HC x64 aktuell. Bei jedem Start von MPC-HC schaut der Updater nach einem neuen Release auf dem Branch `dlss5`, prüft dessen SHA-256-Prüfsumme und ersetzt `MpcVideoRenderer64.ax` und `dlss\nvngx.dll` im Ordner `MPCVR` neben MPC-HC. Danach startet MPC-HC mit der Datei, die du geöffnet hast.

Andere Dateien im Ordner `MPCVR` fasst er nicht an. `nvngx_dlss.dll`, `nvngx_dlssnr.dll` und der Ordner `nvidia-vfx` (die Laufzeit für NVIDIA VFG) bleiben, wie sie sind.

## Voraussetzungen

- Windows 10 oder 11, 64 Bit, mit .NET Framework 4.8 (ist in Windows enthalten)
- MPC-HC x64 unter `C:\Program Files`, mit dem Renderer im Unterordner `MPCVR`

## Einrichten

1. `MPCVR-Updater.exe` aus dem neuesten Release herunterladen.
2. Doppelklick darauf und die Frage mit OK beantworten.
3. Windows fragt einmal nach Administratorrechten.

Danach liegt der Updater in `C:\Program Files\MPC-HC\MPCVR-Updater`. Liegt MPC-HC woanders unter `C:\Program Files`, startest du ihn mit dem Ordner als Argument:

```powershell
.\MPCVR-Updater.exe --install "C:\Program Files\MPC-HC x64"
```

Der Updater braucht ein Administrator-Konto. Mit einem Standardkonto bricht die Einrichtung ab, weil die geplante Aufgabe dann nie in `C:\Program Files` schreiben dürfte.

Ein Update von MPC-HC stellt die Startmenü-Verknüpfung manchmal wieder direkt auf `mpc-hc64.exe` und legt seinen eigenen, älteren Renderer über MPCVR-Plus. Beides repariert der Updater beim nächsten Lauf (Anmeldung oder täglich um 12 Uhr): Er merkt sich in `version.txt` die Prüfsummen der installierten Dateien und spielt MPCVR-Plus neu ein, wenn sie nicht mehr stimmen. Willst du die Verknüpfungen sofort reparieren, starte `MPCVR-Updater.exe --install` noch einmal.

## Wie es funktioniert

Die Verknüpfungen, die auf `mpc-hc64.exe` zeigten, und der Eintrag „Öffnen mit > MPC-HC x64“ zeigen nach dem Einrichten auf den Updater. Startest du darüber MPC-HC, stößt er die geplante Aufgabe „MPCVR-Plus Update“ an, wartet höchstens 30 Sekunden und startet dann MPC-HC mit denselben Argumenten. Schlägt das Update fehl oder bist du offline, startet MPC-HC trotzdem.

Die Aufgabe läuft mit Administratorrechten, weil sie in `C:\Program Files` schreibt. Deshalb kommt beim Start keine UAC-Abfrage. Außerdem läuft sie zwei Minuten nach der Anmeldung und täglich um 12 Uhr. Läuft MPC-HC gerade, verschiebt sie das Update auf den nächsten Start, denn der Player sperrt den Renderer.

Vor dem Ersetzen sichert sie die alten Dateien in `MPCVR-Updater\backup`. Klappt das Kopieren nicht, spielt sie die Sicherung zurück. Was passiert ist, steht in `MPCVR-Updater\update.log`, die installierte Version in `version.txt`.

## Entfernen

```powershell
& "C:\Program Files\MPC-HC\MPCVR-Updater\MPCVR-Updater.exe" --uninstall
```

Das löscht die Aufgabe und den Ordner `MPCVR-Updater` und stellt die Verknüpfungen wieder auf `mpc-hc64.exe`. Der installierte Renderer bleibt, wird aber nicht mehr aktualisiert.

## Bauen und testen

Gebaut wird mit dem C#-Compiler, der in Windows enthalten ist. Ein .NET SDK brauchst du nicht.

```powershell
.\build.ps1
```

`build.ps1` baut `MPCVR-Updater.exe` und führt den Selbsttest aus (Argumente, Aufgaben-XML, Verknüpfungen; ohne Netz und ohne Adminrechte).

```powershell
.\tests\sandbox.ps1
```

`tests\sandbox.ps1` spielt Updates mit dem echten neuesten Release in einem Wegwerf-Ordner unter `%TEMP%` durch: Erstinstallation, gleiche Version, fehlende, überschriebene und schreibgeschützte Dateien. Außerdem prüft es, ob die Argumente beim Start unverändert ankommen. Es braucht Netz, verbraucht 8 der 60 GitHub-API-Abfragen pro Stunde und stößt die eingerichtete Aufgabe einmal an.

## Lizenz und Haftung

Für den eigenen Gebrauch. Der Updater lädt Dateien aus dem Repository HumbleUser33/MPCVR-Plus. Ob diese Dateien vertrauenswürdig sind, entscheidest du mit der Wahl dieses Repos. Die Prüfsumme schützt vor beschädigten oder unterwegs veränderten Downloads, nicht vor einem Release, das dort selbst veröffentlicht wurde.
