// Arena-Darstellung (Bauplan A0): three.js zeigt, was sim.js rechnet. Die Darstellung beeinflusst den Kampf nie.
import * as THREE from "three";
import { GLTFLoader } from "three/addons/loaders/GLTFLoader.js";
import { OrbitControls } from "three/addons/controls/OrbitControls.js";
import RAPIER from "./lib/rapier.mjs";
import { Match, TICK_RATE, MAX_SECONDS, SAWS, HAMMER } from "./sim.js";
import { compile, VORLAGEN, BODEN } from "./katalog.js";
import { LockstepHost, LockstepClient, fingerprint } from "./net.js";
import { identity, canonical, matchId as newMatchId } from "./ident.js";

const params = new URLSearchParams(location.search);
// Die Arena hat ihr eigenes Farbschema (Battlebots-Orange), die Akzentfarbe der App gilt hier nicht.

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
const [, katalog, teileGltf, gefahrenGltf] = await Promise.all([
  RAPIER.init(),
  fetch("katalog.json").then((r) => r.json()),
  load("assets/teile.glb"),
  load("assets/gefahren.glb"),
  showArena(params.get("arena") || localStorage.getItem("arena") || "stahl"),
]);
for (const b of $("arena").querySelectorAll("button")) b.onclick = () => showArena(b.dataset.arena);
const teile = teileGltf.scene;

// ------------------------------------------------------------------ Gefahren (A6): Bodensägen und Arena-Hammer (Positionen aus sim.js)
const gefahren = new THREE.Group();
scene.add(gefahren);
const hazardNode = (name) => { const n = gefahrenGltf.scene.getObjectByName(name).clone(true); n.position.set(0, 0, 0); n.rotation.set(0, 0, 0); shadows(n); return n; };
const sawBlades = SAWS.map((saw) => {
  const slot = hazardNode("saege_schlitz");
  slot.position.set(saw.x, 0.001, saw.z);
  const blade = hazardNode("boden_saege");
  blade.position.set(saw.x, -0.7, saw.z);
  gefahren.add(slot, blade);
  return blade;
});
const hammerArm = hazardNode("arena_hammer");
{
  const len = Math.hypot(HAMMER.x, HAMMER.z), ux = HAMMER.x / len, uz = HAMMER.z / len;
  hammerArm.position.set(HAMMER.x + ux * 1.75, 1.0, HAMMER.z + uz * 1.75);
  hammerArm.rotation.order = "YXZ";
  hammerArm.rotation.y = Math.atan2(uz, -ux);
  const field = hazardNode("hammer_feld");
  field.position.set(HAMMER.x, 0.002, HAMMER.z);
  gefahren.add(hammerArm, field);
}
let sawLift = 0, hammerSlam = 0;
function drawHazards(dt) {
  const h = match?.hazardView;
  gefahren.visible = !!h?.aktiv;
  if (!h?.aktiv) return;
  sawLift = Math.max(0, Math.min(1, sawLift + (h.saws ? dt * 3 : -dt * 2)));
  for (const blade of sawBlades) { blade.position.y = -0.7 + sawLift * 0.95; blade.rotateZ(-dt * 30 * sawLift); }
  hammerSlam = Math.max(0, hammerSlam - dt * 1.2);
  hammerArm.rotation.z = hammerSlam > 0 ? -0.5 + (1 - hammerSlam) * 1.4 : 0.9 + h.hammer * 0.4;
}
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

/** Lackierte Teile (Material „Lack…“) in der Bot-Farbe, Akzente etwas dunkler. */
function paint(root, farbe) {
  root.traverse((o) => {
    if (!o.isMesh) return;
    const mats = Array.isArray(o.material) ? o.material : [o.material];
    const out = mats.map((m) => {
      if (!m.name?.startsWith("Lack")) return m;
      const c = m.clone();
      c.color.set(farbe);
      if (m.name.includes("Akzent")) c.color.multiplyScalar(0.55);
      return c;
    });
    o.material = Array.isArray(o.material) ? out : out[0];
  });
}

const RUMPF = Object.fromEntries(katalog.rumpf.map((r) => [r.id, r]));

function buildModel(spec) {
  const root = new THREE.Group();
  const r = spec.rumpf;
  const L = r.laenge, W = r.breite, H = r.hoehe, top = BODEN + H;
  const base = RUMPF[spec.teile.rumpf] ?? r;
  const body = part(`rumpf_${spec.teile.rumpf}`);
  body.scale.set(L / base.laenge, H / base.hoehe, W / base.breite);
  body.position.y = BODEN;
  root.add(body);
  // Antrieb: Ketten oder vier Räder
  if (spec.teile.antrieb === "ketten") {
    for (const z of [1, -1]) {
      const track = part("kette");
      track.scale.set(L * 0.95, 1, 1);
      track.position.set(0, 0.15, z * (W / 2 + 0.07));
      root.add(track);
    }
  } else {
    for (const [x, z] of [[0.3, 1], [-0.3, 1], [0.3, -1], [-0.3, -1]]) {
      const wheel = part("rad");
      wheel.position.set(x * L, 0.15, z * (W / 2 + 0.07));
      root.add(wheel);
    }
  }
  if (spec.teile.panzerung !== "keine") {
    const t = spec.teile.panzerung === "schwer" ? 0.06 : 0.03;
    for (const z of [1, -1]) {
      const plate = part("panzer_platte");
      plate.scale.set(L * 0.85, H * 0.9, t);
      plate.position.set(0, BODEN + H * 0.45, z * (W / 2 + 0.15 + t / 2));
      root.add(plate);
    }
  }
  if (spec.aufrichter) {
    const arm = part("aufrichter_arm");
    arm.position.set(-L / 2 + 0.04, top + 0.03, 0);
    arm.rotation.y = Math.PI;
    root.add(arm);
  }
  if (spec.sporne) {
    const spikes = part("zusatz_sporne");
    spikes.scale.set(1, 1, W / 0.85);
    spikes.position.set(L / 2 + 0.03, BODEN + H * 0.4, 0);
    root.add(spikes);
  }
  const w = spec.waffe;
  const id = spec.teile.waffe;
  const view = { root, weapons: [], jaws: [], base: 0, nozzle: null };
  const mount = (y, x = L / 2 + 0.02) => {
    const h = part("halter_front");
    h.scale.set(1, 1, W / 0.8);
    h.position.set(x, y, 0);
    root.add(h);
  };
  const add = (name, x, y, z = 0, scaleZ = 1) => {
    const node = part(name);
    node.position.set(x, y, z);
    node.scale.z = scaleZ;
    root.add(node);
    view.weapons.push(node);
    return node;
  };
  if (w.art === "drehbalken") {
    add("waffe_drehbalken", 0, w.hoehe);
  } else if (w.art === "trommel") {
    mount(BODEN + H * 0.45);
    add("waffe_trommel", L / 2 + 0.14, BODEN + H * 0.45, 0, W / 0.8);
  } else if (w.art === "vertikal") {
    mount(0.34, L / 2 + 0.05);
    add("waffe_vertikal", L / 2 + 0.2, 0.34);
  } else if (w.art === "saege") {
    mount(0.3, L / 2 + 0.03);
    if (id === "doppelsaege") { add("waffe_saege", L / 2 + 0.15, 0.3, W * 0.22); add("waffe_saege", L / 2 + 0.15, 0.3, -W * 0.22); }
    else add("waffe_saege", L / 2 + 0.15, 0.3);
  } else if (w.art === "flipper") {
    const plate = add("waffe_flipper", -0.1, top + 0.02);
    if (r.form === "keil") {
      const slope = Math.atan2(H * 0.9, L * 0.95);
      const x = -L * 0.18;
      plate.position.set(x, BODEN + H - (x + L / 2) * Math.tan(slope) + 0.03, 0);
      view.base = -slope;
    }
    plate.scale.z = W / 0.85;
  } else if (w.art === "hammer") {
    add(id === "axt" ? "waffe_axt" : "waffe_hammer", -L * 0.15, top + 0.06);
    view.base = 1.2;
  } else if (w.art === "flamme") {
    add("waffe_flammenwerfer", L * 0.12, top - 0.01);
    view.nozzle = new THREE.Vector3(L * 0.12 + 0.5, top + 0.11, 0);
  } else if (w.art === "zange") {
    add("waffe_zange", L / 2 + 0.06, BODEN + H * 0.45);
    for (const [name, z, sign] of [["zange_links", -0.12, 1], ["zange_rechts", 0.12, -1]]) {
      const jaw = part(name);
      jaw.position.set(L / 2 + 0.11, BODEN + H * 0.45, z);
      root.add(jaw);
      view.jaws.push({ jaw, sign });
    }
  } else if (w.art === "heber") {
    const fork = add("waffe_heber", L / 2 - 0.03, BODEN + 0.06);
    fork.scale.z = W / 0.85;
  }
  for (const node of view.weapons) node.rotation.z = view.base;
  paint(root, spec.farbe);
  return view;
}

// ------------------------------------------------------------------ Flammen (nur Optik)
const flameGeo = new THREE.SphereGeometry(0.07, 8, 8);
const flameParts = [];
function flames(pos, dir, count, speed = 4) {
  for (let i = 0; i < count; i++) {
    const m = new THREE.Mesh(flameGeo, new THREE.MeshBasicMaterial({ color: 0xffc040, transparent: true, opacity: 0.9, blending: THREE.AdditiveBlending, depthWrite: false }));
    m.position.copy(pos);
    m.userData.v = dir.clone().multiplyScalar(speed * (0.7 + Math.random() * 0.6)).add(new THREE.Vector3((Math.random() - 0.5) * 0.8, Math.random() * 0.6, (Math.random() - 0.5) * 0.8));
    m.userData.life = m.userData.max = 0.35 + Math.random() * 0.25;
    scene.add(m);
    flameParts.push(m);
  }
}
function updateFlames(dt) {
  for (let i = flameParts.length - 1; i >= 0; i--) {
    const f = flameParts[i];
    f.userData.life -= dt;
    const t = 1 - f.userData.life / f.userData.max;
    f.position.addScaledVector(f.userData.v, dt);
    f.userData.v.y += 2.5 * dt;
    f.scale.setScalar(1 + t * 2.2);
    f.material.color.setRGB(1, 0.75 - t * 0.6, 0.25 - t * 0.25);
    f.material.opacity = 0.9 * (1 - t);
    if (f.userData.life <= 0) { scene.remove(f); f.material.dispose(); flameParts.splice(i, 1); }
  }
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
    return `<div class="slot" style="--farbe:${c.spec?.farbe ?? "#555"}">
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
    if (botControls[m.slot]) botControls[m.slot].denkt = false;
    if (m.keine || !match || m.match !== matchId || match.over || replaying) return;
    sendInput(m.slot, { art: "taktik", taktik: m.taktik, tempo: m.tempo }, 6);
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
        slot.info = `Gebaut in ${m.versuche} Versuch${m.versuche === 1 ? "" : "en"}, ${m.sekunden} s${m.korrigiert ? ` · automatisch korrigiert: ${m.korrigiert}` : ""}`;
      }
    } else {
      slot.info = `Fehler: ${m.text}`;
    }
    nextBuild();
  } else if (m.typ === "replay" || m.typ === "replayListe") {
    onReplay(m);
  } else if (m.typ === "serverAntwort") {
    const ok = serverWaits.get(m.anfrage);
    if (ok) { serverWaits.delete(m.anfrage); ok(m); }
  } else if (m.typ === "netzStatus" || m.typ === "raeume" || m.typ === "netz") {
    onNet(m);
  }
});
send({ typ: "hallo" });

// ------------------------------------------------------------------ Rangliste (A5): Identität und Server-Anfragen
const me = await identity();
const serverWaits = new Map();
let serverCounter = 0;
/** Anfrage an den Arena-Server über KI-Nexus. Antwort: {daten} oder {fehler}. */
function server(methode, pfad, body = null) {
  if (!host) return Promise.resolve({ fehler: "Nur in KI-Nexus." });
  const anfrage = ++serverCounter;
  send({ typ: "server", anfrage, methode, pfad, body });
  return new Promise((ok) => { serverWaits.set(anfrage, ok); setTimeout(() => { if (serverWaits.delete(anfrage)) ok({ fehler: "Keine Antwort vom Server." }); }, 15000); });
}
let registered = null; // Name, unter dem ich auf dem Server angemeldet bin
async function ensureRegistered() {
  if (registered === myName()) return { ok: true };
  const r = await server("POST", "/api/spieler", { name: myName(), schluessel: me.pub });
  if (r.daten?.id) { registered = r.daten.name; return { ok: true }; }
  return { fehler: r.daten?.fehler ?? r.fehler };
}

const rangliste = { offen: false, modus: "gleich", zeit: "saison", daten: null, fehler: "" };
async function loadRangliste() {
  rangliste.daten = null;
  rangliste.fehler = "Lädt …";
  renderRangliste();
  const r = await server("GET", `/api/rangliste?modus=${rangliste.modus}&zeit=${rangliste.zeit}`);
  rangliste.daten = r.daten?.liste ? r.daten : null;
  rangliste.fehler = r.daten?.fehler ?? r.fehler ?? "";
  renderRangliste();
}
function renderRangliste() {
  const box = $("rangliste");
  box.style.display = rangliste.offen ? "block" : "none";
  if (!rangliste.offen) return;
  const tab = (k, v, t) => `<button data-rl="${k}:${v}" class="${rangliste[k] === v ? "an" : ""}">${t}</button>`;
  const rows = (rangliste.daten?.liste ?? []).map((r, i) => `<tr class="${r.id === me.id ? "ich" : ""}"><td>${i + 1}</td><td>${esc(r.name)}</td><td>${Math.round(r.elo)}</td><td>${r.spiele}</td><td>${r.siege}</td></tr>`).join("");
  box.innerHTML = `<div class="reihe"><h2>Rangliste</h2><button id="rlZu">Schliessen</button></div>
    <div class="reihe"><span class="wahl">${tab("modus", "gleich", "Gleiches Modell")}${tab("modus", "ranked", "Ranked")}</span>
    <span class="wahl">${tab("zeit", "saison", "Saison")}${tab("zeit", "alle", "Aller Zeiten")}</span></div>
    ${rangliste.daten ? `<div class="teile">Saison ${esc(rangliste.daten.zeit === "alle" ? "–" : rangliste.daten.zeit)} · nur Kämpfe zwischen Menschen zählen</div>` : ""}
    ${rows ? `<table><tr><th>#</th><th>Name</th><th>Elo</th><th>Spiele</th><th>Siege</th></tr>${rows}</table>` : `<div class="teile">${esc(rangliste.fehler || "Noch niemand in dieser Liste.")}</div>`}
    <div class="teile">Du: ${esc(myName())} (${me.id})</div>`;
  $("rlZu").onclick = () => { rangliste.offen = false; renderRangliste(); };
  box.querySelectorAll("[data-rl]").forEach((b) => b.onclick = () => { const [k, v] = b.dataset.rl.split(":"); rangliste[k] = v; loadRangliste(); });
}

// Ergebnis eintragen: Jeder unterschreibt dasselbe Ergebnis, der Host sammelt und schickt es an den Server.
let rated = null; // {e, sigs, humans, done}
async function finishRated() {
  if (!rated || rated.done || !match?.over) return;
  const e = { ...rated.base, platz: match.result.platz, pruefsumme: match.checksums.at(-1), tick: match.result.tick };
  rated.e = e;
  const sig = await me.sign(canonical(e));
  if (net.rolle === "spieler") { netSend("host", { typ: "signatur", id: me.id, wert: sig }); rated.done = true; return; }
  rated.sigs[me.id] = sig;
  trySubmit();
  setTimeout(() => trySubmit(true), 10000);
}
async function trySubmit(timeout = false) {
  if (!rated || rated.done || !rated.e) return;
  const missing = rated.humans.filter((id) => !rated.sigs[id]);
  if (missing.length && !timeout) return;
  rated.done = true;
  if (missing.length) { $("pruefung").textContent += " · Rangliste: nicht alle haben unterschrieben"; return; }
  const r = await server("POST", "/api/ergebnis", { ...rated.e, signaturen: rated.sigs });
  const text = r.daten?.ok ? "Rangliste: eingetragen ✓" : `Rangliste: ${r.daten?.fehler ?? r.fehler}`;
  $("pruefung").textContent += ` · ${text}`;
  netSend("alle", { typ: "rangliste", text });
}

// ------------------------------------------------------------------ Heimnetz (A3): Lobby und Start
// Nur Weiterleiten über KI-Nexus (C#). Raus geht: Spielername, Bot-Bauplan, Eingaben, Prüfsummen. Erst nach „Raum eröffnen“ oder „Suchen“.
const KATALOG_FP = fingerprint(JSON.stringify(katalog));
const net = { rolle: null, raeume: [], spieler: [], lobby: null, teamModus: "1v1", fehler: "", status: "", code: null, server: null };
const myName = () => ($("netzname")?.value || localStorage.getItem("arenaName") || "Spieler").slice(0, 20);
const netSend = (an, nachricht) => send({ typ: "netzSenden", an, nachricht });
const TEAMMODI = { "1v1": "1 gegen 1", "2v2": "2 gegen 2", ffa: "Jeder gegen jeden" };
const esc = (t) => String(t).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);

function renderNet() {
  const box = $("netz");
  if (!box) return;
  if (!host) { box.innerHTML = `<div class="teile">Heimnetz nur in KI-Nexus.</div>`; return; }
  const name = `<input id="netzname" maxlength="20" placeholder="Dein Name" value="${esc(localStorage.getItem("arenaName") || "")}">`;
  let html = "";
  if (!net.rolle) {
    html = `${name}<div class="reihe"><button id="netzHost">Raum eröffnen</button><button id="netzSuchen">Räume suchen</button></div>
      <div class="teile">Heimnetz: Windows fragt beim ersten Mal nach der Firewall (privates Netz erlauben).</div>
      <div class="reihe"><button id="netzInternetHost" title="Raum über deinen Arena-Server (Einstellungen → Tools im Chat → Arena)">Im Internet eröffnen</button></div>
      <div class="reihe"><input id="netzCode" maxlength="6" placeholder="Code" style="width:80px;text-transform:uppercase"><button id="netzInternetBeitreten">Mit Code beitreten</button></div>
      <div class="teile">Raus geht (Heimnetz oder Internet-Server): dein Name, dein Bot-Bauplan und deine Eingaben.</div>`;
  } else if (net.rolle === "suchen") {
    html = `${name}<div class="teile">Suche Räume im Heimnetz …</div>`
      + net.raeume.map((r, k) => `<div class="reihe"><span class="teile">${esc(r.name)} (${r.spieler}/${r.max})</span><button data-raum="${k}">Beitreten</button></div>`).join("")
      + `<button id="netzEnde">Aufhören</button>`;
  } else if (net.rolle === "host") {
    const players = [`${esc(myName())} (du): ${esc(slots[0].bauplan?.name ?? "?")}`, ...net.spieler.map((p) => `${esc(p.name)}: ${p.zuschauer ? "schaut zu 👁" : p.bauplan ? esc(p.bauplan.name) + " ✓" : "baut noch …"}`)];
    html = `<div class="teile">${net.code ? `Raum-Code: <b style="font-size:16px;letter-spacing:2px;color:var(--text)">${esc(net.code)}</b> (über ${esc(net.server)}). Schick den Code deinen Freunden.` : "Dein Raum ist offen."}</div>
      <span class="wahl" id="teammodus">${Object.entries(TEAMMODI).map(([k, t]) => `<button data-team="${k}" class="${net.teamModus === k ? "an" : ""}" ${running ? "disabled" : ""}>${t}</button>`).join("")}</span>
      ${players.map((p) => `<div class="teile">• ${p}</div>`).join("")}
      <div class="teile">Freie Plätze bekommen einfache Bots. Dein Bot ist Bot 1 oben.</div>
      <div class="reihe"><button class="haupt" id="netzStart" ${running ? "disabled" : ""}>Netzkampf starten</button><button id="netzEnde">Raum schliessen</button></div>`;
  } else if (net.rolle === "spieler") {
    const l = net.lobby;
    html = `<div class="teile">Im Raum von ${esc(l?.host ?? "…")} · ${TEAMMODI[l?.teamModus] ?? ""} · Bau: ${l?.baumodus === "frei" ? "Frei" : "Gleiches Modell"}</div>
      ${(l?.spieler ?? []).map((p) => `<div class="teile">• ${esc(p.name)}: ${p.bot ? esc(p.bot) + " ✓" : "baut noch …"}</div>`).join("")}
      <div class="teile">Bau deinen Bot oben (Bot 1), dann schicken.</div>
      <div class="reihe"><button class="haupt" id="netzBereit" ${running ? "disabled" : ""}>Bot schicken (bereit)</button><button id="netzZuschauen" ${running ? "disabled" : ""} title="Ohne eigenen Bot mitschauen">Zuschauen</button></div>
      <button id="netzEnde">Verlassen</button>`;
  }
  if (net.fehler) html += `<div class="status" style="color:#ff8a7a">${esc(net.fehler)}</div>`;
  if (net.status) html += `<div class="teile">${esc(net.status)}</div>`;
  box.innerHTML = html;
  $("netzname")?.addEventListener("input", (e) => localStorage.setItem("arenaName", e.target.value));
  $("netzHost")?.addEventListener("click", async () => { net.fehler = ""; await ensureRegistered(); send({ typ: "netzHost", name: myName() }); });
  $("netzSuchen")?.addEventListener("click", () => { net.fehler = ""; send({ typ: "netzSuchen" }); });
  $("netzInternetHost")?.addEventListener("click", async () => {
    net.fehler = ""; net.status = "Verbinde mit dem Arena-Server …"; renderNet();
    const reg = await ensureRegistered();
    if (reg.fehler) net.status = `Rangliste: ${reg.fehler} (Spielen geht trotzdem)`;
    send({ typ: "netzInternetHost", name: myName() });
  });
  $("netzInternetBeitreten")?.addEventListener("click", () => {
    const code = ($("netzCode")?.value ?? "").trim().toUpperCase();
    if (!/^[A-Z0-9]{6}$/.test(code)) { net.fehler = "Der Code hat 6 Zeichen."; renderNet(); return; }
    net.fehler = ""; net.status = "Verbinde …"; renderNet();
    ensureRegistered().then(() => send({ typ: "netzInternetBeitreten", code }));
  });
  $("netzEnde")?.addEventListener("click", () => { send({ typ: "netzEnde" }); });
  box.querySelectorAll("[data-raum]").forEach((b) => b.onclick = async () => { const r = net.raeume[Number(b.dataset.raum)]; await ensureRegistered(); send({ typ: "netzBeitreten", adresse: r.adresse, port: r.port }); });
  box.querySelectorAll("[data-team]").forEach((b) => b.onclick = () => { net.teamModus = b.dataset.team; renderNet(); broadcastLobby(); });
  $("netzStart")?.addEventListener("click", startNetGame);
  $("netzZuschauen")?.addEventListener("click", () => { netSend("host", { typ: "zuschauer" }); net.status = "Du schaust zu. Warte auf den Start …"; renderNet(); });
  $("netzBereit")?.addEventListener("click", () => {
    const c = compile(slots[0].bauplan, katalog, net.lobby?.baumodus ?? modus);
    if (c.fehler.length) { net.fehler = c.fehler[0]; renderNet(); return; }
    netSend("host", { typ: "bot", bauplan: slots[0].bauplan, steuerung: slots[0].steuerung });
    net.status = "Bot geschickt. Warte auf den Start …";
    renderNet();
  });
}

function broadcastLobby() {
  if (net.rolle !== "host") return;
  netSend("alle", {
    typ: "lobby", host: myName(), teamModus: net.teamModus, baumodus: modus,
    spieler: [{ name: myName(), bot: slots[0].bauplan?.name }, ...net.spieler.map((p) => ({ name: p.name, bot: p.zuschauer ? "schaut zu" : p.bauplan?.name ?? null }))],
  });
}

function onNet(m) {
  if (m.typ === "netzStatus") {
    net.rolle = m.rolle ?? null;
    net.fehler = m.fehler ?? "";
    net.status = "";
    net.spieler = [];
    net.lobby = null;
    net.code = m.code ?? null;
    net.server = m.server ?? null;
    if (net.rolle === "spieler") netSend("host", { typ: "hallo", name: myName(), version: KATALOG_FP, spielerId: registered ? me.id : null });
    if (!net.rolle && lockstep) netAbort("Netz beendet.");
  } else if (m.typ === "raeume") {
    net.raeume = m.liste ?? [];
  } else if (m.typ === "netz") {
    const msg = m.nachricht ?? {};
    if (net.rolle === "host") onHostMessage(m.von, msg);
    else if (net.rolle === "spieler") onClientMessage(msg);
  }
  renderNet();
}

function onHostMessage(from, msg) {
  if (from === "server") { if (lockstep) netAbort("Verbindung zum Arena-Server verloren."); net.rolle = null; net.fehler = "Verbindung zum Arena-Server verloren."; return; }
  const player = net.spieler.find((p) => p.id === from);
  if (msg.typ === "hallo") {
    if (msg.version !== KATALOG_FP) { netSend(from, { typ: "fehler", text: "Andere KI-Nexus-Version (Teile-Katalog). Bitte beide aktualisieren." }); return; }
    if (!player && net.spieler.length < 3) net.spieler.push({ id: from, name: String(msg.name ?? "Spieler").slice(0, 20), bauplan: null, steuerung: "regeln", spielerId: /^[0-9a-f]{16}$/.test(msg.spielerId ?? "") ? msg.spielerId : null });
    broadcastLobby();
  } else if (msg.typ === "bot" && player) {
    const c = compile(msg.bauplan, katalog, modus);
    if (c.fehler.length) { netSend(from, { typ: "fehler", text: `Bot ungültig: ${c.fehler[0]}` }); return; }
    player.bauplan = msg.bauplan;
    player.steuerung = ["regeln", "ki", "mensch"].includes(msg.steuerung) ? msg.steuerung : "regeln";
    broadcastLobby();
  } else if (msg.typ === "zuschauer" && player) {
    // Zuschauen (A6): kein Bot, bekommt trotzdem den Kampf (Takt und Eingaben) und rechnet ihn mit.
    player.bauplan = null;
    player.zuschauer = true;
    broadcastLobby();
  } else if (msg.typ === "signatur") {
    if (rated && rated.humans.includes(msg.id)) { rated.sigs[msg.id] = String(msg.wert ?? ""); trySubmit(); }
  } else if (msg.typ === "weg") {
    net.spieler = net.spieler.filter((p) => p.id !== from);
    lockstep?.onMessage?.(from, msg);
    broadcastLobby();
  } else if (lockstep instanceof LockstepHost) {
    lockstep.onMessage(from, msg);
  }
}

function onClientMessage(msg) {
  if (msg.typ === "weg") { if (lockstep) netAbort("Verbindung zum Host verloren."); net.rolle = null; net.fehler = "Verbindung zum Host verloren."; return; }
  if (msg.typ === "lobby") net.lobby = msg;
  else if (msg.typ === "fehler") net.fehler = String(msg.text ?? "Fehler");
  else if (msg.typ === "start") startNetMatch(msg, false);
  else if (msg.typ === "rangliste") { const el = $("pruefung"); if (el) el.textContent += ` · ${msg.text}`; }
  else if (lockstep instanceof LockstepClient) lockstep.onMessage(msg);
}

/** Host: Aufstellung festlegen, allen den Start schicken, selbst starten. */
function startNetGame() {
  const size = net.teamModus === "1v1" ? 2 : 4;
  const entries = [{ owner: "host", bauplan: slots[0].bauplan, steuerung: slots[0].steuerung },
    ...net.spieler.filter((p) => p.bauplan).map((p) => ({ owner: p.id, bauplan: p.bauplan, steuerung: p.steuerung }))].slice(0, size);
  for (let k = 1; entries.length < size; k++) entries.push({ owner: "host", bauplan: VORLAGEN[k % VORLAGEN.length], steuerung: "regeln" });
  const teams = net.teamModus === "2v2" ? [0, 0, 1, 1] : null;
  seed = (seed * 48271 + 11) % 100000;
  const arena = localStorage.getItem("arena") || "stahl";
  const spielerIds = entries.map((e) => (e.owner === "host" ? (e === entries[0] && registered ? me.id : null) : net.spieler.find((p) => p.id === e.owner)?.spielerId ?? null));
  const base = { typ: "start", seed, plaene: entries.map((e) => e.bauplan), teams, baumodus: modus, arena, match: newMatchId(), spieler: spielerIds, gefahren: true };
  for (const p of net.spieler) {
    const mine = entries.map((e, i) => (e.owner === p.id ? i : -1)).filter((i) => i >= 0);
    netSend(p.id, { ...base, du: mine, steuerung: mine.map((i) => entries[i].steuerung) });
  }
  const mine = entries.map((e, i) => (e.owner === "host" && i === 0 ? i : -1)).filter((i) => i >= 0);
  startNetMatch({ ...base, du: mine, steuerung: mine.map((i) => entries[i].steuerung) }, true, Object.fromEntries(entries.map((e, i) => [i, e.owner])));
}

function startNetMatch(start, isHost, owners = null) {
  const specs = [];
  for (const [i, plan] of (start.plaene ?? []).entries()) {
    const c = compile(plan, katalog, start.baumodus ?? "gleich");
    if (c.fehler.length) { netAbort(`Bot ${i + 1} ungültig: ${c.fehler[0]}`); return; }
    specs.push({ ...c.spec, id: `bot${i + 1}`, ...(start.teams ? { team: start.teams[i] } : {}) });
  }
  if (specs.length < 2) return;
  const ctrl = specs.map((_, i) => {
    const k = (start.du ?? []).indexOf(i);
    return k < 0 ? null : { steuerung: start.steuerung?.[k] ?? "regeln", ki: kiFor(slots[0]), denkt: false };
  });
  showArena(start.arena);
  newMatch(start.seed, null, specs, ctrl, { gefahren: start.gefahren !== false });
  lockstep = isHost
    ? new LockstepHost(match, netSend, owners, net.spieler.map((p) => p.id))
    : new LockstepClient(match, (msg) => netSend("host", msg));
  ctrl.forEach((c, i) => { if (c?.steuerung === "mensch") { sendInput(i, { art: "mensch", fahren: 0, drehen: 0, feuer: false }); grabKeyboard(); } });
  net.status = "";
  // Rangliste nur mit mindestens zwei angemeldeten Menschen.
  const humans = (start.spieler ?? []).filter((id) => id);
  rated = humans.length >= 2 && /^[0-9a-f]{16}$/.test(start.match ?? "")
    ? { base: { match: start.match, modus: start.baumodus === "frei" ? "ranked" : "gleich", spieler: start.spieler, teams: start.teams ?? null }, sigs: {}, humans, done: false }
    : null;
  running = true;
  document.body.classList.add("kampf");
  renderPrep();
  renderNet();
}

function netAbort(reason) {
  lockstep = null;
  running = false;
  document.body.classList.remove("kampf");
  $("sieger").textContent = "Abgebrochen";
  $("sieger").style.color = "";
  $("wie").textContent = reason;
  $("pruefung").textContent = "";
  $("ergebnis").style.display = "block";
  renderPrep();
  renderNet();
}

// ------------------------------------------------------------------ Replays (A6): speichern, laden, teilen (Dateien in data\arena\replays)
const replays = { offen: false, liste: [], status: "" };
function renderReplays() {
  const box = $("replays");
  box.style.display = replays.offen ? "block" : "none";
  if (!replays.offen) return;
  box.innerHTML = `<div class="reihe"><h2>Replays</h2><button id="rpZu">Schliessen</button></div>
    ${replays.liste.length ? `<table>${replays.liste.map((r, i) => `<tr><td>${esc(r.zeit)}</td><td>${esc(r.datei.replace(/^[0-9_-]+_/, "").replace(/\.json$/, ""))}</td><td><button data-rp="${i}">Abspielen</button></td></tr>`).join("")}</table>` : `<div class="teile">Noch keine Replays. Nach einem Kampf: „Replay speichern“.</div>`}
    <div class="reihe"><button id="rpImport" title="Replay-Datei von einem Freund öffnen">Importieren …</button><button id="rpOrdner">Ordner öffnen</button></div>
    <div class="teile">Teilen: die Datei aus dem Ordner schicken, der andere öffnet sie mit „Importieren“.</div>
    ${replays.status ? `<div class="status">${esc(replays.status)}</div>` : ""}`;
  $("rpZu").onclick = () => { replays.offen = false; renderReplays(); };
  $("rpImport").onclick = () => send({ typ: "replayImport" });
  $("rpOrdner").onclick = () => send({ typ: "replayOrdner" });
  box.querySelectorAll("[data-rp]").forEach((b) => b.onclick = () => send({ typ: "replayLaden", datei: replays.liste[Number(b.dataset.rp)].datei }));
}
function saveReplay() {
  if (!match?.over || !lastSpecs) return;
  const daten = {
    version: 1, katalog: KATALOG_FP, seed: match.seed, arena: localStorage.getItem("arena") || "stahl", gefahren: match.hazards,
    specs: lastSpecs, inputs: lastInputs, ergebnis: match.result, prufsumme: match.checksums.at(-1),
  };
  send({ typ: "replaySpeichern", name: lastSpecs.map((s) => s.name).join(" vs "), daten });
}
function onReplay(m) {
  if (m.typ === "replayListe") { replays.liste = m.liste ?? []; renderReplays(); return; }
  if (m.fehler) { replays.status = m.fehler; renderReplays(); return; }
  if (m.gespeichert) { $("pruefung").textContent += " · Replay gespeichert"; if (replays.offen) send({ typ: "replayListe" }); return; }
  const d = m.daten;
  if (!d?.specs || !Number.isInteger(d.seed)) { replays.status = "Kein gültiges Replay."; renderReplays(); return; }
  replays.status = d.katalog !== KATALOG_FP ? "Achtung: Replay aus einer anderen Version, kann anders ablaufen." : "";
  replays.offen = false;
  renderReplays();
  if (lockstep) return;
  showArena(d.arena);
  lastChecksums = null;
  begin(d.seed, d.inputs ?? [], d.specs, { gefahren: d.gefahren !== false });
}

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
let lastSpecs = null;
let botControls = []; // pro Bot: {steuerung, ki, denkt} wenn ich ihn lenke, sonst null
let lockstep = null; // LockstepHost oder LockstepClient im Netzspiel
const kiFor = (s) => (s.quelle === "ki" ? (modus === "gleich" ? "arena" : s.ki) : "arena");

/** Eine Eingabe für Bot i: lokal direkt einplanen, im Netzspiel über den Host (der den Tick festlegt). */
function sendInput(i, input, later = 0) {
  if (!match) return;
  if (lockstep instanceof LockstepHost) lockstep.input("host", i, input);
  else if (lockstep instanceof LockstepClient) lockstep.input(i, input);
  else match.queueInput(match.tick + later, i, input);
}

function hud(specs) {
  const half = Math.ceil(specs.length / 2);
  const card = (s) => `<div class="bot" style="--farbe:${s.farbe}"><div class="name"><span style="color:${s.farbe}">${esc(s.name)}</span><span id="hp_${s.id}"></span></div>
      <div class="balken"><div id="bar_${s.id}" style="background:${s.farbe};width:100%"></div></div>
      <div class="balken energie"><div id="en_${s.id}" style="background:#ffd24a;width:100%"></div></div>
      <div class="spruch" id="sp_${s.id}"></div></div>`;
  $("oben").innerHTML = specs.slice(0, half).map(card).join("") + `<div class="mitte"><div class="zeit" id="zeit">2:00</div><div class="grube" id="grube"></div></div>`
    + specs.slice(half).map(card).join("");
}

function newMatch(useSeed, inputs = null, specsOverride = null, ctrl = null, options = {}) {
  const specs = specsOverride ?? slots.map(slotSpec);
  if (specs.some((s) => !s)) return;
  botControls = ctrl ?? slots.map((s) => ({ steuerung: s.steuerung, ki: kiFor(s), denkt: false }));
  lastSpecs = specs;
  if (!ctrl) lockstep = null;
  for (const v of views) scene.remove(v.root);
  match?.free();
  match = new Match(RAPIER, specs, useSeed, options);
  matchId++;
  replaying = !!inputs;
  if (inputs) for (const i of inputs) match.queueInput(i.tick, i.bot, i.input);
  else if (!ctrl) botControls.forEach((c, i) => { if (c?.steuerung === "mensch") match.queueInput(0, i, { art: "mensch", fahren: 0, drehen: 0, feuer: false }); });
  lastSent = null;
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
    for (const weapon of v.weapons) {
      if (art === "drehbalken") weapon.rotateY(b.spin * dt * 45);
      else if (art === "saege") weapon.rotateZ(-dt * 40);
      else if (art === "trommel" || art === "vertikal") weapon.rotateZ(-(0.15 + b.spin) * dt * 40);
      else if (art === "hammer") weapon.rotation.z = v.base * (1 - b.flip);
      else if (art === "flipper") weapon.rotation.z = v.base + b.flip * 0.9;
      else if (art === "heber") weapon.rotation.z = b.flip * 0.5;
    }
    for (const { jaw, sign } of v.jaws) jaw.rotation.y = sign * 0.45 * (1 - b.flip);
    // Flammen aus der Düse, Gegner brennen nach
    if (b.flame && v.nozzle && dt > 0) flames(v.root.localToWorld(v.nozzle.clone()), new THREE.Vector3(1, 0.05, 0).applyQuaternion(v.root.quaternion), 6);
    if (b.burn && dt > 0 && Math.random() < 0.5) flames(v.root.position.clone().add(new THREE.Vector3(0, 0.45, 0)), new THREE.Vector3(0, 1, 0), 1, 0.6);
    $(`hp_${b.id}`).textContent = b.reason ? b.reason : `${b.hp}`;
    $(`bar_${b.id}`).style.width = `${(100 * b.hp) / b.maxHp}%`;
    $(`en_${b.id}`).style.width = `${100 * b.energy}%`;
  });
  const left = Math.max(0, MAX_SECONDS - match.tick / TICK_RATE);
  $("zeit").textContent = `${Math.floor(left / 60)}:${String(Math.floor(left % 60)).padStart(2, "0")}`;
  const pit = match.pitCountdown;
  $("grube").textContent = pit > 0 ? `Grube in ${Math.ceil(pit)} s` : "Grube offen";
  if (pitCover && match.pitOpen) pitCover.position.y = Math.max(pitCover.userData.y0 - 3.3, pitCover.position.y - dt * 4);
  drawHazards(dt);
  for (; eventIndex < match.events.length; eventIndex++) {
    const e = match.events[eventIndex];
    if (e.art === "arenaHammer") { hammerSlam = 1; sound?.("hammer"); continue; }
    sound?.(e.art, e);
    const target = views.find((v) => v.spec.id === e.an);
    if (target) {
      if (e.art === "flamme" || e.art === "grube" || e.art === "aufrichten") continue;
      const color = e.art === "flip" ? 0xffd24a : e.art === "saege" ? 0xffa040 : e.art === "zange" ? 0xd0d8ff : 0xfff3c0;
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
  const plans = JSON.stringify(lastSpecs);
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
  if (lockstep && rated) finishRated();
  $("ergebnis").style.display = "block";
  $("replay").disabled = false;
  running = false;
  lockstep = null;
  document.body.classList.remove("kampf");
  renderPrep();
  renderNet();
}

function begin(useSeed, inputs = null, specs = null, options = {}) {
  vitrine = false;
  document.body.classList.add("kampf");
  if (!inputs && slots.some((s) => s.steuerung === "mensch")) grabKeyboard();
  tone(220, 220, 0.6, "square", 0.08);
  newMatch(useSeed, inputs, specs, null, options);
  if (!match) return;
  running = true;
  renderPrep();
}
$("start").onclick = () => begin(seed);
$("neu").onclick = () => { seed = (seed * 48271 + 11) % 100000; lastChecksums = null; begin(seed); };
$("replay").onclick = () => begin(lastSeed, lastInputs, lastSpecs, { gefahren: match?.hazards !== false });
$("tempo").onclick = () => { speed = speed === 1 ? 2 : speed === 2 ? 4 : 1; $("tempo").textContent = `${speed}×`; };

renderPrep();
renderNet();
$("replaysKnopf").onclick = () => { replays.offen = !replays.offen; renderReplays(); if (replays.offen) send({ typ: "replayListe" }); };
$("replaySpeichern").onclick = saveReplay;
$("ranglisteKnopf").onclick = () => { rangliste.offen = !rangliste.offen; renderRangliste(); if (rangliste.offen) loadRangliste(); };
newMatch(seed);
// Zum Prüfen (Entwicklung): window.arenaDebug().zeige(2, 7) stellt Vorlage 2 gegen 7 auf, die Kamera schaut nah auf Bot 1.
window.arenaDebug = () => ({
  match, slots, katalog,
  zeige(a, b) {
    slots[0].bauplan = VORLAGEN[a]; slots[1].bauplan = VORLAGEN[b];
    newMatch(seed);
    controls.autoRotate = false;
    vitrine = true;
    const p = views[0].root.position;
    controls.target.set(p.x, 0.25, p.z);
    camera.position.set(p.x - 1.3, 1.1, p.z + 1.5);
    return VORLAGEN[a].name + " / " + VORLAGEN[b].name;
  },
});

// Kamera schaut weich auf die Mitte zwischen den Bots (nur Optik).
const focus = new THREE.Vector3();
let vitrine = false;
// Kameras (A6): Übersicht folgt der Mitte, Verfolger fährt hinter einem Bot, Frei bleibt stehen, Kino wechselt selbst.
const KAMERAS = { uebersicht: "Übersicht", verfolger: "Verfolger", frei: "Frei", kino: "Kino" };
let kamera = localStorage.getItem("arenaKamera") || "uebersicht";
let kinoUhr = 0, kinoBot = 0;
const camGoal = new THREE.Vector3();
function chase(i, dt, close = false) {
  const v = views[i];
  if (!v) return false;
  // Fahrtrichtung flach. Steht der Bot hochkant oder liegt er falsch, gilt die letzte gute Richtung.
  const fwd = new THREE.Vector3(1, 0, 0).applyQuaternion(v.root.quaternion);
  if (Math.abs(fwd.y) > 0.6 || fwd.lengthSq() < 0.01) fwd.copy(v.lastFwd ?? new THREE.Vector3(1, 0, 0));
  fwd.y = 0;
  fwd.normalize();
  v.lastFwd = fwd.clone();
  // Nah (selbst steuern): knapp hinter und über dem Bot, Blick etwas nach vorne. Sonst weiter weg.
  camGoal.copy(v.root.position).addScaledVector(fwd, close ? -1.45 : -2.4).add(new THREE.Vector3(0, close ? 0.75 : 1.3, 0));
  // Nie hinter die Bande: bleibt die Kamera innerhalb der Arena, geht sie dafür etwas höher.
  const r = Math.hypot(camGoal.x, camGoal.z);
  if (r > 8.4) { camGoal.x *= 8.4 / r; camGoal.z *= 8.4 / r; camGoal.y += (r - 8.4) * 0.8; }
  camera.position.lerp(camGoal, Math.min(1, dt * (close ? 6 : 3)));
  const look = v.root.position.clone().addScaledVector(fwd, close ? 1.2 : 0).add(new THREE.Vector3(0, 0.3, 0));
  controls.target.lerp(look, Math.min(1, dt * (close ? 8 : 5)));
  return true;
}
function myBot() {
  const i = botControls.findIndex((c) => c && c.steuerung !== "regeln");
  return i >= 0 ? i : Math.max(0, botControls.findIndex((c) => c));
}
function setKamera(k) {
  kamera = k;
  localStorage.setItem("arenaKamera", k);
  controls.autoRotate = k === "uebersicht";
  $("kamera").textContent = `Kamera: ${KAMERAS[k]}`;
}
function follow(dt = 0.016) {
  if (!match || vitrine) return;
  if (kamera === "frei") return;
  // Wer selbst steuert, sitzt knapp hinter seinem Bot (Third Person).
  const human = botControls.findIndex((c) => c?.steuerung === "mensch");
  if (human >= 0 && running && !replaying && !match.bots[human]?.reason) { controls.autoRotate = false; chase(human, dt, true); return; }
  controls.autoRotate = kamera === "uebersicht";
  if (kamera === "verfolger" && chase(myBot(), dt)) return;
  if (kamera === "kino") {
    kinoUhr -= dt;
    if (kinoUhr <= 0) { kinoUhr = 6; kinoBot = (kinoBot + 1) % (views.length + 1); }
    if (kinoBot < views.length && !match.bots[kinoBot]?.reason && chase(kinoBot, dt)) return;
  }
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
const STEER_KEYS = ["KeyW", "KeyA", "KeyS", "KeyD", "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Space"];
const typing = (e) => e.target instanceof HTMLInputElement && e.target.type !== "range";
// Tasten gehen an den Bot, nicht an Knöpfe: Leertaste würde sonst den Knopf mit dem Fokus nochmals drücken.
addEventListener("keydown", (e) => {
  if (typing(e) || !STEER_KEYS.includes(e.code)) return;
  keys.add(e.code);
  e.preventDefault();
}, true);
addEventListener("keyup", (e) => { keys.delete(e.code); if (!typing(e) && STEER_KEYS.includes(e.code)) e.preventDefault(); }, true);
// Nach einem Klick behält kein Knopf den Fokus; Klick in die Arena holt die Tastatur in die Seite (auch aus KI-Nexus heraus).
document.addEventListener("click", (e) => e.target.closest?.("button")?.blur());
renderer.domElement.tabIndex = 0;
renderer.domElement.style.outline = "none";
renderer.domElement.addEventListener("pointerdown", () => { renderer.domElement.focus(); send({ typ: "fokus" }); });
function grabKeyboard() {
  document.activeElement?.blur?.();
  renderer.domElement.focus();
  send({ typ: "fokus" });
}
addEventListener("blur", () => keys.clear());
function humanInput() {
  const i = botControls.findIndex((c) => c?.steuerung === "mensch");
  if (i < 0 || replaying) return;
  const k = (a, b) => keys.has(a) || keys.has(b);
  const input = { art: "mensch", fahren: (k("KeyW", "ArrowUp") ? 1 : 0) - (k("KeyS", "ArrowDown") ? 1 : 0), drehen: (k("KeyA", "ArrowLeft") ? 1 : 0) - (k("KeyD", "ArrowRight") ? 1 : 0), feuer: keys.has("Space") };
  const key = JSON.stringify(input);
  if (key !== lastSent) { lastSent = key; sendInput(i, input); }
}
// KI-Taktik: alle 3 Sekunden (Spielzeit) einen Lagebericht schicken, solange keine Antwort offen ist.
function askTactics() {
  if (!host || replaying) return;
  botControls.forEach((c, i) => {
    if (c?.steuerung !== "ki" || c.denkt || match.bots[i].reason) return;
    if (match.tick !== 1 && match.tick % (3 * TICK_RATE) !== 0) return;
    c.denkt = true;
    send({ typ: "taktik", slot: i, ki: c.ki, name: match.bots[i].spec.name, lage: match.report(i), match: matchId });
  });
}

// ------------------------------------------------------------------ Sound (A6): alles im Browser erzeugt, keine Tondateien
let audio = null, master = null, noiseBuffer = null;
const hums = [];
let volume = Number(localStorage.getItem("arenaLaut") ?? 0.6);
function audioStart() {
  if (audio) return;
  audio = new AudioContext();
  master = audio.createGain();
  master.gain.value = volume;
  master.connect(audio.destination);
  noiseBuffer = audio.createBuffer(1, audio.sampleRate, audio.sampleRate);
  const data = noiseBuffer.getChannelData(0);
  for (let i = 0; i < data.length; i++) data[i] = Math.random() * 2 - 1;
}
addEventListener("pointerdown", audioStart);
addEventListener("keydown", audioStart);
function noise(duration, type, freq, gain, q = 1) {
  if (!audio) return;
  const src = audio.createBufferSource();
  src.buffer = noiseBuffer;
  const f = audio.createBiquadFilter();
  f.type = type; f.frequency.value = freq; f.Q.value = q;
  const g = audio.createGain();
  const t = audio.currentTime;
  g.gain.setValueAtTime(gain, t);
  g.gain.exponentialRampToValueAtTime(0.001, t + duration);
  src.connect(f).connect(g).connect(master);
  src.start(t, Math.random() * 0.5);
  src.stop(t + duration);
}
function tone(from, to, duration, type, gain) {
  if (!audio) return;
  const o = audio.createOscillator(), g = audio.createGain(), t = audio.currentTime;
  o.type = type;
  o.frequency.setValueAtTime(from, t);
  o.frequency.exponentialRampToValueAtTime(to, t + duration);
  g.gain.setValueAtTime(gain, t);
  g.gain.exponentialRampToValueAtTime(0.001, t + duration);
  o.connect(g).connect(master);
  o.start(t);
  o.stop(t + duration);
}
/** Ton zu einem Ereignis aus der Simulation. */
function sound(art) {
  if (!audio) return;
  if (art === "treffer" || art === "sporn") { noise(0.25, "bandpass", 1800, 0.9, 0.8); tone(160, 50, 0.25, "sine", 0.6); }
  else if (art === "hammer") { tone(120, 35, 0.35, "sine", 0.9); noise(0.2, "lowpass", 900, 0.6); }
  else if (art === "flip") { tone(300, 900, 0.15, "square", 0.12); noise(0.12, "highpass", 2500, 0.3); }
  else if (art === "saege") noise(0.12, "highpass", 4500, 0.25, 4);
  else if (art === "zange") { tone(90, 60, 0.2, "sawtooth", 0.25); noise(0.15, "bandpass", 1200, 0.3); }
  else if (art === "ko") { tone(220, 40, 0.8, "sawtooth", 0.4); noise(2.2, "bandpass", 1100, 0.5, 0.4); }
  else if (art === "grube") { tone(600, 900, 0.5, "square", 0.12); setTimeout(() => tone(600, 900, 0.5, "square", 0.12), 600); }
}
/** Motoren (Brummen nach Tempo) und Flammen-Rauschen, jedes Bild. */
function engineSounds() {
  if (!audio || !match) return;
  while (hums.length < views.length) {
    const o = audio.createOscillator(), f = audio.createBiquadFilter(), g = audio.createGain();
    o.type = "sawtooth"; f.type = "lowpass"; f.frequency.value = 400; g.gain.value = 0;
    o.connect(f).connect(g).connect(master);
    o.start();
    hums.push({ o, g });
  }
  hums.forEach((h, i) => {
    const b = match.bots[i];
    const speed = b && !b.reason && running ? Math.hypot(b.body.linvel().x, b.body.linvel().z) : 0;
    h.o.frequency.setTargetAtTime(45 + speed * 22, audio.currentTime, 0.1);
    h.g.gain.setTargetAtTime(i < views.length && running ? 0.015 + speed * 0.012 : 0, audio.currentTime, 0.1);
  });
  if (running && match.bots.some((b) => b.flame > 0) && Math.random() < 0.5) noise(0.15, "lowpass", 700, 0.25);
}
$("laut").value = volume;
$("laut").oninput = (e) => { volume = Number(e.target.value); localStorage.setItem("arenaLaut", volume); if (master) master.gain.value = volume; };
$("kamera").onclick = () => { const keys = Object.keys(KAMERAS); setKamera(keys[(keys.indexOf(kamera) + 1) % keys.length]); };
addEventListener("keydown", (e) => { if (e.code === "KeyC" && !(e.target instanceof HTMLInputElement)) $("kamera").click(); });
setKamera(kamera);

// ------------------------------------------------------------------ Schleife: feste Schritte, Bild so oft wie möglich
const clock = new THREE.Clock();
renderer.setAnimationLoop(() => {
  const dt = Math.min(clock.getDelta(), 0.1);
  if (running && match && !match.over) {
    accumulator += dt * (lockstep ? 1 : speed);
    // Im Netzspiel darf ein Spieler, der hinten ist, schneller aufholen.
    const behind = lockstep instanceof LockstepClient && lockstep.bis - match.tick > 14;
    let steps = 0;
    while ((accumulator >= 1 / TICK_RATE || (behind && steps < 6)) && !match.over && (!lockstep || lockstep.canStep())) {
      humanInput();
      askTactics();
      match.step();
      lockstep?.afterStep();
      accumulator = Math.max(0, accumulator - 1 / TICK_RATE);
      steps++;
    }
    if (lockstep?.error) netAbort(lockstep.error);
    else if (match.over) showResult();
  }
  draw(running ? dt * speed : 0);
  follow(dt);
  updateSparks(dt);
  updateFlames(dt);
  engineSounds();
  controls.update();
  renderer.render(scene, camera);
});
