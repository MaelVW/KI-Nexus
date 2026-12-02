# Code ausführen

Das Tool **Code ausführen** lässt die KI Python schreiben und starten: genaue Rechnungen, Tabellen (CSV, Excel) auswerten, Diagramme zeichnen.
Bauplan: [Bauplan-Module.md](Bauplan-Module.md), Etappe N2.

## Einrichten

```powershell
.\scripts\setup-code.ps1
```

- Eigene Python-Umgebung `python\code\.venv` (uv, Python 3.12) mit numpy, pandas, matplotlib, openpyxl, scipy und sympy. Etwa 300 MB.
- Fehler: Code [KN-550](13-Fehlercodes.md#kn-550).

## Benutzen

1. Im Chat über **+** → **Recherche** → **Code ausführen** einschalten.
2. Fragen wie „Rechne den Zinseszins für 10 000 Fr. bei 3 % über 20 Jahre und zeichne die Kurve“.
3. Vor jedem Lauf zeigt KI-Nexus den Code und fragt. Diagramme kommen als Bild in den Chat.

Eigene Dateien: Die KI holt sie mit `datei_holen` aus dem Arbeitsordner (`data\arbeitsordner`), den freigegebenen Ordnern des Tools Dateien und den Wissensordnern. Sie arbeitet mit einer Kopie im Code-Ordner, das Original bleibt unverändert.

## Einstellungen (Einstellungen → Tools → Code ausführen)

| Einstellung | Standard |
|---|---|
| Vor jedem Lauf nachfragen und den Code zeigen | an |
| Zeitlimit pro Lauf | 1 Minute (30 s bis 10 min) |
| Code-Ordner öffnen | `data\code\<Chat-Nummer>\` |

## Schutz

Windows hat keine echte Sandbox für Python. Darum gibt es mehrere Schichten. **Das Nachfragen ist der wichtigste Schutz**: Code, den man nicht versteht, besser ablehnen.

| Schicht | Was | Art |
|---|---|---|
| Nachfragen | Code wird vor dem Start gezeigt | Hart (ohne Ja läuft nichts) |
| Eigener Prozess pro Lauf | Neu gestartet, danach beendet, hängt am Job Object der App | Hart |
| Zeitlimit | Nach der Zeit wird der Prozess beendet | Hart (gemessen: Endlosschleife nach 5 s gestoppt) |
| Speichergrenze 2 GB | Eigenes Job Object mit Speichergrenze | Hart (gemessen: 3 GB → MemoryError) |
| Kein Netz, keine Programme | `runner.py` sperrt Verbindungen, `subprocess`, `os.system` und Ähnliches | **Weich**: schützt vor Versehen, nicht vor absichtlichem Umgehen |
| Eigener Ordner pro Chat | Der Code läuft in `data\code\<Chat>\` | **Weich**: Python könnte trotzdem anderswo schreiben |

## Wie es funktioniert

- `src/KiNexus.Core/Tools/CodeTool.cs`: Tool im Unter-Chat mit `ausfuehren(code)`, `datei_holen(pfad)`, `dateien()`. In den Hauptchat kommen nur Antwort und Diagramme.
- `src/KiNexus.Engines/Tools/PythonCodeRunner.cs`: startet `python\code\runner.py` pro Lauf (`python -I`), schickt Code als JSON, liest eine JSON-Zeile zurück.
- `python/code/runner.py`: führt den Code aus, fängt Ausgabe und Fehler ab, speichert offene matplotlib-Abbildungen als PNG.

Echter Testlauf ohne App: `KINEXUS_CODE_TEST=1` und dann `KiNexus.Engines.Tests.exe -method "*RealRun_RunsCode*"`.
