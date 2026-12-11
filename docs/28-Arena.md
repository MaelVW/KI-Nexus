# Arena (Bauplan A0)

Tab **Arena**: Roboterkampf in einfachem 3D, wie Robot Wars. Stand A0: zwei feste Bots kämpfen lokal, deterministisch, mit Replay. Die KI baut noch keine Bots (kommt in A1), Netzwerk ab A3. Plan und Entscheide: [Bauplan-Module.md](Bauplan-Module.md#arena-roboterkampf-mit-ki-gebauten-bots--wunsch-von-mael-11122026).

## Bedienen

- **Stahl-Arena / Kolosseum Rom:** wählt die Kulisse. Die Kampffläche (Radius 9 m, Bande 1.2 m) ist in beiden gleich, die Physik also auch.
- **Kampf starten:** Kampf mit dem angezeigten Seed. **Neuer Seed:** anderer Zufall (Startlage). **Replay:** derselbe Kampf nochmals; die Seite prüft, ob er genau gleich ablief („Replay identisch ✓“).
- **1× / 2× / 4×:** Tempo der Wiedergabe. Maus: drehen (links ziehen), zoomen (Rad). Die Kamera folgt den Bots.
- Sieg: Gegner kaputt (Leben 0), aus der Arena geflogen oder 5 s auf dem Rücken (der Kreisel ist invertierbar). Nach 2 Minuten gewinnt, wer mehr Leben übrig hat.

## Aufbau

| Teil | Datei |
|---|---|
| Tab (WebView2, eigenes Profil in `data\arena\webview`, nur die eigene Seite) | `src/KiNexus.App/Views/ArenaView.xaml(.cs)`, `ViewModels/ArenaViewModel.cs` |
| Simulation (ohne Bild, läuft auch in Node) | `src/KiNexus.App/Arena/web/sim.js` |
| Darstellung, Anzeige, Funken, Kamera | `arena.js`, `index.html` |
| Bots (Masse, Waffe, Verhalten als Regeln) | `bots.json` |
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

## Bots-Format (A0, wird in A1 zum Katalog)

`rumpf` (quader oder keil, Masse in m), `masse` (kg), `leben`, `tempo` (m/s), `drehen` (rad/s), `invertierbar`, `waffe` (`drehbalken`: radius, hoehe, schaden, wucht, aufladen; `flipper`: reichweite, schaden, wucht, aufladen) und `verhalten`: Liste von Regeln `{ "wenn": {…}, "dann": { "fahren": -1..1, "drehen": "zumGegner" | "zurMitte" | "weg" | Zahl } }`. Bedingungen: `gegnerDistanz {min,max}`, `waffeBereit`, `nahAnWand`, `lebenUnter`. Die erste passende Regel gilt. Bots sind nur Daten, nie Code.
