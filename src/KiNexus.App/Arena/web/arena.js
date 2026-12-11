// Arena-Darstellung (Bauplan A0): three.js zeigt, was sim.js rechnet. Die Darstellung beeinflusst den Kampf nie.
import * as THREE from "three";
import { GLTFLoader } from "three/addons/loaders/GLTFLoader.js";
import { OrbitControls } from "three/addons/controls/OrbitControls.js";
import RAPIER from "./lib/rapier.mjs";
import { Match, TICK_RATE, MAX_SECONDS } from "./sim.js";
import { compile, VORLAGEN, BODEN } from "./katalog.js";

const params = new URLSearchParams(location.search);
const accent = params.get("akzent");
if (accent) document.documentElement.style.setProperty("--akzent", accent);

const $ = (id) => document.getElementById(id);

// ------------------------------------------------------------------ Szene
const renderer = new THREE.WebGLRenderer({ antialias: true });
renderer.setPixelRatio(Math.min(devicePixelRatio, 2));
renderer.shadowMap.enabled = true;
renderer.shadowMap.type = THREE.PCFSoftShadowMap;
renderer.toneMapping = THREE.ACESFilmicToneMapping;
renderer.outputColorSpace = THREE.SRGBColorSpace;
document.body.prepend(renderer.domElement);

const scene = new THREE.Scene();
scene.background = new THREE.Color(0x07070c);
scene.fog = new THREE.Fog(0x07070c, 28, 60);

const camera = new THREE.PerspectiveCamera(50, 1, 0.1, 200);
camera.position.set(0, 7.5, 10);
const controls = new OrbitControls(camera, renderer.domElement);
controls.target.set(0, 0, 0);
controls.maxPolarAngle = Math.PI * 0.47;
controls.minDistance = 5;
controls.maxDistance = 40;
controls.enableDamping = true;
controls.autoRotate = true;
controls.autoRotateSpeed = 0.4;

scene.add(new THREE.HemisphereLight(0xdfe8ff, 0x302010, 1.1));
const sun = new THREE.DirectionalLight(0xfff1dd, 2.4);
sun.position.set(8, 20, 6);
sun.castShadow = true;
sun.shadow.mapSize.set(2048, 2048);
Object.assign(sun.shadow.camera, { left: -11, right: 11, top: 11, bottom: -11, near: 1, far: 50 });
scene.add(sun);
// Stadionlichter rundherum
for (let i = 0; i < 4; i++) {
  const a = (i / 4) * Math.PI * 2 + Math.PI / 4;
  const spot = new THREE.SpotLight(i % 2 ? 0xff8a3d : 0x6aa8ff, 120, 40, 0.55, 0.6, 1.6);
  spot.position.set(Math.cos(a) * 15, 12, Math.sin(a) * 15);
  spot.target.position.set(0, 0, 0);
  scene.add(spot, spot.target);
}

function resize() {
  renderer.setSize(innerWidth, innerHeight);
  camera.aspect = innerWidth / innerHeight;
  camera.updateProjectionMatrix();
}
addEventListener("resize", resize);
resize();


// ------------------------------------------------------------------ Laden
const loader = new GLTFLoader();
const load = (url) => new Promise((ok, fail) => loader.load(url, ok, undefined, fail));
const shadows = (root) => root.traverse((o) => { if (o.isMesh) { o.castShadow = true; o.receiveShadow = true; } });

// Arenen: nur die Kulisse wechselt, die Kampffläche (und damit die Physik) ist überall gleich.
const ARENAS = { stahl: "assets/kolosseum.glb", rom: "assets/kolosseum_rom.glb" };
const arenaCache = {};
let arenaRoot = null;
let pitCover = null;
async function showArena(key) {
  if (!ARENAS[key]) key = "stahl";
  arenaCache[key] ??= await load(ARENAS[key]).then((g) => { shadows(g.scene); return g.scene; });
  if (arenaRoot) scene.remove(arenaRoot);
  arenaRoot = arenaCache[key];
  pitCover = arenaRoot.getObjectByName("grube_deckel");
  pitCover?.userData.y0 === undefined && pitCover && (pitCover.userData.y0 = pitCover.position.y);
  scene.add(arenaRoot);
  for (const b of $("arena").querySelectorAll("button")) b.classList.toggle("an", b.dataset.arena === key);
  localStorage.setItem("arena", key);
}
const [, katalog, teileGltf] = await Promise.all([
  RAPIER.init(),
  fetch("katalog.json").then((r) => r.json()),
  load("assets/teile.glb"),
  showArena(params.get("arena") || localStorage.getItem("arena") || "stahl"),
]);
for (const b of $("arena").querySelectorAll("button")) b.onclick = () => showArena(b.dataset.arena);
const teile = teileGltf.scene;
$("laden").remove();

// ------------------------------------------------------------------ Bots aus Teilen zusammensetzen (nur Optik)
function part(name) {
  const node = teile.getObjectByName(name).clone(true);
  node.position.set(0, 0, 0);
  node.rotation.set(0, 0, 0);
  node.scale.set(1, 1, 1);
  shadows(node);
  return node;
}

function buildModel(spec) {
  const root = new THREE.Group();
  const r = spec.rumpf;
  const L = r.laenge, W = r.breite, H = r.hoehe, top = BODEN + H;
  const body = part(r.form === "keil" ? "rumpf_keil" : "rumpf_quader");
  body.scale.set(L, H, W);
  body.position.y = r.form === "keil" ? BODEN : BODEN + H / 2;
  body.traverse((o) => { if (o.isMesh) { o.material = o.material.clone(); o.material.color.set(spec.farbe); } });
  root.add(body);
  for (const [x, z] of [[0.3, 1], [-0.3, 1], [0.3, -1], [-0.3, -1]]) {
    const wheel = part("rad");
    wheel.position.set(x * L, 0.15, z * (W / 2 + 0.06));
    root.add(wheel);
  }
  if (spec.teile.panzerung !== "keine") {
    const t = spec.teile.panzerung === "schwer" ? 0.06 : 0.03;
    for (const z of [1, -1]) {
      const plate = part("panzer_platte");
      plate.scale.set(L * 0.85, H * 0.9, t);
      plate.position.set(0, BODEN + H * 0.45, z * (W / 2 + 0.14));
      root.add(plate);
    }
  }
  if (spec.aufrichter) {
    const arm = part("aufrichter_arm");
    arm.position.set(-L / 2 + 0.06, top + 0.03, 0);
    root.add(arm);
  }
  const w = spec.waffe;
  let weapon = null, base = 0;
  if (w.art === "drehbalken") {
    weapon = part("waffe_drehbalken");
    weapon.position.y = w.hoehe;
  } else if (w.art === "flipper") {
    weapon = part("waffe_flipper");
    if (r.form === "keil") {
      const slope = Math.atan2(H * 0.9, L * 0.95);
      const x = -L * 0.18;
      weapon.position.set(x, BODEN + H - (x + L / 2) * Math.tan(slope) + 0.03, 0);
      base = -slope;
    } else {
      weapon.position.set(-0.1, top + 0.02, 0);
    }
  } else if (w.art === "hammer") {
    weapon = part("waffe_hammer");
    weapon.position.set(-L * 0.15, top + 0.06, 0);
    base = 1.2;
  } else if (w.art === "saege") {
    weapon = part("waffe_saege");
    weapon.position.set(L / 2 + 0.12, BODEN + H * 0.6, 0);
  }
  if (weapon) {
    weapon.rotation.z = base;
    root.add(weapon);
  }
  return { root, weapon, base };
}

// ------------------------------------------------------------------ Funken bei Treffern
const sparks = [];
const sparkGeo = new THREE.SphereGeometry(0.035, 6, 6);
function burst(pos, color, count) {
  for (let i = 0; i < count; i++) {
    const m = new THREE.Mesh(sparkGeo, new THREE.MeshBasicMaterial({ color }));
    m.position.copy(pos);
    // Nur Optik: hier darf Math.random sein, die Simulation sieht es nie.
    m.userData.v = new THREE.Vector3((Math.random() - 0.5) * 8, Math.random() * 6 + 1, (Math.random() - 0.5) * 8);
    m.userData.life = 0.5 + Math.random() * 0.4;
    scene.add(m);
    sparks.push(m);
  }
}
function updateSparks(dt) {
  for (let i = sparks.length - 1; i >= 0; i--) {
    const s = sparks[i];
    s.userData.life -= dt;
    s.userData.v.y -= 15 * dt;
    s.position.addScaledVector(s.userData.v, dt);
    if (s.userData.life <= 0) { scene.remove(s); s.material.dispose(); sparks.splice(i, 1); }
  }
}

// ------------------------------------------------------------------ Vorbereitung: wer baut welchen Bot
// Ohne KI-Nexus (z.B. im normalen Browser) gibt es nur die Vorlagen.
const host = window.chrome?.webview ?? null;
const send = (msg) => host?.postMessage(msg);
let kis = [];
let arenaModel = null; // {name, verfuegbar}
let modus = "gleich";
const slots = [0, 1].map((i) => ({ i, quelle: "vorlage", vorlage: i, ki: null, wunsch: "", bauplan: VORLAGEN[i], info: "Einfacher Bot (Vorlage)", busy: false, steuerung: "regeln" }));
const STEUERUNG = { regeln: "Steuerung: Regeln", ki: "Steuerung: KI-Taktik (live)", mensch: "Steuerung: Ich (WASD + Leertaste)" };

function slotSpec(slot, index) {
  const c = compile(slot.bauplan, katalog, modus);
  if (c.fehler.length) return null;
  return { ...c.spec, id: `bot${index + 1}` };
}

function renderPrep() {
  const busy = slots.some((s) => s.busy);
  $("modus").querySelectorAll("button").forEach((b) => { b.classList.toggle("an", b.dataset.modus === modus); b.disabled = busy; });
  $("slots").innerHTML = slots.map((s) => {
    const c = compile(s.bauplan, katalog, modus);
    const quelle = s.quelle === "vorlage" ? `Einfacher Bot: ${VORLAGEN[s.vorlage].name} ▸` : modus === "gleich" ? `KI: ${arenaModel?.name ?? "Arena-Modell"}` : `KI: ${kis.find((k) => k.id === s.ki)?.name ?? "wählen"}`;
    const teile = c.spec ? `${c.spec.teile.rumpf} · ${c.spec.teile.antrieb} · ${c.spec.teile.waffe} · Panzer ${c.spec.teile.panzerung} · ${c.punkte} P · ${c.masse} kg` : c.fehler.join(" ");
    return `<div class="slot">
      <div class="kopf"><b style="color:${c.spec?.farbe ?? "#888"}">${s.bauplan?.name ?? "?"}</b><span>Bot ${s.i + 1}</span></div>
      <button data-quelle="${s.i}" ${busy ? "disabled" : ""} title="Klick wechselt: einfache Bots, dann KI">${quelle}</button>
      ${s.quelle === "ki" ? `<input data-wunsch="${s.i}" placeholder="Wunsch an die KI (optional), z.B. schnell mit Flipper" value="${s.wunsch.replace(/"/g, "&quot;")}" ${busy ? "disabled" : ""}>` : ""}
      <button data-steuerung="${s.i}" ${busy || running ? "disabled" : ""} title="Wer den Bot im Kampf lenkt. KI-Taktik: die KI wählt alle 3 s eine Taktik.">${STEUERUNG[s.steuerung]} ▸</button>
      <div class="teile">${teile}</div>
      <div class="status" id="status_${s.i}">${s.info}</div>
    </div>`;
  }).join("");
  $("slots").querySelectorAll("[data-quelle]").forEach((b) => b.onclick = () => cycleSource(slots[Number(b.dataset.quelle)]));
  $("slots").querySelectorAll("[data-steuerung]").forEach((b) => b.onclick = () => {
    const slot = slots[Number(b.dataset.steuerung)];
    const order = host ? ["regeln", "ki", "mensch"] : ["regeln", "mensch"];
    slot.steuerung = order[(order.indexOf(slot.steuerung) + 1) % order.length];
    // Nur ein Mensch pro Kampf (eine Tastatur).
    if (slot.steuerung === "mensch") for (const other of slots) if (other !== slot && other.steuerung === "mensch") other.steuerung = "regeln";
    renderPrep();
  });
  $("slots").querySelectorAll("[data-wunsch]").forEach((inp) => inp.oninput = () => { slots[Number(inp.dataset.wunsch)].wunsch = inp.value; });
  const anyKi = slots.some((s) => s.quelle === "ki");
  $("bauen").style.display = anyKi ? "" : "none";
  $("bauen").disabled = busy;
  $("start").disabled = busy || running;
  $("abbrechen").style.display = busy ? "" : "none";
}

function cycleSource(slot) {
  // Reihenfolge: alle einfachen Bots, dann die KI (gleiches Modell) bzw. jede eigene KI (frei), dann wieder von vorne.
  // Ohne KI-Nexus (normaler Browser) nur die einfachen Bots.
  const choices = [
    ...VORLAGEN.map((_, k) => ({ quelle: "vorlage", vorlage: k })),
    ...(!host ? [] : modus === "gleich" ? [{ quelle: "ki", ki: "arena" }] : kis.map((k) => ({ quelle: "ki", ki: k.id }))),
  ];
  const current = choices.findIndex((c) => c.quelle === slot.quelle && (c.quelle === "vorlage" ? c.vorlage === slot.vorlage : c.ki === slot.ki));
  Object.assign(slot, choices[(current + 1) % choices.length]);
  if (slot.quelle === "vorlage") { slot.bauplan = VORLAGEN[slot.vorlage]; slot.info = "Einfacher Bot (Vorlage)"; }
  else { slot.bauplan = VORLAGEN[slot.vorlage]; slot.info = "Noch nicht gebaut: „Bots bauen“ drücken. Bis dahin kämpft die Vorlage."; }
  renderPrep();
  newMatch(seed);
}

$("modus").querySelectorAll("button").forEach((b) => b.onclick = () => {
  modus = b.dataset.modus;
  for (const s of slots) if (s.quelle === "ki") { s.bauplan = VORLAGEN[s.vorlage]; s.info = "Noch nicht gebaut: „Bots bauen“ drücken."; s.ki = modus === "frei" ? (kis[0]?.id ?? null) : "arena"; }
  renderPrep();
  newMatch(seed);
});

let buildQueue = [];
$("bauen").onclick = () => {
  buildQueue = slots.filter((s) => s.quelle === "ki");
  nextBuild();
};
$("abbrechen").onclick = () => { buildQueue = []; send({ typ: "abbrechen" }); };

function nextBuild() {
  const slot = buildQueue.shift();
  if (!slot) { renderPrep(); newMatch(seed); return; }
  slot.busy = true;
  slot.info = "Startet …";
  renderPrep();
  const gegner = slots[1 - slot.i];
  send({ typ: "bauen", slot: slot.i, ki: modus === "gleich" ? "arena" : slot.ki, modus, wunsch: slot.wunsch, gegner: gegner.bauplan });
}

host?.addEventListener("message", (e) => {
  const m = e.data;
  if (m.typ === "kis") {
    kis = m.kis;
    arenaModel = m.arenaModell;
    renderPrep();
  } else if (m.typ === "fortschritt") {
    const slot = slots[m.slot];
    slot.info = `${m.text}${m.rest !== undefined ? ` · noch ${Math.floor(m.rest / 60)}:${String(m.rest % 60).padStart(2, "0")}` : ""}`;
    const el = $(`status_${m.slot}`);
    if (el) el.textContent = slot.info;
  } else if (m.typ === "taktik") {
    const slot = slots[m.slot];
    slot.denkt = false;
    if (m.keine || !match || m.match !== matchId || match.over || replaying) return;
    match.queueInput(match.tick + 6, m.slot, { art: "taktik", taktik: m.taktik, tempo: m.tempo });
    const el = $(`sp_bot${m.slot + 1}`);
    if (el) el.textContent = `${m.taktik}${m.kommentar ? " · „" + m.kommentar + "“" : ""}`;
  } else if (m.typ === "bot" || m.typ === "fehler") {
    const slot = slots[m.slot];
    slot.busy = false;
    if (m.typ === "bot") {
      const c = compile(m.bauplan, katalog, modus);
      if (c.fehler.length) {
        slot.info = `Ungültig, Vorlage bleibt: ${c.fehler[0]}`;
      } else {
        slot.bauplan = m.bauplan;
        slot.info = m.notfall ? `Kein gültiger Bot in der Zeit, Ersatz-Bot (${m.versuche} Versuche)` : `Gebaut in ${m.versuche} Versuch${m.versuche === 1 ? "" : "en"}, ${m.sekunden} s`;
      }
    } else {
      slot.info = `Fehler: ${m.text}`;
    }
    nextBuild();
  }
});
send({ typ: "hallo" });

// ------------------------------------------------------------------ Kampf
let match = null;
let views = [];
let seed = Date.now() % 100000;
let lastChecksums = null;
let lastSeed = null;
let lastPlans = null;
let speed = 1;
let accumulator = 0;
let eventIndex = 0;
let running = false;
let replaying = false;
let matchId = 0;
let lastInputs = [];
let lastSent = null; // letzte Tastatur-Eingabe (nur Änderungen werden eingeplant)

function hud(specs) {
  const card = (s) => `<div class="bot"><div class="name"><span style="color:${s.farbe}">${s.name}</span><span id="hp_${s.id}"></span></div>
      <div class="balken"><div id="bar_${s.id}" style="background:${s.farbe};width:100%"></div></div>
      <div class="balken energie"><div id="en_${s.id}" style="background:#ffd24a;width:100%"></div></div>
      <div class="spruch" id="sp_${s.id}"></div></div>`;
  $("oben").innerHTML = card(specs[0]) + `<div class="mitte"><div class="zeit" id="zeit">2:00</div><div class="grube" id="grube"></div></div>` + card(specs[1]);
}

function newMatch(useSeed, inputs = null) {
  const specs = slots.map(slotSpec);
  if (specs.some((s) => !s)) return;
  for (const v of views) scene.remove(v.root);
  match?.free();
  match = new Match(RAPIER, specs, useSeed);
  matchId++;
  replaying = !!inputs;
  if (inputs) for (const i of inputs) match.queueInput(i.tick, i.bot, i.input);
  else slots.forEach((s, i) => { if (s.steuerung === "mensch") match.queueInput(0, i, { art: "mensch", fahren: 0, drehen: 0, feuer: false }); });
  lastSent = null;
  for (const s of slots) s.denkt = false;
  eventIndex = 0;
  accumulator = 0;
  views = specs.map((spec) => ({ spec, ...buildModel(spec) }));
  for (const v of views) scene.add(v.root);
  if (pitCover) pitCover.position.y = pitCover.userData.y0;
  $("ergebnis").style.display = "none";
  $("info").textContent = `Seed ${useSeed}`;
  hud(specs);
  draw(0);
}

function draw(dt) {
  if (!match) return;
  const snap = match.snapshot();
  snap.forEach((b, i) => {
    const v = views[i];
    v.root.position.set(b.p.x, b.p.y, b.p.z);
    v.root.quaternion.set(b.q.x, b.q.y, b.q.z, b.q.w);
    const art = v.spec.waffe.art;
    if (v.weapon) {
      if (art === "drehbalken") v.weapon.rotateY(b.spin * dt * 45);
      else if (art === "saege") v.weapon.rotateZ(-dt * 40);
      else if (art === "hammer") v.weapon.rotation.z = v.base * (1 - b.flip);
      else v.weapon.rotation.z = v.base + b.flip * 0.9;
    }
    $(`hp_${b.id}`).textContent = b.reason ? b.reason : `${b.hp}`;
    $(`bar_${b.id}`).style.width = `${(100 * b.hp) / b.maxHp}%`;
    $(`en_${b.id}`).style.width = `${100 * b.energy}%`;
  });
  const left = Math.max(0, MAX_SECONDS - match.tick / TICK_RATE);
  $("zeit").textContent = `${Math.floor(left / 60)}:${String(Math.floor(left % 60)).padStart(2, "0")}`;
  const pit = match.pitCountdown;
  $("grube").textContent = pit > 0 ? `Grube in ${Math.ceil(pit)} s` : "Grube offen";
  if (pitCover && match.pitOpen) pitCover.position.y = Math.max(pitCover.userData.y0 - 3.3, pitCover.position.y - dt * 4);
  for (; eventIndex < match.events.length; eventIndex++) {
    const e = match.events[eventIndex];
    const target = views.find((v) => v.spec.id === e.an);
    if (target) {
      const color = e.art === "flip" ? 0xffd24a : e.art === "saege" ? 0xffa040 : 0xfff3c0;
      burst(target.root.position.clone().add(new THREE.Vector3(0, 0.5, 0)), color, e.art === "ko" ? 60 : e.art === "saege" ? 6 : 24);
    }
  }
}

function showResult() {
  const r = match.result;
  const winner = match.bots.find((b) => b.spec.id === r.winner)?.spec;
  $("sieger").textContent = winner ? `${winner.name} gewinnt!` : r.how;
  $("sieger").style.color = winner ? winner.farbe : "";
  $("wie").textContent = `${r.how} nach ${(r.tick / TICK_RATE).toFixed(1)} s${r.out.length ? " · " + r.out.join(", ") : ""}`;
  const sum = match.checksums.at(-1);
  const plans = JSON.stringify(slots.map((s) => s.bauplan));
  if (lastSeed === match.seed && lastChecksums && lastPlans === plans) {
    const same = JSON.stringify(lastChecksums) === JSON.stringify(match.checksums);
    $("pruefung").textContent = same ? `Replay identisch ✓ (Prüfsumme ${sum})` : `Replay WEICHT AB ✗ (${sum})`;
  } else {
    $("pruefung").textContent = `Prüfsumme ${sum}`;
  }
  lastSeed = match.seed;
  lastPlans = plans;
  lastChecksums = [...match.checksums];
  if (!replaying) lastInputs = [...match.inputs];
  $("ergebnis").style.display = "block";
  $("replay").disabled = false;
  running = false;
  renderPrep();
}

function begin(useSeed, inputs = null) {
  newMatch(useSeed, inputs);
  if (!match) return;
  running = true;
  renderPrep();
}
$("start").onclick = () => begin(seed);
$("neu").onclick = () => { seed = (seed * 48271 + 11) % 100000; lastChecksums = null; begin(seed); };
$("replay").onclick = () => begin(lastSeed, lastInputs);
$("tempo").onclick = () => { speed = speed === 1 ? 2 : speed === 2 ? 4 : 1; $("tempo").textContent = `${speed}×`; };

renderPrep();
newMatch(seed);
window.arenaDebug = () => ({ match, slots, katalog });

// Kamera schaut weich auf die Mitte zwischen den Bots (nur Optik).
const focus = new THREE.Vector3();
function follow() {
  if (!match) return;
  const alive = views.filter((v, i) => !match.bots[i].reason);
  if (alive.length === 0) return;
  focus.set(0, 0, 0);
  for (const v of alive) focus.add(v.root.position);
  focus.multiplyScalar(1 / alive.length);
  focus.y = 0;
  controls.target.lerp(focus, 0.04);
}

// ------------------------------------------------------------------ Live-Steuerung (A2)
// Tastatur für den Menschen: nur Änderungen werden als Eingabe eingeplant (und mitgeschrieben).
const keys = new Set();
addEventListener("keydown", (e) => {
  if (["KeyW", "KeyA", "KeyS", "KeyD", "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Space"].includes(e.code)) { keys.add(e.code); e.preventDefault(); }
});
addEventListener("keyup", (e) => keys.delete(e.code));
addEventListener("blur", () => keys.clear());
function humanInput() {
  const i = slots.findIndex((s) => s.steuerung === "mensch");
  if (i < 0 || replaying) return;
  const k = (a, b) => keys.has(a) || keys.has(b);
  const input = { art: "mensch", fahren: (k("KeyW", "ArrowUp") ? 1 : 0) - (k("KeyS", "ArrowDown") ? 1 : 0), drehen: (k("KeyA", "ArrowLeft") ? 1 : 0) - (k("KeyD", "ArrowRight") ? 1 : 0), feuer: keys.has("Space") };
  const key = JSON.stringify(input);
  if (key !== lastSent) { lastSent = key; match.queueInput(match.tick, i, input); }
}
// KI-Taktik: alle 3 Sekunden (Spielzeit) einen Lagebericht schicken, solange keine Antwort offen ist.
function askTactics() {
  if (!host || replaying) return;
  slots.forEach((s, i) => {
    if (s.steuerung !== "ki" || s.denkt || match.bots[i].reason) return;
    if (match.tick !== 1 && match.tick % (3 * TICK_RATE) !== 0) return;
    s.denkt = true;
    const ki = s.quelle === "ki" ? (modus === "gleich" ? "arena" : s.ki) : "arena";
    send({ typ: "taktik", slot: i, ki, name: match.bots[i].spec.name, lage: match.report(i), match: matchId });
  });
}

// ------------------------------------------------------------------ Schleife: feste Schritte, Bild so oft wie möglich
const clock = new THREE.Clock();
renderer.setAnimationLoop(() => {
  const dt = Math.min(clock.getDelta(), 0.1);
  if (running && match && !match.over) {
    accumulator += dt * speed;
    while (accumulator >= 1 / TICK_RATE && !match.over) {
      humanInput();
      askTactics();
      match.step();
      accumulator -= 1 / TICK_RATE;
    }
    if (match.over) showResult();
  }
  draw(running ? dt * speed : 0);
  follow();
  updateSparks(dt);
  controls.update();
  renderer.render(scene, camera);
});
