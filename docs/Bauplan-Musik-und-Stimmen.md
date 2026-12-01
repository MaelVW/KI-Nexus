# Bauplan: Musik- und Stimmen-Tab

Stand: 1. Dezember 2026. Wunsch von Mael: nach den Tools ein **Musik-Tab** und ein **Stimmen-Tab**. Entscheide siehe unten, Stimmen S-0 bis S-3 gebaut (Abnahme offen), Musik als Nächstes.

Reihenfolge-Vorschlag: **M-0 → M-2** (Musik), dann **S-0 → S-2** (Stimmen), dann die Tools **musik** und **sprechen** im Chat. Nach jeder Etappe gelten die bekannten Regeln: Build ohne Warnungen, Unit-Tests, Abnahme in der App erst nach Maels OK für ein Testfenster, dann Doku und Commit.

## Musik

### Modell: ACE-Step 1.5

- Open Source unter MIT-Lizenz. Laut Projekt trainiert auf lizenzfreiem Material (Angabe des Projekts, nicht geprüft).
- Erzeugt aus Stil-Stichworten und Liedtext (auch Deutsch) ganze Songs mit Gesang, bis mehrere Minuten lang.
- Läuft laut Projekt mit weniger als 4 GB VRAM, passt also auf die RTX 5070 Laptop (8 GB).
- **ComfyUI kann es schon** (eingebaute Vorlage „ACE-Step 1.5“). KI-Nexus braucht darum keine neue Engine: Der Musik-Tab nutzt dasselbe ComfyUI wie das Studio (`ComfyVideoBackend` bekommt `GenerateMusicAsync`, eine neue Workflow-Vorlage).
- Download: das „AIO“-Paket mit allen Teilen in einer Datei, ca. 10 GB (genaue Grösse wird vor dem Download angezeigt). Es kommt nach `models/music/`.
- Es gibt auch „ACE-Step 1.5 XL“ mit 4B-Decoder. Das wird erst gemessen, wenn das normale Modell läuft.

### Etappen

| Etappe | Was |
|---|---|
| M-0 | Machbarkeit: Modell laden, ein Lied (30 s) über ComfyUI erzeugen, Zeit, VRAM und RAM messen (`docs/15-Musik.md`) |
| M-1 | Engine: `MusicRequest` (Stil, Liedtext, Länge, Seed, Instrumental ja/nein), Workflow-Vorlage, `GenerateMusicAsync`, Fortschritt wie beim Video |
| M-2 | Tab **Musik** (Strg + 7): Stil-Stichworte, Liedtext-Feld (mit „Liedtext schreiben lassen“ durch die Kopf-KI), Länge, Instrumental, Warteschlange, Bibliothek in `data/musik` mit Player (abspielen, Wellenform, löschen, im Explorer zeigen) |
| M-3 | Tool **musik** im Chat: Die KI schreibt Stil und Liedtext, das Lied kommt als Audio-Karte in den Chat (wie Bild und Video) |

## Stimmen

### Was der Tab können soll (Vorschlag)

1. **Sprechen lassen:** Text eingeben, Stimme wählen, als WAV/MP3 speichern und abspielen (Vorlesen, Hörbuch-Abschnitte, Sprachnachrichten).
2. **Eigene Stimme anlegen (Klonen):** 10 bis 30 Sekunden Aufnahme oder eine Audiodatei → neue Stimme. Nur mit eigener Stimme oder mit Erlaubnis der Person (Hinweis im Tab, Häkchen „Ich darf diese Stimme verwenden“).
3. **Stimmen verwalten:** Liste aller Stimmen (Piper-Stimmen, eigene, geklonte) mit Hörprobe; Stimme einer KI zuweisen (dafür ist `KiVoiceOptions.Voice` schon da).

### Modell-Kandidaten

| Modell | Lizenz | Deutsch | Klonen | Bemerkung |
|---|---|---|---|---|
| Piper (schon eingebaut) | MIT | ja | nein | schnell, CPU, feste Stimmen (z.B. Thorsten, Ramona) |
| **Chatterbox Multilingual v3** (Resemble AI) | MIT | ja (23+ Sprachen) | ja, ab ca. 5 s | Vorschlag: gute Qualität, Gefühlsstärke einstellbar, ca. 0.5B Parameter, GPU |
| Kokoro-82M | Apache 2.0 | ja | nein | sehr klein und schnell, aber nur feste Stimmen |
| Qwen3-TTS | Apache 2.0 | zu prüfen | ja | Alternative, falls Chatterbox auf Deutsch nicht überzeugt |
| XTTS v2 (Coqui) | Coqui-Lizenz, nicht kommerziell | ja | ja | Firma aufgelöst, Lizenz unklar → nicht empfohlen |

Vorschlag: **Chatterbox Multilingual** als zweite Engine neben Piper, im bestehenden Python-Worker (`python/voice`) oder in einer eigenen Umgebung (`python/stimmen`, mit `uv`). Download ca. 2 bis 3 GB (wird vorher angezeigt).

### Etappen

| Etappe | Was |
|---|---|
| S-0 | Machbarkeit: Chatterbox installieren, deutscher Satz mit Standardstimme und mit geklonter Stimme (Mael spricht 15 s selbst ein), Zeit und Qualität messen (`docs/16-Stimmen.md`) |
| S-1 | Engine: `ISpeechEngine` mit Piper und Chatterbox, Stimmen-Bibliothek `data/stimmen/<name>/` (Probe, Einstellungen, Lizenz-Häkchen) |
| S-2 | Tab **Stimmen**: Sprechen lassen, Stimme anlegen (Aufnahme oder Datei), Liste mit Hörprobe, „Dieser KI zuweisen“ |
| S-3 | Tool **sprechen** im Chat: Die KI liest einen Text mit einer gewählten Stimme vor, Audio-Karte im Chat |

## Entscheide von Mael (1. Dezember 2026)

Alle Vorschläge angenommen: ACE-Step 1.5 über ComfyUI, Chatterbox mit Klonen zusätzlich zu Piper, Downloads OK, eigene Stimmen auch im Fun-Modul, **zuerst Stimmen, dann Musik**.
Dazu: Der Stil **Gespräch** ist wieder im Chat-Tab neben Terminal und Simpel, geliefert vom privaten Fun-Modul (nur bei Mael), ohne Avatar. Der Avatar bleibt im Fun-Tab.

## Stand Stimmen

| Etappe | Stand |
|---|---|
| S-0 | erledigt: läuft auf der RTX 5070 mit PyTorch 2.11 cu130, 3.8 GB VRAM, etwa Echtzeit nach dem ersten Satz (Messung in `docs/16-Stimmen.md`) |
| S-1 | gebaut: `python/stimmen/worker.py`, `StimmenWorker`, `SpeechRouter`, `VoiceLibrary`, `scripts/setup-stimmen.ps1` (KN-530) |
| S-2 | gebaut: Stimmen-Tab (Strg + 7) mit Aufnahme, Datei, Zustimmung, Hörprobe, „Einer KI geben“, Grafikkarte an/aus |
| S-3 | gebaut: Tool Sprechen, eigene Stimmen im Gespräch-Stil und im Fun-Tab, Auswahl in den Feineinstellungen |

Mael (1. Dezember 2026): Stimmen und Musik in **einen Tab „Mixer“** (Symbol Kopfhörer um ein Mikrofon). Gespräch-Stil hat noch Fehler, kommt später.

## Stand Musik

| Etappe | Stand |
|---|---|
| M-0 | erledigt: ComfyUI 0.43 kann ACE-Step 1.5 schon; Turbo + Planer 1.7B (statt 4B, wegen 8 GB): 45 s Lied in 14 s, 30 s Instrumental in 10 s (`docs/17-Musik.md`) |
| M-1 | gebaut: `MusicRequest`, `MusicModelSet`, Vorlage `ace-step15-musik.json`, `GenerateMusicAsync`, `setup-video.ps1 -Music` mit Prüfsummen |
| M-2 | gebaut: Mixer → Musik mit „Lied schreiben lassen“ (Kopf-KI), Bibliothek `data/musik`, Übernehmen, Player |
| M-3 | gebaut: Tool Musik, Lied als Audio im Chat |

## Ursprünglich offene Entscheide (beantwortet)

1. **Musikmodell:** ACE-Step 1.5 über das vorhandene ComfyUI (Vorschlag) – oder ein anderes?
2. **Stimmen:** Chatterbox Multilingual als zweite Engine neben Piper (Vorschlag) – oder nur Piper-Stimmen verwalten, ohne Klonen?
3. **Downloads:** ca. 10 GB (Musik) und 2–3 GB (Stimmen). OK?
4. **Gespräch-Stil:** Der ist im privaten Fun-Modul. Sollen geklonte Stimmen auch dort nutzbar sein (die Schnittstelle wäre öffentlich, der Fun-Tab nutzt sie nur)?
5. **Reihenfolge:** zuerst Musik oder zuerst Stimmen?

## Quellen

- ACE-Step 1.5: https://github.com/ACE-Step/ACE-Step-1.5, ComfyUI-Anleitung https://docs.comfy.org/tutorials/audio/ace-step/ace-step-v1-5
- Chatterbox Multilingual: https://resemble.ai/introducing-chatterbox-multilingual-open-source-tts-for-23-languages
