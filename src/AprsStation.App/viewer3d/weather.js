// Meteorologia regional tridimensional. Las nubes son volumenes nativos de CesiumJS (CloudCollection / CumulusCloud, la tecnica de PICHON IV: relieve y textura volumetrica a resolucion completa),
// sembrados de forma determinista sobre la region a partir de los mapas que prepara la aplicacion (GOES-East; ver Core/Weather). No conoce recorridos: la nubosidad depende de la region y de la hora.
// De los datos salen la presencia y la altura de cima; la base y el espesor son ESTIMADOS; la forma de cada volumen es ILUSTRATIVA.
// Cada mapa PNG tiene tres bandas: capa baja, capa media y alta, y fraccion SIN INFORMACION. R = cima / 64 m (la del satelite), G = presencia, B = espesor estimado / 32 m.

const TILE = 512, BANDS = 3;
const NEAR_MS = 20 * 60000, LATE_MS = 50 * 60000, FADE_MS = 900;
// anillos alrededor de la posicion vista: [hasta km, paso km, ancho km]. Mas lejos, volumenes mas grandes y separados
// El anillo cercano es igual en todas las calidades (la misma nubosidad se ve igual); la calidad cambia el alcance y el detalle lejano
export const LOW = { baja: [[40, 4.4, 8.6], [90, 12, 24], [230, 28, 56]], media: [[40, 4.4, 8.6], [140, 11, 22], [320, 26, 52]], alta: [[40, 4.4, 8.6], [180, 9.5, 19], [400, 22, 44]] };
const HIGH = { baja: [300, 40, 70], media: [340, 34, 58], alta: [400, 28, 50] };      // nube media y alta: velos anchos y tenues
const AUTO = ["baja", "media"];

/** Posicion del Sol (aproximacion NOAA) como vector este-norte-cenit. */
export function sun(ms, lat, lon) {
  const d = ms / 86400000 - 10957.5, rad = Math.PI / 180;
  const g = (357.529 + 0.98560028 * d) * rad, q = 280.459 + 0.98564736 * d, L = (q + 1.915 * Math.sin(g) + 0.02 * Math.sin(2 * g)) * rad, e = (23.439 - 3.6e-7 * d) * rad;
  const ra = Math.atan2(Math.cos(e) * Math.sin(L), Math.cos(L)), dec = Math.asin(Math.sin(e) * Math.sin(L));
  const gmst = (18.697374558 + 24.06570982441908 * d) * 15 * rad, H = gmst + lon * rad - ra, f = lat * rad;
  return [-Math.cos(dec) * Math.sin(H), Math.sin(dec) * Math.cos(f) - Math.cos(dec) * Math.cos(H) * Math.sin(f), Math.sin(dec) * Math.sin(f) + Math.cos(dec) * Math.cos(H) * Math.cos(f)];
}

/** Elige los mapas que representan un instante: el anterior y el siguiente si estan a no mas de 20 minutos. En vivo (instante reciente) vale el ultimo publicado, de hasta 50 minutos. Si no hay, nada. */
export function pick(maps, ms, now = Date.now()) {
  let a = null, b = null;
  for (const m of maps) { if (m.t <= ms && ms - m.t <= NEAR_MS && (!a || m.t > a.t)) a = m; if (m.t >= ms && m.t - ms <= NEAR_MS && (!b || m.t < b.t)) b = m; }
  if (!a && !b) {
    if (now - ms > LATE_MS) return null;
    for (const m of maps) if (m.t <= ms && ms - m.t <= LATE_MS && (!a || m.t > a.t)) a = m;
    return a ? { a, b: a, mix: 0 } : null;
  }
  if (!a || !b || a.t === b.t) return { a: a || b, b: a || b, mix: 0 };
  return { a, b, mix: (ms - a.t) / (b.t - a.t) };
}
/** Mapa que domina una seleccion. */
export const dominant = (s) => (s.mix > 0.5 ? s.b : s.a);
/** El paso de una seleccion a otra es continuo (avance normal del tiempo) o necesita fundido (otra region, salto o dato que llega tarde). */
export function continuous(prev, next) {
  if (prev.a === next.a && prev.b === next.b) return Math.abs(prev.mix - next.mix) < 0.25;
  if (prev.b === next.a) return prev.mix > 0.75 && next.mix < 0.25;
  if (prev.a === next.b) return prev.mix < 0.25 && next.mix > 0.75;
  return false;
}

/** Presencia, cima (m) y espesor (m) de una banda en un punto, interpolando los cuatro puntos vecinos; null fuera de la region. Las filas del mapa van de sur a norte. */
export function sampleMap(m, lat, lon, band) {
  const x = ((lon - m.lonMin) / m.span) * TILE - 0.5, y = ((lat - m.latMin) / m.span) * TILE - 0.5;
  if (x < 0 || y < 0 || x >= TILE - 1 || y >= TILE - 1) return null;
  const i = Math.floor(x), j = Math.floor(y), fx = x - i, fy = y - j; let p = 0, top = 0, thick = 0, w = 0;
  for (const [di, dj, k] of [[0, 0, (1 - fx) * (1 - fy)], [1, 0, fx * (1 - fy)], [0, 1, (1 - fx) * fy], [1, 1, fx * fy]]) {
    const o = ((band * TILE + j + dj) * TILE + i + di) * 4, g = (m.data[o + 1] / 255) * k; p += g;
    if (g > 0) { top += m.data[o] * 64 * g; thick += m.data[o + 2] * 32 * g; w += g; }      // la altura se promedia solo entre puntos con nube
  }
  return { presence: p, top: w ? top / w : 0, thick: w ? thick / w : 0 };
}

/** Numeros repetibles para una celda: la misma nube vuelve a ser igual al recorrer el tiempo o volver a la zona. */
export function cellRandom(i, j, salt) {
  let a = (Math.imul(i, 73856093) ^ Math.imul(j, 19349663) ^ Math.imul(salt + 1, 83492791)) >>> 0;
  return () => { a = (a + 0x6d2b79f5) >>> 0; let t = Math.imul(a ^ (a >>> 15), 1 | a); t ^= t + Math.imul(t ^ (t >>> 7), 61 | t); return ((t ^ (t >>> 14)) >>> 0) / 4294967296; };
}

// Terreno rayado: sin informacion (fuera de la region o sin medicion). Con «all» se raya cuanto se ve (sin conexion, sin publicacion, descargando o en pausa): nunca parece cielo despejado.
const HATCH = `
uniform sampler2D colorTexture; uniform sampler2D depthTexture; uniform sampler2D atlas; uniform vec4 geo; uniform float slot; uniform float all; uniform vec2 tanF; in vec2 v_textureCoordinates;
void main(){ vec2 uv = v_textureCoordinates; vec4 s = texture(colorTexture, uv); out_FragColor = s;
  vec3 dE = normalize(vec3((uv * 2.0 - 1.0) * tanF, -1.0)); vec3 dW = normalize(czm_inverseViewRotation * dE);
  vec3 k = vec3(1.0 / 6378137.0, 1.0 / 6378137.0, 1.0 / 6356752.3); vec3 q = czm_viewerPositionWC * k, r = dW * k;
  float A = dot(r, r), B = dot(q, r), C = dot(q, q) - 1.0, disc = B * B - A * C; if (disc <= 0.0) return; float t = (-B - sqrt(disc)) / A; if (t <= 0.0) return;
  float depth = czm_unpackDepth(texture(depthTexture, uv));
  if (depth > 0.0 && depth < 1.0) { vec4 e = czm_windowToEyeCoordinates(uv * czm_viewport.zw, depth); if ((e.z / e.w) / dE.z < min(t * 0.8, t - 60.0)) return; }
  float u = 1.0;
  if (all < 0.5) {
    vec3 g = czm_viewerPositionWC + dW * t; vec2 ll = degrees(vec2(atan(g.z, length(g.xy) * 0.993305620), atan(g.y, g.x)));
    vec2 m = vec2((ll.y - geo.y) / geo.z, (ll.x - geo.x) / geo.z);
    vec2 edge = smoothstep(vec2(0.0), vec2(0.04), m) * smoothstep(vec2(0.0), vec2(0.04), 1.0 - m); float outside = 1.0 - edge.x * edge.y;
    float inner = outside < 1.0 ? texture(atlas, vec2((slot + clamp(m.x, 0.001, 0.999)) / 4.0, clamp(m.y, 0.001, 0.999))).r : 1.0;
    u = max(smoothstep(0.35, 0.65, outside), smoothstep(0.3, 0.7, inner));
  }
  if (u <= 0.01) return;
  float line = (gl_FragCoord.x + gl_FragCoord.y) / 26.0, v = u * (0.18 + 0.24 * smoothstep(0.30, 0.40, abs(fract(line) - 0.5)));
  out_FragColor = vec4(mix(s.rgb, vec3(0.50, 0.52, 0.56), v), s.a); }`;

export function createWeather(Cesium, scene, notify, onBadMap = () => {}) {
  const maps = [];                       // {t, url, key, latMin, lonMin, span, data, tile, sat, stats}
  const failed = new Map();              // instante -> {reason, until}
  const st = { enabled: false, quality: "auto", assist: true, visible: false, paused: false, ms: 0, sel: null, shown: null, fade: 1, level: 1, lastSlowAt: 0, blank: false, resumeAt: 0, pauses: 0, frames: [], hold: 0, changes: 0, transitions: 0, median: 0, errors: 0, answeredAt: 0, testFrameMs: 0 };
  let clouds = null, hatch = null, atlas = null, texture = null, subject = null, ramp = null;
  const toSubject = new Cesium.Cartesian3(); let far = 0;
  const cells = new Map();               // clave de celda -> {cloud, lat, lon, band, width, rank, jitter, edge, alpha}
  const spare = [];                      // volumenes libres para reutilizar: CesiumJS 1.146 no renumera la coleccion tras remove() y deja de dibujar
  let center = null, stateKey = "", queue = [];
  const tan = new Cesium.Cartesian2(), geo = new Cesium.Cartesian4(), color = new Cesium.Color(), scale2 = new Cesium.Cartesian2(), size3 = new Cesium.Cartesian3(), toCloud = new Cesium.Cartesian3();

  const levelNow = () => (st.quality === "auto" ? AUTO[st.level] : LOW[st.quality] ? st.quality : "media");

  // ------------------------------------------------------------------ terreno sin informacion
  function ensureHatch() {
    if (!atlas) { atlas = document.createElement("canvas"); atlas.width = 4 * TILE; atlas.height = TILE; texture = new Cesium.Texture({ context: scene.context, source: atlas, flipY: false }); }
    if (hatch) return;
    hatch = scene.postProcessStages.add(new Cesium.PostProcessStage({ name: "meteo_sin_datos", fragmentShader: HATCH, uniforms: {
      atlas: () => texture, geo: () => { const m = st.shown ? dominant(st.shown) : null; return Cesium.Cartesian4.fromElements(m ? m.latMin : 0, m ? m.lonMin : 0, m ? m.span : 1, 0, geo); },
      slot: () => (st.shown ? dominant(st.shown).tile : 0), all: () => (st.visible ? 0 : 1),
      tanF: () => { const f = scene.camera.frustum, y = Math.tan(f.fovy / 2); return Cesium.Cartesian2.fromElements(y * f.aspectRatio, y, tan); } } }));
    hatch.enabled = false;
  }

  // ------------------------------------------------------------------ volumenes
  function collection() {
    if (!clouds) clouds = scene.primitives.add(new Cesium.CloudCollection({ noiseDetail: 16, noiseOffset: Cesium.Cartesian3.ZERO }));
    return clouds;
  }
  function clearClouds() { if (clouds) clouds.removeAll(); spare.length = 0; cells.clear(); center = null; stateKey = ""; queue = []; }
  /** Celdas que corresponden a la posicion vista y la calidad: se conservan las que siguen, se agregan las nuevas y se quitan las que quedaron lejos. */
  function lay(lat, lon, level) {
    const want = new Set(), added = [], cos = Math.max(0.2, Math.cos((lat * Math.PI) / 180)), outer = LOW[level][2][0];
    for (const band of [0, 1]) for (const [from, to, step, width] of band === 0 ? LOW[level].map((r, k) => [k ? LOW[level][k - 1][0] : 0, ...r]) : [[0, ...HIGH[level]]]) {
      const dLat = step / 111.2, dLon = step / (111.2 * Math.cos((Math.round(lat / 4) * 4 * Math.PI) / 180));      // paso fijo por franja: la grilla no se corre al avanzar
      for (let i = Math.floor((lat - to / 111.2) / dLat); i * dLat <= lat + to / 111.2; i++)
        for (let j = Math.floor((lon - to / (111.2 * cos)) / dLon); j * dLon <= lon + to / (111.2 * cos); j++) {
          const rand = cellRandom(i, j, band * 997 + Math.round(step * 10)), cLat = (i + (rand() - 0.5) * 0.75) * dLat, cLon = (j + (rand() - 0.5) * 0.75) * dLon;
          const km = Math.hypot((cLat - lat) * 111.2, (cLon - lon) * 111.2 * cos); if (km < from || km >= to) continue;
          const key = band + "|" + step + "|" + i + "|" + j; want.add(key);
          const edge = to >= outer && km > to * 0.82 ? Math.max(0, 1 - (km - to * 0.82) / (to * 0.18)) : 1;      // el borde exterior se desvanece
          const old = cells.get(key); if (old) { if (old.edge !== edge) { old.edge = edge; added.push(old); } continue; }
          const c = { cloud: null, lat: cLat, lon: cLon, band, width: width * 1000 * (0.55 + rand() * rand() * 1.5), rank: rand(), jitter: rand() - 0.5, shapeX: 24 + rand() * 14, shapeZ: 36 + rand() * 26, edge, alpha: 0, drawn: "" }; cells.set(key, c); added.push(c);
        }
    }
    for (const [key, c] of cells) if (!want.has(key)) { if (c.cloud) { c.cloud.show = false; spare.push(c.cloud); } cells.delete(key); }
    return added;
  }
  /** Forma y opacidad de una celda segun los mapas del instante y el angulo desde el que se mira. */
  function shape(c, elev) {
    const s = st.shown; let p = 0, top = 0, thick = 0, w = 0;
    for (const [m, k] of s.a === s.b ? [[s.a, 1]] : [[s.a, 1 - s.mix], [s.b, s.mix]]) { const v = sampleMap(m, c.lat, c.lon, c.band); if (!v || v.presence <= 0) continue; p += v.presence * k; top += v.top * v.presence * k; thick += v.thick * v.presence * k; w += v.presence * k; }
    const have = c.band === 0 ? Math.min(1, p * 1.2) : p;
    if (!(have > 0.08 && c.rank < have)) { c.alpha = 0; if (c.cloud) c.cloud.show = false; return; }      // se dibuja una fraccion de celdas proporcional a la presencia: la cobertura observada
    top /= w; thick = Math.max(150, thick / w);
    const cosE = Math.cos(elev), sinE = Math.sin(elev), low = c.band === 0, width = c.width * (low ? 0.8 + 0.55 * have * have : 1);      // con mucha cobertura los volumenes crecen, se solapan y forman capa cerrada
    // alto aparente del volumen: de canto, el espesor de la capa; desde arriba, su extension horizontal (tecnica de PICHON IV)
    const height = low ? Math.max(thick * 2.1 * cosE, width * 0.5 * sinE, thick * 1.2, width * 0.2) : Math.max(thick * cosE, width * 0.35 * sinE, width * 0.07);
    const alt = Math.max(top - height * (low ? 0.28 : 0.2) * cosE - thick * 0.15 + c.jitter * thick * 0.3, height * 0.2);
    if (!c.cloud) c.cloud = spare.pop() || collection().add({ position: Cesium.Cartesian3.ZERO, slice: -1, show: false });
    c.cloud.position = Cesium.Cartesian3.fromDegrees(c.lon, c.lat, alt);
    c.cloud.scale = Cesium.Cartesian2.fromElements(width, height, scale2);
    c.cloud.maximumSize = Cesium.Cartesian3.fromElements(low ? c.shapeX : 44, Math.max((c.shapeX * height * 1.5) / width, low ? 14 : 9), low ? c.shapeZ : 22, size3);      // forma interna distinta en cada volumen: sin patron repetido
    c.alpha = (low ? 0.72 + 0.28 * Math.min(1, have) : 0.42 * Math.min(1, have)) * c.edge;
    c.cloud.show = true; c.drawn = "";
  }
  /** Luz del instante, desvanecido junto a la camara (atravesar la capa sin pantallazos) y transparencia de lo que tapa al objeto seguido. */
  function light(c, day, warm) {
    if (!c.cloud || !c.cloud.show) return;
    const camera = scene.camera.positionWC; Cesium.Cartesian3.subtract(c.cloud.position, camera, toCloud);
    const dist = Cesium.Cartesian3.magnitude(toCloud), near = Math.min(1, Math.max(0, (dist - c.width * 0.14) / (c.width * 0.42)));
    let a = c.alpha * st.fade * near;
    if (far > 0 && a > 0.02) {                       // lo que tapa al objeto seguido se transparenta (opcion «Aclarar las nubes delante del objeto»)
      const along = Cesium.Cartesian3.dot(toCloud, toSubject);
      if (along > 0 && along < far) { const off = Math.sqrt(Math.max(0, dist * dist - along * along)) / c.width; if (off < 0.6) a *= 0.22 + 0.78 * Math.max(0, (off - 0.3) / 0.3); }      // solo lo que esta delante: la nubosidad alrededor se conserva
    }
    const key = Math.round(a * 40) + "|" + Math.round(day * 20);
    if (c.drawn === key) return; c.drawn = key;
    const base = 0.16 + 0.8 * day;
    color.red = base; color.green = base * (0.99 - 0.05 * warm); color.blue = Math.min(1, base * (1.0 - 0.13 * warm) + 0.02); color.alpha = a; c.cloud.color = color;
    c.cloud.brightness = c.band === 0 ? 0.5 + 0.42 * day : 0.62 + 0.4 * day;
  }
  function field(lat, lon) {
    const level = levelNow(), s = st.shown;
    let added = null;
    if (!center || center.level !== level || Math.hypot((lat - center.lat) * 111.2, (lon - center.lon) * 90) > 4) { added = lay(lat, lon, level); center = { lat, lon, level }; }
    const bin = Math.round(Math.abs(scene.camera.pitch) / 0.06), key = s.a.key + "|" + s.b.key + "|" + Math.round(s.mix * 20) + "|" + bin;
    const first = !stateKey;
    if (key !== stateKey) { stateKey = key; queue = [...cells.values()]; } else if (added) queue.push(...added);
    // el trabajo se reparte entre cuadros: sin tirones al cambiar el instante
    for (let k = first ? queue.length : 260; k > 0 && queue.length; k--) { const c = queue.pop(); shape(c, bin * 0.06); }
    const sv = sun(st.ms, lat, lon)[2], day = Math.min(1, Math.max(0, (sv + 0.1) / 0.24)), warm = Math.min(1, Math.max(0, 1 - sv / 0.35)) * day;
    far = 0; if (st.assist && subject) { Cesium.Cartesian3.subtract(subject, scene.camera.positionWC, toSubject); far = Cesium.Cartesian3.magnitude(toSubject); if (far > 1) Cesium.Cartesian3.divideByScalar(toSubject, far, toSubject); }
    for (const c of cells.values()) light(c, day, warm);
  }

  function apply() {
    st.visible = st.enabled && !st.paused && !!st.shown;
    const hatched = st.enabled && st.ms > 0;
    if (hatched) ensureHatch();
    if (hatch) hatch.enabled = hatched;
    st.blank = hatched && !st.visible;
    if (clouds) clouds.show = st.visible;
  }
  async function addMap(m) {
    const key = m.t + "|" + m.latMin + "|" + m.lonMin + "|" + m.span; if (maps.some((x) => x.key === key)) { failed.delete(m.t); return; }
    const res = await fetch(m.url); if (!res.ok) throw new Error("mapa " + res.status);
    const bmp = await createImageBitmap(await res.blob(), { premultiplyAlpha: "none", colorSpaceConversion: "none" });
    if (bmp.width !== TILE || bmp.height !== BANDS * TILE) throw new Error("mapa con otro formato");
    if (maps.some((x) => x.key === key)) return;
    const cv = new OffscreenCanvas(TILE, BANDS * TILE), g = cv.getContext("2d", { willReadFrequently: true }); g.drawImage(bmp, 0, 0);
    const data = g.getImageData(0, 0, TILE, BANDS * TILE).data;
    ensureHatch();
    let tile = [0, 1, 2, 3].find((i) => !maps.some((x) => x.tile === i));
    if (tile === undefined) {                                  // sale el mas lejano al instante mostrado, nunca uno en uso
      const used = (x) => [st.sel, st.shown].some((s) => s && (x === s.a || x === s.b));
      const free = maps.filter((x) => !used(x)).sort((x, y) => Math.abs(y.t - st.ms) - Math.abs(x.t - st.ms))[0];
      if (!free) return;
      tile = free.tile; maps.splice(maps.indexOf(free), 1);
    }
    atlas.getContext("2d").drawImage(bmp, 0, 2 * TILE, TILE, TILE, tile * TILE, 0, TILE, TILE); bmp.close();      // el rayado solo necesita la banda «sin informacion»
    texture.copyFrom({ source: atlas, flipY: false });
    maps.push({ ...m, key, tile, data }); failed.delete(m.t);
  }
  // calidad automatica: intervalo real entre cuadros, con histeresis; si ni el nivel minimo sostiene 20 cuadros por segundo se pausa, se avisa y se reintenta solo mas tarde
  let last = 0;
  const offPost = scene.postRender.addEventListener(() => {
    const now = performance.now(), dt = st.testFrameMs || now - last; last = now;
    if (!st.visible || dt > 500 || document.hidden) return;
    st.frames.push(dt); if (st.frames.length < 40) return;
    const sorted = st.frames.sort((x, y) => x - y); st.median = sorted[20]; st.frames = [];
    if (st.quality !== "auto") {
      if (st.median > 55 && !st.warned) { st.warned = true; notify("Esta calidad no sostiene 20 cuadros por segundo: probá «Automática»"); }
      return;
    }
    if (st.hold > 0) { st.hold--; return; }
    if (st.median > 36 && st.level > 0) { st.level--; st.hold = 3; st.changes++; st.lastSlowAt = 0; }
    else if (st.median < 23 && st.level < AUTO.length - 1) { st.level++; st.hold = 6; st.changes++; }
    else if (st.level === 0 && st.median > 52) {
      if (!st.lastSlowAt) st.lastSlowAt = now;
      else if (now - st.lastSlowAt > 8000) { st.paused = true; st.pauses++; st.resumeAt = now + Math.min(600000, 60000 * 2 ** (st.pauses - 1)); apply(); notify("Meteorología en pausa: el equipo no sostiene 20 cuadros por segundo. Se reintentará sola."); }
    } else st.lastSlowAt = 0;
  });
  function resume() { st.paused = false; st.level = 0; st.lastSlowAt = 0; st.frames = []; st.hold = 2; apply(); }
  function drop() { st.sel = null; st.shown = null; ramp = null; clearClouds(); }
  return {
    state: st,
    setEnabled(v) { st.enabled = !!v; st.paused = false; st.pauses = 0; st.lastSlowAt = 0; st.frames = []; if (!v) drop(); apply(); },
    setQuality(q) { st.quality = q === "auto" || LOW[q] ? q : "auto"; st.warned = false; st.paused = false; st.pauses = 0; st.hold = 2; apply(); },
    setAssist(v) { st.assist = !!v; },
    setSubject(position) { subject = position; },
    /** Respuesta de la aplicacion: [{t, state, reason, url, latMin, lonMin, span, sat, stats}]. */
    async receive(results) {
      for (const r of results || []) {
        st.answeredAt = Date.now();
        if (r.state === "ready") {
          try { await addMap(r); } catch (e) { st.errors++; failed.set(r.t, { reason: "Un mapa guardado estaba dañado; se obtiene de nuevo", until: Date.now() + 5000 }); onBadMap(r.url); }
        } else failed.set(r.t, { reason: r.reason || "Meteorología no disponible", until: Date.now() + (r.state === "unavailable" ? 300000 : 45000) });      // los fallos caducan: se reintenta sin intervencion
      }
    },
    clear() { maps.length = 0; failed.clear(); drop(); apply(); },
    /** En cada cuadro: instante y posicion que se estan viendo. */
    frame(ms, lat, lon) {
      const now = performance.now();
      if (st.paused && st.enabled && now >= st.resumeAt) resume();
      if (!st.enabled || ms == null) { if (st.visible || st.blank) { drop(); st.ms = 0; apply(); } return; }
      st.ms = ms;
      const here = maps.filter((m) => lat >= m.latMin + 0.5 && lat <= m.latMin + m.span - 0.5 && lon >= m.lonMin + 0.5 && lon <= m.lonMin + m.span - 0.5);
      const sel = pick(here, ms); st.sel = sel;
      if (!sel) { if (st.shown) { st.shown = null; ramp = null; stateKey = ""; } }
      else if (!st.shown || (!continuous(st.shown, sel) && dominant(st.shown) !== dominant(sel))) { ramp = { at: now }; st.transitions++; }      // un dato nuevo o un salto aparece de a poco
      st.fade = 1;
      if (sel) { if (ramp) { const k = (now - ramp.at) / FADE_MS; if (k >= 1) ramp = null; else st.fade = k; } st.shown = sel; }
      const visible = !st.paused && !!st.shown;
      if (visible !== st.visible || !hatch || !hatch.enabled || st.blank === visible) apply();
      if (st.visible) field(lat, lon);
    },
    /** Los mapas cercanos al instante y la posicion estan (o fallaron hace poco): no hace falta pedirlos. */
    has(ms, lat, lon) {
      const now = Date.now(), slot = Math.floor(ms / NEAR_MS) * NEAR_MS;
      const inside = (m) => lat >= m.latMin + 1 && lat <= m.latMin + m.span - 1 && lon >= m.lonMin + 1 && lon <= m.lonMin + m.span - 1;
      if (now - ms < LATE_MS && now - st.answeredAt < 240000 && maps.some((m) => inside(m) && ms - m.t <= LATE_MS)) return true;      // en vivo: se vuelve a consultar cada 4 minutos
      return [slot, slot + NEAR_MS].every((t) => (failed.get(t)?.until || 0) > now || (!(now - ms < LATE_MS) && maps.some((m) => m.t === t && inside(m))));
    },
    forget() { failed.clear(); st.answeredAt = 0; },
    info() {
      const hm = (t) => new Date(t).toISOString().slice(11, 16), sel = st.sel;
      const reason = sel ? "" : [...failed.entries()].sort((x, y) => Math.abs(x[0] - st.ms) - Math.abs(y[0] - st.ms)).filter((x) => Math.abs(x[0] - st.ms) <= LATE_MS).map((x) => x[1].reason)[0] || "";
      let drawn = 0; for (const c of cells.values()) if (c.cloud && c.cloud.show) drawn++;
      return { enabled: st.enabled, hatched: st.blank, visible: st.visible, paused: st.paused, pauses: st.pauses, quality: st.quality, level: levelNow(), volumes: drawn, median: st.median, changes: st.changes, transitions: st.transitions, errors: st.errors, maps: maps.length, reason,
        date: sel ? new Date(sel.a.t).toISOString().slice(0, 10) : "", from: sel ? hm(sel.a.t) : "", to: sel && sel.b !== sel.a ? hm(sel.b.t) : "", sat: sel ? (sel.a.sat === "goes16" ? "GOES-16" : "GOES-19") : "",
        ageMin: sel ? Math.round((st.ms - sel.b.t) / 60000) : 0, stats: sel ? dominant(sel).stats : null, region: sel ? { latMin: sel.a.latMin, lonMin: sel.a.lonMin, span: sel.a.span } : null };
    },
    /** El equipo grafico no pudo dibujar las nubes: se retiran (el visor sigue funcionando sin ellas). */
    fail() { st.enabled = false; drop(); if (clouds) scene.primitives.remove(clouds); clouds = null; if (hatch) scene.postProcessStages.remove(hatch); hatch = null; apply(); },
    destroy() { offPost(); this.fail(); if (texture) texture.destroy(); },
  };
}
