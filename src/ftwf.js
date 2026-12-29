'use strict';
// Wasserfall für FT8/FT4/FT2: Spektrum des Empfangstons 0–3000 Hz (12 kHz Abtastrate, FFT über 4096 Werte, 2,93 Hz je Punkt).
const RATE = 12000, N = 4096, BINS = 1024;
const ROWS = { FT8: 4, FT4: 8, FT2: 10 };   // Zeilen je Sekunde

const win = Float32Array.from({ length: N }, (_, i) => 0.5 - 0.5 * Math.cos(2 * Math.PI * i / N));
const COS = Float64Array.from({ length: N / 2 }, (_, i) => Math.cos(2 * Math.PI * i / N)), SIN = Float64Array.from({ length: N / 2 }, (_, i) => -Math.sin(2 * Math.PI * i / N));
const REV = Uint16Array.from({ length: N }, (_, i) => { let r = 0; for (let b = 1; b < N; b <<= 1) { r = (r << 1) | (i & 1); i >>= 1; } return r; });
function fft(re, im) {
  for (let i = 0; i < N; i++) { const j = REV[i]; if (j > i) { let t = re[i]; re[i] = re[j]; re[j] = t; t = im[i]; im[i] = im[j]; im[j] = t; } }
  for (let len = 2; len <= N; len <<= 1) {
    const h = len >> 1, st = N / len;
    for (let i = 0; i < N; i += len) for (let k = 0; k < h; k++) {
      const c = COS[k * st], s = SIN[k * st], a = i + k, b = a + h, xr = re[b] * c - im[b] * s, xi = re[b] * s + im[b] * c;
      re[b] = re[a] - xr; im[b] = im[a] - xi; re[a] += xr; im[a] += xi;
    }
  }
}

class FtWaterfall {
  constructor(mode, onRow) { this.onRow = onRow; this.hop = RATE / (ROWS[mode] || 5); this.ring = new Float32Array(N); this.p = 0; this.due = this.hop; this.re = new Float64Array(N); this.im = new Float64Array(N); }
  // endMs = Uhrzeit (ms) des letzten Werts in f
  push(f, endMs) {
    for (let i = 0; i < f.length; i++) {
      this.ring[this.p] = f[i]; this.p = (this.p + 1) & (N - 1);
      if (--this.due <= 0) { this.due = this.hop; this.row(endMs - (f.length - 1 - i) / RATE * 1000); }
    }
  }
  // Ein Byte je Punkt: 0,5 dB je Schritt, 0 = −140 dB
  row(ms) {
    const { re, im, ring } = this; for (let i = 0; i < N; i++) { re[i] = ring[(this.p + i) & (N - 1)] * win[i]; im[i] = 0; }
    fft(re, im);
    const out = new Uint8Array(9 + BINS); out[0] = 10; new DataView(out.buffer).setFloat64(1, ms, true);
    for (let i = 0; i < BINS; i++) { const db = 10 * Math.log10((re[i] * re[i] + im[i] * im[i]) / (N * N / 16) + 1e-14); out[9 + i] = Math.max(0, Math.min(255, Math.round((db + 140) * 2))); }
    this.onRow(out);
  }
}
module.exports = { FtWaterfall, BINS, ROWS };
