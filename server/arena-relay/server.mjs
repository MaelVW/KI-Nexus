// Arena-Vermittlungsserver für den eigenen Server (Docker auf Unraid), Bauplan A4.
// Gleicher Raum-Kern wie der Cloudflare Worker. Port aus PORT (Standard 8080). Nur Weiterleiten, nichts wird gespeichert.
import http from "node:http";
import { WebSocketServer } from "ws";
import { Raum, isCode, MAX_NACHRICHT } from "./raum.js";

const port = Number(process.env.PORT ?? 8080);
const raeume = new Map();
const server = http.createServer((req, res) => {
  res.writeHead(200, { "content-type": "text/plain; charset=utf-8" });
  res.end(`KI-Nexus Arena-Server läuft. Räume: ${raeume.size}\n`);
});
const wss = new WebSocketServer({ noServer: true, maxPayload: MAX_NACHRICHT });

server.on("upgrade", (req, socket, head) => {
  const url = new URL(req.url, "http://x");
  const m = url.pathname.match(/^\/raum\/([A-Za-z0-9]{6})$/);
  const code = m?.[1].toUpperCase();
  if (!code || !isCode(code)) { socket.destroy(); return; }
  wss.handleUpgrade(req, socket, head, (ws) => {
    const raum = raeume.get(code) ?? new Raum();
    raeume.set(code, raum);
    const conn = { send: (t) => ws.send(t), close: (c, r) => ws.close(c, r) };
    const id = raum.join(conn, url.searchParams.get("rolle") === "host" ? "host" : "spieler");
    if (!id) { if (raum.leer) raeume.delete(code); return; }
    ws.on("message", (data, isBinary) => raum.message(id, conn, isBinary ? "" : data.toString("utf8")));
    ws.on("close", () => { raum.leave(id); if (raum.leer) raeume.delete(code); });
    ws.on("error", () => ws.close());
  });
});

server.listen(port, () => console.log(`Arena-Server auf Port ${port}`));
