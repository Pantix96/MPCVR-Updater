# MPCVR-Updater

[English version](README.md)

Hält den Videorenderer [MPCVR-Plus](https://github.com/HumbleUser33/MPCVR-Plus) in MPC-HC x64 aktuell. Bei jedem Start von MPC-HC schaut der Updater nach einem neuen Release auf dem Branch `dlss5`, prüft dessen SHA-256-Prüfsumme und ersetzt `MpcVideoRenderer64.ax` und `dlss\nvngx.dll` im Ordner `MPCVR` neben MPC-HC. Danach startet MPC-HC mit der Datei, die du geöffnet hast.

Andere Dateien im Ordner `MPCVR` fasst er nicht an. `nvngx_dlss.dll`, `nvngx_dlssnr.dll` und der Ordner `nvidia-vfx` (die Laufzeit für NVIDIA VFG) bleiben, wie sie sind.

## Voraussetzungen

- Windows 10 oder 11, 64 Bit, mit .NET Framework 4.8 (ist in Windows enthalten)
- MPC-HC x64 in einem beliebigen Ordner, mit dem Renderer im Unterordner `MPCVR`

## Einrichten

1. `MPCVR-Updater.exe` aus dem neuesten Release herunterladen.
2. Doppelklick darauf und Deutsch oder Englisch wählen. In dieser Sprache erscheinen die Meldungen, das Log und die geplante Aufgabe.
3. Der Updater schlägt den MPC-HC-Ordner vor, den er gefunden hat. Mit „Einrichten“ bestätigen oder mit „Anderer Ordner …“ die `mpc-hc64.exe` selbst auswählen.

Um MPC-HC zu finden, schaut er in den Registry-Eintrag des MPC-HC-Setups, auf die zuletzt gestartete `mpc-hc64.exe`, auf die Verknüpfungen auf dem Desktop und im Startmenü und nach `C:\Program Files\MPC-HC`. Du kannst den Ordner auch direkt angeben:

```powershell
.\MPCVR-Updater.exe --install "D:\Tools\MPC-HC"
```

Der Updater legt sich in den Unterordner `MPCVR-Updater` des MPC-HC-Ordners. Ob er dafür Administratorrechte braucht, hängt von diesem Ordner ab:

- Dürfen nur Administratoren den Ordner ändern (wie unter `C:\Program Files`), fragt Windows einmal nach Administratorrechten. Die geplante Aufgabe läuft dann als SYSTEM, deshalb kommt beim Start von MPC-HC keine UAC-Abfrage. Dein Konto darf die Aufgabe nur starten, nicht ändern. Dafür ist ein Administrator-Konto nötig.
- Darfst du selbst in den Ordner schreiben (etwa bei einem portablen MPC-HC auf einem anderen Laufwerk), läuft alles unter deinem Konto, ohne Administratorrechte und ohne UAC-Abfrage. Dürfen auch andere Konten auf dem PC den Ordner ändern (bei neuen Ordnern auf einem zweiten Laufwerk ist das Standard), warnt die Einrichtung: Sie könnten MPC-HC oder den Updater austauschen, und der ausgetauschte Updater liefe unter deinem Konto. Auf einem PC, den nur du benutzt, spielt das keine Rolle.
- Dürfen andere Konten den Ordner ändern, du selbst aber nicht, bricht die Einrichtung ab. Ein Updater mit Administratorrechten wäre dort ein Einfallstor: Wer die Exe im Ordner austauscht, bekäme Administratorrechte.

Die Sprache wechselst du, indem du `MPCVR-Updater.exe --install` im Ordner `MPCVR-Updater` noch einmal startest. Es geht immer nur eine Einrichtung, weil alle dieselbe Aufgabe „MPCVR-Plus Update“ nutzen.

Ein Update von MPC-HC stellt die Startmenü-Verknüpfung manchmal wieder direkt auf `mpc-hc64.exe` und legt seinen eigenen, älteren Renderer über MPCVR-Plus. Beides repariert der Updater beim nächsten Lauf (Anmeldung oder täglich um 12 Uhr): Er merkt sich in `version.txt` die Prüfsummen der installierten Dateien und spielt MPCVR-Plus neu ein, wenn sie nicht mehr stimmen. Willst du die Verknüpfungen sofort reparieren, starte `MPCVR-Updater.exe --install` noch einmal.

## Wie es funktioniert

Die Verknüpfungen, die auf `mpc-hc64.exe` zeigten, und der Eintrag „Öffnen mit > MPC-HC x64“ zeigen nach dem Einrichten auf den Updater. Startest du darüber MPC-HC, stößt er die geplante Aufgabe „MPCVR-Plus Update“ an, wartet höchstens 30 Sekunden und startet dann MPC-HC mit denselben Argumenten. Schlägt das Update fehl oder bist du offline, startet MPC-HC trotzdem.

Die Aufgabe läuft außerdem zwei Minuten nach der Anmeldung und täglich um 12 Uhr. Läuft MPC-HC gerade, verschiebt sie das Update auf den nächsten Start, denn der Player sperrt den Renderer.

Vor dem Ersetzen sichert sie die alten Dateien in `MPCVR-Updater\backup`. Klappt das Kopieren nicht, spielt sie die Sicherung zurück. Was passiert ist, steht in `MPCVR-Updater\update.log`, die installierte Version in `version.txt`.

## Sicherheit

- Der Updater lädt nur das Zip, das wie das Release heißt, und vergleicht es mit der SHA-256-Prüfsumme, die GitHub für diese Datei meldet. Er packt genau zwei Dateien unter festen Namen aus.
- Er nimmt nur Releases an, die aus dem Branch `dlss5` gebaut wurden.
- Eine Aufgabe mit Administratorrechten richtet er nur für Ordner auf einem lokalen, fest eingebauten Laufwerk ein, die außer Administratoren, SYSTEM und TrustedInstaller niemand ändern darf. Das prüft er auch für die Ordner darüber, für die Besitzer und darauf, ob eine Junction oder ein symbolischer Link im Pfad liegt.
- Diese Aufgabe läuft als SYSTEM, nicht unter deinem Konto. So gelangt nichts aus deinem Benutzerprofil (Umgebungsvariablen, Zertifikate, Proxy) in den Prozess mit Administratorrechten.
- Vor jedem Update prüft die Aufgabe die Renderer-Ordner erneut und bricht ab, wenn sich deren Rechte geändert haben. Eine schon ausgetauschte Updater-Exe erkennt das nicht; davor schützen die Prüfung beim Einrichten und die SYSTEM-Aufgabe.
- Die Prüfsumme schützt vor beschädigten oder unterwegs veränderten Downloads. Ein schlechtes Release, das im Repository MPCVR-Plus selbst veröffentlicht wurde, erkennt sie nicht. Wer den Updater nutzt, vertraut diesem Repository.

## Entfernen

```powershell
& "C:\Program Files\MPC-HC\MPCVR-Updater\MPCVR-Updater.exe" --uninstall
```

Den Pfad deiner eigenen Einrichtung einsetzen. Das löscht die Aufgabe und den Ordner `MPCVR-Updater` und stellt die Verknüpfungen wieder auf `mpc-hc64.exe`. Der installierte Renderer bleibt, wird aber nicht mehr aktualisiert.

## Bauen und testen

Gebaut wird mit dem C#-Compiler, der in Windows enthalten ist. Ein .NET SDK brauchst du nicht.

```powershell
.\build.ps1
```

`build.ps1` baut `MPCVR-Updater.exe` und führt den Selbsttest aus (Argumente, Aufgaben-XML in beiden Sprachen, Ordnerrechte, Verknüpfungen). Der Selbsttest braucht weder Netz noch Administratorrechte.

```powershell
.\tests\sandbox.ps1
```

`tests\sandbox.ps1` spielt Updates mit dem echten neuesten Release in einem Wegwerf-Ordner unter `%TEMP%` durch: Erstinstallation, gleiche Version, fehlende, überschriebene und schreibgeschützte Dateien und ein englisches Log. Außerdem prüft es, ob die Argumente beim Start unverändert ankommen. Es braucht Netz, verbraucht 9 der 60 GitHub-API-Abfragen pro Stunde und lässt die eingerichtete Aufgabe in Ruhe.

## Lizenz und Haftung

MIT-Lizenz, siehe [LICENSE](LICENSE). Sicherheitsprobleme: siehe [SECURITY.md](SECURITY.md). Der Updater lädt Dateien aus dem Repository HumbleUser33/MPCVR-Plus. Ob diese Dateien vertrauenswürdig sind, entscheidest du mit der Wahl dieses Repos.
