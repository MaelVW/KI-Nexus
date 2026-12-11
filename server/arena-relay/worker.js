// Cloudflare Worker für die Arena (Bauplan A4). Jeder Raum-Code ist ein eigenes Durable Object,
// so landen Host und Spieler eines Raums immer im selben Objekt. Nur Weiterleiten, nichts wird gespeichert.
// Hochladen: siehe README.md in diesem Ordner (npx wrangler deploy).
import { Raum, isCode } from "./raum.js";

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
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
