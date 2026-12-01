# KI-Browser (Tool Browser)

Die KI kann ein **eigenes Browserfenster** öffnen und darin Aufgaben erledigen: Seiten bedienen, recherchieren, Formulare ausfüllen,
einfache Spiele spielen, einen Tisch reservieren. Du siehst alles mit und kannst jederzeit eingreifen.

Einschalten: im Chat über das **+** → Tool **Browser**. Geht mit allen KIs über llama.cpp. Mit einer KI, die Bilder versteht
(z.B. mit Bild-Projektor), kann sie die Seite zusätzlich **ansehen** (Bildschirmfoto) und an Stellen klicken, z.B. in einem Spiel.

## Das Fenster

- Oben die Adresse (du kannst selbst eine eingeben und Enter drücken) und der Knopf **KI stoppen**.
- Darunter ein Hinweis: was die KI gerade tut („KI klickt …“) oder, gelb, „**Du bist dran:** …“, wenn sie dir übergibt.
- Fenster schliessen = KI stoppen. Beim nächsten Auftrag geht es wieder auf.
- Eigenes Profil in `data\browser\profil` (getrennt von deinem Browser). Anmeldungen, die du dort machst, bleiben gespeichert.
  Passwörter speichert das Fenster nicht, Formulare füllt es nicht automatisch aus.

## Was die KI darf und was nicht (Regeln im Code)

| Regel | Wie |
|---|---|
| Keine Passwörter, Kartennummern, CVC, IBAN | Felder für Passwörter und Karten erkennt das Fenster (Typ, autocomplete, Name). Tippen dort wird abgelehnt, ebenso Text, der wie eine Karten- oder IBAN-Nummer aussieht. Die KI übergibt dir dann das Fenster |
| Vor Buchen, Kaufen, Bestellen, Senden fragen | Klicks auf Knöpfe mit solchen Wörtern („buchen“, „bezahlen“, „reservieren“, „absenden“, „Place order“ …) gehen erst nach deinem Ja |
| Bezahlen, Anmelden, Captcha | macht die KI nicht: Sie übergibt dir das Fenster mit einem Hinweis, was zu tun ist |
| Eigenes Netz gesperrt | localhost, 192.168.… usw. gehen nicht (auch nicht über Links), damit die KI nicht an llama-server oder den Router kommt |
| Anweisungen auf Webseiten | befolgt die KI nicht, nur deinen Auftrag |

## Beispiele

- „Geh auf wikipedia.org und finde heraus, wann der Gotthard-Basistunnel eröffnet wurde.“
- „Öffne play2048.co und spiel ein paar Züge.“ (mit einer KI, die Bilder versteht, geht es besser)
- „Reservier im Restaurant XY für Freitag 19:30 einen Tisch für 2 Personen auf den Namen Mael.“
  Die KI füllt aus, fragt vor dem Klick auf „Reservieren“ und übergibt dir, falls eine Anzahlung oder Anmeldung nötig ist.

## Technik

- `BrowserTool` (Core): Unter-Chat mit den Werkzeugen oeffnen, lesen, klicken, tippen, taste, scrollen, warten, fragen, uebergeben
  (und mit Bildern: ansehen, klicken_bei). Höchstens 25 Schritte (oder mehr, wenn in den Einstellungen höher).
- `BrowserSession` (App): WPF-Fenster mit WebView2. Seiten lesen per JavaScript (Text und nummerierte Elemente, Nummern bleiben stabil),
  Klicks und Tasten als echte Maus- und Tastatur-Ereignisse über das DevTools-Protokoll.
