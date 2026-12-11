// Raum-Kern des Arena-Vermittlungsservers (Bauplan A4). Läuft im Cloudflare Worker (Durable Object) und im Node-Server (Docker).
// Der Server leitet nur weiter und speichert nichts: Der Host eines Raums bekommt die Nachrichten der Spieler mit Absender,
// Spieler bekommen, was der Host ihnen schickt. Gleiche Form wie im Heimnetz (ArenaNetwork in KI-Nexus).
//
// Verbindung: WebSocket auf /raum/<CODE>?rolle=host|spieler
// Host schickt:   { "an": "p1" | "alle", "nachricht": {…} }
// Host bekommt:   { "von": "p1", "nachricht": {…} }   (bei Trennung nachricht = { "typ": "weg" })
// Spieler schickt: {…} (geht an den Host)       Spieler bekommt: {…} (vom Host)

export const MAX_SPIELER = 3; // plus Host = 4
export const MAX_NACHRICHT = 64 * 1024;
export const MAX_PRO_SEKUNDE = 120; // Nachrichten pro Verbindung (Lockstep braucht etwa 25)
const CODE = /^[A-HJ-NP-Z2-9]{6}$/;

/** Raum-Codes: 6 Zeichen ohne Verwechsler (kein I, O, 0, 1). */
export const isCode = (code) => CODE.test(code);

/**
 * Ein Raum. Verbindungen sind Objekte mit send(text) und close(code, grund).
 * Der Rahmen (Worker oder Node) ruft join, message und leave auf.
 */
export class Raum {
  constructor() {
    this.host = null;
    this.spieler = new Map(); // id -> verbindung
    this.next = 1;
    this.counts = new Map(); // verbindung -> {sekunde, anzahl}
  }

  /** Neue Verbindung. Gibt die Id zurück oder null (dann wurde sie geschlossen). */
  join(conn, rolle) {
    if (rolle === "host") {
      if (this.host) { conn.close(4001, "Diesen Raum gibt es schon."); return null; }
      this.host = conn;
      return "host";
    }
    if (!this.host) { conn.close(4004, "Kein Raum mit diesem Code."); return null; }
    if (this.spieler.size >= MAX_SPIELER) { conn.close(4003, "Der Raum ist voll."); return null; }
    const id = `p${this.next++}`;
    this.spieler.set(id, conn);
    return id;
  }

  /** Nachricht (Text) von Verbindung id. */
  message(id, conn, text, now = Date.now()) {
    if (typeof text !== "string" || text.length > MAX_NACHRICHT) { conn.close(4009, "Nachricht zu gross."); return; }
    if (!this.allow(conn, now)) { conn.close(4008, "Zu viele Nachrichten."); return; }
    let data;
    try { data = JSON.parse(text); } catch { return; }
    if (!data || typeof data !== "object") return;
    if (id === "host") {
      const out = JSON.stringify(data.nachricht ?? {});
      if (data.an === "alle") for (const c of this.spieler.values()) safeSend(c, out);
      else if (this.spieler.has(data.an)) safeSend(this.spieler.get(data.an), out);
    } else if (this.host) {
      safeSend(this.host, JSON.stringify({ von: id, nachricht: data }));
    }
  }

  /** Verbindung zu. Geht der Host, ist der Raum für alle zu. */
  leave(id) {
    if (id === "host") {
      this.host = null;
      for (const c of this.spieler.values()) c.close(4010, "Der Host hat den Raum geschlossen.");
      this.spieler.clear();
    } else if (this.spieler.delete(id) && this.host) {
      safeSend(this.host, JSON.stringify({ von: id, nachricht: { typ: "weg" } }));
    }
  }

  get leer() {
    return !this.host && this.spieler.size === 0;
  }

  allow(conn, now) {
    const sekunde = Math.floor(now / 1000);
    const c = this.counts.get(conn) ?? { sekunde, anzahl: 0 };
    if (c.sekunde !== sekunde) { c.sekunde = sekunde; c.anzahl = 0; }
    c.anzahl++;
    this.counts.set(conn, c);
    return c.anzahl <= MAX_PRO_SEKUNDE;
  }
}

function safeSend(conn, text) {
  try { conn.send(text); } catch { /* Verbindung schon zu */ }
}
