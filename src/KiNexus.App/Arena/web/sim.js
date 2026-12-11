// Arena-Simulation (Bauplan A0): deterministischer Roboterkampf mit Rapier.
// Gleiche Bots + gleicher Seed = genau derselbe Kampf, auf jedem PC (feste Schrittweite, eigener Zufall,
// Rapier in der deterministischen Ausgabe). Kein Zugriff auf three.js: läuft auch in Node (Prüfung).
// Achsen wie glTF: Y oben, ein Bot schaut lokal nach +X.

export const TICK_RATE = 60;
export const MAX_SECONDS = 120;
export const ARENA_RADIUS = 9.0;
const UPSIDE_DOWN_TICKS = 5 * TICK_RATE;
/** Wer so lange nicht fahren kann (z.B. hochkant an der Bande), verliert („bewegungsunfähig“, wie bei Robot Wars). */
const STUCK_TICKS = 8 * TICK_RATE;
/** Taktiken, die eine KI im Kampf wählen kann (A2). "regeln" = zurück zu den eigenen Regeln. */
export const TAKTIKEN = ["angreifen", "zurueckziehen", "umkreisen", "zurMitte", "vonGrubeWeg", "warten", "regeln"];
/** Grube in der Mitte (A1): quadratisch, öffnet sich nach einer Minute. Wer hineinfällt, verliert. */
export const PIT_HALF = 1.5;
export const PIT_OPEN_TICK = 60 * TICK_RATE;
const PIT_DEPTH = 3;
/**
 * Gefahren der Arena (A6), fest nach Zeitplan, damit alle PCs gleich rechnen.
 * Bodensägen: fahren alle 20 s für 4 s aus (ab Sekunde 10). Arena-Hammer an der Bande: schlägt zu, wenn ein Bot in seinem Feld steht.
 */
export const SAWS = [{ x: 0, z: 5 }, { x: 0, z: -5 }];
export const SAW_RADIUS = 0.65;
export const HAMMER = { x: -6.4, z: -4.6, radius: 1.3 };
const SAW_PERIOD = 20 * TICK_RATE, SAW_START = 10 * TICK_RATE, SAW_UP = 4 * TICK_RATE;
const HAMMER_WINDUP = 30, HAMMER_COOLDOWN = 5 * TICK_RATE;
export const sawActive = (tick) => tick >= SAW_START && (tick - SAW_START) % SAW_PERIOD < SAW_UP;

/** Kleiner, schneller Zufall mit Seed (mulberry32). Nie Math.random im Kampf. */
export function rng(seed) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

const clamp = (v, lo, hi) => (v < lo ? lo : v > hi ? hi : v);

/** Dreht einen Vektor mit einer Quaternion {x,y,z,w}. */
function rotate(q, v) {
  const ix = q.w * v.x + q.y * v.z - q.z * v.y;
  const iy = q.w * v.y + q.z * v.x - q.x * v.z;
  const iz = q.w * v.z + q.x * v.y - q.y * v.x;
  const iw = -q.x * v.x - q.y * v.y - q.z * v.z;
  return {
    x: ix * q.w + iw * -q.x + iy * -q.z - iz * -q.y,
    y: iy * q.w + iw * -q.y + iz * -q.x - ix * -q.z,
    z: iz * q.w + iw * -q.z + ix * -q.y - iy * -q.x,
  };
}

/** Winkel auf -PI..PI. */
const wrap = (a) => {
  while (a > Math.PI) a -= 2 * Math.PI;
  while (a < -Math.PI) a += 2 * Math.PI;
  return a;
};

export class Match {
  /**
   * @param RAPIER initialisiertes Rapier-Modul
   * @param specs Bot-Beschreibungen (bots.json)
   * @param seed Zahl, bestimmt Startlage und alles Zufällige
   */
  /** options.gefahren: Bodensägen und Arena-Hammer (Standard an). */
  constructor(RAPIER, specs, seed, options = {}) {
    this.R = RAPIER;
    this.seed = seed >>> 0;
    this.random = rng(this.seed);
    this.tick = 0;
    this.over = false;
    this.result = null;
    this.checksums = [];
    this.events = [];
    // Eingaben (A2): KI-Taktik und Mensch. Sie gelten ab einem bestimmten Tick und werden mitgeschrieben,
    // damit ein Replay (und später das Netzspiel) genau gleich abläuft.
    this.inputs = [];
    this.pending = [];
    this.world = new RAPIER.World({ x: 0, y: -9.81, z: 0 });
    this.world.timestep = 1 / TICK_RATE;
    this.buildArena();
    this.hazards = options.gefahren !== false;
    this.hammer = { phase: 0, wait: 0, cooldown: 0 }; // phase: 0 Ruhe, 1..WINDUP ausholen, dann Schlag
    const count = specs.length;
    this.bots = specs.map((spec, i) => this.spawn({ ...spec, id: spec.id || `bot${i + 1}` }, i, count));
  }

  buildArena() {
    const R = this.R;
    const ground = this.world.createRigidBody(R.RigidBodyDesc.fixed());
    // Boden mit quadratischem Loch für die Grube: vier Platten rundherum, der Deckel ist ein eigener Körper.
    const P = PIT_HALF, S = 30;
    const plate = (hx, hz, x, z) => this.world.createCollider(R.ColliderDesc.cuboid(hx, 0.5, hz).setTranslation(x, -0.5, z).setFriction(0.8), ground);
    plate((S - P) / 2, S, -(S + P) / 2, 0);
    plate((S - P) / 2, S, (S + P) / 2, 0);
    plate(P, (S - P) / 2, 0, -(S + P) / 2);
    plate(P, (S - P) / 2, 0, (S + P) / 2);
    this.world.createCollider(R.ColliderDesc.cuboid(P, 0.5, P).setTranslation(0, -PIT_DEPTH - 0.5, 0).setFriction(0.8), ground);
    for (const [hx, hz, x, z] of [[0.05, P, -P - 0.05, 0], [0.05, P, P + 0.05, 0], [P, 0.05, 0, -P - 0.05], [P, 0.05, 0, P + 0.05]]) {
      this.world.createCollider(R.ColliderDesc.cuboid(hx, PIT_DEPTH / 2, hz).setTranslation(x, -PIT_DEPTH / 2, z), ground);
    }
    this.pitCover = this.world.createCollider(R.ColliderDesc.cuboid(P, 0.5, P).setTranslation(0, -0.5, 0).setFriction(0.8), ground);
    this.pitOpen = false;
    const segments = 64;
    const half = (Math.PI * (ARENA_RADIUS + 0.2)) / segments + 0.05;
    for (let i = 0; i < segments; i++) {
      const a = (2 * Math.PI * i) / segments;
      const r = ARENA_RADIUS + 0.2;
      // Drehung um Y so, dass die lange Seite tangential liegt.
      const angle = -a + Math.PI / 2;
      const q = { x: 0, y: Math.sin(angle / 2), z: 0, w: Math.cos(angle / 2) };
      this.world.createCollider(
        R.ColliderDesc.cuboid(half, 0.6, 0.2).setTranslation(r * Math.cos(a), 0.6, r * Math.sin(a)).setRotation(q).setRestitution(0.3),
        ground,
      );
    }
  }

  spawn(spec, index, count) {
    const R = this.R;
    // Startfelder gegenüber, kleiner Zufall in der Blickrichtung.
    const a = (2 * Math.PI * index) / count;
    const x = 5.5 * Math.cos(a);
    const z = 5.5 * Math.sin(a);
    // Drehung θ um Y bringt +X nach (cos θ, 0, -sin θ): zur Mitte schauen, mit etwas Zufall.
    const heading = Math.atan2(z, -x) + (this.random() - 0.5) * 0.4;
    const q = { x: 0, y: Math.sin(heading / 2), z: 0, w: Math.cos(heading / 2) };
    const body = this.world.createRigidBody(
      R.RigidBodyDesc.dynamic().setTranslation(x, 0.02, z).setRotation(q).setLinearDamping(0.2).setAngularDamping(1.5).setCanSleep(false),
    );
    const hull = spec.rumpf;
    let desc;
    if (hull.form === "keil") {
      const L = hull.laenge, W = hull.breite, H = hull.hoehe, b = hull.boden;
      const pts = new Float32Array([
        -L / 2, b, -W / 2, L / 2, b, -W / 2, L / 2, b, W / 2, -L / 2, b, W / 2,
        -L / 2, b + H, -W / 2, -L / 2, b + H, W / 2, L / 2 - 0.05, b + 0.04, -W / 2, L / 2 - 0.05, b + 0.04, W / 2,
        // Räder als Bodenkontakt
        -L * 0.4, 0, -W / 2, L * 0.4, 0, -W / 2, L * 0.4, 0, W / 2, -L * 0.4, 0, W / 2,
      ]);
      desc = R.ColliderDesc.convexHull(pts);
    } else {
      desc = R.ColliderDesc.cuboid(hull.laenge / 2, (hull.mitteHoehe + hull.hoehe / 2) / 2, hull.breite / 2).setTranslation(
        0, (hull.mitteHoehe + hull.hoehe / 2) / 2, 0);
    }
    const chassis = this.world.createCollider(desc.setMass(spec.masse).setFriction(0.3).setRestitution(0.2), body);

    const w = spec.waffe;
    let sensorDesc;
    if (w.art === "drehbalken") {
      sensorDesc = R.ColliderDesc.cylinder(0.1, w.radius).setTranslation(0, w.hoehe, 0);
    } else if (w.art !== "keine") {
      // Flammen reichen nach vorne hinaus, alle anderen Waffen sitzen an der Front.
      const x = w.art === "flamme" ? hull.laenge / 2 + w.reichweite / 2 - 0.1 : hull.laenge / 2 - w.reichweite / 2 + 0.15;
      sensorDesc = R.ColliderDesc.cuboid(w.reichweite / 2, 0.25, hull.breite / 2).setTranslation(x, 0.35, 0);
    }
    const sensor = sensorDesc ? this.world.createCollider(sensorDesc.setSensor(true).setMass(0), body) : null;
    // Rammsporne: schmaler Fühler direkt vor der Front.
    const spikes = spec.sporne
      ? this.world.createCollider(R.ColliderDesc.cuboid(0.08, 0.15, hull.breite / 2).setTranslation(hull.laenge / 2 + 0.06, 0.25, 0).setSensor(true).setMass(0), body)
      : null;
    return {
      spec, body, chassis, sensor, spikes, spikeCooldown: 0, burn: 0, burnBy: null, flame: 0,
      hp: spec.leben, maxHp: spec.leben,
      energy: 1, cooldown: 0, flip: 0, spin: 0,
      // Teams (A3): 2 gegen 2 = gleiche Zahl; ohne Angabe ist jeder sein eigenes Team (jeder gegen jeden).
      team: Number.isInteger(spec.team) ? spec.team : index,
      upsideDown: 0, stuck: 0, righting: 0, out: false, reason: null,
      control: null, // null = Regeln, {art:"taktik", taktik, tempo} oder {art:"mensch", fahren, drehen, feuer}
      throttle: 0, turn: 0,
    };
  }

  // ---------------------------------------------------------------- Lage (für Regeln, später auch für die KI-Taktik)

  view(bot) {
    const p = bot.body.translation();
    const q = bot.body.rotation();
    const fwd = rotate(q, { x: 1, y: 0, z: 0 });
    const up = rotate(q, { x: 0, y: 1, z: 0 });
    const heading = Math.atan2(-fwd.z, fwd.x);
    const enemies = this.bots.filter((b) => b.team !== bot.team && !b.reason);
    let target = null, best = Infinity;
    for (const e of enemies) {
      const ep = e.body.translation();
      const d = Math.hypot(ep.x - p.x, ep.z - p.z);
      if (d < best) { best = d; target = e; }
    }
    let angleToEnemy = 0;
    if (target) {
      const ep = target.body.translation();
      angleToEnemy = wrap(Math.atan2(-(ep.z - p.z), ep.x - p.x) - heading);
    }
    const r = Math.hypot(p.x, p.z);
    const angleToCenter = r < 0.01 ? 0 : wrap(Math.atan2(p.z, -p.x) - heading);
    return { p, fwd, up, heading, target, distance: best, angleToEnemy, angleToCenter, radius: r, nearPit: this.pitOpen && r < PIT_HALF + 1.3 };
  }

  /** Regeln aus bots.json: die erste passende gilt. */
  /**
   * Eine Eingabe einplanen. Sie gilt ab Tick <tick> (nicht früher als jetzt). Werte werden gerundet und geprüft,
   * damit sie im Protokoll genau gleich wieder ankommen.
   */
  queueInput(tick, botIndex, input) {
    const t = Math.max(tick | 0, this.tick);
    let clean;
    if (input.art === "mensch") {
      clean = { art: "mensch", fahren: clamp(Math.round((input.fahren || 0) * 100) / 100, -1, 1), drehen: clamp(Math.round((input.drehen || 0) * 100) / 100, -1, 1), feuer: !!input.feuer };
    } else if (input.art === "taktik" && TAKTIKEN.includes(input.taktik)) {
      clean = input.taktik === "regeln" ? { art: "regeln" } : { art: "taktik", taktik: input.taktik, tempo: clamp(Math.round((input.tempo ?? 1) * 100) / 100, 0, 1) };
    } else if (input.art === "regeln") {
      clean = { art: "regeln" };
    } else {
      return;
    }
    if (botIndex < 0 || botIndex >= this.bots.length) return;
    this.pending.push({ tick: t, bot: botIndex, input: clean });
  }

  applyInputs() {
    if (this.pending.length === 0) return;
    const due = this.pending.filter((p) => p.tick <= this.tick);
    if (due.length === 0) return;
    this.pending = this.pending.filter((p) => p.tick > this.tick);
    for (const p of due) {
      this.bots[p.bot].control = p.input.art === "regeln" ? null : p.input;
      this.inputs.push({ tick: this.tick, bot: p.bot, input: p.input });
    }
  }

  /** Taktik der KI in Fahren und Drehen übersetzen. */
  tactic(bot, v, c) {
    const t = c.tempo;
    switch (c.taktik) {
      case "angreifen": return this.steer(v.angleToEnemy, t);
      case "zurueckziehen": return this.steer(wrap(v.angleToEnemy + Math.PI), t);
      case "umkreisen": return this.steer(wrap(v.angleToEnemy + Math.PI / 2), t);
      case "zurMitte": return this.steer(v.angleToCenter, t);
      case "vonGrubeWeg": return this.steer(wrap(v.angleToCenter + Math.PI), t);
      default: return { throttle: 0, turn: clamp(v.angleToEnemy * 2.5, -1, 1) };
    }
  }

  steer(aim, throttle) {
    if (Math.abs(aim) > 1.0 && throttle > 0) throttle *= 0.35;
    return { throttle, turn: clamp(aim * 2.5, -1, 1) };
  }

  decide(bot, v) {
    const c = bot.control;
    if (c?.art === "mensch") return { throttle: c.fahren, turn: c.drehen };
    if (c?.art === "taktik") return this.tactic(bot, v, c);
    for (const rule of bot.spec.verhalten) {
      const c = rule.wenn || {};
      if (c.gegnerDistanz && (v.distance < (c.gegnerDistanz.min ?? -1) || v.distance > (c.gegnerDistanz.max ?? Infinity))) continue;
      const ready = bot.energy >= 0.9 && bot.cooldown <= 0;
      if (c.waffeBereit !== undefined && c.waffeBereit !== ready) continue;
      if (c.nahAnWand !== undefined && c.nahAnWand !== v.radius > ARENA_RADIUS - 1.6) continue;
      if (c.lebenUnter !== undefined && !(bot.hp / bot.maxHp < c.lebenUnter)) continue;
      if (c.grubeOffen !== undefined && c.grubeOffen !== this.pitOpen) continue;
      if (c.nahAnGrube !== undefined && c.nahAnGrube !== v.nearPit) continue;
      if (c.aufDemRuecken !== undefined && c.aufDemRuecken !== v.up.y < -0.3) continue;
      const d = rule.dann;
      let aim = 0;
      if (d.drehen === "zumGegner") aim = v.angleToEnemy;
      else if (d.drehen === "zurMitte") aim = v.angleToCenter;
      else if (d.drehen === "weg") aim = wrap(v.angleToEnemy + Math.PI);
      else if (d.drehen === "vonGrubeWeg") aim = wrap(v.angleToCenter + Math.PI);
      else if (typeof d.drehen === "number") aim = d.drehen;
      let throttle = clamp(d.fahren ?? 0, -1, 1);
      if (Math.abs(aim) > 1.0 && throttle > 0) throttle *= 0.35;
      return { throttle, turn: clamp(aim * 2.5, -1, 1) };
    }
    return { throttle: 0, turn: 0 };
  }

  // ---------------------------------------------------------------- Schritt

  step() {
    if (this.over) return;
    const dt = 1 / TICK_RATE;
    this.applyInputs();
    if (!this.pitOpen && this.tick >= PIT_OPEN_TICK) {
      this.world.removeCollider(this.pitCover, true);
      this.pitOpen = true;
      this.events.push({ tick: this.tick, art: "grube" });
    }
    for (const bot of this.bots) {
      if (bot.reason) continue;
      const v = this.view(bot);
      const s = bot.spec;
      // Invertierbare Bots (flach, Räder oben und unten) fahren auch auf dem Rücken.
      const grounded = (v.up.y > 0.7 || (s.invertierbar && v.up.y < -0.7)) && v.p.y < 0.5;
      const ctrl = this.decide(bot, v);
      bot.throttle = ctrl.throttle;
      bot.turn = ctrl.turn;
      if (grounded) {
        const vel = bot.body.linvel();
        const forwardSpeed = vel.x * v.fwd.x + vel.z * v.fwd.z;
        const accel = clamp(ctrl.throttle * s.tempo - forwardSpeed, -s.tempo, s.tempo) * 0.12 * (s.schub ?? 1);
        // Seitliches Rutschen bremsen (Reifen greifen).
        const side = { x: -v.fwd.z, z: v.fwd.x };
        const sideSpeed = vel.x * side.x + vel.z * side.z;
        bot.body.applyImpulse({
          x: (v.fwd.x * accel - side.x * sideSpeed * 0.25) * s.masse,
          y: 0,
          z: (v.fwd.z * accel - side.z * sideSpeed * 0.25) * s.masse,
        }, true);
        const av = bot.body.angvel();
        bot.body.setAngvel({ x: av.x, y: av.y + (ctrl.turn * s.drehen - av.y) * 0.25, z: av.z }, true);
      }
      // Waffe aufladen und auslösen
      bot.energy = s.waffe.art === "keine" ? 0 : Math.min(1, bot.energy + (dt * (s.laden ?? 1)) / (s.waffe.nachladen ?? s.waffe.aufladen));
      bot.cooldown = Math.max(0, bot.cooldown - dt);
      bot.flip = Math.max(0, bot.flip - dt * 4);
      bot.spin = ["drehbalken", "trommel", "vertikal"].includes(s.waffe.art) ? bot.energy : s.waffe.art === "saege" ? 1 : 0;
      bot.flame = Math.max(0, bot.flame - 1);
      // Brennen (Flammenwerfer): jede halbe Sekunde 2 Schaden, solange es brennt.
      if (bot.burn > 0) {
        bot.burn--;
        if (bot.burn % 30 === 0 && bot.burnBy) this.damage(bot, 2, bot.burnBy);
        if (bot.reason) continue;
      }
      // Rammsporne: Schaden nach Tempo, höchstens einmal pro Sekunde.
      bot.spikeCooldown = Math.max(0, bot.spikeCooldown - dt);
      if (bot.spikes && bot.spikeCooldown <= 0) {
        const vel = bot.body.linvel();
        const speed = vel.x * v.fwd.x + vel.z * v.fwd.z;
        for (const enemy of this.bots) {
          if (enemy.team === bot.team || enemy.reason || speed < 1.5) continue;
          if (this.world.intersectionPair(bot.spikes, enemy.chassis)) {
            this.damage(enemy, speed * 4.5, bot);
            bot.spikeCooldown = 1;
            this.events.push({ tick: this.tick, art: "sporn", von: s.id, an: enemy.spec.id, staerke: speed });
            break;
          }
        }
      }
      // Ein Mensch löst die Waffe selbst aus (Leertaste), sonst feuert sie, sobald der Gegner in Reichweite ist.
      if (bot.sensor && (bot.control?.art !== "mensch" || bot.control.feuer)) {
        for (const enemy of this.bots) {
          if (enemy.team === bot.team || enemy.reason) continue;
          if (this.world.intersectionPair(bot.sensor, enemy.chassis)) this.hit(bot, enemy, v);
        }
      }
      // Aufrichter: nach einer Dreiviertelsekunde auf dem Rücken zurückdrehen (dann 3 s Pause).
      bot.righting = Math.max(0, bot.righting - dt);
      bot.stuck = grounded ? 0 : bot.stuck + 1;
      if (s.aufrichter && bot.stuck > 45 && bot.righting <= 0) {
        bot.body.applyImpulse({ x: 0, y: 3.5 * s.masse, z: 0 }, true);
        bot.body.applyTorqueImpulse({ x: v.fwd.x * s.masse * 1.4, y: 0, z: v.fwd.z * s.masse * 1.4 }, true);
        bot.righting = 3;
        bot.flip = 1;
        this.events.push({ tick: this.tick, art: "aufrichten", an: s.id });
      }
      // Rückenlage
      bot.upsideDown = v.up.y < -0.3 && !s.invertierbar ? bot.upsideDown + 1 : 0;
      if (s.invertierbar && v.up.y < -0.3) bot.upsideDown = 0;
    }
    if (this.hazards) this.hazardStep();
    this.world.step();
    this.tick++;
    this.judge();
    if (this.tick % TICK_RATE === 0) this.checksums.push(this.checksum());
  }

  hit(bot, enemy, v) {
    const w = bot.spec.waffe;
    const ep = enemy.body.translation();
    const dx = ep.x - v.p.x, dz = ep.z - v.p.z;
    const len = Math.hypot(dx, dz) || 1;
    const dir = { x: dx / len, z: dz / len };
    const m = enemy.spec.masse;
    if (w.art === "drehbalken") {
      if (bot.energy < 0.35) return;
      const power = bot.energy;
      this.damage(enemy, w.schaden * power, bot);
      enemy.body.applyImpulse({ x: dir.x * w.wucht * power * m, y: 2.5 * power * m, z: dir.z * w.wucht * power * m }, true);
      enemy.body.applyTorqueImpulse({ x: dir.z * power * m * 0.6, y: 0, z: -dir.x * power * m * 0.6 }, true);
      bot.body.applyImpulse({ x: -dir.x * w.wucht * 0.35 * power * bot.spec.masse, y: 0, z: -dir.z * w.wucht * 0.35 * power * bot.spec.masse }, true);
      bot.energy = 0;
      this.events.push({ tick: this.tick, art: "treffer", von: bot.spec.id, an: enemy.spec.id, staerke: power });
    } else if (w.art === "trommel" || w.art === "vertikal") {
      // Schwungmasse wie der Drehbalken: Wucht nach Ladung. Trommel schleudert nach vorne-oben, Vertikalscheibe vor allem hoch und dreht.
      if (bot.energy < 0.35) return;
      const power = bot.energy;
      this.damage(enemy, w.schaden * power, bot);
      const up = w.art === "vertikal" ? w.wucht : w.wucht * 0.6;
      const forward = w.art === "vertikal" ? 1.5 : w.wucht;
      enemy.body.applyImpulse({ x: v.fwd.x * forward * power * m, y: up * power * m, z: v.fwd.z * forward * power * m }, true);
      if (w.art === "vertikal") enemy.body.applyTorqueImpulse({ x: -v.fwd.z * power * m * 1.6, y: 0, z: v.fwd.x * power * m * 1.6 }, true);
      bot.body.applyImpulse({ x: -v.fwd.x * 1.5 * power * bot.spec.masse, y: 0, z: -v.fwd.z * 1.5 * power * bot.spec.masse }, true);
      bot.energy = 0;
      this.events.push({ tick: this.tick, art: "treffer", von: bot.spec.id, an: enemy.spec.id, staerke: power });
    } else if (w.art === "flamme") {
      // Tank (Energie) leert sich beim Brennen und lädt langsam nach.
      if (bot.cooldown > 0 || bot.energy < 0.05) return;
      bot.energy = Math.max(0, bot.energy - 0.04);
      this.damage(enemy, w.schaden, bot);
      enemy.burn = 2 * TICK_RATE;
      enemy.burnBy = bot;
      bot.cooldown = w.aufladen;
      bot.flame = 8;
      if (this.tick % 12 === 0) this.events.push({ tick: this.tick, art: "flamme", von: bot.spec.id, an: enemy.spec.id, staerke: 0.2 });
    } else if (w.art === "zange") {
      // Zupacken: Schaden, Gegner heranziehen und bremsen.
      if (bot.cooldown > 0) return;
      this.damage(enemy, w.schaden, bot);
      const ev = enemy.body.linvel();
      enemy.body.setLinvel({ x: ev.x * 0.4, y: ev.y, z: ev.z * 0.4 }, true);
      enemy.body.applyImpulse({ x: -dir.x * w.wucht * m, y: 0, z: -dir.z * w.wucht * m }, true);
      bot.cooldown = w.aufladen / (bot.spec.laden ?? 1);
      bot.flip = 1;
      this.events.push({ tick: this.tick, art: "zange", von: bot.spec.id, an: enemy.spec.id, staerke: 0.6 });
    } else if (w.art === "heber") {
      if (bot.cooldown > 0) return;
      this.damage(enemy, w.schaden, bot);
      enemy.body.applyImpulse({ x: v.fwd.x * 1.2 * m, y: w.wucht * m, z: v.fwd.z * 1.2 * m }, true);
      bot.cooldown = w.aufladen / (bot.spec.laden ?? 1);
      bot.flip = 1;
      this.events.push({ tick: this.tick, art: "flip", von: bot.spec.id, an: enemy.spec.id, staerke: 0.5 });
    } else if (w.art === "hammer") {
      if (bot.cooldown > 0) return;
      this.damage(enemy, w.schaden, bot);
      enemy.body.applyImpulse({ x: v.fwd.x * w.wucht * m, y: -1.5 * m, z: v.fwd.z * w.wucht * m }, true);
      bot.cooldown = w.aufladen / (bot.spec.laden ?? 1);
      bot.flip = 1;
      this.events.push({ tick: this.tick, art: "hammer", von: bot.spec.id, an: enemy.spec.id, staerke: 1 });
    } else if (w.art === "saege") {
      if (bot.cooldown > 0) return;
      this.damage(enemy, w.schaden, bot);
      enemy.body.applyImpulse({ x: dir.x * w.wucht * m, y: 0.3 * m, z: dir.z * w.wucht * m }, true);
      bot.cooldown = w.aufladen / (bot.spec.laden ?? 1);
      this.events.push({ tick: this.tick, art: "saege", von: bot.spec.id, an: enemy.spec.id, staerke: 0.3 });
    } else {
      if (bot.cooldown > 0) return;
      this.damage(enemy, w.schaden, bot);
      enemy.body.applyImpulse({ x: v.fwd.x * 1.5 * m, y: w.wucht * m, z: v.fwd.z * 1.5 * m }, true);
      enemy.body.applyTorqueImpulse({ x: -v.fwd.z * m * 1.2, y: 0, z: v.fwd.x * m * 1.2 }, true);
      bot.cooldown = w.aufladen / (bot.spec.laden ?? 1);
      bot.flip = 1;
      this.events.push({ tick: this.tick, art: "flip", von: bot.spec.id, an: enemy.spec.id, staerke: 1 });
    }
  }

  damage(bot, amount, by) {
    bot.hp = Math.max(0, bot.hp - Math.round(amount * (1 - (bot.spec.schutz ?? 0))));
    if (bot.hp === 0 && !bot.reason) {
      bot.reason = "kaputt";
      this.events.push({ tick: this.tick, art: "ko", an: bot.spec.id, von: by.spec.id });
    }
  }

  judge() {
    for (const bot of this.bots) {
      if (bot.reason) { bot.outTick ??= this.tick; continue; }
      const p = bot.body.translation();
      if (p.y < -0.5 && Math.abs(p.x) < PIT_HALF + 0.2 && Math.abs(p.z) < PIT_HALF + 0.2) bot.reason = "in der Grube";
      else if (Math.hypot(p.x, p.z) > ARENA_RADIUS + 0.6 || p.y < -2) bot.reason = "aus der Arena";
      else if (bot.upsideDown > UPSIDE_DOWN_TICKS) bot.reason = "auf dem Rücken";
      else if (bot.stuck > STUCK_TICKS) bot.reason = "bewegungsunfähig";
    }
    const alive = this.bots.filter((b) => !b.reason);
    const teams = [...new Set(alive.map((b) => b.team))];
    if (teams.length <= 1) {
      this.finish(alive[0] ?? null, teams.length === 1 ? "K.O." : "Alle draussen");
    } else if (this.tick >= MAX_SECONDS * TICK_RATE) {
      // Punkte: Durchschnitt der Leben (Anteil) aller Bots eines Teams, auch der ausgeschiedenen.
      const score = (t) => {
        const members = this.bots.filter((b) => b.team === t);
        return members.reduce((sum, b) => sum + b.hp / b.maxHp, 0) / members.length;
      };
      const sorted = [...teams].sort((a, b) => score(b) - score(a));
      const tie = score(sorted[0]) === score(sorted[1]);
      const best = alive.filter((b) => b.team === sorted[0]).sort((a, b) => b.hp / b.maxHp - a.hp / a.maxHp)[0];
      this.finish(tie ? null : best, tie ? "Unentschieden" : "Punkte (Zeit um)");
    }
  }

  finish(winner, how) {
    this.over = true;
    for (const b of this.bots) if (b.reason) b.outTick ??= this.tick;
    this.result = { winner: winner ? winner.spec.id : null, team: winner ? winner.team : null, how, platz: this.places(winner), tick: this.tick, out: this.bots.filter((b) => b.reason).map((b) => `${b.spec.name}: ${b.reason}`) };
    this.checksums.push(this.checksum());
  }

  /**
   * Plätze für die Rangliste (A5), pro Bot-Index: 1 = bester. Teams teilen ihren Platz.
   * Sieger-Team zuerst, dann noch lebende Teams nach Leben, dann ausgeschiedene: wer später raus ist, ist besser.
   */
  places(winner) {
    const teams = [...new Set(this.bots.map((b) => b.team))];
    const alive = (t) => this.bots.some((b) => b.team === t && !b.reason);
    const hp = (t) => this.bots.filter((b) => b.team === t).reduce((s, b) => s + b.hp / b.maxHp, 0);
    const lastOut = (t) => Math.max(...this.bots.filter((b) => b.team === t).map((b) => b.outTick ?? Infinity));
    const key = (t) => [winner && winner.team === t ? 0 : 1, alive(t) ? 0 : 1, alive(t) ? -hp(t) : -lastOut(t)];
    const cmp = (a, b) => { const x = key(a), y = key(b); for (let i = 0; i < 3; i++) if (x[i] !== y[i]) return x[i] - y[i]; return 0; };
    const sorted = [...teams].sort(cmp);
    const place = new Map();
    sorted.forEach((t, i) => place.set(t, i > 0 && cmp(sorted[i - 1], t) === 0 ? place.get(sorted[i - 1]) : i + 1));
    return this.bots.map((b) => place.get(b.team));
  }

  /** FNV-1a über Lage, Drehung und Leben aller Bots: gleich auf allen PCs, sonst ist etwas falsch. */
  checksum() {
    const buf = new DataView(new ArrayBuffer(4));
    let h = 0x811c9dc5;
    const mix = (f) => {
      buf.setFloat32(0, f);
      for (let i = 0; i < 4; i++) {
        h ^= buf.getUint8(i);
        h = Math.imul(h, 0x01000193) >>> 0;
      }
    };
    for (const b of this.bots) {
      const p = b.body.translation(), q = b.body.rotation();
      mix(p.x); mix(p.y); mix(p.z); mix(q.x); mix(q.y); mix(q.z); mix(q.w); mix(b.hp);
    }
    return h.toString(16).padStart(8, "0");
  }

  /** Lagebericht für die KI-Taktik (A2): kurz, gerundet, auf Deutsch. */
  report(botIndex) {
    const bot = this.bots[botIndex];
    const v = this.view(bot);
    const enemy = v.target;
    const deg = (a) => Math.round((a * 180) / Math.PI);
    return {
      zeitRest: Math.round(MAX_SECONDS - this.tick / TICK_RATE),
      grube: this.pitOpen ? "offen" : `öffnet in ${Math.ceil(this.pitCountdown)} s`,
      ich: {
        leben: bot.hp, maxLeben: bot.maxHp, waffe: bot.spec.waffe.art, waffeBereit: bot.energy >= 0.9 && bot.cooldown <= 0,
        abstandZurMitte: Math.round(v.radius * 10) / 10, nahAnWand: v.radius > ARENA_RADIUS - 1.6, nahAnGrube: v.nearPit,
        aufDemRuecken: v.up.y < -0.3, taktik: bot.control?.art === "taktik" ? bot.control.taktik : "regeln",
      },
      gegner: enemy ? {
        name: enemy.spec.name, leben: enemy.hp, maxLeben: enemy.maxHp, waffe: enemy.spec.waffe.art,
        abstand: Math.round(v.distance * 10) / 10, winkel: deg(v.angleToEnemy),
        nahAnGrube: this.pitOpen && Math.hypot(enemy.body.translation().x, enemy.body.translation().z) < 2.8,
      } : null,
    };
  }

  /** Für die Darstellung. */
  snapshot() {
    return this.bots.map((b) => ({
      id: b.spec.id, name: b.spec.name, farbe: b.spec.farbe,
      p: b.body.translation(), q: b.body.rotation(),
      hp: b.hp, maxHp: b.maxHp, energy: b.energy, spin: b.spin, flip: b.flip, reason: b.reason, flame: b.flame > 0, burn: b.burn > 0,
    }));
  }

  /** Sekunden bis die Grube aufgeht (0 = offen). */
  /** Gefahren: Sägen nach Zeitplan, Hammer schlägt auf Bots in seinem Feld. Nur Abstände, keine Physik-Sensoren. */
  hazardStep() {
    const active = sawActive(this.tick);
    for (const bot of this.bots) {
      if (bot.reason) continue;
      const p = bot.body.translation();
      if (active && this.tick % 12 === 0 && p.y < 0.6) {
        for (const saw of SAWS) {
          const dx = p.x - saw.x, dz = p.z - saw.z, d = Math.hypot(dx, dz);
          if (d < SAW_RADIUS + 0.35) {
            this.damage(bot, 3, { spec: { id: "arena" } });
            const k = bot.spec.masse * 1.2 / (d || 1);
            bot.body.applyImpulse({ x: dx * k, y: bot.spec.masse * 0.8, z: dz * k }, true);
            this.events.push({ tick: this.tick, art: "saege", von: "arena", an: bot.spec.id, staerke: 0.3 });
          }
        }
      }
    }
    // Hammer: ausholen, sobald ein Bot im Feld steht, dann zuschlagen (trifft, wer dann noch drin ist).
    const h = this.hammer;
    h.cooldown = Math.max(0, h.cooldown - 1);
    const inZone = (b) => !b.reason && Math.hypot(b.body.translation().x - HAMMER.x, b.body.translation().z - HAMMER.z) < HAMMER.radius;
    if (h.phase === 0 && h.cooldown === 0 && this.bots.some(inZone)) h.phase = 1;
    else if (h.phase > 0 && h.phase < HAMMER_WINDUP) h.phase++;
    else if (h.phase >= HAMMER_WINDUP) {
      for (const bot of this.bots.filter(inZone)) {
        this.damage(bot, 15, { spec: { id: "arena" } });
        bot.body.applyImpulse({ x: 0, y: -2 * bot.spec.masse, z: 0 }, true);
        bot.body.applyTorqueImpulse({ x: bot.spec.masse * 0.8, y: 0, z: bot.spec.masse * 0.5 }, true);
        this.events.push({ tick: this.tick, art: "hammer", von: "arena", an: bot.spec.id, staerke: 1 });
      }
      this.events.push({ tick: this.tick, art: "arenaHammer" });
      h.phase = 0;
      h.cooldown = HAMMER_COOLDOWN;
    }
  }

  /** Für die Darstellung: Sägen draussen?, Hammer 0 (oben) bis 1 (Schlag). */
  get hazardView() {
    return { saws: this.hazards && sawActive(this.tick), hammer: this.hammer.phase / HAMMER_WINDUP, aktiv: this.hazards };
  }

  get pitCountdown() {
    return Math.max(0, (PIT_OPEN_TICK - this.tick) / TICK_RATE);
  }

  free() {
    this.world.free();
  }
}

/** Ganzer Kampf ohne Bild (für Replays, Prüfung und später den Netz-Abgleich). */
export function runHeadless(RAPIER, specs, seed, inputs = [], options = {}) {
  const match = new Match(RAPIER, specs, seed, options);
  for (const i of inputs) match.queueInput(i.tick, i.bot, i.input);
  while (!match.over) match.step();
  const out = { result: match.result, checksums: match.checksums, events: match.events.length, inputs: match.inputs.length };
  match.free();
  return out;
}
