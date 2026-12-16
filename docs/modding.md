# Erweiterungen für KI-Nexus (Modding)

KI-Nexus lädt Erweiterungen nach der Elios-Vorgabe (Format 1). Elios installiert sie, schaltet sie ein und aus und teilt sie. KI-Nexus liest nur den Ordner.

## Was KI-Nexus kann

| Art (`kind`) | Unterstützt | Was es macht |
|---|---|---|
| `tab` | ja | Ein zusätzlicher Reiter rechts in der Reiterleiste. Darin läuft eine HTML-Seite (WebView2). |
| `mod` | noch nicht | Wird übersprungen und gemeldet. Ideen für später: eigene Rezepte, Prompt-Vorlagen, Farben. |

## Ordner

- Aktiv: `<KI-Nexus>\mods\<id>\` (neben `data\`, `kis\`, `models\`). Ausgeschaltet: `mods.aus\<id>\` liest KI-Nexus nie.
- Geladen wird beim Start. Nach dem Installieren oder Ausschalten KI-Nexus neu starten.
- Fehlerhafte Erweiterungen werden übersprungen. Nach dem Start erscheint ein Hinweis mit dem Grund, und es gibt einen Eintrag im Log (`data\logs`).

## mod.json

```json
{
  "format": 1,
  "id": "notizen",
  "name": "Notizen",
  "version": "1.0.0",
  "author": "Name",
  "description": "Ein Reiter für schnelle Notizen.",
  "game": "ki-nexus",
  "gameVersion": "1.23.0",
  "kind": "tab",
  "entry": "index.html",
  "icon": "icon.png",
  "options": [
    { "id": "schrift", "label": "Schriftgrösse", "type": "number", "min": 10, "max": 28, "default": 15 }
  ],
  "permissions": ["ki"]
}
```

Geprüft wird: `format` ist 1, `id` (a–z, 0–9, `-`) ist gleich dem Ordnernamen, `game` ist `ki-nexus`, `gameVersion` ist nicht neuer als die installierte KI-Nexus-Version, `kind` ist `tab`, `entry` liegt im Ordner und existiert.

- `name`: Text im Reiter (höchstens 40 Zeichen).
- `icon`: PNG oder JPG im Ordner, wird mit 16 × 16 Pixeln gezeigt. Ohne Symbol erscheint ein Werkzeug.
- `entry`: die HTML-Seite des Reiters (Standard `index.html`). Skripte, Bilder und Schriften daneben lädt sie mit relativen Pfaden.

## Grenzen

Die Seite läuft unter `https://<id>.mod.kinexus/`. KI-Nexus liefert nur Dateien aus dem eigenen Ordner aus.

| Recht in `permissions` | Ohne | Mit |
|---|---|---|
| (immer) | Eigenen Ordner lesen und schreiben (`KiNexus.lesen`, `KiNexus.schreiben`, ausser `mod.json`), höchstens 5 MB pro Datei. Eigener Browser-Speicher (localStorage). | |
| `netz` | Keine fremden Adressen: `fetch`, WebSocket, Bilder und Skripte von aussen sind gesperrt. | Fremde Adressen dürfen geladen werden. Der Reiter selbst bleibt immer auf der eigenen Seite. |
| `ki` | `KiNexus.ki` meldet einen Fehler. | Fragt die KI, die oben in der Kopfleiste gewählt ist. |
| `dateien` | `KiNexus.dateiOeffnen` und `dateiSpeichern` melden einen Fehler. | Der Spieler wählt selbst eine Datei (Öffnen- oder Speichern-Fenster). Die Erweiterung sieht nur diese eine Datei. |

Andere Einträge in `permissions` werden nicht freigegeben. Keine neuen Fenster, keine Kamera, kein Mikrofon, keine Entwicklerwerkzeuge.

## Schnittstelle `window.KiNexus`

Steht der Seite schon beim Laden zur Verfügung. Alle Funktionen geben ein Promise zurück. Fehler kommen als `Error` mit deutscher Meldung.

| Funktion | Ergebnis |
|---|---|
| `KiNexus.akzent` | Akzentfarbe der App, z.B. `"#A78BFA"` (kein Promise) |
| `KiNexus.info()` | `{ id, name, version, kiNexus, rechte }` |
| `KiNexus.einstellungen()` | Die gewählten Optionen: Werte aus `einstellungen.json`, sonst die `default`-Werte. Ungültige Werte (falscher Typ, ausserhalb von `min`/`max`, nicht in `choices`) zählen nicht. |
| `KiNexus.lesen(datei)` | Text der Datei im eigenen Ordner, `null`, wenn es sie nicht gibt |
| `KiNexus.schreiben(datei, text)` | Speichert Text im eigenen Ordner (Unterordner werden angelegt) |
| `KiNexus.ki(text, system?)` | Die ganze Antwort der KI als Text (Recht `ki`, höchstens 5 Minuten) |
| `KiNexus.dateiOeffnen()` | `{ name, text }` oder `null`, wenn abgebrochen (Recht `dateien`) |
| `KiNexus.dateiSpeichern(name, text)` | `true`, wenn gespeichert (Recht `dateien`) |

Eigene Daten am besten in einen Unterordner wie `daten/` legen, damit sie beim Aktualisieren der Erweiterung leicht zu erkennen sind.

## Beispiel

Der Ordner [`beispiel-mod/`](../beispiel-mod/) ist ein Notizen-Reiter: Er speichert in `daten/notizen.txt` und lässt die Notizen von der KI zusammenfassen.

Zum Ausprobieren ohne Elios: den Inhalt von `beispiel-mod\` nach `<KI-Nexus>\mods\notizen\` kopieren und KI-Nexus neu starten. Als zip für Elios: den Inhalt (nicht den Ordner) zippen, `mod.json` muss oben im zip liegen.

```powershell
Compress-Archive -Path .\beispiel-mod\* -DestinationPath .\notizen.zip -Force
```

## Katalog-Eintrag für Elios

```json
"modding": { "folder": "mods", "docs": "https://github.com/MaelVW/KI-Nexus/blob/main/docs/modding.md", "kinds": ["tab"] }
```
