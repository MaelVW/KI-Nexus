# Bauplan: Kompatibilität, Kontext und Tools

Stand: 1. Dezember 2026. Wunsch von Mael: KI-Nexus soll auf mehr Laptops laufen, fast alle Modelle laden können, klar sagen, warum etwas nicht passt, und danach Tools bekommen, die den Kontext nicht auffressen.

Reihenfolge: **K0 → K4** (Kompatibilität), dann **Push**, dann **C1 → C2** (Kontext) und **W1 → W3** (Tools und Skills). Nach jeder Etappe: Build ohne Warnungen, Tests, Abnahme in der App **erst nach Maels OK für ein Testfenster**, Doku, Commit.

## Was es heute gibt (Ausgangslage)

| Teil | Heute | Lücke |
|---|---|---|
| Kopfleiste | VRAM und RAM, VRAM nur über NVML (nur NVIDIA) | AMD/Intel zeigen „–“, kein Grafikkartenname |
| Engine | llama.cpp CUDA 13.4 (nur NVIDIA) | Auf AMD/Intel läuft alles auf dem Prozessor (langsam), ohne dass man es merkt |
| Ampel | `FitEstimator`: Datei + Kontext gegen VRAM + 60 % RAM | Kennt nur Grösse, nicht Architektur, Grafikkarte, fehlende Dateien |
| Hugging Face | Nur GGUF-Dateien, Bild- und Videomodelle erkannt | safetensors-Modelle gehen nicht, Projektor (mmproj) und Text-Encoder einzeln |
| Kontext | `ContextBudget`: älteste Nachrichten fallen weg | Keine Übersicht, kein Komprimieren |
| Tools | keine | – |

---

## K0 – Hardware erkennen

- **Grafikkarten über DXGI** (geht für NVIDIA, AMD und Intel): Name, Hersteller, eigener Grafikspeicher, geteilter Speicher, integriert oder eigene Karte. Bei mehreren Karten zählt die mit dem meisten eigenen VRAM.
- **VRAM-Belegung für alle Hersteller** über die Windows-Leistungsindikatoren („GPU Adapter Memory“). NVML bleibt für NVIDIA (genauer).
- **Treiber**: Version, bei NVIDIA die CUDA-Version (für die Prüfung „Treiber zu alt“).
- **Prozessor**: Name, Kerne, AVX2/AVX-512 (wichtig, wenn auf dem Prozessor gerechnet wird). **RAM**, **Akku/Netzteil** (gibt es schon).
- **Kopfleiste**: zusätzlich der Grafikkartenname, z.B. „RTX 5060 Laptop · 8 GB“, mit Hersteller-Farbe. Tooltip mit allem.
- **Einstellungen → System**: eine Seite „Dein Laptop“ mit allen Werten und was davon in KI-Nexus geht (Chat, Bild, Video, Training) – mit Grund, wenn nicht.
- Datei: `Core/Hardware/HardwareInfo.cs` (+ Tests mit festen Beispielwerten).

## K1 – Engine passend zum Laptop

- `einrichten.ps1` / `setup-engines.ps1` wählen den passenden llama.cpp-Build:
  - **NVIDIA** → CUDA 13.4 (wie heute). Treiber zu alt → CUDA 12.4 oder Hinweis.
  - **AMD und Intel** → **Vulkan**-Build (offiziell von llama.cpp, gleiche Version).
  - **Keine Grafikkarte** → CPU-Build.
- `engines\llama.cpp\version.json` merkt sich den Build. Die App zeigt ihn (Kopfleiste-Tooltip, System-Seite).
- Neue Fehlercodes: KN-303 (Build passt nicht zur Grafikkarte), KN-311 (Treiber zu alt für CUDA 13).
- **Video, Bild, Training** brauchen weiterhin NVIDIA (PyTorch mit CUDA). Auf AMD/Intel sind die Knöpfe nicht versteckt, sondern zeigen klar: „Braucht eine NVIDIA-Grafikkarte. Gefunden: AMD Radeon 780M.“

## K2 – Klar sagen, warum etwas nicht passt

Ein **Kompatibilitäts-Prüfer** (`Core/Models/CompatibilityCheck.cs`) ersetzt die reine Grössen-Ampel. Er gibt Grün/Gelb/Rot **und eine Liste von Gründen** zurück, je mit Lösung:

| Prüfung | Beispiel-Meldung |
|---|---|
| Speicher | „Braucht ca. 18.4 GB, nutzbar sind 6.8 GB VRAM + 18.8 GB RAM. Kleinere Variante: Q4_K_M (11.2 GB).“ |
| Architektur | „llama.cpp b11960 kennt die Architektur ‚xyz‘ nicht. Update von llama.cpp oder anderes Modell.“ |
| Modellart | „Das ist ein Videomodell (ltxv), kein Chat-Modell. Im Studio nutzbar.“ |
| Grafikkarte | „Bildmodelle brauchen NVIDIA. Gefunden: Intel Arc 140V.“ |
| Fehlende Teile | „Bilder verstehen geht nur mit dem Projektor (mmproj). Wird mitgeladen (0.9 GB).“ |
| Format | „Nur safetensors vorhanden. KI-Nexus kann es umwandeln (siehe K3).“ |
| Zugang | „Gesperrt (gated): auf huggingface.co zustimmen und Token speichern.“ |
| Kontext | „Mit 32k Kontext zu gross, mit 8k passt es.“ |

Die Gründe erscheinen überall gleich: Hugging-Face-Suche, Create-Hub, Import, und beim Laden einer KI (statt „llama-server ist abgestürzt“).
Die Liste der Architekturen kommt aus llama.cpp selbst (`llama-server` beim Einrichten einmal abfragen bzw. aus dem Build gelesen) und wird in `version.json` gespeichert.

## K3 – Mehr Modelle laden

- **Chat-Modelle ohne GGUF (safetensors)**: „Herunterladen und umwandeln“ → `convert_hf_to_gguf.py` + `llama-quantize` (beides gibt es schon vom Training). Wahl der Grösse (Q4_K_M / Q5_K_M / Q8_0) mit Ampel. Braucht die Python-Umgebung vom Training (wird angeboten, ca. 2.3 GB, wie bisher).
- **Suche**: Filter „Alle / Chat / Bilder verstehen / Bild / Video / Sonstige“. Nicht ladbare Modelle bleiben sichtbar, aber mit Grund (K2).
- **Ollama-Bibliothek**: Modelle, die nur in Ollama sind, über Ollama laden (geht schon) und dann hardlinken.
- Nicht geplant (sagen, warum): Audio-Modelle (TTS/STT ausser Whisper/Piper), Embedding-Modelle als Chat, AWQ/GPTQ/EXL2 (nur für Linux-Engines).

## K4 – Zusammengehörende Dateien automatisch

Ein Download ist ein **Paket**: Alles, was das Modell braucht, kommt zusammen, mit einer Gesamtgrösse vorher.

| Modell | lädt automatisch mit |
|---|---|
| Chat-Modell mit Bildern (Vision) | passender Projektor `mmproj` aus demselben Repo (sonst aus dem Original-Repo) |
| Geteiltes Modell (`-00001-of-00003`) | alle Teile |
| FLUX.2 klein / Z-Image | Text-Encoder (`qwen_3_4b` bzw. `qwen_3_8b`) und VAE, falls sie fehlen |
| LTX-2.3 | Gemma-Text-Encoder, Projektion, VAEs, falls sie fehlen |
| safetensors → GGUF | Tokenizer- und Config-Dateien |

Schon vorhandene Teile werden erkannt und nicht doppelt geladen. Fehlt beim Laden einer KI ein Teil, bietet der Hinweis „Fehlende Teile laden“ an.

**→ Danach: Push** (Installer-Commit a26940c + K0–K4) und Version freigeben, wenn Mael will.

---

## C1 – Kontext-Anzeige

Wie `/context` bei Claude Code: ein Knopf neben dem Token-Zähler öffnet eine Übersicht des aktuellen Chats.

```
Kontext: 5 210 / 8 192 Token (64 %)
████████████████░░░░░░░░
System-Prompt     610
Tools (geladen)   420   ← nur geladene Tools zählen
Skills            0
Zusammenfassung   0
Verlauf          4 180   (23 Nachrichten)
Frei             2 982
```

Echte Zahlen kommen von llama-server (`/tokenize`), nicht mehr nur geschätzt.

## C2 – Komprimieren

- **Knopf „Komprimieren“** und **automatisch ab z.B. 80 %** (Schalter pro KI).
- Ältere Nachrichten werden von der KI selbst (oder einer kleinen Helfer-KI) zu einer Zusammenfassung verdichtet. Die Zusammenfassung ersetzt sie im Kontext, die Originale bleiben in `chats.db` und im Chat sichtbar (ausgegraut, „zusammengefasst“).
- Die letzten Nachrichten bleiben immer wörtlich.
- Statt heute „älteste fallen weg“ zuerst komprimieren, erst dann wegfallen.

## W1 – Tool-System mit eigenem Kontext

Ziel: Tools kosten im Hauptchat fast keinen Kontext.

1. **Katalog statt Beschreibungen**: Im Hauptchat steht nur eine Zeile pro **geladenem** Tool (Name + ein Satz). Die volle Beschreibung, Parameter und Beispiele bleiben draussen.
2. **Laden**: vorher im Chat (Leiste „Tools“, ankreuzen) oder **während des Chats** („Lade das Tool Websuche“ bzw. die KI fragt danach).
3. **Eigener Kontext**: Ruft die KI ein Tool auf, läuft die Arbeit in einem **Unter-Chat** mit eigenem Kontext (volle Tool-Beschreibung, Zwischenergebnisse, mehrere Schritte). In den Hauptchat kommt nur das **Ergebnis** (kurz).
4. **Sichtbar**: Im Hauptchat eine aufklappbare Karte „🔧 Websuche – 3 Schritte, 1 240 Token im Unter-Chat“, aufgeklappt mit allen Schritten.
5. Technik: llama-server mit `--jinja` und OpenAI-`tools`. Modelle ohne Tool-Unterstützung (Chat-Vorlage ohne `tools`) bekommen eine klare Meldung (K2).
6. **Sicherheit**: Tools, die etwas verändern (Dateien schreiben, Programme starten), fragen vorher nach. Lesen ist frei.

## W2 – Skills

- Ein Skill ist eine Anleitung (Markdown) mit Name und einem Satz Beschreibung, z.B. „Bewerbung schreiben“, „Code erklären“.
- Ordner `data\skills\` (eigene) und `skills\` (mitgeliefert). Im Hauptchat steht nur die Liste; der Text wird erst geladen, wenn er gebraucht wird (gleicher Mechanismus wie W1).
- Editor im Tab System-Prompt (neuer Bereich „Skills“).

## W3 – Erste Tools

Welche Tools zuerst, entscheidet Mael nach W2.

## Stand (1. Dezember 2026)

| Etappe | Stand |
|---|---|
| K0 Hardware | gebaut: DXGI, NVML, Leistungsindikatoren, Kopfleiste, Einstellungen → Dein Laptop |
| K1 Engine | gebaut: CUDA/Vulkan/CPU in setup-engines.ps1, Architektur-Liste, Studio/Training mit NVIDIA-Meldung |
| K2 Gründe | gebaut: CompatibilityCheck in Hugging Face, Create-Hub, neue KI; LlamaLoadErrors beim Laden; konkreter Kontext in Feineinstellungen |
| K3 Mehr Modelle | gebaut: Suchfilter, safetensors → GGUF (Q4_K_M/Q5_K_M/Q8_0) |
| K4 Pakete | gebaut: Text-Encoder/VAE automatisch; Projektor aus anderem Repository noch nicht |
| Abnahme | erledigt durch Mael, Umwandeln-Fehler behoben; freigegeben als v1.15.0 |

## Entscheide von Mael (1. Dezember 2026)

1. AMD/Intel bekommen den **Vulkan-Build** von llama.cpp. Video, Bild und Training bleiben NVIDIA, mit klarer Meldung.
2. safetensors-Modelle werden **heruntergeladen und umgewandelt** (Training-Umgebung wird vorher angeboten).
3. Komprimieren macht **die aktuelle KI selbst**.
4. K0 bis K4 am Stück bauen. Build, Syntax-Prüfung und Unit-Tests laufend, die echte Abnahme in der App am Schluss zusammen.
