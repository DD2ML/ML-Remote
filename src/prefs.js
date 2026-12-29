'use strict';
// Einstellungen je Benutzer und Radio (radioprefs.json):
//  • je Betriebsart: Filterbreite, AGC, NB, NR, Notch (automatisch), Kompressor
//  • je Band: Preamp und ATT, beim Flex der RF-Gain des Panadapters
// Gespeichert wird, was der Benutzer in ML-Remote verstellt. Gesetzt wird bei Mode- und Bandwechsel und beim Übernehmen der Kontrolle,
// nie beim Senden. Verlässt er eine Betriebsart oder ein Band, ohne dort etwas gespeichert zu haben, gilt der zuletzt gesehene Stand.
const cfgMod = require('./config');
const MODES = [['SSB', /^(LSB|USB)$/], ['CW', /^CW/], ['DATA', /^(DATA|DATA-R|PKT-U|PKT-L|DIGU|DIGL)$/], ['RTTY', /^RTTY/], ['FM', /^(FM|NFM|DFM|FM-N|PKT-FM)$/], ['AM', /^(AM|SAM)$/]];
const groupOf = (m) => { const g = MODES.find(([, re]) => re.test(m || '')); return g ? g[0] : ''; };

class Prefs {
  constructor(rig) { this.rig = rig; this.last = {}; this.due = null; this.expect = null; }
  all() { const st = this.rig.st; return st.radioPrefs || (st.radioPrefs = cfgMod.readJson('radioprefs.json', {})); }
  save() { const st = this.rig.st; clearTimeout(st.prefsT); st.prefsT = setTimeout(() => { try { cfgMod.writeJson('radioprefs.json', this.all()); } catch (e) { this.rig.log('Einstellungen speichern: ' + e.message); } }, 400); }
  // Nur Benutzer im Browser: bei Bedienung über Maestro oder Bridge bestimmt das Gerät dort
  user() { const g = this.rig; return g.controller && !g.emuOwner && !g.bridge ? g.controller : ''; }
  flex() { return this.rig.dev.type === 'flex'; }
  slot(user, kind, name, make) {
    const a = this.all(); if (!Object.hasOwn(a, user)) { if (!make) return {}; a[user] = {}; }
    const u = a[user]; if (!u[this.rig.id]) { if (!make) return {}; u[this.rig.id] = {}; }
    const r = u[this.rig.id]; if (!r[kind]) { if (!make) return {}; r[kind] = {}; }
    return r[kind][name] || (make ? (r[kind][name] = {}) : {});
  }
  // Solange FT8/FT4/FT2, RTTY oder RADE läuft, gehören Filter und DSP der Betriebsart, nicht dem Benutzer
  held() { const g = this.rig; return g.ftx.on_ || g.rtty.on_ || g.rade.on_; }
  slices() { const r = this.rig.radio; return (r && r.state.slices) || []; }
  slice(i) { const r = this.rig.radio; return this.slices().find(s => s.idx === (i ?? r.state.activeSlice)) || this.slices()[0]; }

  // ---------- Werte lesen ----------
  readMode(s) {
    const st = this.rig.radio.state, g = groupOf(s.mode), x = st.x || {}, tx = (st.flex && st.flex.tx) || {}, w = Math.abs((s.filterHi || 0) - (s.filterLo || 0));
    const v = { w: w || undefined, agc: s.agc, nb: s.nb, nr: s.nr, notch: this.flex() ? s.anf : x.anotch };
    if (g !== 'CW') Object.assign(v, this.flex() ? { cmpOn: tx.proc, cmpL: tx.procLevel } : { cmpOn: x.cmpOn, cmpL: x.cmpL });
    return v;
  }
  readBand() { const st = this.rig.radio.state, x = st.x || {}; return this.flex() ? { gain: st.pan && st.pan.rfgain } : { pre: x.pre, att: x.att }; }
  // nur fehlende Werte ergänzen
  ensure(user, kind, name, vals) {
    if (!user || !name) return; const have = this.slot(user, kind, name, false), add = {};
    for (const [k, v] of Object.entries(vals)) if (v !== undefined && v !== null && have[k] === undefined) add[k] = v;
    if (Object.keys(add).length) { Object.assign(this.slot(user, kind, name, true), add); this.save(); }
  }

  // ---------- Befehl aus dem Browser ----------
  cmd(user, m) {
    if (m.cmd === 'mode') { this.expect = { mode: String(m.mode), idx: m.slice, t: Date.now() }; return; }
    if (!user || user !== this.user()) return; const s = this.slice(m.slice); if (!s) return;
    let mode = null, band = null; const v = m.val;
    if (m.cmd === 'filter') { if (+m.width > 0) mode = { w: Math.round(+m.width) }; }
    else if (m.cmd === 'option') { if (m.key === 'agc') mode = { agc: String(v) }; else if (m.key === 'nb' || m.key === 'nr') mode = { [m.key]: !!v }; else if (m.key === 'anf') mode = { notch: !!v }; else if (m.key === 'rfgain' && this.flex()) band = { gain: Math.round(+v) || 0 }; }
    else if (m.cmd === 'x') { if (m.key === 'anotch') mode = { notch: v }; else if (m.key === 'cmpOn' || m.key === 'cmpL') mode = { [m.key]: v }; else if (m.key === 'pre' || m.key === 'att') band = { [m.key]: v }; }
    else if (m.cmd === 'flex') { if (m.key === 'proc') mode = { cmpOn: !!v }; else if (m.key === 'procLevel') mode = { cmpL: Math.round(+v) || 0 }; else if (m.key === 'rfgain') band = { gain: Math.round(+v) || 0 }; }
    if (mode && !this.held()) {
      const e = this.expect, md = e && Date.now() - e.t < 1200 && (e.idx === undefined || e.idx === s.idx) ? e.mode : s.mode, g = groupOf(md);
      if (g) { Object.assign(this.slot(user, 'modes', g, true), mode); this.save(); }
    }
    if (band) { const b = this.rig.bandOf(s.freq); if (b) { Object.assign(this.slot(user, 'bands', b, true), band); this.save(); } }
  }

  // ---------- Änderungen des Radios verfolgen ----------
  track() {
    const r = this.rig.radio, user = this.user(); if (!r || !r.state.connected || !user) return;
    const now = Date.now(), act = this.slice(); let ch = false;
    for (const i of Object.keys(this.last)) if (!this.slices().some(s => String(s.idx) === i)) delete this.last[i];
    for (const s of this.slices()) {
      const g = groupOf(s.mode), b = s.freq ? this.rig.bandOf(s.freq) : '', isAct = act && s.idx === act.idx;
      let l = this.last[s.idx]; if (!l || l.user !== user) { l = this.last[s.idx] = { user, g, b, at: now }; continue; }
      if (g && g !== l.g && !this.held()) { if (l.mv) this.ensure(user, 'modes', l.g, l.mv); l.g = g; l.mv = null; l.at = now; this.plan({ [s.idx]: 'm' }, 300); ch = true; }
      if (b && b !== l.b) { if (l.bv) this.ensure(user, 'bands', l.b, l.bv); l.b = b; l.bv = null; l.at = now; if (isAct) { this.plan({ band: 1 }, 300); ch = true; } }
      // Stand merken, sobald er nach einem Wechsel zur Ruhe gekommen ist
      if (!ch && now - l.at > 2500 && !this.due && !r.state.tx && !this.rig.tx) { if (!this.held() && g === l.g) l.mv = this.readMode(s); if (isAct && b === l.b) l.bv = this.readBand(); }
    }
  }
  // Neuer Benutzer mit Kontrolle: alles nach seinen gespeicherten Werten stellen
  taken() { this.last = {}; this.expect = null; if (!this.user()) { clearTimeout(this.dueT); this.due = null; return; } const w = { band: 1 }; for (const s of this.slices()) w[s.idx] = 'm'; this.plan(w, 200); this.track(); }
  // FT8/FT4/FT2, RTTY oder RADE beendet
  resumed() { const s = this.user() && this.slice(); if (!s) return; const l = this.last[s.idx]; if (l) { l.g = groupOf(s.mode) || l.g; l.mv = null; l.at = Date.now(); } this.plan({ [s.idx]: 'm' }, 400); }
  plan(what, ms) { this.due = { ...(this.due || {}), ...what }; clearTimeout(this.dueT); this.dueT = setTimeout(() => this.run(), ms); }
  run() {
    const g = this.rig, r = g.radio, user = this.user(), d = this.due;
    if (!d || !user || !r || !g.running) { this.due = null; return; }
    if (g.tx || r.state.tx || !r.state.connected || g.trxOff()) { this.dueT = setTimeout(() => this.run(), 300); return; }   // nie beim Senden
    this.due = null;
    try {
      if (d.band) { const s = this.slice(); if (s) this.setBand(r, this.slot(user, 'bands', g.bandOf(s.freq), false)); }
      if (!this.held()) for (const s of this.slices()) if (d[s.idx]) this.setMode(r, s, this.slot(user, 'modes', groupOf(s.mode), false));
    } catch (e) { g.log('Gespeicherte Einstellungen: ' + e.message); }
    for (const l of Object.values(this.last)) l.at = Date.now();
  }
  setBand(r, v) {
    if (this.flex()) { if (v.gain !== undefined) r.flexSet('rfgain', v.gain); return; }
    if (v.pre !== undefined) r.xCmd('pre', v.pre); if (v.att !== undefined) r.xCmd('att', v.att);
  }
  setMode(r, s, v) {
    const F = this.flex();
    if (v.w && r.setFilterWidth) r.setFilterWidth(v.w, F ? s.idx : s.mode);
    if (v.agc && (F || (r.state.agcModes || []).includes(v.agc))) r.setOption('agc', v.agc, s.idx);
    if (v.nb !== undefined) r.setOption('nb', v.nb, s.idx);
    if (v.nr !== undefined) r.setOption('nr', v.nr, s.idx);
    if (v.notch !== undefined) { if (F) r.setOption('anf', v.notch, s.idx); else r.xCmd('anotch', v.notch); }
    if (groupOf(s.mode) === 'CW' || (F && !s.tx)) return;
    if (F) { if (v.cmpOn !== undefined) r.flexSet('proc', v.cmpOn); if (v.cmpL !== undefined) r.flexSet('procLevel', v.cmpL); }
    else { if (v.cmpL !== undefined) r.xCmd('cmpL', v.cmpL); if (v.cmpOn !== undefined) r.xCmd('cmpOn', v.cmpOn); }
  }

  // ---------- FT8/FT4/FT2: immer 3 kHz, NR und Notch aus ----------
  // vor dem Start: Stand der jetzigen Betriebsart festhalten, damit NR und Notch danach wiederkommen
  ftBefore() { const s = this.user() && this.slice(); if (s && !this.held()) { this.ensure(this.user(), 'modes', groupOf(s.mode), this.readMode(s)); this.last[s.idx] = { user: this.user(), g: groupOf(s.mode), b: this.rig.bandOf(s.freq), at: Date.now() }; } }
  ftOff() {
    clearTimeout(this.ftT); this.ftT = setTimeout(() => {
      const g = this.rig, r = g.radio, s = this.slice(); if (!g.ftx.on_ || !r || !s || g.tx || r.state.tx) return;
      try {
        r.setOption('nr', false, s.idx);
        if (this.flex()) { r.setOption('anf', false, s.idx); r.setFilterWidth(3000, s.idx); } else { r.xCmd('anotch', false); r.xCmd('mnotch', false); }
      } catch (e) { g.log('FT: ' + e.message); }
    }, 500);
  }
}
module.exports = { Prefs, groupOf };
