# Bauplan: Neue Module

Stand: 2. Dezember 2026. Mael hat Reihenfolge und Auswahl festgelegt.
**Dieser Bauplan ist so geschrieben, dass auch eine andere KI ihn fortsetzen kann.** Zuerst `AGENTS.md` im Projektordner lesen (Regeln, Aufbau, wie man ein Tool baut).

## Status-Zeichen

| Zeichen | Bedeutung |
|---|---|
| ✅ | fertig, von Mael in der App abgenommen, veröffentlicht |
| 🔧 | gebaut und committet, **Abnahme durch Mael offen** |
| 📝 | geplant und **freigegeben**, als Nächstes in dieser Reihenfolge bauen |
| 💤 | Idee, **nicht freigegeben**. Erst bauen, wenn Mael es sagt |
| 🔒 | Kategorie 2 (grosse Systeme, Server, Freunde). **Erst auf Maels ausdrückliches Wort**, er will es zuerst selbst testen können |
| 🧩 | Extension (separat installierbar). **Später**, erst auf Maels Wort |

## Regeln (gelten für jede Etappe)

- Eine Etappe nach der anderen. Pro Etappe: Build ohne Warnungen (`dotnet build KI-Nexus.sln`), Unit-Tests grün (`dotnet test --solution KI-Nexus.sln`), Doku in `docs/`, Abschnitt `[Unveröffentlicht]` im `CHANGELOG.md`, Commit (lokal).
- Abnahme in der App macht Mael selbst, in einem Testfenster, das er wählt. Er bekommt eine Prüfliste, auch für Kontrast und Klicks. **Nie seinen Laptop fernsteuern, die App nicht selbst für Tests starten**, ausser Mael sagt es.
- **Veröffentlicht wird nur, was Mael testen konnte.** Push und Release (`scripts\release.ps1`) nur auf sein Wort.
- Downloads über 1 GB und neue Software vorher fragen. Modellnamen und Lizenzen **vor dem Bau neu prüfen**: Die Namen hier sind Stand Dezember 2026 und können veraltet sein.
- Oberfläche: Schriftfarben immer aus dem Theme setzen (`{DynamicResource Brush.…}`), auch in Popups und Listen. Nichts verschachteln, was Klicks schluckt. Maels Stil aus seinen eigenen Korrekturen übernehmen (Lehre aus 1.16.1: schwarze Schrift auf dunklem Grund, Klicks im Tool-Menü).
- Texte in der App, Kommentare und Doku: Deutsch mit Schweizer Schreibung (nie „ß“), einfach und kurz. Bezeichner im Code: Englisch.
- Alles lokal. Was Daten aus dem Laptop schickt, ist aus, bis man es einschaltet, und sagt deutlich, was rausgeht.

---

## Kategorie 1: läuft auf Maels Laptop (RTX 5070 Laptop, 8 GB VRAM)

| Etappe | Modul | Kurz | Status |
|---|---|---|---|
| **N1** | Wissen (RAG) | Eigene Dokumente durchsuchen, Antwort mit Quellen | 🔧 gebaut (97b2dc5), Abnahme offen, Doku [19-Wissen.md](19-Wissen.md) |
| **N2** | Code ausführen | Python rechnet, wertet Tabellen aus, zeichnet Diagramme | 🔧 gebaut, Abnahme offen, Doku [20-Code.md](20-Code.md) |
| **N3** | Bildbearbeitung | Hintergrund weg, hochskalieren, Stellen ersetzen | 🔧 gebaut (Grundlage Mael, fertig Claude), Abnahme offen, Doku [21-Bildbearbeitung.md](21-Bildbearbeitung.md) |
| **N4** | Protokoll | Aufnahme mitschreiben, Sprecher trennen, zusammenfassen | 🔧 gebaut, Abnahme offen, Doku [22-Protokoll.md](22-Protokoll.md) |
| **N5** | Texterkennung | Fotos, Scans, Handschrift zu Text, auch für Wissen | 🔧 gebaut (Stufe 1, Windows-OCR), Abnahme offen, Doku [23-Texterkennung.md](23-Texterkennung.md) |
| **N6** | Trainingsset mit KI | Im Training-Tab lässt eine KI Beispiele erzeugen, mit Vorschau | 🔧 gebaut, Abnahme offen, Doku [06-Training.md](06-Training.md) |

Wer baut: N3 macht zuerst eine andere KI (oder später Claude). Die Reihenfolge N3 → N4 → N5 → N6 gilt weiter. Will Mael N6 früher, geht das: N6 hängt von nichts anderem ab.

### N1 – Wissen (RAG) 🔧

Gebaut, siehe [19-Wissen.md](19-Wissen.md). Kurz: `Core/Knowledge/` (Text lesen, Stücke, `KnowledgeStore` in `data\wissen.db` mit Vektoren und FTS5, `KnowledgeBase` mit Reciprocal Rank Fusion und Reranker), `Engines/Knowledge/LlamaEmbeddingService.cs` (zwei llama-server, Ports 8094/8095, beenden sich nach 3 min), Tool `Core/Tools/KnowledgeTool.cs` („wissen“, Gruppe Gedächtnis), Einstellungen → Tools → Wissen, `scripts\setup-wissen.ps1` (KN-540).
Offen nach der Abnahme: Wissensordner pro KI (Feineinstellungen), Hinweis im Chat, wenn ein Ordner fehlt. N5 hängt sich hier ein (gescannte PDFs).

### N2 – Code ausführen 🔧

Gebaut, siehe [20-Code.md](20-Code.md). Umgesetzt wie unten beschrieben, mit diesen Abweichungen: Sperren direkt in `runner.py` statt `sitecustomize.py`; Speichergrenze für den ganzen Lauf (Job Object, 2 GB); das Tool liest auch aus den Wissensordnern. Offen nach der Abnahme: Excel-Ausgabe als Anhang im Chat (heute nur im Code-Ordner).

Ursprünglicher Plan:

**Ziel:** Die KI schreibt Python, führt es aus und gibt Ergebnis, Tabellen und Diagramme in den Chat. Für Rechnungen, CSV/Excel auswerten, Diagramme, Umrechnungen, kleine Simulationen.

**Bauen:**
- `python/code/pyproject.toml` (uv, Python 3.12, feste Versionen, `exclude-newer` wie bei `python/voice`): numpy, pandas, matplotlib, openpyxl, scipy, sympy. Etwa 300 MB. `scripts\setup-code.ps1` (Fehlercode **KN-550** in `scripts\lib\fehlercodes.ps1` und `docs\13-Fehlercodes.md`).
- `python/code/runner.py`: liest JSON von stdin (`code`, `ordner`, `zeitlimit`), führt den Code mit `exec` in eigenem Namensraum aus, matplotlib mit Backend `Agg`. Am Ende jede offene Abbildung als PNG in den Ausgabeordner, stdout/stderr gekürzt (20 000 Zeichen), Fehler mit Traceback. Antwort als eine JSON-Zeile.
- **Schutz** (Windows hat keine echte Sandbox, darum mehrere Schichten, in der Doku ehrlich beschreiben):
  - Jeder Lauf ist ein neuer Prozess über `ProcessSupervisor` (Job Object). Dazu ein Speicherlimit (z.B. 2 GB) und Zeitlimit (Standard 60 s), danach wird der Prozess hart beendet. `JobObject` dafür um Limits erweitern (`JOBOBJECT_EXTENDED_LIMIT_INFORMATION`).
  - Arbeitsordner pro Chat: `data\code\<chatId>\`. Eingabedateien kopiert das Tool aus dem Arbeitsordner oder den freigegebenen Ordnern dorthin. Schreiben ausserhalb ist nicht gewollt, wird aber nur weich verhindert (siehe nächster Punkt).
  - `sitecustomize.py` in der Umgebung: sperrt Netz (`socket.socket` wirft), `subprocess`, `os.system`, `ctypes`. Das ist ein weicher Schutz gegen Versehen, keine Sicherheitsgrenze.
  - **Vor jedem Lauf fragt das Tool** mit `IToolHost.ConfirmAsync` und zeigt den Code. In den Einstellungen gibt es den Schalter „Code ohne Nachfrage ausführen“ (Standard aus).
- `Core/Tools/CodeTool.cs` („code“, Anzeige „Code ausführen“, Gruppe **Recherche**): Unter-Chat mit `ausfuehren(code)`, `dateien()` und `datei_holen(pfad)`. Bilder gehen über `AttachmentStore` in den Chat (wie beim Bild-Tool), Text kurz in den Hauptchat.
- `Engines/Tools/PythonCodeRunner.cs`: startet den Runner und liest die JSON-Antwort. Ein Interface in Core (`ICodeRunner`), damit Tests ohne Python laufen.
- Einstellungen → Tools: Zeitlimit, Schalter „ohne Nachfrage“, „Arbeitsordner öffnen“.

**Tests:** Runner-Protokoll mit Fake (Ergebnis, Fehler, Zeitüberschreitung, Bilder), Tool im Unter-Chat mit `ScriptedHost`, Ablehnen beim Nachfragen, Ein echter Lauf nur mit `KINEXUS_CODE_TEST=1`.
**Prüfliste für Mael:** Tool einschalten, „Rechne den Zinseszins für 10 000 Fr. bei 3 % über 20 Jahre und zeichne die Kurve“: Nachfrage mit Code, Diagramm im Chat. Eine CSV im Arbeitsordner auswerten lassen. Endlosschleife: Abbruch nach dem Zeitlimit.

### N3 – Bildbearbeitung 🔧

Gebaut, siehe [21-Bildbearbeitung.md](21-Bildbearbeitung.md). Abweichungen vom Plan unten: Hintergrund und Hochskalieren mit den **in ComfyUI 0.43 eingebauten Knoten** (kein eigener Knoten, kein Python-Skript). Stellen ersetzen rechnet in passender Grösse und setzt nur die Maske ins Original zurück. Im Chat noch **ohne** Ersetzen per Beschreibung (Segmentierung): offen, falls gewünscht.

Ursprünglicher Plan:

**Ziel:** Hintergrund entfernen, hochskalieren (2× oder 4×), Stellen ersetzen (Inpainting mit Maske und Text). Im Studio und als Tool im Chat. Braucht NVIDIA (wie Bild und Video).

**Bauen:**
- **Hochskalieren:** ComfyUI kann das ohne Zusatz (`UpscaleModelLoader` + `ImageUpscaleWithModel`). Modell: Real-ESRGAN x4plus oder 4x-UltraSharp (`.pth`/`.safetensors`, ca. 70 MB) nach `models\image\upscale_models`. Lizenz prüfen. Neue Vorlage `src/KiNexus.Engines/Video/Workflows/bild-hochskalieren.json`.
- **Hintergrund entfernen:** BiRefNet (MIT) über ein kleines Python-Skript in der vorhandenen ComfyUI-Umgebung (`python/video/hintergrund.py`, transformers `AutoModelForImageSegmentation`). Alternativ ein Custom Node mit fester Version. Entscheid beim Bau: was ohne zusätzliche Abhängigkeiten geht. Ausgabe PNG mit Transparenz.
- **Inpainting:** mit dem vorhandenen Bildmodell (FLUX.2 klein oder Z-Image) über `SetLatentNoiseMask` bzw. `InpaintModelConditioning`, Maske als PNG. Vorlage `bild-inpaint.json`. Vorher in einem Test (wie B0 in `docs/11-Bild.md`) messen, welches Modell saubere Ränder gibt.
- `ComfyWorkflowBuilder` um die drei Abläufe erweitern. Die Aufträge laufen über die Warteschlange des Studios (`StudioJob`) und für den Chat über `StudioRunner` (Modell entladen, Engine sperren, ComfyUI, wieder frei).
- **Studio → Bild:** neuer Modus „Bearbeiten“: Bild wählen (Galerie oder Datei), Aktion wählen. Für Inpainting eine Malfläche für die Maske (WPF `InkCanvas` über dem Bild, Pinselgrösse, Radierer, „Maske löschen“), Textfeld „Was soll dort hin?“. Ergebnis in die Galerie (`data\images`), Original bleibt.
- `Core/Tools/ImageEditTool.cs` („bildbearbeitung“, Gruppe **Sinne und Medien**): arbeitet am letzten Bild im Chat oder an einem angehängten. Hintergrund und Hochskalieren direkt. Inpainting im Chat nur mit Beschreibung („ersetze den Himmel“): erst eine Maske über ein Segmentierungsmodell (z.B. CLIPSeg oder GroundingDINO+SAM), sonst Hinweis aufs Studio. Diesen Teil zuletzt und nur, wenn er zuverlässig ist.

**Tests:** Workflow-JSON pro Ablauf (Knoten, Verbindungen, Masken-Pfad), Tool-Auswahl des Bildes, Fehler ohne NVIDIA. Echter Lauf mit `KINEXUS_VIDEO_TEST=1`.
**Prüfliste:** Foto → Hintergrund weg (Rand sauber?), 512er-Bild 4× hochskalieren, im Studio Maske malen und „blauer Himmel“ einsetzen, im Chat „mach das Bild grösser“.

### N4 – Protokoll 🔧 (gebaut: Transkript, Sprecher, Zusammenfassung, Ablage, Chat-Tool, Mixer-Teil; Abnahme durch Mael offen)

Stand Teil 1 (Claude, siehe [22-Protokoll.md](22-Protokoll.md)):
- eigenes Skript `python/voice/protokoll.py` statt eines Befehls im Sprach-Worker, ein Prozess pro Aufnahme
- sherpa-onnx als Extra `protokoll` in `python/pyproject.toml`, eingerichtet mit `scripts/setup-protokoll.ps1`
- Teil 2 (Mixer → Protokoll): `ProtocolViewModel` und `ProtocolView`. Statt „In den Chat“ gibt es „Kopieren“; das Tool Protokoll liest gespeicherte Protokolle im Chat.

**Ziel:** Eine Aufnahme (live oder Datei: wav, mp3, m4a, mp4) wird zu Transkript mit Sprechern, Zusammenfassung, Entscheidungen und Aufgaben.

**Bauen:**
- **Transkript:** das vorhandene faster-whisper im Sprach-Worker (`python/voice/worker.py`, neuer Befehl `transcribe_file` mit Wort-Zeitstempeln). Lange Dateien in Stücken mit Fortschritt. Auf der Grafikkarte, falls frei, sonst Prozessor.
- **Sprecher trennen:** sherpa-onnx Diarization (Apache 2.0, ohne Hugging-Face-Konto, Modelle ca. 40 MB) bevorzugt. pyannote nur, wenn sherpa nicht reicht (braucht Konto und Zustimmung auf Hugging Face). Ergebnis: Abschnitte „Sprecher 1/2/…“ mit Zeit, danach im Protokoll umbenennbar.
- **Zusammenfassung:** die Kopf-KI (wie beim Komprimieren, `Compaction`), mit fester Vorlage: Überblick, Entscheidungen, Aufgaben (wer, was, bis wann), offene Fragen. Lange Transkripte in Teilen zusammenfassen und dann zusammenführen.
- Ablage: `data\protokolle\<datum>-<titel>\` mit `aufnahme.*`, `transkript.md` (mit Zeitmarken), `protokoll.md`, `protokoll.json`.
- **Oberfläche:** Mixer bekommt einen dritten Teil **Protokoll** (Stimmen | Musik | Protokoll): Aufnehmen (Mikrofon über NAudio, Pegel, Pause) oder Datei wählen, Fortschritt, Sprecher umbenennen, Protokoll anzeigen, kopieren, als Markdown speichern, „In den Chat“.
- Hinweis vor jeder Aufnahme: Alle Anwesenden müssen einverstanden sein.
- `Core/Tools/ProtocolTool.cs` („protokoll“, Gruppe **Gedächtnis**): Protokoll aus einer Datei im Arbeitsordner oder einem freigegebenen Ordner, oder Fragen zu einem gespeicherten Protokoll beantworten.
- Später: Protokolle automatisch in Wissen (N1) aufnehmen (Ordner `data\protokolle` als Wissensordner anbieten).

**Tests:** Zusammenführen von Wörtern und Sprecherabschnitten, Teile-Zusammenfassung mit Fake-Backend, Ablage. Echter Lauf mit kurzer Testdatei (`KINEXUS_PROTOKOLL_TEST=1`).
**Prüfliste:** 2 Minuten mit zwei Personen aufnehmen (Sprecher richtig?), eine mp3 laden, Aufgabenliste prüfen, Sprecher umbenennen.

### N5 – Texterkennung (OCR) 🔧 (Stufe 1 gebaut: Windows-Texterkennung, Tool, Scans im Wissen; Stufe 2 offen)

Stand (Claude, siehe [23-Texterkennung.md](23-Texterkennung.md)):
- PDF-Seiten rendert `Windows.Data.Pdf`. Dafür ist das Zielframework `net10.0-windows10.0.19041.0`.
- Scans im Wissen werden immer gelesen, wenn die Texterkennung geht (kein Schalter).
- „Text erkennen“ im Studio oder Kontextmenü fehlt noch.
- Stufe 2 (OCR-Modell über llama.cpp) ist noch offen.

**Ziel:** Text aus Fotos, Scans, Belegen und Handschrift. Gescannte PDFs werden für Wissen lesbar.

**Bauen (zwei Stufen):**
1. **Schnell und ohne Download:** die eingebaute Windows-Texterkennung (`Windows.Media.Ocr`, Deutsch braucht das Sprachpaket). Gut für saubere Drucke.
2. **Genau (Handschrift, Tabellen):** ein kleines OCR-Bild-Sprach-Modell über llama.cpp. Der eingebaute llama.cpp-Build (b11960) kennt die Architekturen `paddleocr` und `deepseek2-ocr`. Kandidaten: PaddleOCR-VL (GGUF + mmproj), DeepSeek-OCR. Vor dem Bau prüfen: welche GGUF es gibt, Grösse, Lizenz, Qualität auf Deutsch. Läuft wie N1 als eigener llama-server, der sich nach ein paar Minuten beendet.
- **PDF-Seiten als Bild:** mit `Windows.Data.Pdf` (in Windows eingebaut, braucht ein Projekt mit Windows-TFM) oder PDFium über ein NuGet-Paket. Entscheid beim Bau.
- `Core/Ocr/IOcrService.cs` mit `RecognizeAsync(bild, genau)`. Das Ergebnis ist Text mit Zeilen, bei Tabellen Markdown.
- **Einbau in Wissen:** `KnowledgeBase.IndexFileAsync` wirft heute bei PDFs ohne Text („wohl ein Scan“). Neu: Seiten rendern, OCR, als Text mit Seitenzahl einlesen. Fortschritt anzeigen, weil das pro Seite Sekunden dauert. Schalter „Scans mit Texterkennung einlesen“.
- Tool `Core/Tools/OcrTool.cs` („texterkennung“, Gruppe **Sinne und Medien**): Text aus angehängten Bildern oder Dateien. Bei Belegen auf Wunsch Felder (Datum, Betrag, Firma) als Tabelle.
- Studio oder Kontextmenü an Bildern im Chat: „Text erkennen“.

**Tests:** OCR-Schnittstelle mit Fake, gescanntes PDF im Wissen (Fake-OCR), Belegfelder. Echter Lauf mit einem Testbild (`KINEXUS_OCR_TEST=1`).
**Prüfliste:** Foto eines Belegs, eine Handschrift-Notiz, ein gescanntes PDF in einem Wissensordner, danach Frage im Chat.

### N6 – Trainingsset mit einer KI erzeugen 🔧 (gebaut, Abnahme durch Mael offen)

Stand (Claude): Quellen Beschreibung, Unterlagen (Text oder Datei, auch aus einem Wissensordner) und Bestehende verbessern. Einstellungen (letzte KI, Anzahl, Stil) in TrainingSettings. Offen: Warnung bei gleicher KI (trainiert wird ein Grundmodell, nicht eine KI, darum nur Hinweis im Tooltip).


**Ziel:** Im Training-Tab schreibt eine KI die Trainingsbeispiele (Frage-Antwort-Paare), statt dass man alle von Hand tippt. Grundlage ist der nie gebaute Plan T2 in [Bauplan-Bild-und-Szenen.md](Bauplan-Bild-und-Szenen.md), Kapitel 2.2. Diese Etappe ersetzt ihn.

**Ausgangslage (heute):** `src/KiNexus.App/ViewModels/TrainingViewModel.cs` und `Views/TrainingView.xaml` haben eine Liste von Beispielen, gespeichert in `data/training/datensatz.jsonl`. Import von JSONL über `Core/Training/TrainingDataset.cs` (`ParseLine` liest viele Formate tolerant). Training über `python/training/train.py`, Versionen über `TrainingHistory` ([06-Training.md](06-Training.md)).

**Bauen:**
- **Knopf „Mit KI erzeugen …“** im Training-Tab neben „JSONL importieren“. Öffnet einen Bereich (kein verschachteltes Popup, siehe Regeln) mit:
  - **Schreibende KI:** Auswahl aus den KIs (Standard: die grösste geladene oder die Kopf-KI). Hinweis, dass grössere KIs bessere Beispiele schreiben.
  - **Quelle**, eine von vier:
    1. *Beschreibung:* z.B. „Sie heisst Nexi, antwortet freundlich auf Schweizerdeutsch und endet mit ‚Gruss, Nexi.‘“
    2. *Text einfügen:* Unterlagen, aus denen Fragen und Antworten werden (z.B. Schulstoff).
    3. *Aus Wissen (N1):* einen Wissensordner oder einzelne Dateien wählen. Die Stücke aus `data/wissen.db` werden der Reihe nach als Text-Quelle benutzt, die Quelle (Datei, Seite) wird beim Beispiel gemerkt.
    4. *Bestehende verbessern:* die gewählten Beispiele besser schreiben oder dieselbe Frage auf mehrere Arten stellen (mehr Abwechslung).
  - **Anzahl** (10–200), **Sprache/Stil** (frei, z.B. „Schweizerdeutsch, kurz“), optional ein **Systemprompt**, der mit ins Beispiel kommt (`messages` mit system/user/assistant).
- **Erzeugen:** `Core/Training/TrainingDataGenerator.cs`:
  - In Teilen zu je 10 Beispielen. Pro Teil eine Anfrage an die gewählte KI mit **JSON-Schema** (`ChatRequest.ResponseSchema`, llama.cpp `json_schema`): `{"beispiele":[{"frage":…,"antwort":…}]}`. Ohne Schema (Ollama alt) tolerant lesen mit `TrainingDataset.ParseLine`.
  - Die bisher erzeugten Fragen gehen gekürzt in die nächste Anfrage („diese gibt es schon, mach andere“), damit es nicht doppelt wird. Doppelte und fast gleiche (gleiche Frage nach Normalisieren) fallen weg.
  - Fortschritt („Teil 3 von 5“), Abbrechen jederzeit, Fehler eines Teils überspringen und melden.
  - Vorbild für das Laden und Entladen der KI: `Core/Video/VideoPromptWriter.cs`. Vor dem Training wird das Chat-Modell wie heute entladen.
- **Vorschau ist Pflicht:** Die erzeugten Beispiele kommen in eine eigene Liste, nicht direkt in den Datensatz. Pro Beispiel: behalten (Häkchen, Standard an), ändern (Textfelder), verwerfen. Knöpfe „Alle behalten“, „Ausgewählte übernehmen“. Erst dann in `datensatz.jsonl`.
- **Qualität sichtbar machen:** Pro Teil kurz anzeigen, wie viele doppelt oder leer waren. Warnung, wenn die schreibende KI dieselbe ist wie die, die trainiert wird (sie lernt dann nur, was sie schon kann).
- Speichern der Einstellungen des Generators (letzte KI, Anzahl, Stil) in `AppSettings` (neue Klasse `TrainingSettings`).

**Ehrliche Grenze (in die Doku):** Die Beispiele sind nur so gut wie die schreibende KI. Ein falsches Beispiel lernt die neue KI mit. Darum die Vorschau. Neues Wissen lernt ein LoRA mit wenigen Beispielen kaum (siehe [06-Training.md](06-Training.md)), für Wissen ist N1 besser.

**Tests:** Generator mit `FakeBackend` (Antworten in Teilen, kaputtes JSON, Doppelte, Abbrechen), Quelle „Aus Wissen“ mit Fake-Wissen, Übernahme nur der behaltenen Beispiele.
**Prüfliste für Mael:** Training-Tab → „Mit KI erzeugen“ → Beschreibung „Sie heisst Nexi …“, 20 Beispiele mit seiner grössten KI. Vorschau: 5 verwerfen, 1 ändern, übernehmen. Damit eine neue KI trainieren und im Chat fragen „Wie heisst du?“. Dazu einmal „Aus Wissen“ mit einem PDF. Kontrast und Klicks in der Vorschau-Liste prüfen.

---

## Arena: Roboterkampf mit KI-gebauten Bots 📝 (Wunsch von Mael, 11.12.2026)

Neuer Tab **Arena**. Wie Robot Wars, in einfachem 3D: Jede KI baut in einer Vorbereitungsphase aus einem Teile-Katalog (JSON) einen Kampfroboter. Dann kämpfen die Bots live in einem Kolosseum, gegen Freunde mit eigenem KI-Nexus. Modi 1 gegen 1, 2 gegen 2 und jeder gegen jeden (4).

### Entscheide (Mael, 11.12.2026)

| Frage | Entscheid |
|---|---|
| Wer spielt | Zuerst ein paar Freunde, später mehr |
| Live oder zeitversetzt | **Live.** Ablauf: Lobby → Vorbereitung (jede KI baut ihren Bot) → Kampf im Kolosseum |
| Look | Robot Wars, „ein wenig 3D“, nicht High-End. **Kein Unity**: WebView2 + three.js + Rapier (Physik) im Tab |
| 3D-Modelle | Claude baut Arena und Teile in **Blender über die Kommandozeile** (`blender -b -P …`, Skripte im Repo), Export als glTF/GLB. **CC0-Assets** (Poly Haven, ambientCG, Kenney) dürfen geladen werden |
| Modus „Gleiches Modell“ | **Fixes Arena-Modell** für alle (klein, läuft fast überall, z.B. Qwen3 4B; vor dem Bau prüfen, Download fragen falls über 1 GB) |
| Modus „Ranked / Best of Best“ | Eigenes Modell **ohne Grössengrenze**, Ränge, der Beste gewinnt |
| Steuerung im Kampf | Pro Match einstellbar: **KI-Taktik** (die KI sieht alle ~3 s die Lage und wechselt die Taktik, der Bot führt mit seinen Regeln aus) **oder Mensch steuert** den KI-gebauten Bot |
| Fairness Rangliste | **Vertrauen + Kampf prüfen:** Welches Modell gebaut hat, wird nicht kontrolliert. Jeder Client rechnet den Kampf mit, ein Ergebnis zählt nur, wenn alle dieselbe Prüfsumme melden |
| Verbindung | Zuerst Heimnetz (LAN), dann Internet über **Cloudflare Worker** (Raum-Code). Ersatz: derselbe Server als **Docker-Container auf Maels Unraid-Server**, in den Einstellungen umschaltbar |
| Rangliste | Beste in der Arena (Saison), Beste aller Zeiten, Ränge im Ranked-Modus |

### Grundidee (damit es fair und einfach übers Netz geht)

- **Die KI baut, die Physik kämpft.** Der Kampf ist eine deterministische Simulation: feste Schrittweite (60 Hz), eigener Zufall mit Seed, Rapier in der deterministischen Ausgabe. Alle Clients rechnen dasselbe.
- **Übers Netz gehen nur kleine Daten:** Bot-JSON (vor dem Kampf), Eingaben und Taktikwechsel pro Tick (Lockstep, ~30 Hz mit kurzer Eingabeverzögerung), dazu jede Sekunde eine Prüfsumme. Weicht sie ab: Kampf ungültig.
- **Fremde Bots sind nur Daten, nie Code.** Bot-JSON wird streng geprüft (Schema, Grössen, Budget). Verhalten sind Regeln (Bedingung → Aktion) aus einer festen Liste, keine Skripte.
- Was rausgeht, sagt die App deutlich: Spielername, Bot-JSON, Eingaben. Keine Chats, keine Dateien.

### Etappen (in dieser Reihenfolge)

| Etappe | Inhalt | Status |
|---|---|---|
| **A0** | Tab Arena (WebView2, three.js, Rapier), Kolosseum aus Blender, zwei feste Bots kämpfen lokal, deterministisch (gleicher Seed = gleicher Kampf), Replay. Dazu Arena „Kolosseum Rom“ (CC0-Modell) | 🔧 gebaut, Abnahme offen, Doku [28-Arena.md](28-Arena.md) |
| **A1** | Teile-Katalog als JSON (Chassis, Räder/Antrieb, Waffen: Hammer, Säge, Flipper, Spinner, Rammkeil; Panzerung, Batterie, Sensoren; je Gewicht, Energie, Punkte). Teile-Modelle aus Blender. Prüfung im Code (Budget, Gewicht). Vorbereitungsphase mit Zeitlimit: die KI baut über einen Unter-Chat Bot und Regeln | 🔧 gebaut, Abnahme offen, Doku [28-Arena.md](28-Arena.md). Dazu (Wunsch Mael): KI gegen einfache Vorlage-Bots lokal |
| **A2** | Steuerung im Kampf: nur Regeln, KI-Taktik alle ~3 s (Lagebericht als JSON → Taktik), Mensch steuert (Tastatur/Maus). Lokale Matches gegen eigene KIs | 🔧 gebaut, Abnahme offen, Doku [28-Arena.md](28-Arena.md) |
| **A3** | Heimnetz: Lobby finden (UDP), Lockstep, Prüfsummen, Modi 1v1, 2v2, jeder gegen jeden | 🔧 gebaut, Abnahme mit zweitem PC offen, Doku [28-Arena.md](28-Arena.md) |
| **A4** | Internet: Vermittlungsserver mit Raum-Code auf Cloudflare Worker (Durable Objects, WebSocket). Derselbe Server als Docker-Image für Unraid. Umschalten in den Einstellungen | 🔧 gebaut und lokal getestet; Worker hochladen (Maels Cloudflare-Konto) und Unraid-Container offen, Anleitung [server/arena-relay/README.md](../server/arena-relay/README.md) |
| **A5** | Spieler und Rangliste: Name plus Schlüsselpaar lokal (kein Passwort), Elo, zwei Ranglisten (Gleiches Modell, Ranked), Saison (Monat) und aller Zeiten. Speicher: Durable Object mit Speicher im Worker, JSON-Datei im Container | 🔧 gebaut und lokal getestet, Doku [28-Arena.md](28-Arena.md) |
| **A6** | Feinschliff: Arena-Gefahren (Sägen, Grube, Hammer), Zuschauer, Replays teilen, Kameras, Sound | 🔧 gebaut, Abnahme offen, Doku [28-Arena.md](28-Arena.md) |

**Für später (Mael, 11.12.2026):** Die Arena wird Schritt für Schritt immer weiter ausgebaut, bis sie in die Nähe von **Mech-Systemen** kommt (so verstanden aus dem Diktat „Mac-Systems“, bitte bei Mael nachfragen). Details erklärt Mael später. Bis dahin: Teile-Katalog, Modelle und Simulation so bauen, dass neue Teile und Systeme leicht dazukommen.

Entscheide für A1 (Mael, 11.12.2026):

| Frage | Entscheid |
|---|---|
| Arena-Modell (Modus „Gleiches Modell“) | **Qwen3 1.7B** (2.1 GB, läuft fast überall; Mael hat es schon in `models\qwen3-1.7b`) |
| Vorbereitungsphase | **3 Minuten** |
| Siegregeln | Wie A0 (Leben 0, aus der Arena, 5 s auf dem Rücken, nach 2 Minuten mehr Leben) **plus Grube in der Mitte**: öffnet sich nach 1 Minute, wer hineinfällt, verliert sofort |
| Was die KI wählt | **Gleiches Modell:** nur Teile aus dem Katalog (Rumpf, Räder, Waffen, Panzerung, Batterie, Punktebudget) plus Regeln. **Freie/Ranked Matches:** zusätzlich Grösse und Form in Grenzen (Länge, Breite, Höhe, Keilwinkel) |

---

## Weitere Ideen 💤 (nicht freigegeben)

Erst bauen, wenn Mael eine davon auswählt. Je Idee: Ziel, Ansatz, betroffene Teile.

| Idee | Ziel | Ansatz |
|---|---|---|
| Spuren trennen | Lied in Gesang, Schlagzeug, Bass, Rest | Demucs (MIT) in eigener uv-Umgebung, ca. 2 GB. Mixer → Musik: „Spuren trennen“ für eigene Lieder und Dateien |
| Dolmetscher | Sprechen → übersetzen → vorlesen, fast live | Whisper (vorhanden) → Kopf-KI übersetzt → Piper oder Chatterbox. Eigener Modus im Gespräch, Sprachen wählbar |
| Video veredeln | Flüssiger (mehr Bilder pro Sekunde), grösser | RIFE und Upscaler als ComfyUI-Abläufe, Knopf im Studio an jedem Video |
| MCP-Anschluss ✅ ([24-Externe-Tools.md](24-Externe-Tools.md)) | KI-Nexus nutzt fremde Tools (MCP-Server) | MCP-Client (stdio und HTTP). Ein Tool „Externe Tools“ mit allen Servern im Unter-Chat. Einstellungen: Server hinzufügen, testen, nachfragen, nur bestimmte Werkzeuge |
| 3D aus Bild 🔧 (v1.18.0, mit drehender Vorschau, siehe 21-Bildbearbeitung.md) | Bild → 3D-Modell (.glb) | Hunyuan3D-mini oder TripoSR, knapp unter 8 GB. Vorher messen. Ausgabe für Blender |
| Aufgaben mit Zeitplan | Die KI erledigt etwas zu fester Zeit (z.B. Morgen-Zusammenfassung) | Planer in der App (nur solange sie läuft), Aufgabe = KI + Auftrag + Tools, Ergebnis als neuer Chat. Windows-Aufgabenplanung nur mit Zustimmung |
| Agenten-Rezepte (Skills) 🔧 ([26-Rezepte.md](26-Rezepte.md)) | Abläufe aus mehreren Tools als Knopf speichern | Entspricht W2 in `Bauplan-Kompatibilitaet-und-Tools.md`. Rezept = Markdown mit Schritten, im + wählbar |
| Bildschirm-Frage 🔧 (im Schnellfenster, [27-Schnellfenster.md](27-Schnellfenster.md)) | Bildschirmfoto auf Knopfdruck in den Chat | Nur auf Klick oder Tastenkürzel, nie automatisch. Ausschnitt wählen, nur mit Bild-KIs |
| Modelle vergleichen | Gleiche Frage an zwei KIs, nebeneinander | Zwei Antworten nacheinander (8 GB reichen nicht für zwei gleichzeitig), Tempo und Token anzeigen |
| KI-Bewertung | Fragenkatalog pro KI, nach Training oder neuem Prompt prüfen | Katalog in `kis\<id>.tests.json`, Bewertung durch die Kopf-KI, Verlauf pro Version |
| Diktat überall | Tastenkürzel, sprechen, Text landet in jedem Programm | Globales Tastenkürzel, Whisper, Text über die Zwischenablage einfügen |
| Zwischenablage-KI 🔧 (im Schnellfenster) | Kopierten Text übersetzen, kürzen, umformulieren | Tastenkürzel öffnet ein kleines Fenster mit Aktionen |
| Export ✅ ([25-Export.md](25-Export.md)) | Chats als Markdown oder PDF, Medien gesammelt | Knopf am Chat in der Chat-Liste, PDF über WebView2-Druck |
| Schnellstarter 🔧 (Schnellfenster, Strg+Alt+K) | Kleines Fenster mit Tastenkürzel für schnelle Fragen | Eigenes randloses Fenster, nutzt die geladene KI |

---

## Kategorie 2: grosse Systeme, Server und Freunde 🔒

**Erst auf Maels ausdrückliches Wort.** Er will alles zuerst selbst testen können, und dafür braucht es oft Hardware, die er noch nicht hat. Bauweise für alle: Die Hardware-Ampel (K0–K2) zeigt „braucht ab X GB VRAM“ und schaltet das Modul nur frei, wenn es passt. Bei Mael bleiben die Knöpfe sichtbar, aber ausgegraut mit Grund.

| Modul | Was es kann | Braucht etwa | Ansatz |
|---|---|---|---|
| Server-Modus | KI-Nexus läuft auf einem starken Rechner, Freunde nutzen ihn übers Netz | eine starke Grafikkarte | Kopfloser Dienst (Windows-Dienst oder Linux), OpenAI-kompatible Schnittstelle mit Konten und Schlüsseln, nur über HTTPS, Freigabe pro KI. Vorbild: `docs/08-Server-und-Chatraum.md`. In der App: Gegenstelle „Entfernter KI-Nexus“ als eigener `IInferenceBackend` |
| Mehrere Nutzer gleichzeitig | Viele Anfragen parallel | 24 GB+ | vLLM (Linux/WSL) oder llama.cpp mit `-np` > 1 |
| Grosse Sprachmodelle | 70B und grosse MoE-Modelle | 24–48 GB+ | llama.cpp mit `--n-cpu-moe`, über mehrere Rechner mit llama.cpp RPC. Ampel um RPC-Rechner erweitern |
| Grosses Video | Wan 2.2 14B, HunyuanVideo, länger und schärfer | 16–24 GB+ | Weitere Vorlagen im `ComfyWorkflowBuilder`, Modell-Erkennung in `VideoModelCatalog` |
| Bild mit Anweisungen ändern | „Mach den Himmel rot“ ohne Maske | 16–24 GB | Qwen-Image-Edit oder FLUX.2 gross, als Ablauf im Studio (Bearbeiten) und im Tool von N3 |
| Sprechender Avatar | Bild plus Stimme ergibt Video mit Lippen | 16 GB+ | Lip-Sync-Modell über ComfyUI, Stimme aus dem Mixer |
| Podcast und Hörspiel | Lange Texte mit mehreren Sprechern | 12–24 GB | VibeVoice oder Higgs Audio in eigener uv-Umgebung, Rollen aus Mixer-Stimmen |
| Sprache zu Sprache live | Gespräch ohne Umweg über Text | 16–24 GB | Speech-to-Speech-Modell, eigener Worker wie `StimmenWorker` |
| Computer-Agent | Die KI bedient ganze Programme | 16–24 GB+ | Grosses Bild-Sprach-Modell, Bildschirmfotos und Eingaben nur in einer eigenen Windows-Sandbox oder VM, Regeln wie beim Browser (nie Passwörter, vor Senden fragen) |
| 3D mit Texturen | Hunyuan3D gross, TRELLIS | 16–24 GB | Wie „3D aus Bild“, mit Texturen |
| Grösseres Training | LoRA für 14B–32B | 24 GB+ | Training-Worker (`python/training/train.py`) mit QLoRA, Ampel pro Grundmodell |

---

## Extension: Cloud-Hosting 🧩 (später, erst auf Maels Wort)

**Wunsch von Mael (2.12.2026):** Grössere Modelle gratis auf Hosting-Seiten laufen lassen und aus KI-Nexus nutzen. Als **Extension**, die man mit einem PowerShell-Befehl dazuholt und wieder entfernt. Nicht im normalen KI-Nexus eingebaut.

### Teil 1: Extensions allgemein (E0)

- Heute lädt `src/KiNexus.App/Modules/AppModules.cs` nur bekannte DLLs (`KiNexus.Fun.dll`) neben der App. Neu: zusätzlich `extensions\<name>\` mit `extension.json` (Name, Version, DLL, SHA-256 der DLL, minimale KI-Nexus-Version).
- **Nur bekannte Extensions:** Die Liste mit Name, Download und Prüfsumme liegt im Repo (`extensions.json`). Eine DLL, deren Prüfsumme nicht passt, wird nicht geladen (Meldung im Log und in Einstellungen → Extensions).
- Achtung beim Umbau: `AppModules.HasConversation` heisst heute „irgendein Modul geladen“. Daraus muss eine Eigenschaft des Moduls werden (z.B. `IAppModule.HasConversation`), sonst schaltet jede Extension den Gesprächsstil ein.
- **PowerShell:**

  ```powershell
  .\scripts\extension.ps1 -Install cloud     # lädt die Extension aus dem GitHub Release, prüft die Prüfsumme
  .\scripts\extension.ps1 -Remove cloud      # löscht extensions\cloud (Einstellungen bleiben)
  .\scripts\extension.ps1 -List              # was installiert ist und was es gibt
  ```

  Fehlercode **KN-560**. ASCII ohne BOM schreiben, falls das Skript auch per `irm | iex` laufen soll (siehe `install.ps1`).
- Gebaut wird eine Extension als eigenes Projekt (z.B. `extensions/KiNexus.Cloud/`), `scripts\release.ps1` hängt das ZIP ans Release.
- `install.ps1` und Updates lassen `extensions\` stehen (wie `kis\` und `data\`).

### Teil 2: Extension „cloud“ (E1)

**Idee:** Auf einer Gratis-Plattform läuft llama-server mit einem grossen Modell, ein Tunnel macht ihn erreichbar, KI-Nexus spricht mit ihm wie mit einer lokalen KI.

- **Anbieter**, Stand meines Wissens. **Vor dem Bau neu prüfen** (Gratis-Angebote und Nutzungsbedingungen ändern sich oft, manche verbieten Tunnel oder Web-Oberflächen im Gratis-Teil):

  | Anbieter | Gratis etwa | Taugt für |
  |---|---|---|
  | Kaggle Notebooks | GPU (T4 ×2 oder P100) ca. 30 h pro Woche, Sitzung bis 12 h, Handynummer nötig | 14B–32B (Q4) mit zwei T4 |
  | Google Colab (gratis) | T4 16 GB, Sitzungen begrenzt und nicht garantiert | bis ca. 14B; Bedingungen zu Tunneln prüfen |
  | Lightning AI | monatliche Gratis-Guthaben, GPU-Studio | je nach Guthaben |
  | Modal | monatliches Gratis-Guthaben, GPU pro Sekunde | grosse Modelle kurz, kalter Start |
  | Hugging Face Spaces | CPU gratis, GPU (ZeroGPU) eingeschränkt | eher klein oder nur CPU |
  | Oracle Cloud Always Free | ARM-Server mit viel RAM, ohne GPU, dauerhaft | 7B–14B langsam, aber immer an |

- **Vorlagen pro Anbieter** in der Extension (`extensions\cloud\vorlagen\`): Notebook (`.ipynb`) bzw. Skript, das llama.cpp holt, das gewählte Modell von Hugging Face lädt, `llama-server` mit `--api-key <zufällig>` startet und einen Tunnel öffnet (cloudflared Quick Tunnel). Am Ende steht eine Adresse und ein Schlüssel, die man in KI-Nexus einträgt (oder per Kopier-Code).
- **In KI-Nexus:** neuer `IInferenceBackend` „Fern (Cloud)“ für OpenAI-kompatible Adressen (`/v1/chat/completions`, Streaming, Tools). Neue KIs können ihn wählen. Der Schlüssel wird wie der Hugging-Face-Token verschlüsselt gespeichert (`ProtectedData`).
- **Deutlich zeigen, dass Daten rausgehen:** Bei jeder KI auf „Fern“ ein Hinweis im Chat-Kopf („Läuft in der Cloud bei Kaggle: Nachrichten verlassen den Laptop“). Tools mit lokalen Dateien (Dateien, Wissen) fragen bei Fern-KIs einmal pro Chat nach.
- **Einstellungen → Extensions → Cloud:** Anbieter wählen, Vorlage öffnen oder herunterladen, Adresse und Schlüssel eintragen, „Verbindung prüfen“, Ampel mit Tempo.
- Ohne Extension gibt es nichts davon, und KI-Nexus bleibt rein lokal.

**Tests:** Laden und Ablehnen von Extensions (falsche Prüfsumme, zu alte App), Fern-Backend gegen einen Fake-Server (Streaming, Fehler, Abbruch), Schlüssel verschlüsselt.
**Prüfliste:** `extension.ps1 -Install cloud`, App neu starten, Kaggle-Vorlage starten, Adresse eintragen, chatten, `-Remove cloud`, App startet sauber ohne.

---

## Offene Punkte aus früheren Etappen

- Gesprächsstil (privates Modul, nicht im Repo): noch fehlerhaft, Mael will es später angehen.
- KI-Browser: Abnahme in der App nach der Überarbeitung offen.
- Hugging Face: Download von Stimmen und Musik-LoRAs in der App noch nicht geprüft, LoRA-Format für ACE-Step prüfen.
- Szenen S3 (Keyframes) und „Szenen vorschlagen“: nicht gebaut (`Bauplan-Bild-und-Szenen.md`).
- W2 Skills und W3 weitere Tools: siehe `Bauplan-Kompatibilitaet-und-Tools.md` (W2 ≈ Agenten-Rezepte oben).
