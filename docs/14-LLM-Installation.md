# 14 – Schnelleintrag für KI-Assistenten (LLMs)

Diese Seite ist für KI-Assistenten (Claude, ChatGPT, Copilot usw.), die KI-Nexus für einen Benutzer auf dessen Windows-PC installieren. Kurz und in Befehlen.

## Regeln

- Nur Windows 10/11 x64. Befehle in **PowerShell**.
- Vor dem Installieren von Software (.NET SDK, Treiber) und vor Downloads über 1 GB **den Benutzer fragen**.
- `-NoPopup` (oder `$env:KINEXUS_NOPOPUP = "1"`) verwenden: Dann erscheinen keine Windows-Meldungen, die ein Skript blockieren. Fehler stehen als `FEHLER KN-xxx - Titel` in der Ausgabe.
- Exit-Code = Nummer des Fehlercodes (0 = ok, 101 = KN-101). Lösungen: [13-Fehlercodes.md](13-Fehlercodes.md).
- Log: `<Ordner>\data\logs\installation.log`, Build: `<Ordner>\data\logs\build.log`.
- Nie anfassen: `data\`, `models\`, `kis\` des Benutzers (Chats, Modelle, eigene KIs).

## 1. Voraussetzung prüfen (nur .NET 10 SDK)

```powershell
dotnet --list-sdks   # braucht eine Zeile 10.x oder höher
```

Fehlt es (nach Rückfrage beim Benutzer):

```powershell
winget install Microsoft.DotNet.SDK.10 --accept-source-agreements
```

Danach eine **neue** PowerShell öffnen (PATH).

## 2. Installieren ohne Meldungen und ohne Start

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/MaelVW/KI-Nexus/main/scripts/install.ps1))) -NoPopup -NoStart -Path "$env:USERPROFILE\KI-Nexus"
```

Das lädt die neueste freigegebene Version, prüft .NET und Speicherplatz und richtet llama.cpp (ca. 560 MB) und uv (ca. 20 MB) ein.
Ein Ordner mit `.git` wird nicht überschrieben (dort `git pull`).

## 3. Einrichten prüfen, bauen, starten

```powershell
cd "$env:USERPROFILE\KI-Nexus"
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\einrichten.ps1 -NoPopup; "Exit: $LASTEXITCODE"
dotnet build src\KiNexus.App\KiNexus.App.csproj -c Release --nologo -v quiet
Start-Process .\src\KiNexus.App\bin\Release\net10.0-windows\KI-Nexus.exe
```

Für den Benutzer später: Doppelklick auf `Start-KI-Nexus.bat` (macht Schritt 3 selbst).

## Grafikkarte

`scripts\setup-engines.ps1` wählt selbst: NVIDIA → CUDA, AMD/Intel → Vulkan, sonst CPU. Erzwingen: `-Backend cuda|vulkan|cpu -Force`.
Bild, Video und Training gehen nur mit NVIDIA. Was erkannt wurde, steht in der App unter Einstellungen → Dein Laptop (Knopf „Angaben kopieren“).

## 4. Erweitert (optional, nur auf Wunsch)

| Was | Befehl | Grösse | Braucht |
|---|---|---|---|
| Sprache (Whisper, Piper) | `.\scripts\setup-voice.ps1` | ca. 2 GB | uv |
| Training (LoRA) | `.\scripts\setup-training.ps1` | ca. 2.3 GB | uv, NVIDIA |
| Video (ComfyUI + LTX-2.3) | `.\scripts\setup-video.ps1 -Models` | ca. 25 GB | uv, NVIDIA, 32 GB RAM empfohlen |
| Bild (FLUX.2 klein) | `.\scripts\setup-video.ps1 -Images` | mehrere GB | uv, NVIDIA |
| Ollama (optional) | `winget install Ollama.Ollama` | – | – |

Alle mit `powershell -NoProfile -ExecutionPolicy Bypass -File <Skript>` starten und vorher `$env:KINEXUS_NOPOPUP = "1"` setzen. Fehlercodes KN-500 / KN-510 / KN-520.
Ein erstes Sprachmodell lädt der Benutzer in der App: Tab **Create-Hub** → Hugging Face.

## Häufige Codes

| Code | Bedeutung | Massnahme |
|---|---|---|
| 100 / 101 | .NET 10 SDK fehlt | Schritt 1 |
| 102 | Build fehlgeschlagen | `data\logs\build.log` lesen |
| 104 | unter 3 GB frei | anderes Laufwerk mit `-Path` (dann kommen auch die uv- und NuGet-Caches dorthin, Ordner `KI-Nexus-Cache` daneben) |
| 200–202 | GitHub/Download | Internet prüfen, wiederholen |
| 204 | App läuft noch | `KI-Nexus.exe` schliessen |
| 300–302 | llama.cpp | wiederholen; 302: `winget install Microsoft.VCRedist.2015+.x64` |
| 310 | keine NVIDIA-Karte (Hinweis) | nichts nötig, läuft langsamer |
| 400 | uv | `winget install astral-sh.uv` |
