'use strict';
// Soundkarten-Audio für Radios ohne Netzwerk-Audio (K3S, FT-2000) über RtAudio (WASAPI).
const { nativeRequire } = require('../native');
const { Decimator, Interpolator } = require('../dsp');

const RATE = 48000, FRAME = 960;

function audify() { return nativeRequire('audify'); }
function rt(a) { return process.platform === 'win32' ? new a.RtAudio(a.RtAudioApi.WINDOWS_WASAPI) : new a.RtAudio(); }

function listDevices() {
  try {
    const a = audify();
    return rt(a).getDevices().map(d => ({ id: d.id, name: d.name, in: d.inputChannels, out: d.outputChannels }));
  } catch (e) { return { error: e.message }; }
}

function findDevice(devs, wanted, dir) {
  const ok = devs.filter(d => (dir === 'in' ? d.inputChannels : d.outputChannels) > 0);
  if (!wanted) return null;
  const w = String(wanted).toLowerCase();
  return ok.find(d => d.name.toLowerCase() === w) || ok.find(d => d.name.toLowerCase().includes(w)) || null;
}

class SoundcardIO {
  constructor(inName, outName, onAudio, log) {
    this.inName = inName; this.outName = outName; this.onAudio = onAudio; this.log = log;
    this.dec = new Decimator(4); this.interp = new Interpolator(4);
    this.gRx = 1; this.gTx = 1; this.resetPeaks();
  }
  // Pegel in dB: RX hinter dem Eingang, TX vor dem Ausgang der Soundkarte; wirkt ab dem nächsten Block
  setGain(rxDb, txDb) { this.gRx = 10 ** (rxDb / 20); this.gTx = 10 ** (txDb / 20); }
  resetPeaks() { this.pkIn = 0; this.pkRx = 0; this.pkTx = -1; }
  // Spitzenwerte seit der letzten Abfrage: in = am Eingang (vor dem Regler), rx = nach dem RX-Regler, tx = nach dem TX-Regler (-1 = nichts gesendet)
  peaks() { const p = { in: this.rin ? this.pkIn : -1, rx: this.rin ? this.pkRx : -1, tx: this.pkTx }; this.resetPeaks(); return p; }
  start() {
    let a;
    try { a = audify(); } catch (e) { this.log('Audio-Modul nicht ladbar: ' + e.message); return; }
    const devs = rt(a).getDevices();
    const din = findDevice(devs, this.inName, 'in'), dout = findDevice(devs, this.outName, 'out');
    if (this.inName && !din) this.log(`Audio-Eingang „${this.inName}“ nicht gefunden`);
    if (this.outName && !dout) this.log(`Audio-Ausgang „${this.outName}“ nicht gefunden`);
    if (din) {
      this.rin = rt(a);
      this.rin.openStream(null, { deviceId: din.id, nChannels: 1, firstChannel: 0 }, a.RtAudioFormat.RTAUDIO_SINT16, RATE, FRAME, 'ML-Remote RX',
        (pcm) => {
          const n = pcm.length >> 1; const f = new Float32Array(n);
          for (let i = 0; i < n; i++) f[i] = pcm.readInt16LE(i * 2) / 32768;
          this.onAudio(this.rxLevel(f, this.dec.process(f)));
        });
      this.rin.start(); this.log('Audio-Eingang: ' + din.name);
    }
    if (dout) {
      this.rout = rt(a);
      this.rout.openStream({ deviceId: dout.id, nChannels: 1, firstChannel: 0 }, null, a.RtAudioFormat.RTAUDIO_SINT16, RATE, FRAME, 'ML-Remote TX', null, null);
      this.rout.start(); this.log('Audio-Ausgang: ' + dout.name);
      this.outBuf = new Float32Array(0);
    }
  }
  rxLevel(raw, f) {
    const g = this.gRx; let a = this.pkIn, b = this.pkRx;
    for (let i = 0; i < raw.length; i++) { const v = Math.abs(raw[i]); if (v > a) a = v; }
    for (let i = 0; i < f.length; i++) { let v = f[i] * g; const m = Math.abs(v); if (m > b) b = m; if (g !== 1) f[i] = v > 1 ? 1 : v < -1 ? -1 : v; }
    this.pkIn = a; this.pkRx = b; return f;
  }
  write(f12k) {
    if (!this.rout) return;
    const up = this.interp.process(f12k), g = this.gTx; let pk = this.pkTx < 0 ? 0 : this.pkTx;
    for (let i = 0; i < up.length; i++) { if (g !== 1) up[i] *= g; const m = Math.abs(up[i]); if (m > pk) pk = m; }
    this.pkTx = pk;
    const merged = new Float32Array(this.outBuf.length + up.length); merged.set(this.outBuf); merged.set(up, this.outBuf.length);
    let o = 0;
    while (merged.length - o >= FRAME) {
      const b = Buffer.alloc(FRAME * 2);
      for (let i = 0; i < FRAME; i++) { let s = Math.round(merged[o + i] * 32767); b.writeInt16LE(s > 32767 ? 32767 : s < -32768 ? -32768 : s, i * 2); }
      this.rout.write(b); o += FRAME;
    }
    this.outBuf = merged.slice(o);
  }
  // Rest des Puffers mit Stille auf einen vollen Block auffüllen und ausgeben
  flush() { if (this.rout && this.outBuf && this.outBuf.length) this.write(new Float32Array(Math.ceil((FRAME - this.outBuf.length) / 4) + 1)); }
  stop() {
    for (const r of [this.rin, this.rout]) { try { r && r.stop(); r && r.closeStream(); } catch {} }
    this.rin = this.rout = null;
  }
}

module.exports = { SoundcardIO, listDevices };
