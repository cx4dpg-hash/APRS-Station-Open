// Biblioteca de modelos 3D de APRS Station 2.0 (viewer3d/models/*.glb). Modelos de terceros con licencia redistribuible (CC BY 4.0 y MIT), preparados con tools/modelos/importar_modelos.py; autoria, enlaces y cambios en
// models/LICENCIAS.md. El marcador neutro y el globo (envoltura y cordaje) son propios. Son representaciones ILUSTRATIVAS: el tipo sale del simbolo APRS (o de la eleccion manual) y no afirma marca, color real ni medidas.
// Ejes: glTF estandar (+Y arriba, +Z adelante), metros; origen en el punto de apoyo (en el globo, en la carga util). El marcador neutro conserva sus ejes propios (+x adelante, +z arriba).

/** nominalH = dimension representativa (m) para calcular el tamano proyectado en pantalla; credit = atribucion que se muestra en el visor. */
export const TYPES = {
  balloon: { label: "Globo estratosférico", nominalH: 12, group: "Aéreos", credit: "Envoltura propia; paracaídas «PARACUTE FREE», sarthcreations, y carga útil «Real Weather balloon Probe \"BILBHY\"», BlueMesh (CC BY 4.0)" },
  plane: { label: "Avioneta", nominalH: 11.4, group: "Aéreos", credit: "«Cesna Airplane», Hardy Noer (CC BY 4.0)" },
  heli: { label: "Helicóptero", nominalH: 11, group: "Aéreos", credit: "«Helicopter», irs1182 (CC BY 4.0)" },
  car: { label: "Automóvil", nominalH: 4.5, group: "Terrestres", credit: "«Fairheaven LT '80 - Low poly model», Daniel Zhabotinsky (CC BY 4.0)" },
  suv: { label: "SUV", nominalH: 4.7, group: "Terrestres", credit: "«Urban '10 - Low poly model», Daniel Zhabotinsky (CC BY 4.0)" },
  pickup: { label: "Pickup", nominalH: 5.3, group: "Terrestres", credit: "«Conquer '89 Pickup - Low poly model», Daniel Zhabotinsky (CC BY 4.0)" },
  van: { label: "Furgoneta", nominalH: 5.2, group: "Terrestres", credit: "«Shvan '92 - Low poly model», Daniel Zhabotinsky (CC BY 4.0)" },
  truck: { label: "Camión", nominalH: 8, group: "Terrestres", credit: "«LCT 3000 '95 - Low poly model», Daniel Zhabotinsky (CC BY 4.0)" },
  bus: { label: "Ómnibus", nominalH: 11, group: "Terrestres", credit: "«Generic Town Bus», own.guest (CC BY 4.0)" },
  moto: { label: "Motocicleta", nominalH: 2.1, group: "Terrestres", credit: "«Cafe Racer», Andrei Milin (CC BY 4.0)" },
  bicycle: { label: "Bicicleta", nominalH: 1.8, group: "Terrestres", credit: "«Old Bicycle», Tidominer (CC BY 4.0)" },
  scooter: { label: "Monopatín", nominalH: 1.3, group: "Terrestres", credit: "«scooter patinete electrico M365», EnPixeles (CC BY 4.0)" },
  train: { label: "Locomotora", nominalH: 14, group: "Terrestres", credit: "«Industrial train Dr14», Simon Pasi (CC BY 4.0)" },
  pedestrian: { label: "Peatón", nominalH: 1.8, group: "Terrestres", credit: "Microsoft Rocketbox «Male_Adult_08», © Microsoft (MIT)" },
  boat: { label: "Embarcación", nominalH: 7, group: "Marítimos", credit: "«Fisher boat», Batuhan13 (CC BY 4.0)" },
  neutral: { label: "Marcador neutro", nominalH: 3.2, group: "Genéricos", credit: "Marcador propio de APRS Station" },
};

/** Piezas que no se eligen a mano: las del globo (balloon.js) y la sombra de contacto. */
const EXTRA = { bl_envelope: { nominalH: 1 }, bl_line: { nominalH: 3 }, bl_chute: { nominalH: 3.4 }, bl_payload: { nominalH: 1 }, bl_shred: { nominalH: 1 }, shadow: { nominalH: 1 } };

/** Presentacion de cada tipo (solo visual): medidas aproximadas [largo, ancho, alto] en metros para el rectangulo en pantalla y la sombra; px = tamaño proyectado en seguimiento (medida mayor);
 *  dist = distancia de camara en seguimiento (m); mid = altura del punto mirado como fraccion de la medida mayor. */
export const VIEW = {
  car: { dim: [4.5, 1.9, 1.5], px: 150, dist: 105, mid: 0.12 }, suv: { dim: [4.7, 2.1, 1.8], px: 155, dist: 105, mid: 0.14 }, pickup: { dim: [5.3, 2.1, 1.9], px: 165, dist: 115, mid: 0.13 },
  van: { dim: [5.2, 2.2, 2.4], px: 160, dist: 115, mid: 0.17 }, truck: { dim: [8.0, 2.6, 3.4], px: 200, dist: 140, mid: 0.16 }, bus: { dim: [11.0, 2.7, 3.2], px: 230, dist: 160, mid: 0.11 },
  moto: { dim: [2.1, 0.8, 1.2], px: 145, dist: 85, mid: 0.24 }, bicycle: { dim: [1.8, 0.6, 1.1], px: 142, dist: 84, mid: 0.27 }, scooter: { dim: [1.1, 0.5, 1.15], px: 128, dist: 82, mid: 0.42 },
  pedestrian: { dim: [0.5, 0.8, 1.8], px: 150, dist: 82, mid: 0.45 }, train: { dim: [14.0, 3.0, 4.2], px: 260, dist: 180, mid: 0.12 }, boat: { dim: [7.0, 2.8, 3.0], px: 180, dist: 150, mid: 0.14 },
  plane: { dim: [8.3, 11.4, 2.8], px: 210, dist: 450, mid: 0.08 }, heli: { dim: [11.0, 9.0, 3.4], px: 260, dist: 450, mid: 0.1 },
  balloon: { dim: [6.0, 6.0, 12.0], px: 300, dist: 450, mid: 0.45 },
  neutral: { dim: [2.0, 2.0, 0.4], px: 54, dist: 130, mid: 0.0 },
};

/** Tipo de objeto a partir del simbolo APRS (tabla + codigo, p. ej. «/O»). null = no identificable. Solo se reconocen simbolos estandar sin ambiguedad. */
export function typeFromSymbol(sym) {
  if (!sym || sym.length < 2) return null; const t = sym[0], c = sym[1];
  if (t === "/") { const m = { O: "balloon", "'": "plane", "^": "plane", X: "heli", ">": "car", j: "suv", a: "van", v: "van", R: "van", k: "truck", f: "truck", u: "bus", U: "bus", "<": "moto", b: "bicycle", "[": "pedestrian", "=": "train", s: "boat", Y: "boat", C: "boat" }; return m[c] || null; }
  const m = { ">": "car", "^": "plane", s: "boat", k: "suv", u: "truck" }; return m[c] || null;       // tabla alternativa o con superposicion: solo los que significan lo mismo
}

/** Carga el GLB del tipo. Devuelve un contenedor inmediato (la malla llega de forma asincrona): <code>prim.show</code> y <code>prim.modelMatrix</code> se aplican en cuanto el modelo esta listo.
 *  Iluminacion de estudio: luz ambiente neutra y uniforme mas la luz principal de la escena; sin reflejos de cielo y suelo (teñian de azul y de verde los materiales, y los dejaban oscuros de noche). */
export function createModel(Cesium, scene, type) {
  const known = TYPES[type] || EXTRA[type], spec = known || TYPES.neutral, h = { type, nominalH: spec.nominalH, model: null, ready: false, failed: false, _show: false, _mm: null };
  h.prim = { get show() { return h._show; }, set show(v) { h._show = !!v; if (h.model) h.model.show = h._show; }, set modelMatrix(m) { h._mm = m; if (h.model) h.model.modelMatrix = m; } };
  const file = known ? type : "neutral", own = file === "neutral";
  Cesium.Model.fromGltfAsync({ url: "models/" + file + ".glb", ...(own ? { upAxis: Cesium.Axis.Z, forwardAxis: Cesium.Axis.X } : {}), show: false, scene, allowPicking: false, incrementallyLoadTextures: false, shadows: Cesium.ShadowMode.DISABLED })
    .then((model) => { h.model = model; studio(Cesium, model); scene.primitives.add(model); model.show = h._show; if (h._mm) model.modelMatrix = h._mm; h.ready = true; scene.requestRender && scene.requestRender(); })
    .catch((e) => { h.failed = true; h.error = String((e && e.message) || e).slice(0, 120); });
  return h;
}

function studio(Cesium, model) {
  const env = model.environmentMapManager; if (env) env.enabled = false;
  const ibl = model.imageBasedLighting; if (!ibl) return; const z = Cesium.Cartesian3.ZERO, a = 1.05;
  ibl.sphericalHarmonicCoefficients = [new Cesium.Cartesian3(a, a, a * 1.03), z, z, z, z, z, z, z, z];
}
