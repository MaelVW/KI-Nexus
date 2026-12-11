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
process.exit(ok ? 0 : 1);
