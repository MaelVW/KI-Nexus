// Prüft den Ranglisten-Kern ohne Netz: node test-rangliste.mjs
import assert from "node:assert/strict";
import { register, submit, leaderboard, canonical, playerId, b64 } from "./rangliste.js";

const mem = new Map();
const store = { get: async (k) => mem.get(k), put: async (k, v) => { mem.set(k, v); } };
const keys = await Promise.all([0, 1, 2].map(() => crypto.subtle.generateKey({ name: "ECDSA", namedCurve: "P-256" }, true, ["sign", "verify"])));
const pubs = await Promise.all(keys.map((k) => crypto.subtle.exportKey("jwk", k.publicKey)));
const ids = await Promise.all(pubs.map(playerId));
assert.equal((await register(store, { name: "Mael", schluessel: pubs[0] })).id, ids[0]);
assert.equal((await register(store, { name: "Luka", schluessel: pubs[1] })).id, ids[1]);
assert.ok((await register(store, { name: "mael", schluessel: pubs[2] })).fehler, "Name gehört schon jemandem");
assert.ok((await register(store, { name: "x", schluessel: pubs[2] })).fehler, "Name zu kurz");
const sign = async (k, e) => b64.encode(await crypto.subtle.sign({ name: "ECDSA", hash: "SHA-256" }, k.privateKey, new TextEncoder().encode(canonical(e))));

const e = { match: "0123456789abcdef", modus: "ranked", spieler: [ids[0], ids[1]], teams: null, platz: [1, 2], pruefsumme: "3ac85ba2", tick: 864 };
e.signaturen = { [ids[0]]: await sign(keys[0], e) };
assert.match((await submit(store, e)).fehler, /Luka/, "Unterschrift fehlt");
e.signaturen[ids[1]] = await sign(keys[1], { ...e, pruefsumme: "ffffffff" });
assert.match((await submit(store, e)).fehler, /Luka/, "andere Prüfsumme unterschrieben");
e.signaturen[ids[1]] = await sign(keys[1], e);
assert.deepEqual(await submit(store, e), { ok: true });
assert.deepEqual(await submit(store, e), { ok: true, schon: true }, "zählt nur einmal");
const board = await leaderboard(store, "ranked", "alle");
assert.equal(board.liste[0].name, "Mael");
assert.equal(board.liste[0].elo, 1016);
assert.equal(board.liste[1].elo, 984);
assert.equal((await leaderboard(store, "ranked", "saison")).liste.length, 2);
assert.equal((await leaderboard(store, "gleich", "alle")).liste.length, 0);
const solo = { ...e, match: "1123456789abcdef", spieler: [ids[0], null] };
assert.match((await submit(store, solo)).fehler, /zwei Menschen/);
console.log("Rangliste: alle Prüfungen ok", board.liste.map((r) => `${r.name} ${r.elo}`).join(", "));
