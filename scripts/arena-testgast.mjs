// Test-Gast für das Arena-Netzspiel (Bauplan A3): spielt wie ein zweiter PC mit, ohne Bild.
// Tritt einem Raum bei, schickt einen einfachen Bot, rechnet den Kampf im Lockstep mit und meldet Prüfsummen.
// Aufruf Heimnetz:  node scripts/arena-testgast.mjs [adresse] [port] [vorlage-nummer]
//   Beispiel (Raum in KI-Nexus auf diesem PC eröffnen, dann): node scripts/arena-testgast.mjs 127.0.0.1 47821 2
// Aufruf Internet:  node scripts/arena-testgast.mjs <server> <raum-code> [vorlage-nummer]
//   Beispiel: node scripts/arena-testgast.mjs http://127.0.0.1:8099 K7F2QX 2
import { readFileSync } from "node:fs";
import net from "node:net";
import { fileURLToPath, pathToFileURL } from "node:url";

const web = fileURLToPath(new URL("../src/KiNexus.App/Arena/web/", import.meta.url));
const RAPIER = (await import(pathToFileURL(web + "lib/rapier.mjs"))).default;
await RAPIER.init();
const { Match } = await import(pathToFileURL(web + "sim.js"));
const { compile, VORLAGEN } = await import(pathToFileURL(web + "katalog.js"));
const { LockstepClient, fingerprint } = await import(pathToFileURL(web + "net.js"));
const katalog = JSON.parse(readFileSync(web + "katalog.json", "utf8"));

const [address = "127.0.0.1", port = "47821", vorlage = "2"] = process.argv.slice(2);
const relay = /^(https?|wss?):\/\//.test(address);
let match = null, lockstep = null, timer = null, buffer = "", send, end;
const hello = () => {
  console.log(`Verbunden mit ${address} ${port}`);
  send({ typ: "hallo", name: "Testgast", version: fingerprint(JSON.stringify(katalog)) });
  send({ typ: "bot", bauplan: VORLAGEN[Number(vorlage) % VORLAGEN.length], steuerung: "regeln" });
};
const closed = (why = "") => { console.log("Verbindung zu.", why); clearInterval(timer); process.exit(match?.over ? 0 : 1); };
if (relay) {
  const url = address.replace(/^http/, "ws").replace(/\/$/, "") + `/raum/${port.toUpperCase()}?rolle=spieler`;
  const ws = new WebSocket(url);
  send = (msg) => ws.send(JSON.stringify(msg));
  end = () => ws.close();
  ws.onopen = hello;
  ws.onmessage = (e) => onMessage(JSON.parse(e.data));
  ws.onclose = (e) => closed(e.reason);
} else {
  const socket = net.connect(Number(port), address);
  send = (msg) => socket.write(JSON.stringify(msg) + "\n");
  end = () => socket.end();
  socket.on("connect", hello);
  socket.on("data", (data) => {
    buffer += data.toString("utf8");
    let i;
    while ((i = buffer.indexOf("\n")) >= 0) {
      const line = buffer.slice(0, i);
      buffer = buffer.slice(i + 1);
      if (line.trim()) onMessage(JSON.parse(line));
    }
  });
  socket.on("close", () => closed());
}

function onMessage(msg) {
  if (msg.typ === "lobby") console.log("Lobby:", msg.spieler.map((p) => `${p.name}${p.bot ? " (" + p.bot + ")" : ""}`).join(", "), "·", msg.teamModus);
  else if (msg.typ === "fehler") console.log("Fehler vom Host:", msg.text);
  else if (msg.typ === "start") start(msg);
  else if (lockstep) {
    lockstep.onMessage(msg);
    if (lockstep.error) { console.log("Abbruch:", lockstep.error); process.exit(1); }
  }
}

function start(msg) {
  const specs = msg.plaene.map((p, i) => ({ ...compile(p, katalog, msg.baumodus).spec, id: `bot${i + 1}`, ...(msg.teams ? { team: msg.teams[i] } : {}) }));
  console.log(`Start: Seed ${msg.seed}, ${specs.map((s) => s.name).join(" vs ")}, meine Bots ${JSON.stringify(msg.du)}`);
  match = new Match(RAPIER, specs, msg.seed);
  lockstep = new LockstepClient(match, send);
  timer = setInterval(() => {
    for (let k = 0; k < 4 && lockstep.canStep(); k++) { match.step(); lockstep.afterStep(); }
    if (match.over) {
      clearInterval(timer);
      console.log(`Ende: ${match.result.how} nach ${(match.result.tick / 60).toFixed(1)} s, Sieger ${match.result.winner}, Prüfsumme ${match.checksums.at(-1)}`);
      setTimeout(() => end(), 1500);
    }
  }, 16);
}
