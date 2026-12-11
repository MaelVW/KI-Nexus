// Arena-Vermittlungsserver für den eigenen Server (Docker auf Unraid), Bauplan A4.
// Gleicher Raum-Kern wie der Cloudflare Worker. Port aus PORT (Standard 8080). Nur Weiterleiten, nichts wird gespeichert.
import http from "node:http";
import { WebSocketServer } from "ws";
import { Raum, isCode, MAX_NACHRICHT } from "./raum.js";
import { handleApi } from "./rangliste.js";
import { existsSync, mkdirSync, readFileSync, renameSync, writeFileSync } from "node:fs";

// Rangliste (A5): eine JSON-Datei im Ordner DATA_DIR (im Docker-Container /app/daten, als Volume einbinden).
const dataDir = process.env.DATA_DIR ?? "./daten";
mkdirSync(dataDir, { recursive: true });
const file = `${dataDir}/rangliste.json`;
const data = existsSync(file) ? JSON.parse(readFileSync(file, "utf8")) : {};
const store = {
  get: async (k) => data[k] ?? undefined,
  put: async (k, v) => { data[k] = v; writeFileSync(file + ".neu", JSON.stringify(data)); renameSync(file + ".neu", file); },
};
const CORS = { "access-control-allow-origin": "*", "access-control-allow-headers": "content-type", "access-control-allow-methods": "GET, POST" };

const port = Number(process.env.PORT ?? 8080);
const raeume = new Map();
const server = http.createServer((req, res) => {
  const url = new URL(req.url, "http://x");
  if (!url.pathname.startsWith("/api/")) {
    res.writeHead(200, { "content-type": "text/plain; charset=utf-8" });
    res.end(`KI-Nexus Arena-Server läuft. Räume: ${raeume.size}\n`);
    return;
  }
  if (req.method === "OPTIONS") { res.writeHead(204, CORS); res.end(); return; }
  let text = "";
  req.on("data", (c) => { text += c; if (text.length > 16 * 1024) req.destroy(); });
  req.on("end", async () => {
    let body = null;
    try { body = req.method === "POST" ? JSON.parse(text) : null; } catch { body = null; }
    const result = await handleApi(store, req.method, url.pathname, url.searchParams, body);
    res.writeHead(result.fehler ? 400 : 200, { "content-type": "application/json; charset=utf-8", ...CORS });
    res.end(JSON.stringify(result));
  });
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
