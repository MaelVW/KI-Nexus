# Anleitung für KI-Assistenten (Claude, Codex, Copilot …)

Du arbeitest an **KI-Nexus**, einer WPF-App (.NET 10, Windows) für lokale KI. Besitzer ist Mael.
Diese Datei sagt, wie hier gearbeitet wird. Was als Nächstes gebaut wird: **[docs/Bauplan-Module.md](docs/Bauplan-Module.md)** (Status-Zeichen dort beachten).

## Feste Regeln

1. **Nur bauen, was freigegeben ist:** Etappen mit 📝 in der dort genannten Reihenfolge. 💤, 🔒 und 🧩 erst, wenn Mael es ausdrücklich sagt.
2. **Nicht selbst in der App testen:** Die App nicht für Tests starten und Maels Laptop nie fernsteuern (keine Bildschirm- oder Maussteuerung). Bauen und Unit-Tests sind erlaubt. Für die Abnahme bekommt Mael eine kurze **Prüfliste**, er testet selbst und meldet zurück.
3. **Pushen und Releases nur auf Maels Wort.** Commits lokal sind gut, nach jeder Etappe einer.
4. Vor **Downloads über 1 GB** oder **neuer Software** fragen. Nie etwas unter `%USERPROFILE%\.ollama\` ändern.
5. **Persönliches nie committen:** `kis/*.json` (seine KIs), `data/`, `models/`, `engines/`, `privat/` (privates Modul mit eigenem Git). Steht alles in `.gitignore`, trotzdem bei `git add` hinschauen. Nur gezielte Pfade adden, nie `git add -A` im ganzen Ordner.
6. Sprache: Oberfläche, Kommentare, Doku und Commits auf **Deutsch mit Schweizer Schreibung** (nie „ß“), kurz und einfach. Bezeichner im Code: Englisch.
7. Mael spricht Schweizerdeutsch und tippt oft per Diktat. Bei Unklarem kurz nachfragen statt raten.

## Ablauf pro Etappe

1. Bauplan-Abschnitt lesen, Modelle und Lizenzen im Internet neu prüfen (Stand kann veraltet sein).
2. Bauen. Wo möglich wie die bestehenden Teile (siehe unten).
3. `dotnet build KI-Nexus.sln`: **0 Fehler, 0 Warnungen**.
4. `dotnet test --solution KI-Nexus.sln`: alles grün. Teure echte Läufe nur hinter einer Umgebungsvariable (z.B. `KINEXUS_WISSEN_TEST=1`), ausführen mit der Test-EXE: `tests\<Projekt>\bin\Debug\net10.0-windows\<Projekt>.exe -method "*Name*"`.
5. Doku: eigene Datei in `docs/` (z.B. `19-Wissen.md`), Status in `docs/00-Uebersicht.md` und im Bauplan, Abschnitt `## [Unveröffentlicht]` im `CHANGELOG.md` (Neu, Getestet: ehrlich, was nicht geprüft ist).
6. Commit mit gezielten Pfaden. Danach Prüfliste für Mael.
7. Release (nur auf sein Wort): Version in `Directory.Build.props`, Changelog-Abschnitt mit Version und Datum, commit, push, dann `powershell -ExecutionPolicy Bypass -File .\scripts\release.ps1` (fragt am Ende nach `ja`).

## Aufbau

| Projekt | Inhalt |
|---|---|
| `src/KiNexus.App` | WPF, MVVM (CommunityToolkit.Mvvm). `Services/ServiceRegistration.cs` meldet alles an. Ansichten in `Views/`, Theme in `Themes/` |
| `src/KiNexus.Core` | Logik ohne Oberfläche: Chats, KIs, Einstellungen (`Settings/AppSettings.cs`), Tools, Wissen, Video-Aufträge |
| `src/KiNexus.Engines` | llama.cpp, Ollama, ComfyUI, Hugging Face, Python-Worker |
| `python/` | Worker in eigenen uv-Umgebungen (Sprache, Stimmen, Training, Video) |
| `scripts/` | Einrichten (`setup-*.ps1`, Fehlercodes in `lib/fehlercodes.ps1` und `docs/13-Fehlercodes.md`), Installieren, Release |
| `tests/` | xUnit v3. Hilfen: `TempDirectory`, `FakeBackend`, `ScriptedHost` (in `ToolTests.cs`) |

Mehr: `docs/00-Uebersicht.md` und `docs/01-Architektur.md`.

## So baust du ein neues Tool im Chat

- Klasse in `src/KiNexus.Core/Tools/`, implementiert `ITool` (`Name` klein ohne Umlaute, `DisplayName`, ein Satz `ShortDescription`, `Unavailable()` mit Grund oder null).
- Die Arbeit läuft in einem **Unter-Chat** (`SubAgent.RunAsync`) mit eigenen Werkzeugen (`SubTool`, Schemas über `ToolSchema`). In den Hauptchat kommt nur das Ergebnis. Vorbilder: `FileTool.cs` (einfach), `KnowledgeTool.cs`, `WebSearchTool.cs`, `ImageTool.cs` (Studio im Hintergrund).
- Alles, was schreibt, löscht oder ausführt, fragt vorher mit `IToolHost.ConfirmAsync`.
- Anmelden in `ServiceRegistration.AddTools`, Gruppe im +-Menü in `ViewModels/ChatToolsViewModels.cs` (`ToolCategoryViewModel.Groups`).
- Einstellungen: Feld in `AppSettings`, laden und speichern in `ViewModels/SettingsViewModel.cs`, Oberfläche in `Views/SettingsWindow.xaml`.
- Langsame Hilfsprozesse (llama-server, Python) über `ProcessSupervisor` starten (Job Object: sie enden mit der App) und nach ein paar Minuten ohne Arbeit beenden, damit der Chat seinen Grafikspeicher behält (Vorbild: `Engines/Knowledge/LlamaEmbeddingService.cs`).

## Stolperfallen

- PowerShell 5.1 liest `.ps1` ohne BOM als ANSI: Skripte mit Umlauten als UTF-8 **mit** BOM speichern. Ausnahme `scripts/install.ps1` (läuft per `irm | iex`): nur ASCII, ohne BOM.
- Python-Hilfsskripte mit `\n`, `\a`, `\b` in normalen Strings erzeugen Steuerzeichen in Dateien. Vor dem Commit prüfen: `grep -c $'[\x01-\x08\x0b\x0c]' <dateien>`.
- Neue Spalten in `data/chats.db` immer als **neue Migration** in `ChatRepository` (nie eine alte ändern: Maels Datenbank ist schon migriert).
- WPF: In Popups und Listen erben Texte nicht immer die Theme-Farbe. Foreground ausdrücklich setzen.
- Auf dem Laptop im Akkubetrieb ist die Grafikkarte stark gedrosselt. Messungen nur am Netzteil.
