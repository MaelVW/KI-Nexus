// Arena-Darstellung (Bauplan A0): three.js zeigt, was sim.js rechnet. Die Darstellung beeinflusst den Kampf nie.
import * as THREE from "three";
import { GLTFLoader } from "three/addons/loaders/GLTFLoader.js";
import { OrbitControls } from "three/addons/controls/OrbitControls.js";
import RAPIER from "./lib/rapier.mjs";
import { Match, TICK_RATE, MAX_SECONDS } from "./sim.js";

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
async function showArena(key) {
  if (!ARENAS[key]) key = "stahl";
  arenaCache[key] ??= await load(ARENAS[key]).then((g) => { shadows(g.scene); return g.scene; });
  if (arenaRoot) scene.remove(arenaRoot);
  arenaRoot = arenaCache[key];
  scene.add(arenaRoot);
  for (const b of $("arena").querySelectorAll("button")) b.classList.toggle("an", b.dataset.arena === key);
  localStorage.setItem("arena", key);
}
const [, specs] = await Promise.all([
  RAPIER.init(),
  fetch("bots.json").then((r) => r.json()),
  showArena(params.get("arena") || localStorage.getItem("arena") || "stahl"),
]);
for (const b of $("arena").querySelectorAll("button")) b.onclick = () => showArena(b.dataset.arena);
const botModels = {};
for (const spec of specs) botModels[spec.id] = (await load(spec.modell)).scene;
$("laden").remove();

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

// ------------------------------------------------------------------ Kampf
let match = null;
let views = [];
let seed = Date.now() % 100000;
let lastChecksums = null;
let lastSeed = null;
let speed = 1;
let accumulator = 0;
let eventIndex = 0;

function hud() {
  $("oben").innerHTML = "";
  const left = specs[0], right = specs[1];
  const card = (s) => `<div class="bot"><div class="name"><span style="color:${s.farbe}">${s.name}</span><span id="hp_${s.id}"></span></div>
      <div class="balken"><div id="bar_${s.id}" style="background:${s.farbe};width:100%"></div></div>
      <div class="balken energie"><div id="en_${s.id}" style="background:#ffd24a;width:100%"></div></div></div>`;
  $("oben").innerHTML = card(left) + `<div class="zeit" id="zeit">2:00</div>` + card(right);
}

function newMatch(useSeed) {
  for (const v of views) scene.remove(v.root);
  match?.free();
  match = new Match(RAPIER, specs, useSeed);
  eventIndex = 0;
  accumulator = 0;
  views = specs.map((spec) => {
    const root = botModels[spec.id].clone(true);
    shadows(root);
    const weapon = root.getObjectByName("weapon");
    scene.add(root);
    return { spec, root, weapon, base: weapon ? weapon.quaternion.clone() : null };
  });
  $("ergebnis").style.display = "none";
  $("info").textContent = `Seed ${useSeed}`;
  hud();
  draw(0);
}

function draw(dt) {
  const snap = match.snapshot();
  snap.forEach((b, i) => {
    const v = views[i];
    v.root.position.set(b.p.x, b.p.y, b.p.z);
    v.root.quaternion.set(b.q.x, b.q.y, b.q.z, b.q.w);
    if (v.weapon) {
      if (v.spec.waffe.art === "drehbalken") v.weapon.rotateY(b.spin * dt * 45);
      else v.weapon.quaternion.copy(v.base).multiply(new THREE.Quaternion().setFromAxisAngle(new THREE.Vector3(0, 0, 1), b.flip * 0.9));
    }
    $(`hp_${b.id}`).textContent = b.reason ? b.reason : `${b.hp}`;
    $(`bar_${b.id}`).style.width = `${(100 * b.hp) / b.maxHp}%`;
    $(`en_${b.id}`).style.width = `${100 * b.energy}%`;
  });
  const left = Math.max(0, MAX_SECONDS - match.tick / TICK_RATE);
  $("zeit").textContent = `${Math.floor(left / 60)}:${String(Math.floor(left % 60)).padStart(2, "0")}`;
  for (; eventIndex < match.events.length; eventIndex++) {
    const e = match.events[eventIndex];
    const target = views.find((v) => v.spec.id === e.an);
    if (target) burst(target.root.position.clone().add(new THREE.Vector3(0, 0.5, 0)), e.art === "flip" ? 0xffd24a : 0xfff3c0, e.art === "ko" ? 60 : 24);
  }
}

function showResult() {
  const r = match.result;
  const winner = specs.find((s) => s.id === r.winner);
  $("sieger").textContent = winner ? `${winner.name} gewinnt!` : r.how;
  $("sieger").style.color = winner ? winner.farbe : "";
  $("wie").textContent = `${r.how} nach ${(r.tick / TICK_RATE).toFixed(1)} s${r.out.length ? " · " + r.out.join(", ") : ""}`;
  const sum = match.checksums.at(-1);
  if (lastSeed === match.seed && lastChecksums) {
    const same = JSON.stringify(lastChecksums) === JSON.stringify(match.checksums);
    $("pruefung").textContent = same ? `Replay identisch ✓ (Prüfsumme ${sum})` : `Replay WEICHT AB ✗ (${sum})`;
  } else {
    $("pruefung").textContent = `Prüfsumme ${sum}`;
  }
  lastSeed = match.seed;
  lastChecksums = [...match.checksums];
  $("ergebnis").style.display = "block";
  $("replay").disabled = false;
  $("start").disabled = false;
  running = false;
}

let running = false;
$("start").onclick = () => { newMatch(seed); running = true; $("start").disabled = true; };
$("neu").onclick = () => { seed = (seed * 48271 + 11) % 100000; lastChecksums = null; newMatch(seed); running = true; $("start").disabled = true; };
$("replay").onclick = () => { newMatch(lastSeed); running = true; $("start").disabled = true; };
$("tempo").onclick = () => { speed = speed === 1 ? 2 : speed === 2 ? 4 : 1; $("tempo").textContent = `${speed}×`; };

newMatch(seed);
window.arenaDebug = () => ({ match, specs });

// Kamera schaut weich auf die Mitte zwischen den Bots (nur Optik).
const focus = new THREE.Vector3();
function follow() {
  const alive = views.filter((v, i) => !match.bots[i].reason);
  if (alive.length === 0) return;
  focus.set(0, 0, 0);
  for (const v of alive) focus.add(v.root.position);
  focus.multiplyScalar(1 / alive.length);
  focus.y = 0;
  controls.target.lerp(focus, 0.04);
}

// ------------------------------------------------------------------ Schleife: feste Schritte, Bild so oft wie möglich
const clock = new THREE.Clock();
renderer.setAnimationLoop(() => {
  const dt = Math.min(clock.getDelta(), 0.1);
  if (running && !match.over) {
    accumulator += dt * speed;
    while (accumulator >= 1 / TICK_RATE && !match.over) {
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
