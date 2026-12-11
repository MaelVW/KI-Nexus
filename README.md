# KI-Nexus

KI-Nexus ist eine Desktop-App für Windows. Damit chattest du mit deinen lokalen KI-Modellen, verwaltest Modelle und baust eigene KIs.
Alles läuft lokal auf dem Laptop: keine Cloud-KI, keine Telemetrie.

> **Stand: Version 1.16.1.** Chat (Simpel, Terminal) mit Projekten mit Tools (Websuche, Dateien, Bild, Video, Szenen, Browser, Sprechen, Musik, Rechner, Gedächtnis), Seitenleiste mit Kontext und Komprimieren, Mixer mit Stimmen (auch eigene, geklont) und Musik, Create-Hub mit Hugging Face (auch safetensors, Stimmen, Musik), Open WebUI, Training mit Versionen und das Studio für Videos, Bilder und Szenen. Läuft auf NVIDIA, AMD und Intel. Was neu ist: `CHANGELOG.md`.

![Simpel-Stil von KI-Nexus](docs/bilder/hauptfenster-m2.png)

![Terminal-Stil von KI-Nexus](docs/bilder/terminal-m2.png)

![Create-Hub mit Ampel](docs/bilder/create-hub-m3.png)

## Installieren (für Kollegen)

In PowerShell ein Befehl:

```powershell
irm https://raw.githubusercontent.com/MaelVW/KI-Nexus/main/scripts/install.ps1 | iex
```

Er lädt die neueste freigegebene Version nach `%USERPROFILE%\KI-Nexus`, richtet llama.cpp und uv selbst ein, baut die App und startet sie. Für einen anderen oder schon bestehenden Ordner: siehe `docs/12-Updates.md`.

**Kein Platz auf C:?** Dann auf eine andere Festplatte installieren, z.B. `D:`:

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/MaelVW/KI-Nexus/main/scripts/install.ps1))) -Path "D:\KI-Nexus"
```

Modelle, Python-Umgebungen und Daten liegen dann alle auf `D:`. Die Zwischenspeicher für Python-Pakete (uv) und NuGet legt der Installer daneben nach `D:\KI-Nexus-Cache` (Umgebungsvariablen `UV_CACHE_DIR`, `NUGET_PACKAGES`, nur wenn sie noch nicht gesetzt sind). Auf C: bleibt nur das .NET SDK (etwa 1 GB).
**Selbst installieren musst du nur das .NET 10 SDK** (`winget install Microsoft.DotNet.SDK.10`).
**Fehlercode?** Geht etwas schief, zeigt eine Windows-Meldung einen Code wie `KN-101`. Was er bedeutet und wie du es behebst: [docs/13-Fehlercodes.md](docs/13-Fehlercodes.md).
**KI-Assistenten (LLMs)**, die KI-Nexus für jemanden installieren: [docs/14-LLM-Installation.md](docs/14-LLM-Installation.md).
**Aktualisieren:** in der App unter Einstellungen → Updates → „Nach Updates suchen“. KI-Nexus sucht nur, wenn du klickst. Deine Chats, Modelle und KIs bleiben. Details: `docs/12-Updates.md`.

## Starten

1. Doppelklick auf **KI-Nexus** auf dem Desktop (die Installation legt die Verknüpfung an) oder auf **`Start-KI-Nexus.bat`**.
2. Ein kleines Startfenster zeigt das Logo, während im Hintergrund alles vorbereitet wird (`scripts\starten.ps1`).
3. Fehlt llama.cpp oder uv noch, lädt das Skript sie selbst (zusammen ca. 600 MB, nur beim ersten Mal). Fehlt .NET 10, kommt eine Meldung mit Fehlercode.
4. Beim ersten Mal baut das Skript die App. Das dauert etwa eine halbe Minute.
5. Sobald KI-Nexus offen ist, schliesst sich das Startfenster.
5. Fehlt einer KI die Modell-Datei, bietet ein Hinweis über dem Chat „Aus Ollama übernehmen“ an. Das braucht keinen zusätzlichen Speicherplatz (Hardlink).
6. Neue Modelle und KIs: Tab **Create-Hub** (`Strg + 5`).
7. **Open WebUI:** Weltkugel in der Kopfleiste → Starten. Der Browser öffnet sich von selbst.
8. Für **Video** (Tab Video, `Strg + 6`) einmal `.\scripts\setup-video.ps1 -Models` ausführen (ComfyUI und das Videomodell LTX-2.3, zusammen ca. 25 GB). Details: `docs/10-Video.md`.

## Voraussetzungen

| Was | Version | Prüfen mit |
|---|---|---|
| Windows | 11 (10 sollte auch gehen) | – |
| .NET SDK | 10.0 oder neuer (**das Einzige, was du selbst installierst**) | `dotnet --list-sdks` |
| Grafikkarte | NVIDIA (CUDA), AMD oder Intel (Vulkan) für den Chat; Bild, Video, Training nur NVIDIA. Ohne Grafikkarte geht der Chat langsam auf dem Prozessor | Einstellungen → Dein Laptop |
| Ollama | optional | Ollama-App |
| uv (Python) | kommt von selbst (0.11.26), für Open WebUI, Training und Video | `uv --version` |

## Für Entwickler

```powershell
dotnet build KI-Nexus.sln            # alles bauen
dotnet test --solution KI-Nexus.sln  # alle Tests
.\scripts\setup-engines.ps1          # llama.cpp nach engines\ laden
.\scripts\setup-voice.ps1            # Sprache: python\.venv, Whisper und Piper-Stimme
```

Die Solution `KI-Nexus.sln` kannst du mit Visual Studio 2026 oder Rider öffnen.

| Projekt | Inhalt |
|---|---|
| `src/KiNexus.App` | Oberfläche (WPF, MVVM) |
| `src/KiNexus.Core` | Logik ohne Oberfläche |
| `src/KiNexus.Engines` | Anbindung an llama.cpp und Ollama |
| `tests/*` | Unit-Tests (xUnit v3) |

## Tastenkürzel

| Taste | Wirkung |
|---|---|
| `Strg + 1` … `Strg + 6` | Tab wechseln |
| `Strg + ,` | Einstellungen |
| `Strg + N` | Neuer Chat |
| `Enter` / `Shift + Enter` / `Esc` | Senden / neue Zeile / abbrechen (Simpel) |
| `Strg + C`, `/help` | Abbrechen, alle Befehle (Terminal) |

## Version freigeben (für Mael)

`.\scripts\release.ps1` erstellt aus der Version in `Directory.Build.props` und dem Abschnitt im `CHANGELOG.md` ein GitHub Release. Erst dann bekommen andere die Version per Update. Vorher zeigt `-DryRun`, was passieren würde.

## Doku

Die Doku liegt in [`docs/`](docs/), eine Datei pro System. Einstieg: [docs/00-Uebersicht.md](docs/00-Uebersicht.md).
Messwerte der Engines: [docs/02-Engines.md](docs/02-Engines.md).
Was sich pro Version geändert hat, steht im [CHANGELOG.md](CHANGELOG.md).

## Daten

Chats (`data/chats.db`), angehängte Bilder, Einstellungen und Logs liegen in `data/`. Modelle liegen in `models/`, Engines in `engines/`.
Diese drei Ordner sind **nicht** in Git, weil sie gross oder persönlich sind. Auch deine KIs in `kis/` sind nicht in Git, sichere sie bei Bedarf selbst.
