// Iconos circulares del mapa 2D: pictogramas blancos PROPIOS (dibujados en una caja de 24x24) y su categoria de color, a partir del simbolo APRS. Un simbolo sin pictograma equivalente muestra el DIBUJO APRS ORIGINAL
// (tabla primaria, alternativa y superposicion): nunca se sustituye por una figura generica ni se inventa un tipo.

const COLORS = { vehicle: "#1f6fd8", person: "#1f6fd8", fixed: "#2c9447", infra: "#7650c8", air: "#b8397f", boat: "#5442b0", weather: "#0f829f", emergency: "#c33434", other: "#5d6672" };
const CAT = { car: "vehicle", suv: "vehicle", van: "vehicle", truck: "vehicle", bus: "vehicle", moto: "vehicle", bike: "vehicle", train: "vehicle", person: "person", house: "fixed", digi: "infra", gateway: "infra", satellite: "infra", tent: "infra", weather: "weather", balloon: "air", plane: "air", heli: "air", boat: "boat", sail: "boat", emergency: "emergency", phone: "other", radio: "other" };

// tabla primaria "/": solo equivalentes inequivocos (el resto conserva su dibujo APRS original)
const PRIMARY = { ">": "car", "j": "suv", "v": "van", "R": "van", "k": "truck", "u": "truck", "f": "truck", "U": "bus", "<": "moto", "b": "bike", "=": "train", "[": "person",
  "-": "house", "y": "house", "#": "digi", "r": "digi", "n": "digi", "m": "digi", "&": "gateway", "I": "gateway", "(": "satellite", ";": "tent",
  "_": "weather", "W": "weather", "O": "balloon", "'": "plane", "^": "plane", "g": "plane", "X": "heli", "s": "boat", "C": "boat", "Y": "sail", "h": "emergency", "+": "emergency", "a": "emergency", "$": "phone" };
// tabla alternativa (y superposiciones)
const ALTERNATE = { ">": "car", "k": "suv", "u": "truck", "v": "van", "-": "house", "#": "digi", "&": "gateway", "_": "weather", "W": "weather", "^": "plane", "s": "boat", "!": "emergency" };

/** true si el simbolo tiene un pictograma propio equivalente; si no, se dibuja el simbolo APRS original. */
export function known(sym) { return !!(sym && sym.length >= 2 && (sym[0] === "/" ? PRIMARY : ALTERNATE)[sym[1]]); }
export function kindOf(sym) { if (!sym || sym.length < 2) return "radio"; return (sym[0] === "/" ? PRIMARY : ALTERNATE)[sym[1]] || "radio"; }
export function categoryOf(sym) { return CAT[kindOf(sym)]; }
export const colorOf = (kind) => COLORS[CAT[kind] || "other"];
/** Caracter superpuesto (tabla alternativa con letra o numero), que distingue p. ej. el tipo de digipeater o iGate. */
export const overlayOf = (sym) => (sym && sym.length >= 2 && sym[0] !== "/" && /[0-9A-Z]/.test(sym[0]) ? sym[0] : "");

const rr = (g, x, y, w, h, r) => { g.beginPath(); g.roundRect(x, y, w, h, r); g.fill(); };
const dot = (g, x, y, r) => { g.beginPath(); g.arc(x, y, r, 0, 7); g.fill(); };
const poly = (g, pts) => { g.beginPath(); pts.forEach(([x, y], i) => (i ? g.lineTo(x, y) : g.moveTo(x, y))); g.closePath(); g.fill(); };
const path = (g, pts, w = 2) => { g.lineWidth = w; g.beginPath(); pts.forEach(([x, y], i) => (i ? g.lineTo(x, y) : g.moveTo(x, y))); g.stroke(); };
const arc = (g, x, y, r, a, b, w = 1.8) => { g.lineWidth = w; g.beginPath(); g.arc(x, y, r, a, b); g.stroke(); };
const wheels = (g, bg, y, xs, r = 2.4) => { for (const x of xs) { g.fillStyle = bg; dot(g, x, y, r + 1); g.fillStyle = "#fff"; dot(g, x, y, r); g.fillStyle = bg; dot(g, x, y, r * 0.4); g.fillStyle = "#fff"; } };

const DRAW = {
  car(g, bg) { poly(g, [[5, 11], [7.2, 6.6], [8.4, 6], [15.6, 6], [16.8, 6.6], [19, 11]]); rr(g, 3, 10, 18, 7.5, 2.4); rr(g, 4.5, 16, 3.6, 3.6, 1.2); rr(g, 15.9, 16, 3.6, 3.6, 1.2); g.fillStyle = bg; poly(g, [[7.4, 10], [8.8, 7.6], [15.2, 7.6], [16.6, 10]]); dot(g, 6.6, 13.6, 1.5); dot(g, 17.4, 13.6, 1.5); },
  suv(g, bg) { poly(g, [[2.5, 16], [2.5, 8], [4, 6.2], [14.5, 6.2], [17.8, 10.6], [21.5, 11.6], [21.5, 16]]); g.fillStyle = bg; rr(g, 4.4, 8, 4.4, 3.2, 0.8); poly(g, [[10, 8], [13.8, 8], [16, 11.2], [10, 11.2]]); g.fillStyle = "#fff"; wheels(g, bg, 16.4, [7, 17]); },
  van(g, bg) { poly(g, [[2.5, 16], [2.5, 6], [15, 6], [21.5, 11.5], [21.5, 16]]); g.fillStyle = bg; rr(g, 4.2, 7.8, 4, 3.4, 0.8); rr(g, 9.4, 7.8, 4, 3.4, 0.8); poly(g, [[14.8, 8], [18.2, 11.2], [14.8, 11.2]]); g.fillStyle = "#fff"; wheels(g, bg, 16.4, [7, 17]); },
  truck(g, bg) { rr(g, 2, 5.5, 12.5, 10.5, 1); poly(g, [[15.6, 16], [15.6, 8.5], [19.2, 8.5], [22, 12], [22, 16]]); g.fillStyle = bg; poly(g, [[17, 10], [18.7, 10], [20.3, 12.2], [17, 12.2]]); g.fillStyle = "#fff"; wheels(g, bg, 16.6, [6, 11, 18.5], 2.1); },
  bus(g, bg) { rr(g, 4, 3.5, 16, 15.5, 2.8); rr(g, 5.5, 17.5, 3, 3.5, 1); rr(g, 15.5, 17.5, 3, 3.5, 1); g.fillStyle = bg; rr(g, 6, 6.4, 12, 6, 1); dot(g, 7.6, 15.6, 1.2); dot(g, 16.4, 15.6, 1.2); g.fillStyle = "#fff"; rr(g, 11.6, 6.4, 0.9, 6, 0); },
  moto(g, bg) { for (const x of [5.2, 18.8]) { g.fillStyle = "#fff"; dot(g, x, 16.4, 4.2); g.fillStyle = bg; dot(g, x, 16.4, 1.7); } g.fillStyle = "#fff"; poly(g, [[3.6, 9.4], [9.6, 8.6], [12.4, 10.2], [14.6, 7.4], [17.2, 8.4], [18.8, 12.4], [14.6, 17], [8.6, 16.4], [8.2, 12.6]]); path(g, [[15.6, 8], [14, 4.8], [11.6, 4.8]], 2); },
  bike(g) { arc(g, 5.6, 15.6, 4, 0, 7, 1.6); arc(g, 18.4, 15.6, 4, 0, 7, 1.6); path(g, [[5.6, 15.6], [9.4, 9], [15.6, 9], [12, 15.6], [5.6, 15.6]], 1.7); path(g, [[12, 15.6], [8.8, 7.4]], 1.7); path(g, [[18.4, 15.6], [14.8, 6.6], [17, 6.4]], 1.7); path(g, [[7.4, 7.4], [10.4, 7.4]], 1.9); },
  train(g, bg) { rr(g, 5, 2.8, 14, 15, 3.5); path(g, [[8.5, 17.5], [6, 21.4]], 1.8); path(g, [[15.5, 17.5], [18, 21.4]], 1.8); g.fillStyle = bg; rr(g, 7, 5.6, 10, 5.4, 1.2); dot(g, 8.6, 14.4, 1.4); dot(g, 15.4, 14.4, 1.4); },
  person(g) { dot(g, 13.2, 4.4, 2.3); path(g, [[12.4, 7.8], [11, 13.4]], 3.4); path(g, [[11.2, 13], [14.4, 16.4], [15, 21]], 2.3); path(g, [[11, 13], [9.6, 17.2], [6.8, 20.6]], 2.3); path(g, [[12.2, 8.6], [8.8, 10.4], [8, 13.4]], 1.8); path(g, [[12.6, 8.8], [15, 11.4], [17.6, 12]], 1.8); },
  house(g, bg) { poly(g, [[12, 3], [22, 11.8], [19.4, 11.8], [19.4, 20.5], [4.6, 20.5], [4.6, 11.8], [2, 11.8]]); g.fillStyle = bg; rr(g, 9.6, 13.4, 4.8, 7.1, 0.8); },
  digi(g) { path(g, [[7, 21.5], [12, 8.5], [17, 21.5]], 1.9); path(g, [[9.2, 16.4], [14.8, 16.4]], 1.6); dot(g, 12, 7.4, 2); arc(g, 12, 7.4, 4.6, -0.75, 0.75); arc(g, 12, 7.4, 4.6, Math.PI - 0.75, Math.PI + 0.75); arc(g, 12, 7.4, 7.6, -0.7, 0.7); arc(g, 12, 7.4, 7.6, Math.PI - 0.7, Math.PI + 0.7); },
  gateway(g) { arc(g, 12, 12, 8.6, 0, 7, 1.7); g.lineWidth = 1.5; g.beginPath(); g.ellipse(12, 12, 3.9, 8.6, 0, 0, 7); g.stroke(); path(g, [[3.8, 9.2], [20.2, 9.2]], 1.5); path(g, [[3.8, 14.8], [20.2, 14.8]], 1.5); },
  satellite(g) { g.save(); g.translate(12, 12); g.rotate(-0.78); rr(g, -3, -3, 6, 6, 1); rr(g, -11, -2.4, 6.4, 4.8, 0.6); rr(g, 4.6, -2.4, 6.4, 4.8, 0.6); path(g, [[-5, 0], [5, 0]], 1.4); path(g, [[0, 3], [0, 8]], 1.4); dot(g, 0, 8.4, 1.4); g.restore(); },
  tent(g, bg) { poly(g, [[12, 4], [22, 20], [2, 20]]); g.fillStyle = bg; poly(g, [[12, 10.5], [16, 20], [8, 20]]); },
  weather(g) { dot(g, 15.8, 8, 3.4); for (let a = -2.4; a <= 0.9; a += 0.8) path(g, [[15.8 + 5 * Math.cos(a), 8 + 5 * Math.sin(a)], [15.8 + 6.8 * Math.cos(a), 8 + 6.8 * Math.sin(a)]], 1.4); g.save(); g.shadowColor = "rgba(0,0,0,.35)"; g.shadowBlur = 2; dot(g, 8, 15.6, 3.8); dot(g, 12.4, 13.6, 4.6); dot(g, 16.2, 16, 3.4); rr(g, 6, 15.4, 12, 4.1, 2); g.restore(); },
  balloon(g) { g.beginPath(); g.moveTo(12, 14.6); g.bezierCurveTo(8, 13, 4.6, 10.6, 4.6, 7.8); g.bezierCurveTo(4.6, 3.8, 7.9, 1.2, 12, 1.2); g.bezierCurveTo(16.1, 1.2, 19.4, 3.8, 19.4, 7.8); g.bezierCurveTo(19.4, 10.6, 16, 13, 12, 14.6); g.fill(); path(g, [[10.2, 14.4], [10.6, 19]], 1); path(g, [[13.8, 14.4], [13.4, 19]], 1); rr(g, 9.6, 19, 4.8, 3.6, 0.8); },
  plane(g) { poly(g, [[12, 2], [13.5, 4], [13.6, 9.2], [22, 14], [22, 16], [13.6, 13.6], [13.2, 18], [16, 20.2], [16, 21.6], [12, 20.6], [8, 21.6], [8, 20.2], [10.8, 18], [10.4, 13.6], [2, 16], [2, 14], [10.4, 9.2], [10.5, 4]]); },
  heli(g, bg) { path(g, [[3, 5], [21, 5]], 1.8); path(g, [[12, 5], [12, 8.6]], 1.8); g.beginPath(); g.ellipse(13.4, 13, 6.6, 4.6, 0, 0, 7); g.fill(); path(g, [[7.4, 12.4], [2.6, 10.6]], 2); path(g, [[2.6, 8.4], [2.6, 12.8]], 1.6); path(g, [[9, 20], [19.4, 20]], 1.6); path(g, [[11, 17], [10.4, 20]], 1.4); path(g, [[16, 17], [16.8, 20]], 1.4); g.fillStyle = bg; g.beginPath(); g.ellipse(16.2, 11.8, 2.4, 2.1, 0, 0, 7); g.fill(); },
  boat(g) { poly(g, [[2.5, 13.5], [21.5, 13.5], [18.4, 18.4], [5.6, 18.4]]); rr(g, 7, 9, 9, 4, 1); rr(g, 9.6, 5, 3.6, 4, 0.8); path(g, [[3, 21], [6, 20], [9, 21], [12, 20], [15, 21], [18, 20], [21, 21]], 1.3); },
  sail(g) { poly(g, [[12.8, 2.6], [12.8, 15], [20, 15]]); poly(g, [[11.2, 5], [11.2, 15], [4.6, 15]]); poly(g, [[3, 16.8], [21, 16.8], [17.6, 20.6], [6.4, 20.6]]); },
  emergency(g) { rr(g, 9.2, 3.6, 5.6, 16.8, 1.2); rr(g, 3.6, 9.2, 16.8, 5.6, 1.2); },
  phone(g, bg) { rr(g, 7.4, 7, 9.2, 15, 2); path(g, [[9.4, 7], [9.4, 2.4]], 2); g.fillStyle = bg; rr(g, 9.4, 9.4, 5.2, 4.2, 0.6); dot(g, 10.4, 17, 0.9); dot(g, 13.6, 17, 0.9); dot(g, 10.4, 19.4, 0.9); dot(g, 13.6, 19.4, 0.9); },
  radio(g) { dot(g, 12, 12, 2.6); arc(g, 12, 12, 5.6, -0.8, 0.8, 2); arc(g, 12, 12, 5.6, Math.PI - 0.8, Math.PI + 0.8, 2); arc(g, 12, 12, 9.2, -0.75, 0.75, 2); arc(g, 12, 12, 9.2, Math.PI - 0.75, Math.PI + 0.75, 2); },
};

/** Dibuja el pictograma blanco del tipo dentro de la caja (x, y, lado). */
export function drawPictogram(g, kind, x, y, side, background) {
  g.save(); g.translate(x, y); g.scale(side / 24, side / 24); g.fillStyle = "#fff"; g.strokeStyle = "#fff"; g.lineCap = "round"; g.lineJoin = "round"; (DRAW[kind] || DRAW.radio)(g, background); g.restore();
}
export const KINDS = Object.keys(DRAW);
