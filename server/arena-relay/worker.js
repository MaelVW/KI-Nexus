// Cloudflare Worker für die Arena (Bauplan A4). Jeder Raum-Code ist ein eigenes Durable Object,
// so landen Host und Spieler eines Raums immer im selben Objekt. Nur Weiterleiten, nichts wird gespeichert.
// Hochladen: siehe README.md in diesem Ordner (npx wrangler deploy).
import { Raum, isCode } from "./raum.js";
import { handleApi } from "./rangliste.js";

const CORS = { "access-control-allow-origin": "*", "access-control-allow-headers": "content-type", "access-control-allow-methods": "GET, POST" };

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    // Rangliste (A5): ein einziges Durable Object mit Speicher für alle.
    if (url.pathname.startsWith("/api/")) {
      if (request.method === "OPTIONS") return new Response(null, { headers: CORS });
      return env.RANGLISTE.get(env.RANGLISTE.idFromName("global")).fetch(request);
    }
    const match = url.pathname.match(/^\/raum\/([A-Za-z0-9]{6})$/);
    if (!match) return new Response("KI-Nexus Arena-Server läuft.", { headers: { "content-type": "text/plain; charset=utf-8" } });
    const code = match[1].toUpperCase();
    if (!isCode(code)) return new Response("Ungültiger Code.", { status: 400 });
    if (request.headers.get("Upgrade") !== "websocket") return new Response("WebSocket erwartet.", { status: 426 });
    return env.RAUM.get(env.RAUM.idFromName(code)).fetch(request);
  },
};

export class RaumObjekt {
  constructor() {
    this.raum = new Raum();
  }

  async fetch(request) {
    const rolle = new URL(request.url).searchParams.get("rolle") === "host" ? "host" : "spieler";
    const [client, server] = Object.values(new WebSocketPair());
    server.accept();
    const conn = { send: (t) => server.send(t), close: (c, r) => server.close(c, r) };
    const id = this.raum.join(conn, rolle);
    if (id) {
      server.addEventListener("message", (e) => this.raum.message(id, conn, typeof e.data === "string" ? e.data : ""));
      server.addEventListener("close", () => this.raum.leave(id));
      server.addEventListener("error", () => this.raum.leave(id));
    }
    return new Response(null, { status: 101, webSocket: client });
  }
}

export class RanglisteObjekt {
  constructor(ctx) {
    this.store = { get: (k) => ctx.storage.get(k), put: (k, v) => ctx.storage.put(k, v) };
  }

  async fetch(request) {
    const url = new URL(request.url);
    let body = null;
    if (request.method === "POST") {
      const text = await request.text();
      if (text.length > 16 * 1024) return Response.json({ fehler: "Zu gross." }, { status: 413, headers: CORS });
      try { body = JSON.parse(text); } catch { return Response.json({ fehler: "Kein JSON." }, { status: 400, headers: CORS }); }
    }
    const result = await handleApi(this.store, request.method, url.pathname, url.searchParams, body);
    return Response.json(result, { status: result.fehler ? 400 : 200, headers: CORS });
  }
}
