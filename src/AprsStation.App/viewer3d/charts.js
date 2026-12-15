// Graficos de telemetria (canvas 2D, sin dependencias): un punto por observacion recibida; nada se interpola ni se rellena. Los huecos (valores ausentes e intervalos sin datos) quedan como huecos.
// Canales seleccionables, unidades originales, cursor sincronizado con la reproduccion; clic = ir a ese instante.

const GRID = "rgba(160,160,166,0.16)", TEXT = "#a0a0a6", MAX_ACTIVE = 3;

export function createCharts(host, chipsHost, onSeek) {
  const st = { times: [], channels: [], gaps: [], marks: [], active: [], cells: new Map(), onChange: null };

  function setData(times, channels, gaps, marks) {
    st.times = times; st.channels = channels; st.gaps = gaps || []; st.marks = marks || [];
    st.active = st.active.filter((id) => channels.some((c) => c.id === id)); if (!st.active.length) st.active = channels.filter((c) => ["alt", "spd", "spdc", "vs", "ti"].includes(c.id)).slice(0, 2).map((c) => c.id);
    renderChips(); renderCells();
  }
  function renderChips() {
    chipsHost.textContent = "";
    for (const c of st.channels) {
      const b = document.createElement("button"); b.className = "chip" + (st.active.includes(c.id) ? " on" : ""); b.textContent = c.name; b.style.color = st.active.includes(c.id) ? c.color : ""; b.title = c.name + " (" + c.unit + ") · " + c.src;
      b.addEventListener("click", () => { setActive(st.active.includes(c.id) ? st.active.filter((x) => x !== c.id) : st.active.concat([c.id]).slice(-MAX_ACTIVE)); });
      chipsHost.appendChild(b);
    }
  }
  function setActive(ids) { st.active = ids; renderChips(); renderCells(); if (st.onChange) st.onChange(ids); }
  function renderCells() {
    host.textContent = ""; st.cells.clear();
    for (const id of st.active) {
      const ch = st.channels.find((c) => c.id === id); if (!ch) continue;
      const box = document.createElement("div"); box.className = "chart"; const head = document.createElement("div"); head.className = "chartHead";
      const t = document.createElement("span"); t.textContent = ch.name + " (" + ch.unit + ")" + (ch.src === "calculado" ? " · calculado" : ""); const v = document.createElement("b"); head.append(t, v);
      const cv = document.createElement("canvas"); box.append(head, cv); host.appendChild(box);
      cv.addEventListener("click", (e) => { const r = cv.getBoundingClientRect(); const f = Math.min(1, Math.max(0, (e.clientX - r.left - 4) / Math.max(1, r.width - 8))); const n = st.times.length; if (n) onSeek(st.times[0] + f * (st.times[n - 1] - st.times[0])); });
      st.cells.set(id, { ch, cv, v });
    }
  }
  const fmt = (v, unit) => (v == null ? "—" : (Math.abs(v) >= 1000 ? Math.round(v).toLocaleString("es-UY") : Math.abs(v) >= 100 ? v.toFixed(0) : v.toFixed(1).replace(".", ",")) + " " + unit);

  function draw(tNow, idx) {
    const n = st.times.length; if (!n) return; const t0 = st.times[0], t1 = st.times[n - 1], span = Math.max(1, t1 - t0);
    for (const { ch, cv, v } of st.cells.values()) {
      const dpr = window.devicePixelRatio || 1, w = cv.clientWidth, h = cv.clientHeight; if (!w || !h) continue;
      if (cv.width !== Math.round(w * dpr) || cv.height !== Math.round(h * dpr)) { cv.width = Math.round(w * dpr); cv.height = Math.round(h * dpr); }
      const g = cv.getContext("2d"); g.setTransform(dpr, 0, 0, dpr, 0, 0); g.clearRect(0, 0, w, h);
      const vals = ch.series.filter((x) => x != null); const has = vals.length > 0;
      const lo = has ? Math.min(...vals) : 0, hi = has ? Math.max(...vals) : 1, pad = (hi - lo || 1) * 0.1, y0 = lo - pad, y1 = hi + pad;
      const X = (t) => 4 + ((t - t0) / span) * (w - 8), Y = (val) => h - 4 - ((val - y0) / (y1 - y0)) * (h - 8);
      g.strokeStyle = GRID; g.lineWidth = 1; g.beginPath(); for (let k = 1; k < 4; k++) { const y = (h * k) / 4; g.moveTo(0, y); g.lineTo(w, y); } g.stroke();
      g.fillStyle = "rgba(160,160,166,0.10)"; for (const gp of st.gaps) g.fillRect(X(gp.t0), 0, Math.max(1, X(gp.t1) - X(gp.t0)), h);          // intervalo sin datos
      for (const m of st.marks) { g.strokeStyle = m.color; g.setLineDash([3, 3]); g.beginPath(); g.moveTo(X(m.t), 0); g.lineTo(X(m.t), h); g.stroke(); g.setLineDash([]); }
      if (has) {
        const gapAfter = new Set(st.gaps.map((gp) => gp.b)); g.strokeStyle = ch.color; g.lineWidth = 1.5; let pen = false; g.beginPath();
        ch.series.forEach((val, i) => { if (val == null || gapAfter.has(i)) pen = false; if (val == null) return; const x = X(st.times[i]), y = Y(val); if (pen) g.lineTo(x, y); else g.moveTo(x, y); pen = true; }); g.stroke();
        if (n < 400) { g.fillStyle = ch.color; ch.series.forEach((val, i) => { if (val != null) g.fillRect(X(st.times[i]) - 1, Y(val) - 1, 2, 2); }); }
        const cur = idx >= 0 && idx < n ? ch.series[idx] : null; if (cur != null) { g.fillStyle = ch.color; g.beginPath(); g.arc(X(st.times[idx]), Y(cur), 3, 0, 6.3); g.fill(); }
        v.textContent = fmt(cur, ch.unit);
      } else { g.fillStyle = TEXT; g.font = "11px sans-serif"; g.fillText("sin dato", 6, h / 2); v.textContent = "—"; }
      g.fillStyle = TEXT; g.font = "10px 'Segoe UI', sans-serif"; if (has) { g.textAlign = "left"; g.fillText(fmt(hi, ch.unit), 6, 10); g.fillText(fmt(lo, ch.unit), 6, h - 3); }
      const hm = (t) => new Date(t).toISOString().slice(11, 16) + "Z"; g.textAlign = "right"; g.fillText(hm(t0) + " – " + hm(t1), w - 6, 10); g.textAlign = "left";
      const x = X(Math.min(t1, Math.max(t0, tNow))); g.strokeStyle = "rgba(255,255,255,0.85)"; g.lineWidth = 1; g.beginPath(); g.moveTo(x, 0); g.lineTo(x, h); g.stroke();
    }
  }
  return { setData, setActive, draw, st, onChange(f) { st.onChange = f; } };
}
