import { readFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';
// Prüft, ob die Arena-Simulation deterministisch ist: jeder Seed zweimal, beide Läufe müssen gleich sein.
// Aufruf: node scripts/arena-pruefen.mjs [seed]
import { fileURLToPath } from "node:url";
const web = fileURLToPath(new URL("../src/KiNexus.App/Arena/web", import.meta.url));
process.argv[3] = process.argv[2];
const RAPIER = (await import(pathToFileURL(web + '/lib/rapier.mjs'))).default;
await RAPIER.init();
const { runHeadless } = await import(pathToFileURL(web + '/sim.js'));
const bots = JSON.parse(readFileSync(web + '/bots.json', 'utf8'));
for (const seed of (process.argv[3] ? [Number(process.argv[3])] : [1, 2, 3, 42, 777])) {
  const a = runHeadless(RAPIER, bots, seed), b = runHeadless(RAPIER, bots, seed);
  const same = JSON.stringify(a) === JSON.stringify(b);
  console.log(seed, a.result.winner, a.result.how, (a.result.tick / 60).toFixed(1) + 's', 'Treffer', a.events, a.result.out.join(';'), 'gleich:', same, a.checksums.at(-1));
}
