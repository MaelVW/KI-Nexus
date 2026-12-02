# Wissen

Das Tool **Wissen** durchsucht deine eigenen Dokumente und antwortet mit Quellen, z.B. „Wie lange ist die Kündigungsfrist in meinem Mietvertrag?“ → „Drei Monate auf Quartalsende (Mietvertrag.pdf, S. 2).“
Alles bleibt auf dem Laptop. Bauplan: [Bauplan-Module.md](Bauplan-Module.md), Etappe N1.

## Einrichten

```powershell
.\scripts\setup-wissen.ps1
```

- Lädt zwei Modelle nach `models\wissen`, zusammen ca. 1.3 GB, mit Prüfsumme:
  - **Qwen3-Embedding-0.6B** (Q8_0, Apache 2.0): macht aus Text Vektoren für die Suche.
  - **Qwen3-Reranker-0.6B** (Q8_0, Apache 2.0): bewertet die besten Treffer neu (genauer). Ohne ihn geht es auch.
- Beide laufen über das vorhandene llama.cpp, keine Python-Umgebung.
- Fehler: Code [KN-540](13-Fehlercodes.md#kn-540).
- Andere Modelle: eine GGUF mit „embed“ im Namen (und optional eine mit „rerank“) in `models\wissen` legen. Wechselt das Embedding-Modell, liest KI-Nexus alles neu ein.

## Benutzen

1. **Einstellungen → Tools → Wissen:** Ordner hinzufügen, optional „Jetzt einlesen“, speichern.
2. Im Chat über **+** → **Gedächtnis** → **Wissen** einschalten.
3. Fragen stellen. Die KI ruft das Tool selbst auf, wenn es um deine Unterlagen geht.

## Was es liest

| Art | Dateien |
|---|---|
| Dokumente | PDF mit Textebene (bis 100 MB), Word `.docx` (bis 100 MB) |
| Text und Code | txt, md, html, csv, json, cs, py, js, ps1 und weitere wie beim Tool Dateien (bis 5 MB) |
| Nicht | Gescannte PDFs ohne Text (kommt mit N5 Texterkennung), Bilder, alte `.doc`, Ordner wie `.git`, `bin`, `obj`, `node_modules`, `.venv`, versteckte Dateien |

Höchstens 5000 Dateien. Was nicht lesbar ist, steht in den Einstellungen und in `dateien()` mit Grund.

## Wie es funktioniert

- **Einlesen:** Text in Stücke von etwa 1200 Zeichen teilen (an Absätzen und Sätzen, mit 200 Zeichen Überlappung), Dateiname und Text als Vektor rechnen, alles in `data\wissen.db` (SQLite) speichern. Seitenzahlen bei PDFs bleiben erhalten.
- **Nachführen:** Vor jeder Suche prüft das Tool Grösse und Änderungszeit. Nur neue und geänderte Dateien werden neu gelesen, gelöschte fliegen raus. Unverändert kostet fast nichts.
- **Suchen:** Vektorsuche (Bedeutung) und Wortsuche (FTS5, genaue Begriffe) zusammen, die 30 besten Kandidaten bewertet der Reranker neu, die 6 besten gehen in den Unter-Chat.
- **Unter-Chat:** Die KI kann mehrmals mit anderen Wörtern suchen (`suchen`), den Text rund um eine Stelle lesen (`umgebung`) und die Dateien auflisten (`dateien`). In den Hauptchat kommt nur die Antwort mit Quellen.
- **Speicher:** Die zwei llama-server (je ca. 0.7 GB, Ports 8094 und 8095) starten beim ersten Gebrauch und beenden sich nach 3 Minuten ohne Arbeit. Logs: `data\logs\wissen-embedding.log`, `wissen-rerank.log`.
- Das Tool **liest nur**. Es ändert, verschiebt und löscht nie etwas in deinen Ordnern.

## Messwerte (RTX 5070 Laptop, 8 GB)

| Was | Wert |
|---|---|
| Einlesen | 64 Stücke à 1200 Zeichen in 1.5 s (ca. 40 Stücke pro Sekunde) |
| Start beider Server | ca. 1 s |
| Testfrage „Wie lange muss ich im Voraus kündigen?“ | richtiger Treffer mit 0.99, andere unter 0.01 |

Echter Testlauf ohne App: `KINEXUS_WISSEN_TEST=1` und dann `KiNexus.Engines.Tests.exe -method "*RealRun_IndexesAndFindsGermanText*"`.
