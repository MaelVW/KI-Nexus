// Teile-Katalog (Bauplan A1): macht aus einem Bauplan (was die KI wählt) die Werte für die Simulation.
// Prüft alles: Bots sind nur Daten, nie Code. Dieselben Regeln prüft KI-Nexus in C# (ArenaCatalog), bevor ein Bot die Seite erreicht.

export const BODEN = 0.12; // Bodenfreiheit: Unterkante Rumpf über dem Boden
const TEILE = ["rumpf", "antrieb", "waffe", "panzerung", "batterie", "aufrichter", "zusatz"];
/** Teile, die ein älterer Bauplan noch nicht kennt, bekommen diesen Standard. */
const STANDARD = { zusatz: "keine" };

const round2 = (v) => Math.round(v * 100) / 100;

/**
 * @param bauplan {name, farbe, rumpf, antrieb, waffe, panzerung, batterie, aufrichter, form?, verhalten[]}
 * @param katalog katalog.json
 * @param modus "gleich" (nur Teile) oder "frei" (auch Grösse und Form)
 * @returns {fehler: string[], punkte, masse, spec}
 */
export function compile(bauplan, katalog, modus = "gleich") {
  const fehler = [];
  const b = bauplan && typeof bauplan === "object" ? { ...STANDARD, ...bauplan } : {};
  const teil = {};
  for (const art of TEILE) {
    teil[art] = katalog[art].find((t) => t.id === b[art]);
    if (!teil[art]) fehler.push(`${art}: „${b[art]}“ gibt es nicht. Erlaubt: ${katalog[art].map((t) => t.id).join(", ")}`);
  }
  const name = typeof b.name === "string" ? b.name.trim().slice(0, 24) : "";
  if (!name) fehler.push("name fehlt (höchstens 24 Zeichen).");
  const farbe = typeof b.farbe === "string" && /^#[0-9a-fA-F]{6}$/.test(b.farbe) ? b.farbe : null;
  if (!farbe) fehler.push("farbe muss so aussehen: #ff8800.");
  if (fehler.length) return { fehler, punkte: 0, masse: 0, spec: null };

  // Rumpf, im freien Modus mit eigener Grösse
  const r = teil.rumpf;
  let L = r.laenge, W = r.breite, H = r.hoehe;
  if (modus === "frei" && b.form && typeof b.form === "object") {
    const f = katalog.frei;
    const take = (key, fallback) => {
      const v = b.form[key];
      if (v === undefined) return fallback;
      if (typeof v !== "number" || v < f[key][0] || v > f[key][1]) {
        fehler.push(`form.${key} muss zwischen ${f[key][0]} und ${f[key][1]} liegen.`);
        return fallback;
      }
      return v;
    };
    L = take("laenge", L);
    W = take("breite", W);
    H = take("hoehe", H);
    if (r.form === "keil") {
      const winkel = take("keilwinkel", 18);
      H = Math.min(H, Math.tan((winkel * Math.PI) / 180) * L);
    }
  } else if (b.form !== undefined && modus !== "frei") {
    fehler.push("form (eigene Grösse) gibt es nur in freien Matches.");
  }
  const scale = (L * W * H) / (r.laenge * r.breite * r.hoehe);

  const regeln = Array.isArray(b.verhalten) ? b.verhalten : [];
  if (regeln.length === 0) fehler.push("verhalten braucht mindestens eine Regel.");
  if (regeln.length > katalog.maxRegeln) fehler.push(`Höchstens ${katalog.maxRegeln} Regeln.`);
  const verhalten = [];
  regeln.slice(0, katalog.maxRegeln).forEach((rule, i) => {
    const w = rule && typeof rule.wenn === "object" && rule.wenn ? rule.wenn : {};
    const d = rule && typeof rule.dann === "object" && rule.dann ? rule.dann : null;
    for (const key of Object.keys(w)) if (!katalog.bedingungen.includes(key)) fehler.push(`Regel ${i + 1}: Bedingung „${key}“ gibt es nicht.`);
    if (!d) { fehler.push(`Regel ${i + 1}: dann fehlt.`); return; }
    if (typeof d.fahren !== "number" || d.fahren < -1 || d.fahren > 1) fehler.push(`Regel ${i + 1}: fahren muss zwischen -1 und 1 liegen.`);
    if (!katalog.drehen.includes(d.drehen)) fehler.push(`Regel ${i + 1}: drehen muss eines davon sein: ${katalog.drehen.join(", ")}.`);
    const wenn = {};
    if (w.gegnerDistanz && typeof w.gegnerDistanz === "object") {
      wenn.gegnerDistanz = {};
      if (typeof w.gegnerDistanz.min === "number") wenn.gegnerDistanz.min = w.gegnerDistanz.min;
      if (typeof w.gegnerDistanz.max === "number") wenn.gegnerDistanz.max = w.gegnerDistanz.max;
    }
    for (const flag of ["waffeBereit", "nahAnWand", "grubeOffen", "nahAnGrube", "aufDemRuecken"]) if (typeof w[flag] === "boolean") wenn[flag] = w[flag];
    if (typeof w.lebenUnter === "number") wenn.lebenUnter = w.lebenUnter;
    verhalten.push({ wenn, dann: { fahren: Number(d.fahren) || 0, drehen: d.drehen } });
  });

  const punkte = TEILE.reduce((sum, art) => sum + teil[art].punkte, 0);
  const masse = round2(r.masse * scale + TEILE.slice(1).reduce((sum, art) => sum + teil[art].masse, 0));
  if (punkte > katalog.budget) fehler.push(`Zu teuer: ${punkte} Punkte, erlaubt sind ${katalog.budget}.`);
  if (masse > katalog.maxMasse) fehler.push(`Zu schwer: ${masse} kg, erlaubt sind ${katalog.maxMasse} kg.`);
  if (fehler.length) return { fehler, punkte, masse, spec: null };

  const top = BODEN + H;
  const w = teil.waffe;
  const waffe = { ...w };
  if (w.art === "drehbalken") waffe.hoehe = top + 0.12;
  const spec = {
    id: "", name, farbe,
    masse, leben: Math.round(r.leben * Math.sqrt(scale)),
    tempo: teil.antrieb.tempo, drehen: teil.antrieb.drehen, schub: teil.antrieb.schub,
    invertierbar: r.invertierbar, aufrichter: teil.aufrichter.id === "ja", sporne: teil.zusatz.id === "sporne",
    schutz: teil.panzerung.schutz, laden: teil.batterie.laden,
    rumpf: r.form === "keil"
      ? { form: "keil", laenge: L, breite: W, hoehe: H, boden: BODEN }
      : { form: "quader", laenge: L, breite: W, hoehe: H, mitteHoehe: BODEN + H / 2 },
    waffe,
    verhalten,
    teile: Object.fromEntries(TEILE.map((art) => [art, teil[art].id])),
  };
  return { fehler, punkte, masse, spec };
}

/** Die zwei Bots aus A0 im neuen Format (für Kämpfe ohne KI). */
export const VORLAGEN = [
  {
    name: "Kreisel", farbe: "#2f7bff", rumpf: "mittel", antrieb: "schnell", waffe: "drehbalken", panzerung: "keine", batterie: "gross", aufrichter: "nein",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: { waffeBereit: false, gegnerDistanz: { max: 2.2 } }, dann: { fahren: -0.7, drehen: "zumGegner" } },
      { wenn: { nahAnWand: true, gegnerDistanz: { min: 2.5 } }, dann: { fahren: 0.6, drehen: "zurMitte" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Roter Keil", farbe: "#ff3b2f", rumpf: "keil", antrieb: "stark", waffe: "flipper", panzerung: "leicht", batterie: "klein", aufrichter: "ja",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true, gegnerDistanz: { min: 1.5 } }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: { nahAnWand: true, gegnerDistanz: { min: 2.5 } }, dann: { fahren: 0.7, drehen: "zurMitte" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Schieber", farbe: "#8a8f98", rumpf: "schwer", antrieb: "stark", waffe: "keine", panzerung: "schwer", batterie: "klein", aufrichter: "nein",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true, gegnerDistanz: { min: 2 } }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Hammer-Hans", farbe: "#e0a020", rumpf: "mittel", antrieb: "schnell", waffe: "hammer", panzerung: "leicht", batterie: "klein", aufrichter: "nein",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: { gegnerDistanz: { max: 1.2 } }, dann: { fahren: 0.3, drehen: "zumGegner" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Säger", farbe: "#3fcf6a", rumpf: "leicht", antrieb: "schnell", waffe: "saege", panzerung: "leicht", batterie: "gross", aufrichter: "nein",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: { nahAnWand: true, gegnerDistanz: { min: 2.5 } }, dann: { fahren: 0.6, drehen: "zurMitte" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Feuerteufel", farbe: "#ff7a1a", rumpf: "leicht", antrieb: "schnell", waffe: "flammenwerfer", panzerung: "leicht", batterie: "gross", aufrichter: "nein", zusatz: "keine",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true, gegnerDistanz: { min: 1.5 } }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: { gegnerDistanz: { max: 0.9 } }, dann: { fahren: -0.5, drehen: "zumGegner" } },
      { wenn: { nahAnWand: true, gegnerDistanz: { min: 2.5 } }, dann: { fahren: 0.6, drehen: "zurMitte" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Trommelwirbel", farbe: "#9b5cff", rumpf: "mittel", antrieb: "stark", waffe: "trommel", panzerung: "keine", batterie: "gross", aufrichter: "nein", zusatz: "keine",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true, gegnerDistanz: { min: 1.5 } }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: { waffeBereit: false, gegnerDistanz: { max: 2 } }, dann: { fahren: -0.6, drehen: "zumGegner" } },
      { wenn: { nahAnWand: true, gegnerDistanz: { min: 2.5 } }, dann: { fahren: 0.6, drehen: "zurMitte" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Kopfstand", farbe: "#20c9b8", rumpf: "leicht", antrieb: "schnell", waffe: "vertikal", panzerung: "leicht", batterie: "gross", aufrichter: "nein", zusatz: "keine",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true, gegnerDistanz: { min: 1.5 } }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: { waffeBereit: false, gegnerDistanz: { max: 2 } }, dann: { fahren: -0.6, drehen: "zumGegner" } },
      { wenn: { nahAnWand: true, gegnerDistanz: { min: 2.5 } }, dann: { fahren: 0.6, drehen: "zurMitte" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Kneifzange", farbe: "#c8a032", rumpf: "schwer", antrieb: "ketten", waffe: "zange", panzerung: "leicht", batterie: "klein", aufrichter: "nein", zusatz: "keine",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true, gegnerDistanz: { min: 1.5 } }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: { nahAnWand: true, gegnerDistanz: { min: 2.5 } }, dann: { fahren: 0.6, drehen: "zurMitte" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Gabelstapler", farbe: "#f2c230", rumpf: "keil", antrieb: "ketten", waffe: "heber", panzerung: "leicht", batterie: "klein", aufrichter: "ja", zusatz: "keine",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true, gegnerDistanz: { min: 1.5 } }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: { nahAnWand: true, gegnerDistanz: { min: 2.5 } }, dann: { fahren: 0.6, drehen: "zurMitte" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Holzfäller", farbe: "#8b5a2b", rumpf: "mittel", antrieb: "stark", waffe: "axt", panzerung: "leicht", batterie: "klein", aufrichter: "nein", zusatz: "sporne",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true, gegnerDistanz: { min: 1.5 } }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: { gegnerDistanz: { max: 1.2 } }, dann: { fahren: 0.3, drehen: "zumGegner" } },
      { wenn: { nahAnWand: true, gegnerDistanz: { min: 2.5 } }, dann: { fahren: 0.6, drehen: "zurMitte" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Doppelte Lotte", farbe: "#e8457a", rumpf: "leicht", antrieb: "schnell", waffe: "doppelsaege", panzerung: "leicht", batterie: "gross", aufrichter: "nein", zusatz: "keine",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true, gegnerDistanz: { min: 1.5 } }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: { nahAnWand: true, gegnerDistanz: { min: 2.5 } }, dann: { fahren: 0.6, drehen: "zurMitte" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Rammbock", farbe: "#5a6b7d", rumpf: "schwer", antrieb: "ketten", waffe: "keine", panzerung: "schwer", batterie: "klein", aufrichter: "nein", zusatz: "sporne",
    verhalten: [
      { wenn: { grubeOffen: true, nahAnGrube: true, gegnerDistanz: { min: 1.5 } }, dann: { fahren: 0.8, drehen: "vonGrubeWeg" } },
      { wenn: { gegnerDistanz: { max: 1.0 } }, dann: { fahren: -0.8, drehen: "zumGegner" } },
      { wenn: { nahAnWand: true, gegnerDistanz: { min: 2.5 } }, dann: { fahren: 0.6, drehen: "zurMitte" } },
      { wenn: {}, dann: { fahren: 1, drehen: "zumGegner" } },
    ],
  },
  {
    name: "Zielscheibe", farbe: "#ffffff", rumpf: "mittel", antrieb: "einfach", waffe: "keine", panzerung: "keine", batterie: "klein", aufrichter: "nein",
    verhalten: [{ wenn: {}, dann: { fahren: 0, drehen: "zumGegner" } }],
  },
];
