# 13 – Fehlercodes (Wiki)

Geht bei der Installation oder beim Start etwas schief, zeigt KI-Nexus eine Windows-Meldung wie **„Fehlercode KN-101 ist fehlgeschlagen“**.
Hier steht zu jedem Code, was fehlt und wie du es behebst. Der Knopf „Ja“ in der Meldung öffnet direkt den passenden Abschnitt.

Jeder Fehler steht auch in `data\logs\installation.log` (Datum, Code, Details; bei einer ganz neuen Installation erst, wenn der Ordner existiert). Beim Bauen zusätzlich `data\logs\build.log`.

**Selbst installieren musst du nur das .NET 10 SDK.** Alles andere (llama.cpp, uv) lädt KI-Nexus beim ersten Start selbst.

| Bereich | Codes |
|---|---|
| Voraussetzungen (.NET, Speicher, Build) | KN-100 bis KN-104 |
| Installation und Update | KN-200 bis KN-204 |
| llama.cpp (die KI-Engine) | KN-300 bis KN-310 |
| uv (Python-Werkzeug) | KN-400 |
| Zusatzfunktionen (Sprache, Training, Video, Stimmen, Wissen, Code) | KN-500 bis KN-550 |
| Sonstiges | KN-900 |

Für Skripte und KI-Assistenten: Der Exit-Code ist die Zahl aus dem Fehlercode (KN-101 → 101). Mit `-NoPopup` oder `KINEXUS_NOPOPUP=1` erscheint keine Meldung, nur Text.

---

## KN-100

**.NET ist nicht installiert.** Der Befehl `dotnet` fehlt ganz.

Lösung: In PowerShell

```powershell
winget install Microsoft.DotNet.SDK.10
```

Danach PowerShell **schliessen und neu öffnen** (damit `dotnet` gefunden wird) und die Installation oder `Start-KI-Nexus.bat` nochmals starten.
Ohne winget: das SDK (nicht nur die „Runtime“) von https://dotnet.microsoft.com/download/dotnet/10.0 laden.

## KN-101

**Das .NET 10 SDK fehlt.** `dotnet` ist da, aber nur die Laufzeit („Runtime“) oder ein älteres SDK (z.B. 8 oder 9).
KI-Nexus wird beim Start aus dem Quellcode gebaut, dafür braucht es das **SDK** ab Version 10. Ein neueres SDK (z.B. 11) geht auch.

Prüfen: `dotnet --list-sdks` muss eine Zeile mit `10.` (oder höher) zeigen.
Lösung: wie bei [KN-100](#kn-100).

## KN-102

**Die App liess sich nicht bauen.** `dotnet build` ist fehlgeschlagen.

- Die Fehler stehen im schwarzen Fenster und in `data\logs\build.log`.
- Häufig: Beim allerersten Build fehlt das Internet (NuGet-Pakete werden geladen). Internet prüfen, nochmals starten.
- `error NETSDK1045` oder „SDK nicht gefunden“: siehe [KN-101](#kn-101).
- Sonst: `data\logs\build.log` an Mael schicken.

## KN-104

**Zu wenig Speicherplatz.** Für Programm, Build und llama.cpp braucht es mindestens 3 GB frei (Modelle kommen später dazu, oft 5–20 GB pro Modell).

Lösung: Platz schaffen (Papierkorb leeren, Downloads aufräumen) oder KI-Nexus auf ein anderes Laufwerk installieren:

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/MaelVW/KI-Nexus/main/scripts/install.ps1))) -Path "D:\KI-Nexus"
```

## KN-200

**GitHub ist nicht erreichbar.** Die Frage nach der neuesten Version ging nicht durch.

- Internet prüfen (geht https://github.com im Browser?).
- Firmen- oder Schulnetz: GitHub ist manchmal gesperrt. Anderes Netz (z.B. Handy-Hotspot) versuchen.
- GitHub erlaubt ohne Anmeldung 60 Anfragen pro Stunde. Wer sehr oft hintereinander installiert, wartet eine Stunde.

## KN-201

**Download von KI-Nexus fehlgeschlagen.** Die Verbindung ist während des Downloads abgebrochen.
Lösung: Nochmals starten. Hilft das nicht, siehe [KN-200](#kn-200).

## KN-202

**Die heruntergeladene Datei ist kein KI-Nexus.** Die ZIP-Datei ist beschädigt oder unvollständig.
Lösung: Nochmals starten. Manche Virenscanner verändern Downloads: kurz prüfen, ob der Scanner etwas gemeldet hat.

## KN-203

**Dateien liessen sich nicht kopieren.**

- Fehlt das Schreibrecht? Nicht nach `C:\Programme` installieren, der Standard `%USERPROFILE%\KI-Nexus` geht immer.
- Ist eine Datei im Ordner offen (z.B. im Editor oder Explorer-Vorschau)? Schliessen und nochmals starten.
- Virenscanner kann Dateien sperren: kurz warten, nochmals starten.

## KN-204

**KI-Nexus läuft noch.** Beim Update muss die App zu sein, sonst sind die Dateien gesperrt.
Lösung: KI-Nexus schliessen (auch in der Taskleiste rechts nachschauen). Hängt es: Task-Manager → `KI-Nexus.exe` beenden. Dann nochmals starten.

## KN-300

**Download von llama.cpp fehlgeschlagen.** llama.cpp ist die Engine, die die KI-Modelle ausführt (ca. 560 MB von GitHub).

- Internet prüfen und `Start-KI-Nexus.bat` nochmals starten, der Download beginnt neu.
- Von Hand: im Ordner von KI-Nexus `.\scripts\setup-engines.ps1` ausführen.
- Ohne llama.cpp gehen nur KIs über Ollama.

## KN-301

**Prüfsumme von llama.cpp falsch.** Die Datei kam beschädigt an und wurde gelöscht.
Lösung: Nochmals starten. Kommt der Fehler immer wieder, verändert vielleicht ein Virenscanner oder Proxy die Datei.

## KN-302

**llama.cpp startet nicht.** Die Dateien sind da, aber `llama-server.exe` läuft nicht.

- Meist fehlt die Microsoft Visual C++ Runtime:

  ```powershell
  winget install Microsoft.VCRedist.2015+.x64
  ```

- Virenscanner hat `llama-server.exe` in Quarantäne geschoben: dort wiederherstellen.
- Danach neu laden: `.\scripts\setup-engines.ps1 -Force`.

## KN-303

**Kein passender llama.cpp-Build.** Für diesen Laptop (Grafikkarte und Windows-Version, z.B. ARM) fehlt im llama.cpp-Release die passende Datei.

- Anderen Build von Hand wählen: `.\scripts\setup-engines.ps1 -Backend vulkan -Force` (geht auf fast allen Grafikkarten) oder `-Backend cpu`.
- Neuere llama.cpp-Version: `.\scripts\setup-engines.ps1 -Version latest -Force`.

## KN-310

**Keine passende Grafikkarte gefunden** (nur ein Hinweis, KI-Nexus startet trotzdem).
KI-Nexus hat den CPU-Build von llama.cpp eingerichtet: Chats gehen, aber deutlich langsamer. Video, Bild und Training brauchen eine NVIDIA-Karte.

Welcher Build wofür (wählt `scripts\setup-engines.ps1` selbst):

| Grafikkarte | Build |
|---|---|
| NVIDIA, Treiber für CUDA 13 | CUDA 13.4 |
| NVIDIA, älterer Treiber (CUDA 12.4–12.x) | CUDA 12.4 |
| NVIDIA mit sehr altem Treiber, AMD, Intel | Vulkan |
| keine | CPU |

- Hast du eine Grafikkarte, aber trotzdem diesen Hinweis: Grafiktreiber vom Hersteller installieren (NVIDIA, AMD oder Intel), dann `Start-KI-Nexus.bat` nochmals starten.
- Was genau erkannt wurde: Einstellungen → **Dein Laptop**.
- Laptop: Netzteil anschliessen, am Akku wird die Grafikkarte stark gedrosselt.

## KN-400

**uv liess sich nicht installieren.** uv ist ein kleines Python-Werkzeug (ca. 20 MB) für Open WebUI, Training und Video. KI-Nexus lädt es nach `%USERPROFILE%\.local\bin`.

- Internet prüfen und nochmals starten.
- Von Hand (offizieller Weg): `winget install astral-sh.uv`, danach PowerShell neu öffnen.
- Chat und Create-Hub gehen auch ohne uv.

## KN-500

**Einrichtung der Sprache fehlgeschlagen** (`scripts\setup-voice.ps1`). Die genaue Meldung steht im Fenster und im Log.
Häufig: Internet weg (Python-Pakete, Whisper- und Piper-Modelle werden geladen). Nochmals starten, Fertiges wird nicht neu geladen.

## KN-510

**Einrichtung des Trainings fehlgeschlagen** (`scripts\setup-training.ps1`, ca. 2.3 GB).

- „llama.cpp fehlt“: zuerst `Start-KI-Nexus.bat` einmal starten (siehe KN-300).
- Sonst: Internet und Speicherplatz prüfen, nochmals starten.

## KN-520

**Einrichtung von Video/Bild fehlgeschlagen** (`scripts\setup-video.ps1`, bis ca. 25 GB).

- „PyTorch findet keine Grafikkarte“: NVIDIA-Treiber fehlt oder ist alt (siehe [KN-310](#kn-310)).
- „Prüfsumme stimmt nicht“ oder Download abgebrochen: nochmals starten, es geht dort weiter.
- Speicherplatz prüfen: Video braucht viel Platz.

## KN-530

**Einrichtung der Stimmen fehlgeschlagen** (`scripts\setup-stimmen.ps1`, ca. 6 GB).

- „Das Modell konnte nicht geladen werden“: Internet prüfen und nochmals starten, der Download geht dort weiter (Hugging Face bricht manchmal ab).
- „uv sync ist fehlgeschlagen“: Speicherplatz prüfen (PyTorch ist gross), nochmals starten.
- Keine NVIDIA-Karte: Das ist kein Fehler. Chatterbox läuft dann auf dem Prozessor (Schalter im Stimmen-Tab ausschalten).

## KN-540

**Einrichtung von Wissen fehlgeschlagen** (`scripts\setup-wissen.ps1`, ca. 1.3 GB).

- „Das Modell konnte nicht geladen werden“: Internet prüfen und nochmals starten.
- „Prüfsumme stimmt nicht“: Download war unvollständig. Nochmals starten.

## KN-550

**Einrichtung von „Code ausführen“ fehlgeschlagen** (`scripts\setup-code.ps1`, ca. 300 MB).

- „uv sync ist fehlgeschlagen“: Internet und Speicherplatz prüfen, nochmals starten.
- „Die Bibliotheken lassen sich nicht laden“: Ordner `python\code\.venv` löschen und das Skript nochmals starten.

## KN-900

**Unerwarteter Fehler.** Etwas ist schiefgegangen, für das es noch keinen eigenen Code gibt.
Die Meldung steht im Fenster und in `data\logs\installation.log`. Diese Zeilen an Mael schicken, dann bekommt der Fehler einen eigenen Code.

---

## Für Entwickler: neuen Code hinzufügen

1. Code und Kurztitel in `scripts\lib\fehlercodes.ps1` (`$KnCodes`) eintragen. Gehört er zur Installation, auch in `scripts\install.ps1` (`$KnTitles`, nur ASCII).
2. Im Skript `throw "[KN-xyz] Text"` (der `trap` oben zeigt die Meldung) oder direkt `Stop-KnError "KN-xyz" "Text"`.
3. Hier einen Abschnitt `## KN-xyz` anlegen (die Überschrift ist der Link-Anker der Meldung).
