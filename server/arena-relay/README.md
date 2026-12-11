# Arena-Server (Bauplan A4)

Vermittlungsserver für das Internet-Spiel der KI-Nexus-Arena. Er **leitet nur weiter** (Raum-Code → Host ↔ Spieler) und speichert nichts.
Gerechnet wird der Kampf auf jedem PC selbst (Lockstep, siehe `docs/28-Arena.md`). Zwei Wege, gleicher Raum-Kern (`raum.js`):

| Weg | Dateien | Wofür |
|---|---|---|
| Cloudflare Worker | `worker.js`, `wrangler.toml` | Erste Wahl: gratis, weltweit erreichbar |
| Docker (Unraid) | `server.mjs`, `Dockerfile`, `package.json` | Ersatz, falls Cloudflare nicht geht |

In KI-Nexus: **Einstellungen → Tools im Chat → Arena: Server fürs Internet-Spiel**, eine Adresse pro Zeile (zuerst Cloudflare, dann Unraid).
KI-Nexus probiert sie der Reihe nach. Wer beitritt, muss dieselben Server eingetragen haben.

## Cloudflare Worker hochladen

Einmalig ein Cloudflare-Konto (gratis). Dann in diesem Ordner:

```powershell
npx wrangler login
npx wrangler deploy
```

`wrangler` wird dabei von npm geholt (einmalig, einige MB). Am Ende steht die Adresse `https://battlebot-fight.<subdomain>.workers.dev`.
Maels Worker: `https://battlebot-fight.kinexus-arena-relay.workers.dev` (11.12.2026). Neues Hochladen nach Änderungen: wieder `npx wrangler deploy`.
Die Subdomain (Teil vor `.workers.dev`) ändert man im Cloudflare-Dashboard unter Workers & Pages → Einstellungen; danach die Adresse in KI-Nexus anpassen.
Prüfen: Die Adresse im Browser öffnen, es erscheint „KI-Nexus Arena-Server läuft.“

## Docker auf Unraid

Ordner `server/arena-relay` auf den Unraid-Server kopieren, dann im Terminal von Unraid:

```bash
docker build -t kinexus-arena .
docker run -d --name kinexus-arena --restart unless-stopped -p 8080:8080 -v /mnt/user/appdata/kinexus-arena:/app/daten kinexus-arena
```

Adresse in KI-Nexus: `http://<unraid-ip>:8080` (im Heimnetz). Für Freunde von aussen braucht es eine Portweiterleitung oder einen Tunnel
(z.B. Cloudflare Tunnel oder Tailscale Funnel) mit `https://…`; dann die https-Adresse eintragen.

## Lokal testen

```powershell
npm install
$env:PORT=8099; node server.mjs
node test-raum.mjs
```

Dann in KI-Nexus `http://127.0.0.1:8099` eintragen, „Im Internet eröffnen“, und mit dem Code den Test-Gast starten:
`node scripts\arena-testgast.mjs http://127.0.0.1:8099 <CODE> 2`.

## Rangliste (A5)

`/api/spieler` (anmelden), `/api/ergebnis` (unterschriebenes Ergebnis), `/api/rangliste?modus=gleich|ranked&zeit=saison|alle`.
Im Worker liegt alles in einem Durable Object mit Speicher (`RanglisteObjekt`), im Docker-Container in `/app/daten/rangliste.json`
(als Volume einbinden, z.B. `-v /mnt/user/appdata/kinexus-arena:/app/daten`). Prüfen: `node test-rangliste.mjs`.

## Grenzen (Schutz)

Höchstens 4 Spieler pro Raum, Nachrichten höchstens 64 KB, höchstens 120 Nachrichten pro Sekunde und Verbindung.
Codes: 6 Zeichen ohne Verwechsler. Geht der Host, ist der Raum für alle zu.
