// Representacion del globo estratosferico por piezas (models/bl_*.glb). Solo dibuja: la fase, el diametro estimado, la rotura y la apertura los decide balloonflight.js.
// Es una REPRESENTACION GRAFICA: la envoltura crece en la proporcion estimada respecto de la carga util (que no cambia), pero el conjunto se amplia o reduce en pantalla para que se reconozca.
// Lejos (a escala geografica) el modelo deja paso, con una transicion, a un simbolo propio de cada fase.

const NECK = 4.4, UNION = 1.6, GROUND_LIFT = 0.5;
export const SYMBOL_FROM_M = 40000, MODEL_UNTIL_M = 55000;
export const BALLOON_REF_H = 12; // altura de referencia (unidades graficas) para el tamano en pantalla: constante, para que la expansion se vea

const SHREDS = 11;
const clamp01 = (v) => Math.min(1, Math.max(0, v));
/** Alto/ancho de la envoltura: algo estirada al soltar, casi esferica en altura. */
export const elongation = (d) => 1.24 - 0.2 * clamp01((d - 1.7) / 4.5);
/** Direcciones repartidas (espiral aurea), siempre las mismas: la rotura es repetible al recorrer el tiempo. */
const DIRS = Array.from({ length: SHREDS }, (_, k) => { const z = 1 - (2 * (k + 0.5)) / SHREDS, r = Math.sqrt(1 - z * z), a = k * 2.399963; return [r * Math.cos(a), r * Math.sin(a), z]; });

/** Dimensiones del conjunto segun la fase: base y tope (unidades graficas sobre el origen) y semiancho de la parte superior. */
export function extent(st) {
  if (st.stage === "landed") return { bottom: 0, top: 1.4, radius: 2.8, lift: GROUND_LIFT };
  const lift = st.stage === "ground" ? GROUND_LIFT : 0, d = st.envelope, e = elongation(d);
  if (st.stage === "ground" || st.stage === "ascent" || st.stage === "unknown") return { bottom: -0.5 + lift, top: lift + NECK + d * e, radius: Math.max(0.7, d / 2), lift };
  if (st.stage === "burst") return { bottom: -0.5, top: NECK + d * e, radius: Math.max(1.7, d * 0.8), lift };
  return { bottom: -0.5, top: UNION + 1.2 + 2.4 * Math.max(0.35, st.open), radius: Math.max(0.5, 1.75 * st.open), lift };
}

function symbolCanvas(kind) {
  const c = document.createElement("canvas"); c.width = 96; c.height = 128; const g = c.getContext("2d"); g.lineJoin = "round"; g.shadowColor = "rgba(0,0,0,.55)"; g.shadowBlur = 5;
  const box = (x, y) => { g.fillStyle = "#e9e9ec"; g.fillRect(x - 11, y, 22, 17); g.fillStyle = "#ff8a30"; g.fillRect(x - 11, y + 6, 22, 5); g.strokeRect(x - 11, y, 22, 17); };
  g.strokeStyle = "#26262a"; g.lineWidth = 4;     // borde oscuro: el simbolo se distingue sobre mapa claro, nubes o campo
  if (kind === "up") {
    g.fillStyle = "#f1ecdb"; g.beginPath(); g.moveTo(48, 78); g.bezierCurveTo(8, 62, 8, 4, 48, 4); g.bezierCurveTo(88, 4, 88, 62, 48, 78); g.fill(); g.stroke();
    g.beginPath(); g.moveTo(48, 78); g.lineTo(48, 104); g.stroke(); box(48, 104);
  } else if (kind === "down") {
    g.fillStyle = "#ff8a30"; g.beginPath(); g.moveTo(8, 48); g.bezierCurveTo(12, 2, 84, 2, 88, 48); g.quadraticCurveTo(68, 36, 48, 46); g.quadraticCurveTo(28, 36, 8, 48); g.fill(); g.stroke(); g.lineWidth = 3;
    g.beginPath(); for (const x of [8, 48, 88]) { g.moveTo(x, 47); g.lineTo(48, 100); } g.stroke(); box(48, 100);
  } else { g.fillStyle = "#ff8a30"; g.beginPath(); g.ellipse(60, 112, 32, 9, 0, 0, 6.3); g.fill(); box(30, 98); }
  return c;
}

export function createBalloon(Cesium, scene, createModel) {
  const part = (name) => createModel(Cesium, scene, name);
  const payload = part("bl_payload"), line = part("bl_line"), envelope = part("bl_envelope"), chute = part("bl_chute"), shreds = Array.from({ length: SHREDS }, () => part("bl_shred"));
  const parts = [payload, line, envelope, chute, ...shreds];
  const billboards = scene.primitives.add(new Cesium.BillboardCollection({ scene }));
  const icons = { up: symbolCanvas("up"), down: symbolCanvas("down"), ground: symbolCanvas("ground") };
  const symbol = billboards.add({ show: false, position: Cesium.Cartesian3.ZERO, image: icons.up, width: 33, height: 44, verticalOrigin: Cesium.VerticalOrigin.BOTTOM, disableDepthTestDistance: Number.POSITIVE_INFINITY });
  let icon = "up";
  const local = new Cesium.Matrix4(), out = new Cesium.Matrix4(), q = new Cesium.Quaternion(), tr = new Cesium.Cartesian3(), sc = new Cesium.Cartesian3(), white = new Cesium.Color(1, 1, 1, 1);
  const h = { type: "balloon", key: "balloon", nominalH: BALLOON_REF_H, composite: true, show: false, info: { lod: "detallado" } };
  function place(m, base, x, y, z, sx, sy, sz, heading = 0, tilt = 0) {
    Cesium.Quaternion.fromHeadingPitchRoll(new Cesium.HeadingPitchRoll(heading, tilt, 0), q); Cesium.Cartesian3.fromElements(x, y, z, tr); Cesium.Cartesian3.fromElements(sx, sy, sz, sc);
    Cesium.Matrix4.fromTranslationQuaternionRotationScale(tr, q, sc, local); Cesium.Matrix4.multiply(base, local, out); m.prim.modelMatrix = Cesium.Matrix4.clone(out); m.prim.show = true;
  }
  let solid = false; const opaque = new Cesium.CustomShader({ translucencyMode: Cesium.CustomShaderTranslucencyMode.OPAQUE, fragmentShaderText: "void fragmentMain(FragmentInput fsInput, inout czm_modelMaterial material) { material.diffuse *= 0.5; }" });      // mismo tono que la envoltura translucida sin nubes
  const tint = (m, a) => {
    if (!m.model) return; const full = solid && a >= 0.85; white.alpha = a; m.model.color = full || a >= 0.999 ? undefined : Cesium.Color.clone(white);
    const want = full ? opaque : undefined; if (m.model.customShader !== want) m.model.customShader = want;      // con meteorologia la envoltura escribe profundidad
  };
  h.setSolid = (v) => { solid = !!v; };
  const hideAll = () => { for (const p of parts) p.prim.show = false; };
  h.hide = () => { hideAll(); symbol.show = false; h.show = false; };
  /**
   * base: matriz local→mundo (con la escala grafica) en la carga util; position: posicion; cameraDist: distancia de la camara (m); st: fase (balloonflight.stageAt).
   */
  h.draw = (base, position, cameraDist, st) => {
    h.show = true; hideAll(); const ex = extent(st);
    const far = clamp01((cameraDist - SYMBOL_FROM_M) / (MODEL_UNTIL_M - SYMBOL_FROM_M));
    const want = st.stage === "landed" ? "ground" : st.stage === "descent" || st.stage === "opening" ? "down" : "up";
    if (want !== icon) { icon = want; symbol.image = icons[want]; }
    symbol.show = far > 0; symbol.position = position; symbol.color = Cesium.Color.WHITE.withAlpha(far);
    h.info = { lod: far <= 0 ? "detallado" : far < 1 ? "transicion" : "simbolo", icon: want, stage: st.stage, envelope: st.envelope, open: st.open, burst: st.burst, payload: false, envelopeShown: false, chuteShown: false, shreds: 0 };
    if (far >= 1) return;
    const L = ex.lift;
    place(payload, base, 0, 0, L, 1, 1, 1); h.info.payload = true;
    if (st.stage === "landed") {
      place(chute, base, 1.9, 0.6, 0.12, 0.8, 0.8, 0.05); h.info.chuteShown = true; return;
    }
    const d = st.envelope, e = elongation(d), burst = st.burst, intact = st.stage === "ground" || st.stage === "ascent" || st.stage === "unknown";
    if (intact || (burst != null && burst < 0.16)) {
      const k = intact ? 1 : 1 - 0.45 * (burst / 0.16), a = intact ? 1 - 0.14 * clamp01((d - 1.7) / 4.5) : 1 - burst / 0.16;
      place(envelope, base, 0, 0, L + NECK, d * k, d * k, d * e * k); tint(envelope, a); h.info.envelopeShown = true;
    }
    if (st.open <= 0.04) { place(line, base, 0, 0, L, 1, 1, 1); } else {
      const o = st.open; place(chute, base, 0, 0, UNION, 0.14 + 0.86 * o, 0.14 + 0.86 * o, 1.32 - 0.32 * o); h.info.chuteShown = true;
    }
    if (burst != null) {
      const u = 1 - (1 - burst) * (1 - burst), cz = NECK + (d * e) / 2;
      for (let k = 0; k < SHREDS; k++) {
        const v = DIRS[k], r = (d / 2) * (0.85 + 1.5 * u * (0.7 + 0.3 * ((k * 7) % 5) / 4)), size = d * 0.46 * (1 - 0.55 * burst);
        place(shreds[k], base, v[0] * r, v[1] * r, cz + v[2] * r * 0.8 - d * 0.9 * burst * burst, size, size, size, k * 1.9 + burst * 5, v[2] + burst * 2.5 * (k % 2 ? 1 : -1)); tint(shreds[k], 1 - burst * burst);
      }
      h.info.shreds = SHREDS;
    }
  };
  Object.defineProperty(h, "ready", { get: () => parts.every((p) => p.ready) });
  Object.defineProperty(h, "failed", { get: () => parts.some((p) => p.failed) });
  h.prim = { get show() { return h.show; }, set show(v) { if (!v) h.hide(); else h.show = true; }, set modelMatrix(_m) { /* cada pieza recibe la suya en draw */ } };
  return h;
}
