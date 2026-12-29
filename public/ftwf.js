'use strict';
// FT8/FT4/FT2: Wasserfall des Empfangstons 0–3000 Hz mit Tonskala, RX- und TX-Marke. Liegt nur bei laufendem FT über dem
// normalen Wasserfall, das Spektrum darüber bleibt wie es ist. Klick = TX-Ton, Umschalt + Klick = RX-Ton.
const FW = { rows: [], H: 700, N: 1024, SPAN: 3000, floor: null, key: '', dirty: true,
  on() { return !!(FT.st && FT.st.on); },
  init() {
    const L = this.box = h('div', { id: 'ftLayer', class: 'hidden' }); this.sc = h('canvas', { id: 'ftScale' }); this.cv = h('canvas', { id: 'ftWf' }); L.append(this.sc, this.cv); $('#specArea').append(L);
    this.img = document.createElement('canvas'); this.img.width = this.N; this.img.height = this.H; this.ix = this.img.getContext('2d'); this.line = this.ix.createImageData(this.N, 1);
    this.cv.addEventListener('mousedown', (e) => { if (e.shiftKey) e.preventDefault(); });
    this.cv.addEventListener('click', (e) => {
      if (!isCtl()) return toast(t('noControl'), 'warn');
      const r = this.cv.getBoundingClientRect(), hz = Math.round((e.clientX - r.left) / r.width * this.SPAN);
      ftCmd('set', e.shiftKey ? { rxFreq: hz } : { txFreq: hz });
    });
    this.show();
  },
  show() {
    if (!this.box) return; const on = this.on(); this.box.classList.toggle('hidden', !on);
    this.cv.title = LANG === 'de' ? 'Klick = TX-Ton, Umschalt + Klick = RX-Ton' : 'Click = TX tone, Shift + click = RX tone'; this.dirty = true;
  },
  params() { return { black: this.floor + (WFL.auto ? 50 - WFL.off : 15 - WFL.black) * 0.5 - 2, range: gainRange(WFL.gain) * 0.55 }; },
  paint(row, y) {
    const p = this.params(), px = this.line.data;
    for (let i = 0; i < this.N; i++) { const q = Math.max(0, Math.min(255, Math.round((row.d[i] / 2 - 140 - p.black) / p.range * 255))) * 3, o = i * 4; px[o] = LUT[q]; px[o + 1] = LUT[q + 1]; px[o + 2] = LUT[q + 2]; px[o + 3] = 255; }
    this.ix.putImageData(this.line, 0, y);
  },
  onRow(b) {
    if (!this.box || Layout.hidden('spec') || S.view !== 'main') return;
    const ms = new DataView(b.buffer, b.byteOffset, 9).getFloat64(1, true) - 170, d = b.slice(9);
    if (d.length !== this.N) return;
    // Rauschteppich = Median zwischen 200 und 2900 Hz, beim Senden eingefroren
    if (!S.radio.tx || this.floor === null) { const m = Array.from(d.subarray(68, 990)).sort((x, y) => x - y)[461] / 2 - 140; this.floor = this.floor === null || Math.abs(m - this.floor) > 15 ? m : 0.95 * this.floor + 0.05 * m; }
    this.rows.unshift({ ms, d, len: (FT.st && FT.st.slotLen) || 15 }); if (this.rows.length > this.H) this.rows.length = this.H;
    this.ix.drawImage(this.img, 0, 0, this.N, this.H - 1, 0, 1, this.N, this.H - 1); this.paint(this.rows[0], 0);
    this.dirty = true;
  },
  fit(c) { const dpr = devicePixelRatio || 1, w = Math.round(c.clientWidth * dpr), k = Math.round(c.clientHeight * dpr); if (w && (c.width !== w || c.height !== k)) { c.width = w; c.height = k; this.dirty = true; } return [c.clientWidth, c.clientHeight, dpr]; },
  draw() {
    if (!this.box || this.box.classList.contains('hidden')) return;
    const key = [WFL.auto, WFL.off, WFL.black, WFL.gain].join(); if (key !== this.key) { this.key = key; if (this.rows.length) this.rows.forEach((r, y) => this.paint(r, y)); this.dirty = true; }   // Pegelregler
    const top = $('#pan').offsetHeight; if (this.top !== top) { this.top = top; this.box.style.top = top + 'px'; }
    const low = this.box.clientHeight < 110; this.sc.style.height = (low ? 34 : 46) + 'px';
    const [W, H, dpr] = this.fit(this.cv), [, HS] = this.fit(this.sc); if (!this.dirty || !W) return; this.dirty = false;
    const st = FT.st || {}, bw = st.bw || 50, X = (f) => f / this.SPAN * W, g = this.cv.getContext('2d'), s = this.sc.getContext('2d');
    // Wasserfall: eine Zeile je Bildpunkt, neueste oben
    g.setTransform(dpr, 0, 0, dpr, 0, 0); g.fillStyle = '#000'; g.fillRect(0, 0, W, H);
    const n = Math.min(this.rows.length, Math.ceil(H)); if (n) g.drawImage(this.img, 0, 0, this.N, n, 0, 0, W, n);
    // Zeitschlitze: Linie an der Grenze, Uhrzeit des Schlitzes darunter
    g.font = '11px system-ui, sans-serif'; g.textAlign = 'left';
    const idx = (r) => Math.floor(r.ms / 1000 / r.len);
    for (let y = 0; y < n;) {
      const r = this.rows[y], k = idx(r); let e = y + 1; while (e < n && this.rows[e].len === r.len && idx(this.rows[e]) === k) e++;
      if (y) { g.fillStyle = 'rgba(255,255,255,.55)'; g.fillRect(0, y, W, 1); }
      if (e - y >= 18) { g.fillStyle = 'rgba(0,0,0,.6)'; g.fillRect(3, y + 3, 54, 15); g.fillStyle = '#fff'; g.fillText(new Date(k * r.len * 1000).toISOString().slice(11, 19), 6, y + 14); }
      y = e;
    }
    g.setLineDash([5, 5]); g.globalAlpha = 0.85;
    for (const [f, c] of [[st.rxFreq, '#3fb950'], [st.txFreq, '#ff3b30']]) { if (f === undefined) continue; g.strokeStyle = c; for (const q of [f, f + bw]) { g.beginPath(); g.moveTo(X(q), 0); g.lineTo(X(q), H); g.stroke(); } }
    g.setLineDash([]); g.globalAlpha = 1;
    // Tonskala
    s.setTransform(dpr, 0, 0, dpr, 0, 0); s.fillStyle = '#1d2530'; s.fillRect(0, 0, W, HS); s.fillStyle = '#3a4757'; s.fillRect(0, 0, W, 1);
    const k = low ? 0.55 : 1, stp = W < 420 ? 500 : W < 760 ? 400 : 200, ty = HS - (low ? 10 : 18), hz = (stp === 200 || W > 620 ? '3000 Hz' : '3000');
    for (let f = 0; f <= 3000; f += 50) {
      const M = f % 500 === 0, m = f % 100 === 0, l = (M ? 14 : m ? 9 : 5) * k; s.fillStyle = M ? '#e6edf3' : m ? '#aab6c4' : '#66758a'; s.fillRect(Math.min(W - 1.5, X(f)), HS - l, M ? 2 : 1, l);
      if ((f % stp === 0 || f === 3000) && !(f !== 3000 && f > 3000 - stp * 0.6)) { s.font = (f % 1000 === 0 ? '600 ' : '') + (low ? 11 : 13) + 'px system-ui, sans-serif'; s.textAlign = f === 0 ? 'left' : f === 3000 ? 'right' : 'center'; s.fillText(f === 3000 ? hz : f, f === 0 ? 3 : f === 3000 ? W - 3 : X(f), ty); }
    }
    const lb = low ? 12 : 16;
    const mark = (f, c, tx, left) => {
      if (f === undefined) return; const a = X(f), b = X(f + bw), q = tx + ' ' + f; s.fillStyle = c; s.fillRect(a - 1, 1, b - a + 2, low ? 3 : 5); s.fillRect(a - 1, 1, 3, lb - 2); s.fillRect(b - 2, 1, 3, lb - 2);
      s.font = `700 ${low ? 10 : 12}px system-ui, sans-serif`; s.textAlign = 'left'; const w = s.measureText(q).width + 10, x = left || b + 5 + w > W ? a - 5 - w : b + 5;
      s.fillRect(x, 1, w, lb); s.fillStyle = '#fff'; s.fillText(q, x + 5, low ? 10 : 13);
    };
    // liegen die Marken nah beieinander, steht die Beschriftung der linken links
    const near = Math.abs(X(st.rxFreq || 0) - X(st.txFreq || 0)) < X(bw) + 70;
    mark(st.rxFreq, '#2c8f3c', 'RX', near && st.rxFreq <= st.txFreq && X(st.rxFreq) > 75); mark(st.txFreq, '#d92d24', 'TX', near && st.txFreq < st.rxFreq && X(st.txFreq) > 75);
  }
};
