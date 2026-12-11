// Spieler-Identität für die Rangliste (Bauplan A5): ein Schlüsselpaar (ECDSA P-256) pro PC, kein Passwort.
// Der private Schlüssel bleibt im Arena-Profil von KI-Nexus (data\arena\webview). Wer ihn verliert, fängt mit neuer Id an.
// canonical() und playerId() müssen genau gleich rechnen wie server/arena-relay/rangliste.js.

const STORAGE = "arenaSchluessel";

export const b64 = (bytes) => btoa(String.fromCharCode(...new Uint8Array(bytes)));

export async function playerId(jwk) {
  const hash = new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(`${jwk.x}.${jwk.y}`)));
  return [...hash.slice(0, 8)].map((b) => b.toString(16).padStart(2, "0")).join("");
}

export function canonical(e) {
  return JSON.stringify({
    v: 1, match: e.match, modus: e.modus, spieler: e.spieler, teams: e.teams ?? null, platz: e.platz, pruefsumme: e.pruefsumme, tick: e.tick,
  });
}

/** Lädt oder erzeugt das Schlüsselpaar. */
export async function identity() {
  let saved = null;
  try { saved = JSON.parse(localStorage.getItem(STORAGE) ?? "null"); } catch { saved = null; }
  if (!saved?.priv || !saved?.pub) {
    const pair = await crypto.subtle.generateKey({ name: "ECDSA", namedCurve: "P-256" }, true, ["sign", "verify"]);
    saved = { priv: await crypto.subtle.exportKey("jwk", pair.privateKey), pub: await crypto.subtle.exportKey("jwk", pair.publicKey) };
    localStorage.setItem(STORAGE, JSON.stringify(saved));
  }
  const pub = { kty: "EC", crv: "P-256", x: saved.pub.x, y: saved.pub.y };
  const key = await crypto.subtle.importKey("jwk", saved.priv, { name: "ECDSA", namedCurve: "P-256" }, false, ["sign"]);
  return {
    id: await playerId(pub),
    pub,
    sign: async (text) => b64(await crypto.subtle.sign({ name: "ECDSA", hash: "SHA-256" }, key, new TextEncoder().encode(text))),
  };
}

/** Zufällige Match-Id (16 Hex-Zeichen). Nur für die Rangliste, nie im Kampf. */
export function matchId() {
  return [...crypto.getRandomValues(new Uint8Array(8))].map((b) => b.toString(16).padStart(2, "0")).join("");
}
