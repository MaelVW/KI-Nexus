# Rezepte (Agenten-Rezepte)

Ein Rezept ist eine kurze Anleitung in Markdown, wie die KI eine Aufgabe mit mehreren Tools erledigt (Bauplan W2 „Skills“).

- Im Chat: **+** → **Rezepte** einschalten (und die Tools, die das Rezept braucht). Dann z.B. „Mach einen Recherche-Bericht über Solarstrom“.
- Die KI sieht nur Namen und Beschreibungen. Passt eine Bitte, holt sie die Schritte mit dem Tool und arbeitet sie ab.
- Mitgeliefert (`rezepte\`): Recherche-Bericht, Bild zu Video, Unterlagen zusammenfassen.
- Eigene: Einstellungen → Tools → Rezepte → „Neues Rezept …“. Sie liegen in `data\rezepte\`. Eine eigene Datei mit gleichem Namen ersetzt die mitgelieferte („Bearbeiten“ macht diese Kopie selbst).

Aufbau einer Datei:

```markdown
# Wochenbericht
Beschreibung: Fasst die Woche aus meinen Notizen zusammen
Tools: wissen, dateien

1. Durchsuche mit Wissen die Notizen dieser Woche.
2. Schreibe eine Zusammenfassung in fünf Punkten.
3. Speichere sie mit Dateien als Markdown.
```

Code: `KiNexus.Core/Tools/RecipeTool.cs`, Tests `RecipeToolTests`.
