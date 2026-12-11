# Arena (Bauplan A0 bis A6)

Tab **Arena**: Roboterkampf in einfachem 3D, wie Robot Wars. Stand A1: Eine KI baut ihren Bot aus einem Teile-Katalog und kämpft lokal gegen einfache Bots oder eine zweite KI. Deterministisch, mit Replay. Netzwerk ab A3. Plan und Entscheide: [Bauplan-Module.md](Bauplan-Module.md#arena-roboterkampf-mit-ki-gebauten-bots--wunsch-von-mael-11122026).

## Bedienen

- **Stahl-Arena / Kolosseum Rom:** wählt die Kulisse. Die Kampffläche (Radius 9 m, Bande 1.2 m) ist in beiden gleich, die Physik also auch.
- **Kampf starten:** Kampf mit dem angezeigten Seed. **Neuer Seed:** anderer Zufall (Startlage). **Replay:** derselbe Kampf nochmals; die Seite prüft, ob er genau gleich ablief („Replay identisch ✓“).
- **1× / 2× / 4×:** Tempo der Wiedergabe. Maus: drehen (links ziehen), zoomen (Rad). Die Kamera folgt den Bots.
- Sieg: Gegner kaputt (Leben 0), aus der Arena geflogen oder 5 s auf dem Rücken (der Kreisel ist invertierbar). Nach 2 Minuten gewinnt, wer mehr Leben übrig hat.

## Teile (Katalog Version 2)

| Art | Teile |
|---|---|
| Rumpf | leicht, mittel, schwer (Quader, invertierbar), keil |
| Antrieb | einfach, schnell, stark, ketten |
| Waffe | keine, drehbalken, flipper, hammer, axt, saege, doppelsaege, trommel, vertikal, flammenwerfer, zange, heber |
| Panzerung, Batterie, Aufrichter | wie bisher |
| Zusatz | keine, sporne (Rammschaden nach Tempo) |

Modelle: `scripts/blender/arena_build.py` baut `teile.glb` (mit `-- teile` nur die Teile). Lackierte Teile heissen „Lack…“ und bekommen die Bot-Farbe. Prüfen der Optik im Browser: `window.arenaDebug().zeige(6, 7)` (Vorlage 6 gegen 7, Kamera nah).

## Vorbereitung (A1)

- **Gleiches Modell:** Alle bauen mit Qwen3 1.7B (`models\qwen3-1.7b`), nur Teile aus dem Katalog. **Frei:** eigene KI, zusätzlich Grösse und Form (`form`).
- Pro Bot wählt der Knopf der Reihe nach einen **einfachen Bot** (Kreisel, Roter Keil, Schieber, Hammer-Hans, Säger, Zielscheibe) oder die **KI**. Optional ein Wunsch an die KI („schnell mit Flipper“).
- **Bots bauen:** Jede KI hat 3 Minuten. Sie antwortet als JSON nach einem Schema mit den erlaubten Teilen; `ArenaCatalog` (C#) prüft Budget (100 Punkte), Gewicht (60 kg) und Regeln, bei Fehlern gibt es einen neuen Versuch mit den Fehlern. Schafft sie es nicht, kämpft die Vorlage. Die Seite prüft den Bot nochmals mit `katalog.js`.
- **Grube:** öffnet sich nach 60 Sekunden, wer hineinfällt, verliert. **Bewegungsunfähig:** 8 Sekunden nicht fahren können (z.B. hochkant an der Bande) verliert auch. Der **Aufrichter** dreht den Bot zurück.

## Steuerung im Kampf (A2)

Pro Bot der Knopf **Steuerung**: **Regeln** (die eigenen Regeln), **KI-Taktik (live)** oder **Ich** (nur ein Bot):

- **KI-Taktik:** Alle 3 Sekunden Spielzeit schickt die Seite einen Lagebericht (`Match.report`: Leben, Abstand, Winkel, Wand, Grube, Zeit). Die KI (`ArenaTactician`, Antwort nach Schema, höchstens 6 s) wählt `angreifen`, `zurueckziehen`, `umkreisen`, `zurMitte`, `vonGrubeWeg`, `warten` oder `regeln`, dazu `tempo` und einen Spruch. Die Taktik gilt 6 Ticks später, bis zur nächsten. Vorlage-Bots nehmen das Arena-Modell. Bei zwei verschiedenen eigenen KIs müsste ständig das Modell gewechselt werden: besser dieselbe KI für beide.
- **Ich:** W/S oder ↑/↓ fahren, A/D oder ←/→ drehen, Leertaste löst die Waffe aus (sonst feuert sie nicht). Vorher einmal in die Arena klicken.
- **Eingaben sind deterministisch:** `Match.queueInput(tick, bot, eingabe)` plant sie für einen festen Tick ein und schreibt sie in `match.inputs`. Das Replay spielt genau diese Eingaben ab (`node scripts\arena-pruefen.mjs` prüft das auch).

## Heimnetz (A3)

- **Raum eröffnen:** Dein Bot ist Bot 1 aus der Vorbereitung. Wähle 1 gegen 1, 2 gegen 2 oder jeder gegen jeden. Freie Plätze bekommen einfache Bots. **Netzkampf starten**, sobald die anderen ihren Bot geschickt haben.
- **Räume suchen → Beitreten:** Bot 1 oben bauen (Vorlage oder KI), Steuerung wählen, dann **Bot schicken**. Der Host prüft ihn.
- **Ports:** UDP 47820 (Räume melden), TCP 47821 (Spiel). Windows (oder simplewall) fragt beim ersten Mal: für das private Netz erlauben.
- **Ablauf:** `ArenaNetwork` (C#) leitet nur weiter. `net.js`: Der Host plant jede Eingabe 8 Ticks in die Zukunft und schickt alle 3 Ticks den Takt mit den Eingaben; ein Spieler rechnet nie über den Takt hinaus. Der Host bleibt höchstens 30 Ticks vor dem langsamsten Spieler. Jede Sekunde schickt jeder Spieler seine Prüfsumme; weicht sie ab, ist der Kampf ungültig.
- **Ohne zweiten PC testen:** Raum in KI-Nexus eröffnen, dann `node scripts\arena-testgast.mjs 127.0.0.1 47821 2` (spielt mit Vorlage 2 ohne Bild mit und zeigt das Ergebnis mit Prüfsumme).

## Internet (A4)

- **Server eintragen:** Einstellungen → Tools im Chat → **Arena: Server fürs Internet-Spiel** (eine Adresse pro Zeile: zuerst Cloudflare Worker, dann eigener Server). Alle Spieler brauchen dieselben Einträge.
- **Im Internet eröffnen** → Raum-Code (z.B. `DF8ZVE`) an die Freunde schicken. Sie geben ihn bei **Mit Code beitreten** ein. Danach wie im Heimnetz.
- Server aufsetzen (Cloudflare und Unraid): [server/arena-relay/README.md](../server/arena-relay/README.md). Gleiches Protokoll wie im Heimnetz, nur per WebSocket (`ArenaNetwork.RelayAsync`).

## Rangliste (A5)

- **Wer bin ich?** Beim ersten Start erzeugt die Arena ein Schlüsselpaar (ECDSA P-256) im Arena-Profil (`data\arena\webview`). Kein Passwort. Der Name kommt aus dem Feld unter „Heimnetz“ und wird beim Eröffnen oder Beitreten beim Arena-Server angemeldet; ein Name gehört dem ersten Schlüssel.
- **Was zählt:** Netzkämpfe mit mindestens zwei angemeldeten Menschen. Nach dem Kampf unterschreibt jeder dasselbe Ergebnis (Plätze, Prüfsumme, Tick). Der Host sammelt die Unterschriften und schickt sie an den Server; der prüft alle und trägt das Match genau einmal ein. Einfache Bots zählen nicht mit.
- **Elo:** Start 1000, K = 32, jeder gegen jeden paarweise (geteilt durch Anzahl Gegner), Team-Kollegen zählen nicht gegeneinander. **Gleiches Modell** und **Ranked** (freie Matches) getrennt, je **Saison** (Kalendermonat) und **aller Zeiten**.
- **Ansehen:** Knopf **Rangliste** in der Vorbereitung. Server-Teil: `server/arena-relay/rangliste.js`.

## Feinschliff (A6)

- **Gefahren:** Bodensägen bei (0, ±5) fahren alle 20 s für 4 s aus (ab Sekunde 10): 3 Schaden alle 0.2 s und Stoss nach aussen. Arena-Hammer an der Bande bei (−6.4, −4.6): steht ein Bot im gelben Ring, holt er 0.5 s aus und schlägt zu (15 Schaden), dann 5 s Pause. Fester Zeitplan in `sim.js` (`SAWS`, `HAMMER`), deshalb im Netz und im Replay gleich. Modelle: `gefahren.glb` (`arena_build.py -- gefahren`).
- **Kameras:** Knopf unten oder Taste **C**: Übersicht (folgt der Mitte), Verfolger (hinter deinem Bot), Frei (mit der Maus), Kino (wechselt alle 6 s).
- **Sound:** mit WebAudio erzeugt (keine Tondateien), startet beim ersten Klick. Regler unten.
- **Replays:** nach dem Kampf „Replay speichern“ → `data\arena\replays\*.json` (Seed, Bots, alle Eingaben, Arena). Knopf **Replays**: abspielen, **Importieren …** (Datei von Freunden), Ordner öffnen. Replays aus einer anderen Version können anders ablaufen (Hinweis erscheint).
- **Zuschauen:** im Netz-Raum statt „Bot schicken“ **Zuschauen**. Der Zuschauer rechnet den Kampf mit, hat aber keinen Bot. Test-Gast: `node scripts\arena-testgast.mjs 127.0.0.1 47821 zuschauen`.

## Aufbau

| Teil | Datei |
|---|---|
| Tab (WebView2, eigenes Profil in `data\arena\webview`, nur die eigene Seite) | `src/KiNexus.App/Views/ArenaView.xaml(.cs)`, `ViewModels/ArenaViewModel.cs` |
| Simulation (ohne Bild, läuft auch in Node) | `src/KiNexus.App/Arena/web/sim.js` |
| Darstellung, Anzeige, Funken, Kamera | `arena.js`, `index.html` |
| Teile-Katalog, Prüfung, Vorlage-Bots | `katalog.json`, `katalog.js`; C#: `src/KiNexus.Core/Arena/ArenaCatalog.cs` |
| KI-Bauer (3 Minuten, Schema, neue Versuche) | `src/KiNexus.Core/Arena/ArenaBotBuilder.cs`, Brücke `ViewModels/ArenaViewModel.cs` |
| Modelle (GLB) | `Arena/web/assets/`, gebaut von `scripts/blender/arena_build.py` |
| Quellen: Texturen und CC0-Modell | `Arena/source/` (mit `QUELLEN.md`) |
| Bibliotheken | `Arena/web/lib/`: three.js 0.187 (MIT), Rapier 0.21 deterministisch (Apache-2.0) |

**Deterministisch:** feste Schrittweite 60 Hz, eigener Zufall mit Seed (`rng` in sim.js, nie `Math.random` im Kampf), Rapier in der deterministischen Ausgabe. Jede Sekunde eine Prüfsumme (FNV-1a über Lage, Drehung, Leben). Geprüft: gleicher Seed gibt dieselbe Prüfsumme im Kampf mit Bild, im Browser ohne Bild und in Node. Prüfen:

```powershell
node scripts\arena-pruefen.mjs
```

**Modelle neu bauen** (Blender 5.2, dauert etwa eine halbe Minute):

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.2\blender.exe" -b --factory-startup -P scripts\blender\arena_build.py
```

## Bauplan-Format (was die KI schickt)

`{ "name", "farbe": "#rrggbb", "rumpf", "antrieb", "waffe", "panzerung", "batterie", "aufrichter", "form"?: {laenge, breite, hoehe, keilwinkel}, "verhalten": [ { "wenn": {…}, "dann": { "fahren": -1..1, "drehen": "zumGegner" | "zurMitte" | "weg" | "vonGrubeWeg" } } ] }`. Teile-IDs stehen in `katalog.json`. Bedingungen: `gegnerDistanz {min,max}`, `waffeBereit`, `nahAnWand`, `lebenUnter`, `grubeOffen`, `nahAnGrube`, `aufDemRuecken`. Höchstens 8 Regeln, die erste passende gilt. Bots sind nur Daten, nie Code.
