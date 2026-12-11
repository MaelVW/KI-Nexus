// Prüft die Arena-Simulation: Vorlagen-Bots bauen, jeden Seed zweimal kämpfen lassen, beide Läufe müssen gleich sein.
// Aufruf: node scripts/arena-pruefen.mjs [seed] [alle]   (alle = alle Vorlagen jeder gegen jeden)
import { readFileSync } from "node:fs";
import { fileURLToPath, pathToFileURL } from "node:url";
const web = fileURLToPath(new URL("../src/KiNexus.App/Arena/web/", import.meta.url));
const RAPIER = (await import(pathToFileURL(web + "lib/rapier.mjs"))).default;
await RAPIER.init();
const { runHeadless } = await import(pathToFileURL(web + "sim.js"));
const { compile, VORLAGEN } = await import(pathToFileURL(web + "katalog.js"));
const katalog = JSON.parse(readFileSync(web + "katalog.json", "utf8"));
const specs = (process.argv[3] === "alle" ? VORLAGEN : VORLAGEN.slice(0, 2)).map((v) => {
  const c = compile(v, katalog, "gleich");
  if (c.fehler.length) throw new Error(v.name + ": " + c.fehler.join("; "));
  console.log(`${v.name}: ${c.punkte} Punkte, ${c.masse} kg`);
  return c.spec;
});
let ok = true;
const seeds = process.argv[2] ? [Number(process.argv[2])] : [1, 2, 3, 42, 777, 2026];
for (const seed of seeds) {
  const a = runHeadless(RAPIER, specs, seed), b = runHeadless(RAPIER, specs, seed);
  const same = JSON.stringify(a) === JSON.stringify(b);
  ok &&= same;
  console.log(seed, a.result.winner, a.result.how, (a.result.tick / 60).toFixed(1) + " s", a.result.out.join("; "), same ? "gleich" : "VERSCHIEDEN", a.checksums.at(-1));
}
// A2: Eingaben (KI-Taktik, Mensch) mitschreiben und als Replay abspielen: muss genau gleich enden.
{
  const { Match } = await import(pathToFileURL(web + "sim.js"));
  const live = new Match(RAPIER, specs, 99);
  const plan = [[30, 0, { art: "taktik", taktik: "umkreisen", tempo: 0.8 }], [200, 1, { art: "mensch", fahren: 1, drehen: 0.3, feuer: true }],
    [400, 0, { art: "taktik", taktik: "angreifen", tempo: 1 }], [700, 1, { art: "regeln" }]];
  while (!live.over) {
    for (const [t, b, input] of plan) if (t === live.tick) live.queueInput(t, b, input);
    live.step();
  }
  const replay = runHeadless(RAPIER, specs, 99, live.inputs);
  const same = replay.checksums.at(-1) === live.checksums.at(-1) && replay.result.tick === live.result.tick;
  ok &&= same;
  console.log("Eingaben-Replay:", live.inputs.length, "Eingaben", (live.result.tick / 60).toFixed(1) + " s", same ? "gleich" : "VERSCHIEDEN", live.checksums.at(-1));
  live.free();
}
// A3: Netzspiel im Kleinen. Host und Spieler tauschen Nachrichten mit Verzögerung (2 bis 9 Bilder) aus;
// beide geben Eingaben. Am Ende müssen beide Kämpfe genau gleich sein, ohne Abbruch.
{
  const { Match } = await import(pathToFileURL(web + "sim.js"));
  const { LockstepHost, LockstepClient } = await import(pathToFileURL(web + "net.js"));
  const toClient = [], toHost = [];
  let frame = 0;
  const lag = () => 2 + ((frame * 7) % 8);
  const hostMatch = new Match(RAPIER, specs, 4242), clientMatch = new Match(RAPIER, specs, 4242);
  const host = new LockstepHost(hostMatch, (an, msg) => toClient.push({ at: frame + lag(), msg: JSON.parse(JSON.stringify(msg)) }), { 0: "host", 1: "p1" }, ["p1"]);
  const client = new LockstepClient(clientMatch, (msg) => toHost.push({ at: frame + lag(), msg: JSON.parse(JSON.stringify(msg)) }));
  while ((!hostMatch.over || !clientMatch.over) && frame < 20000 && !host.error && !client.error) {
    frame++;
    while (toClient.length && toClient[0].at <= frame) client.onMessage(toClient.shift().msg);
    while (toHost.length && toHost[0].at <= frame) host.onMessage("p1", toHost.shift().msg);
    if (frame === 40) host.input("host", 0, { art: "mensch", fahren: 1, drehen: 0.5, feuer: true });
    if (frame === 90) client.input(1, { art: "taktik", taktik: "umkreisen", tempo: 0.7 });
    if (frame === 300) client.input(1, { art: "regeln" });
    if (frame === 500) host.input("p1", 1, { art: "mensch", fahren: -1 }); // fremder Bot: muss ignoriert werden
    for (let k = 0; k < 2 && host.canStep(); k++) { hostMatch.step(); host.afterStep(); }
    for (let k = 0; k < 3 && client.canStep(); k++) { clientMatch.step(); client.afterStep(); }
  }
  const same = hostMatch.checksums.at(-1) === clientMatch.checksums.at(-1) && hostMatch.result?.tick === clientMatch.result?.tick && !host.error && !client.error;
  ok &&= same;
  console.log("Netzspiel:", hostMatch.inputs.length, "Eingaben", (hostMatch.tick / 60).toFixed(1) + " s", same ? "gleich" : "VERSCHIEDEN", hostMatch.checksums.at(-1), clientMatch.checksums.at(-1), host.error ?? client.error ?? "");
  hostMatch.free(); clientMatch.free();
}
process.exit(ok ? 0 : 1);
