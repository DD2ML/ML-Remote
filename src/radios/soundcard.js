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

// Verschwindet eine Soundkarte, kann der Thread von WASAPI endlos auf sie warten; Schließen würde dann das ganze Gateway anhalten.
// Solche Streams bleiben hier liegen (auch vor dem Aufräumen durch Node geschützt) und werden erst geschlossen, wenn ihr Thread zu Ende ist.
const parked = new Set();
function park(r) { let run = false; try { run = !r.isStreamRunning || r.isStreamRunning(); } catch {} if (run) parked.add(r); else { parked.delete(r); try { r.closeStream(); } catch {} } }

class SoundcardIO {
  constructor(inName, outName, onAudio, log, watch) {   // watch: Soundkarte kann mit dem Radio verschwinden und wird dann neu gesucht
    this.watch = !!watch;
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
    this.a = a; this.active = true;
    if (this.watch) { clearInterval(this.keep); this.keep = setInterval(() => this.check(), 2000); }
    const devs = rt(a).getDevices();
    const din = findDevice(devs, this.inName, 'in'), dout = findDevice(devs, this.outName, 'out');
    if (this.inName && !din) this.log(`Audio-Eingang „${this.inName}“ nicht gefunden`);
    if (this.outName && !dout) this.log(`Audio-Ausgang „${this.outName}“ nicht gefunden`);
    if (din) this.openIn(rt(a), din);
    if (dout) this.openOut(rt(a), dout);
  }
  openIn(r, din) {
    const a = this.a; this.inAt = Date.now(); this.got = false;
    r.openStream(null, { deviceId: din.id, nChannels: 1, firstChannel: 0 }, a.RtAudioFormat.RTAUDIO_SINT16, RATE, FRAME, 'ML-Remote RX',
      (pcm) => {
        if (this.rin !== r) { if (parked.delete(r)) setImmediate(() => { try { r.stop(); } catch {} try { r.closeStream(); } catch {} }); return; }   // abgelegt, lebt aber noch: jetzt schließen
        this.inAt = Date.now(); this.got = true;
        const n = pcm.length >> 1; const f = new Float32Array(n);
        for (let i = 0; i < n; i++) f[i] = pcm.readInt16LE(i * 2) / 32768;
        this.onAudio(this.rxLevel(f, this.dec.process(f)));
      });
    this.rin = r; r.start(); this.log('Audio-Eingang: ' + din.name);
  }
  openOut(r, dout) {
    const a = this.a;
    r.openStream({ deviceId: dout.id, nChannels: 1, firstChannel: 0 }, null, a.RtAudioFormat.RTAUDIO_SINT16, RATE, FRAME, 'ML-Remote TX', null, null);
    this.outBuf = new Float32Array(0); this.rout = r; r.start(); this.log('Audio-Ausgang: ' + dout.name);
  }
  // Radio wird ausgeschaltet: Soundkarte schließen; resume sucht sie, bis sie wieder da ist
  suspend() { this.active = false; this.shutAll(); }
  resume() { if (this.active || !this.a) return; this.active = true; this.check(); }
  // Kommt seit 3 s kein Ton mehr, ist die Soundkarte weg. Kam nach dem Öffnen noch nie Ton (z. B. von Windows gesperrt), nur jede Minute neu versuchen
  silent() { return !!this.rin && Date.now() - this.inAt > (this.got ? 3000 : 60000); }
  check() {
    if (!this.active || !this.a) return;
    // zweiter Blick nach 300 ms: war nur das Gateway kurz beschäftigt, liegt der Ton schon bereit
    if (this.silent()) { setTimeout(() => { if (this.active && this.silent()) { this.log('Kein Ton mehr von der Soundkarte, verbinde neu'); this.shutAll(); } }, 300); return; }
    for (const r of parked) park(r);
    for (const [k, name, dir, open] of [['rin', this.inName, 'in', 'openIn'], ['rout', this.outName, 'out', 'openOut']]) {
      if (this[k] || !name) continue;
      try { const r = rt(this.a), d = findDevice(r.getDevices(), name, dir); if (d) { this[open](r, d); this.failed = ''; } }
      catch (e) { this.shut(k); if (this.failed !== e.message) { this.failed = e.message; this.log('Audio: ' + e.message); } }
    }
  }
  // Kam eben noch Ton, lebt die Karte und lässt sich normal schließen, sonst nur ablegen
  shutAll() {
    if (this.watch && this.rin && Date.now() - this.inAt > 700) { for (const k of ['rin', 'rout']) { const r = this[k]; this[k] = null; if (r) park(r); } return; }
    this.shut('rin'); this.shut('rout');
  }
  shut(k) { const r = this[k]; this[k] = null; if (!r) return; try { r.stop(); } catch {} try { r.closeStream(); } catch {} }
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
      if (this.watch) { try { this.rout.write(b); } catch (e) { this.log('Audio-Ausgang: ' + e.message); this.shut('rout'); return; } } else this.rout.write(b);
      o += FRAME;
    }
    this.outBuf = merged.slice(o);
  }
  // Rest des Puffers mit Stille auf einen vollen Block auffüllen und ausgeben
  flush() { if (this.rout && this.outBuf && this.outBuf.length) this.write(new Float32Array(Math.ceil((FRAME - this.outBuf.length) / 4) + 1)); }
  stop() { clearInterval(this.keep); this.active = false; this.a = null; this.shutAll(); }
}

module.exports = { SoundcardIO, listDevices };
