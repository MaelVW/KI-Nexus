# Bauplan: Neue Module

Stand: 2. Dezember 2026. Mael hat Reihenfolge und Auswahl festgelegt.

Regeln:

- Eine Etappe nach der anderen. Pro Etappe: Build ohne Warnungen, Unit-Tests, Doku, Changelog, Commit.
- Abnahme in der App macht Mael selbst, in einem Testfenster, das er wählt. Er bekommt dafür eine Prüfliste, auch für Kontrast und Klicks (siehe Lehre unten).
- **Veröffentlicht wird nur, was Mael selbst testen konnte.** Push und Release nur auf sein Wort.
- Downloads über 1 GB und neue Software vorher fragen. Modellnamen vor dem Bau neu prüfen (was ist dann aktuell, welche Lizenz).
- Lehre aus 1.16.1: In neuer Oberfläche Schriftfarben immer aus dem Theme setzen, auch in Popups und Listen. Nichts verschachteln, was Klicks schluckt. Maels Stil aus seinen Korrekturen übernehmen.

## Kategorie 1: läuft auf Maels Laptop (RTX 5070, 8 GB)

Reihenfolge:

| Etappe | Modul | Was es kann | Womit (vorläufig) | Status |
|---|---|---|---|---|
| **N1** | Wissen (RAG) | Ordner mit PDFs, Notizen und Code einlesen. Die KI antwortet mit Quellen daraus. Als Tool „wissen“ im Chat und als Wissensordner pro KI | Kleines Embedding-Modell (z.B. Qwen3-Embedding 0.6B oder bge-m3, als GGUF über llama.cpp `--embedding`), Reranker, Index in SQLite | 🔧 gebaut, Abnahme offen ([19-Wissen.md](19-Wissen.md)) |
| **N2** | Code ausführen | Die KI rechnet, wertet Tabellen (CSV, Excel) aus und zeichnet Diagramme mit echtem Python. Ergebnis und Bilder kommen in den Chat | Eigene uv-Umgebung `python/code`, Sandbox: nur Arbeitsordner, kein Netz, Zeitlimit, Prozess wird danach beendet | geplant |
| **N3** | Bildbearbeitung | Hintergrund entfernen, hochskalieren, Stellen ersetzen (Inpainting). Im Studio (Bild) und als Tool im Chat | BiRefNet/RMBG, Real-ESRGAN, Inpainting über das vorhandene ComfyUI | geplant |
| **N4** | Protokoll | Aufnahme oder Datei mitschreiben, nach Sprecher trennen, zusammenfassen, Aufgaben herausziehen | Whisper (vorhanden), pyannote für Sprecher, Kopf-KI für die Zusammenfassung | geplant |
| **N5** | Texterkennung (Claudes Wahl) | Fotos von Belegen, Scans und Handschrift werden Text. Gescannte PDFs werden damit auch für „Wissen“ lesbar | PaddleOCR oder kleines Bild-Sprach-Modell | geplant |

Erst danach, falls gewünscht: Spuren trennen (Demucs) für den Mixer, Dolmetscher, Video veredeln, MCP-Anschluss, 3D aus Bild.

### N1 – Wissen (RAG), erste Skizze

- Einstellungen → Tools: Wissensordner freigeben (wie bei „Dateien“). Pro KI ein Standard-Ordner möglich.
- Einlesen im Hintergrund: Text aus txt, md, pdf (mit Textebene), docx, Code. In Stücke teilen (etwa 500 Token mit Überlappung), Embeddings rechnen, in `data/wissen.db` speichern. Geänderte Dateien werden neu eingelesen (Zeitstempel und Hash).
- Tool „wissen“: sucht die passenden Stücke (Vektor- und Wortsuche, dann Reranker) und antwortet im Unter-Chat mit Quellen (Datei, Seite).
- Stand und „Jetzt einlesen“: in Einstellungen → Tools → Wissen (statt in der Seitenleiste, dort ist es nur einmal nötig). Pro-KI-Ordner: später, falls gewünscht.
- Das Embedding-Modell lädt nur kurz und entlädt sich danach, damit der Chat seinen VRAM behält.

## Kategorie 2: für grössere Systeme, Server und Freunde

**Nur notiert. Gebaut wird erst, wenn Mael es sagt**, weil er es zuerst selbst testen können will. Bauweise später: Die Hardware-Ampel schaltet ein Modul frei oder zeigt „braucht ab X GB“.

| Modul | Was es kann | Braucht etwa |
|---|---|---|
| Server-Modus | KI-Nexus auf einem starken Rechner, Freunde nutzen ihn übers Netz: Konten, OpenAI-kompatible Schnittstelle, ohne Bildschirm (auch Linux), mehrere Nutzer gleichzeitig (vLLM) | eine starke Grafikkarte |
| Grosse Sprachmodelle | 70B- und grosse MoE-Modelle, verteilt über mehrere Grafikkarten oder Rechner (llama.cpp RPC) | 24–48 GB+ |
| Grosses Video | Wan 2.2 14B, HunyuanVideo, höhere Auflösung und länger | 16–24 GB+ |
| Bild mit Anweisungen ändern | „Mach den Himmel rot“ ohne Maske (Qwen-Image-Edit, FLUX.2 in voller Grösse) | 16–24 GB |
| Sprechender Avatar | Bild plus Stimme ergibt ein Video mit passenden Lippen | 16 GB+ |
| Podcast und Hörspiel | Lange Texte mit mehreren Sprechern (VibeVoice, Higgs Audio) | 12–24 GB |
| Sprache zu Sprache live | Gespräch ohne Umweg über Text, sehr kurze Verzögerung | 16–24 GB |
| Computer-Agent | Die KI bedient ganze Programme, nicht nur den Browser | 16–24 GB+ |
| 3D mit Texturen | Hunyuan3D in voller Grösse, TRELLIS | 16–24 GB |
| Grösseres Training | LoRA für 14B- bis 32B-Modelle | 24 GB+ |
