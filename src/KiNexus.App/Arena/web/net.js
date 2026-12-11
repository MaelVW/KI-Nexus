// Netzspiel (Bauplan A3): Lockstep mit Host. Alle rechnen denselben deterministischen Kampf.
// Übers Netz gehen nur Eingaben (KI-Taktik, Mensch), der Takt und Prüfsummen. Der Host plant jede Eingabe für einen festen Tick ein:
// Erst wenn ein Spieler den Takt bis Tick X hat, rechnet er bis X. So kommen bei allen die Eingaben am selben Tick an.
// Kein Zugriff auf three.js oder das Netz selbst: send() gibt die Nachricht weiter (in der App über C#, im Test direkt).

/** So viele Ticks liegt eine Eingabe in der Zukunft (8 Ticks = 133 ms). */
export const DELAY = 8;
/** Alle so viele Ticks schickt der Host den Takt. */
export const TAKT_EVERY = 3;
/** So weit darf der Host vor dem langsamsten Spieler sein. */
export const MAX_LEAD = 30;

/** Kurzer Fingerabdruck (FNV-1a) z.B. des Katalogs: alle müssen dieselbe Version haben. */
export function fingerprint(text) {
  let h = 0x811c9dc5;
  for (let i = 0; i < text.length; i++) {
    h ^= text.charCodeAt(i);
    h = Math.imul(h, 0x01000193) >>> 0;
  }
  return h.toString(16).padStart(8, "0");
}

export class LockstepHost {
  /**
   * @param match laufender Kampf (sim.js)
   * @param send (an, nachricht): an = Spieler-Id oder "alle"
   * @param owners Map Bot-Index → Spieler-Id ("host" für eigene und einfache Bots)
   * @param players Ids der verbundenen Spieler (ohne Host)
   */
  constructor(match, send, owners, players) {
    this.match = match;
    this.send = send;
    this.owners = owners;
    this.announced = DELAY;
    this.batch = [];
    this.stand = Object.fromEntries(players.map((p) => [p, 0]));
    this.error = null;
    this.send("alle", { typ: "takt", bis: this.announced, eingaben: [] });
  }

  /** Eingabe für einen Bot: vom Host selbst oder (geprüft) von dem Spieler, dem der Bot gehört. */
  input(from, bot, input) {
    if (this.owners[bot] !== from || this.match.over) return;
    const tick = Math.max(this.match.tick + DELAY, this.announced + 1);
    const before = this.match.pending.length;
    this.match.queueInput(tick, bot, input);
    if (this.match.pending.length > before) this.batch.push(this.match.pending.at(-1));
  }

  onMessage(from, msg) {
    if (msg.typ === "eingabe") this.input(from, msg.bot, msg.input ?? {});
    else if (msg.typ === "stand" && from in this.stand) this.stand[from] = Math.max(this.stand[from], msg.tick | 0);
    else if (msg.typ === "pruefsumme") this.compare(from, msg.index | 0, String(msg.wert));
    else if (msg.typ === "weg" && from in this.stand) this.abort(`Spieler ${from} hat die Verbindung verloren.`);
  }

  compare(from, index, value) {
    const own = this.match.checksums[index];
    if (own !== undefined && own !== value) this.abort(`Abweichung bei Spieler ${from} (Sekunde ${index + 1}). Der Kampf ist ungültig.`);
  }

  abort(reason) {
    if (this.error) return;
    this.error = reason;
    this.send("alle", { typ: "abbruch", grund: reason });
  }

  /** Darf der Host einen Schritt rechnen? Nicht zu weit vor dem langsamsten Spieler. */
  canStep() {
    if (this.error || this.match.over) return false;
    const slowest = Math.min(Infinity, ...Object.values(this.stand));
    return this.match.tick < this.announced && (slowest === Infinity || this.match.tick < slowest + MAX_LEAD);
  }

  afterStep() {
    if (this.match.tick % TAKT_EVERY === 0 || this.match.over) {
      this.announced = this.match.tick + DELAY;
      this.send("alle", { typ: "takt", bis: this.announced, eingaben: this.batch });
      this.batch = [];
    }
  }
}

export class LockstepClient {
  /** @param send (nachricht) an den Host */
  constructor(match, send) {
    this.match = match;
    this.send = send;
    this.bis = 0;
    this.sentChecksums = 0;
    this.error = null;
  }

  onMessage(msg) {
    if (msg.typ === "takt") {
      for (const e of msg.eingaben ?? []) this.match.queueInput(e.tick, e.bot, e.input);
      this.bis = Math.max(this.bis, msg.bis | 0);
    } else if (msg.typ === "abbruch") {
      this.error = String(msg.grund ?? "Abgebrochen.");
    }
  }

  input(bot, input) {
    this.send({ typ: "eingabe", bot, input });
  }

  canStep() {
    return !this.error && !this.match.over && this.match.tick < this.bis;
  }

  afterStep() {
    if (this.match.tick % 30 === 0 || this.match.over) this.send({ typ: "stand", tick: this.match.tick });
    while (this.sentChecksums < this.match.checksums.length) {
      this.send({ typ: "pruefsumme", index: this.sentChecksums, wert: this.match.checksums[this.sentChecksums] });
      this.sentChecksums++;
    }
  }
}
