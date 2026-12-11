// Ranglisten-Kern (Bauplan A5). Läuft im Cloudflare Worker (Durable Object) und im Node-Server (Docker).
// Spieler haben kein Passwort, sondern ein Schlüsselpaar (ECDSA P-256), das KI-Nexus auf ihrem PC erzeugt.
// Ein Ergebnis zählt nur, wenn ALLE beteiligten Menschen es unterschrieben haben (gleicher Text, gleiche Prüfsumme).
// Elo: Start 1000, K = 32, jeder gegen jeden paarweise (Team-Kollegen zählen nicht gegeneinander).
// Ranglisten: modus "gleich" (Gleiches Modell) oder "ranked", zeit "saison" (Monat) oder "alle".
// store: { get(key) → Promise<value|undefined>, put(key, value) → Promise }

export const START = 1000;
export const K = 32;
const NAME = /^[\p{L}\p{N} _-]{3,20}$/u;

const b64 = {
  encode: (bytes) => btoa(String.fromCharCode(...new Uint8Array(bytes))),
  decode: (text) => Uint8Array.from(atob(text), (c) => c.charCodeAt(0)),
};

/** Spieler-Id aus dem öffentlichen Schlüssel: die ersten 16 Zeichen von SHA-256 (hex). */
export async function playerId(jwk) {
  const data = new TextEncoder().encode(`${jwk.x}.${jwk.y}`);
  const hash = new Uint8Array(await crypto.subtle.digest("SHA-256", data));
  return [...hash.slice(0, 8)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

const validKey = (k) => k && k.kty === "EC" && k.crv === "P-256" && typeof k.x === "string" && typeof k.y === "string" && k.x.length < 100 && k.y.length < 100;

/** Spieler anmelden (oder Namen bestätigen). Ein Name gehört dem ersten Schlüssel. */
export async function register(store, body) {
  const name = String(body?.name ?? "").trim();
  if (!NAME.test(name)) return { fehler: "Name: 3 bis 20 Zeichen (Buchstaben, Zahlen, Leerzeichen, - und _)." };
  if (!validKey(body?.schluessel)) return { fehler: "Ungültiger Schlüssel." };
  const schluessel = { kty: "EC", crv: "P-256", x: body.schluessel.x, y: body.schluessel.y };
  const id = await playerId(schluessel);
  const owner = await store.get(`name:${name.toLowerCase()}`);
  if (owner && owner !== id) return { fehler: `Den Namen „${name}“ hat schon jemand.` };
  const old = await store.get(`spieler:${id}`);
  if (old && old.name.toLowerCase() !== name.toLowerCase()) await store.put(`name:${old.name.toLowerCase()}`, null);
  await store.put(`name:${name.toLowerCase()}`, id);
  await store.put(`spieler:${id}`, { name, schluessel, seit: old?.seit ?? Date.now() });
  return { id, name };
}

/** Der Text, den alle unterschreiben. Feste Reihenfolge der Felder. */
export function canonical(e) {
  return JSON.stringify({
    v: 1, match: e.match, modus: e.modus, spieler: e.spieler, teams: e.teams ?? null, platz: e.platz, pruefsumme: e.pruefsumme, tick: e.tick,
  });
}

async function verify(jwk, text, signature) {
  try {
    const key = await crypto.subtle.importKey("jwk", { ...jwk, ext: true }, { name: "ECDSA", namedCurve: "P-256" }, false, ["verify"]);
    return await crypto.subtle.verify({ name: "ECDSA", hash: "SHA-256" }, key, b64.decode(signature), new TextEncoder().encode(text));
  } catch {
    return false;
  }
}

/** Saison = Kalendermonat (UTC), z.B. "2026-12". */
export const season = (now) => new Date(now).toISOString().slice(0, 7);

/** Ergebnis eintragen. Gibt {ok} oder {fehler} zurück. Jedes Match zählt nur einmal. */
export async function submit(store, e, now = Date.now()) {
  if (!e || typeof e !== "object") return { fehler: "Kein Ergebnis." };
  if (!/^[0-9a-f]{16}$/.test(e.match ?? "")) return { fehler: "Ungültige Match-Id." };
  if (!["gleich", "ranked"].includes(e.modus)) return { fehler: "Ungültiger Modus." };
  if (!Array.isArray(e.spieler) || !Array.isArray(e.platz) || e.spieler.length !== e.platz.length || e.spieler.length > 4) return { fehler: "Ungültige Aufstellung." };
  const humans = e.spieler.filter((p) => p);
  if (new Set(humans).size !== humans.length) return { fehler: "Ein Spieler darf nur einen Bot haben." };
  if (humans.length < 2) return { fehler: "Für die Rangliste braucht es mindestens zwei Menschen." };
  if (await store.get(`ergebnis:${e.match}`)) return { ok: true, schon: true };
  const text = canonical(e);
  const players = {};
  for (const id of humans) {
    const p = await store.get(`spieler:${id}`);
    if (!p) return { fehler: `Spieler ${id} ist nicht angemeldet.` };
    if (!(await verify(p.schluessel, text, e.signaturen?.[id] ?? ""))) return { fehler: `Unterschrift von ${p.name} fehlt oder stimmt nicht.` };
    players[id] = p;
  }

  for (const scope of [`${e.modus}:alle`, `${e.modus}:${season(now)}`]) {
    const table = (await store.get(`rating:${scope}`)) ?? {};
    const rating = (id) => table[id]?.elo ?? START;
    const delta = Object.fromEntries(humans.map((id) => [id, 0]));
    const entries = e.spieler.map((id, i) => ({ id, i })).filter((x) => x.id);
    for (const a of entries) {
      for (const b of entries) {
        if (a === b || (e.teams && e.teams[a.i] === e.teams[b.i])) continue;
        const expected = 1 / (1 + 10 ** ((rating(b.id) - rating(a.id)) / 400));
        const score = e.platz[a.i] < e.platz[b.i] ? 1 : e.platz[a.i] === e.platz[b.i] ? 0.5 : 0;
        delta[a.id] += (K / Math.max(1, entries.length - 1)) * (score - expected);
      }
    }
    for (const { id, i } of entries) {
      const old = table[id] ?? { elo: START, spiele: 0, siege: 0 };
      table[id] = { elo: Math.round((old.elo + delta[id]) * 10) / 10, spiele: old.spiele + 1, siege: old.siege + (e.platz[i] === 1 ? 1 : 0) };
    }
    await store.put(`rating:${scope}`, table);
  }
  await store.put(`ergebnis:${e.match}`, { zeit: now });
  return { ok: true };
}

/** Rangliste: die besten 50. */
export async function leaderboard(store, modus, zeit, now = Date.now()) {
  if (!["gleich", "ranked"].includes(modus)) return { fehler: "Ungültiger Modus." };
  const scope = zeit === "alle" ? `${modus}:alle` : `${modus}:${season(now)}`;
  const table = (await store.get(`rating:${scope}`)) ?? {};
  const rows = [];
  for (const [id, r] of Object.entries(table)) {
    const p = await store.get(`spieler:${id}`);
    rows.push({ id, name: p?.name ?? "?", ...r });
  }
  rows.sort((a, b) => b.elo - a.elo);
  return { modus, zeit: zeit === "alle" ? "alle" : season(now), liste: rows.slice(0, 50) };
}

/** HTTP-Teil für beide Server: /api/spieler (POST), /api/ergebnis (POST), /api/rangliste (GET). */
export async function handleApi(store, method, path, query, body) {
  if (method === "POST" && path === "/api/spieler") return register(store, body);
  if (method === "POST" && path === "/api/ergebnis") return submit(store, body);
  if (method === "GET" && path === "/api/rangliste") return leaderboard(store, query.get("modus"), query.get("zeit"));
  return { fehler: "Unbekannt." };
}

export { b64 };
