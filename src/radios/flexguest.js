'use strict';
// Begleiter zu einem echten Flex, das über ML-Remote Link (Bridge) von einem Maestro/AetherSDR bedient wird.
// Eigene Verbindung ohne Bedien-Client, ohne Panadapter und ohne Slice: Er liest die Slices des Bedien-Clients mit (Grundlage für Bandgrenzen,
// Antennenvorgabe, Interlock, Leistungsgrenze), stellt für die Logprogramme an Link ein und nimmt im Notfall die Sendung weg.
const FlexRadio = require('./flex');
const hexId = s => parseInt(String(s).replace(/^0x/i, ''), 16) >>> 0;

class FlexGuest extends FlexRadio {
  constructor(cfg, dev) {
    super(cfg, dev); this.follow = 0; this.uuids = new Map(); this.bound = '';
    this.state.caps = { pan: false, cw: true, slices: true, voiceTx: true, flex: true, ftx: false }; this.state.guest = true;
  }
  async init() {
    this.set({ status: 'Warte auf den Bedien-Client …' });
    await this.cmd('client program ML-Remote-Link').catch((e) => this.log('client program: ' + e.message));
    this.send('client set send_reduced_bw_dax=1');
    for (const s of ['radio', 'client', 'tx', 'slice', 'meter', 'atu', 'cwx', 'amplifier']) this.send(`sub ${s} all`);
    this.send('keepalive enable'); this.bound = ''; this.daxTx = 0;
    clearInterval(this.pingTimer); this.pingTimer = setInterval(() => this.send('ping'), 2000);
    this.checkFollow();
  }
  // Handle des Bedien-Clients, sobald er sich als solcher angemeldet hat
  setFollow(h) { this.follow = h >>> 0; for (const x of [...this.state.slices]) if (!this.ownSlice(x.idx)) this.removeSlice(x.idx); if (this.sock) this.send('sub slice all'); this.checkFollow(); }
  checkFollow() {
    if (!this.follow || !this.sock) return;
    const id = this.uuids.get(this.follow);
    if (id && this.bound !== id) { this.bound = id; this.cmd('client bind client_id=' + id).catch((e) => { this.log('client bind: ' + e.message); }); }
    if (!this.state.connected) { this.set({ connected: true, status: 'Verbunden' }); this.emit('ready'); }
  }
  onStatus(from, body) {
    let m = /^client (0x[0-9a-f]+) (connected|disconnected)(.*)$/i.exec(body);
    if (m) { const h = hexId(m[1]), id = /client_id=([0-9A-Fa-f-]{8,})/.exec(m[3]); if (m[2].toLowerCase() === 'disconnected') this.uuids.delete(h); else if (id) this.uuids.set(h, id[1]); this.checkFollow(); return; }
    m = /^interlock .*\btx_client_handle=(0x[0-9a-f]+)/i.exec(body); if (m) this.txHandle = hexId(m[1]);
    super.onStatus(from, body);
    if (/^slice /.test(body)) { const a = this.active(), s = a && this.sliceMeta[a.idx]; this.panId = s && s.pan || 0; }
  }
  // Slices ohne bekannten Besitzer zählen nicht: Ohne eigene Angabe könnte es der Slice eines anderen Programms sein
  ownSlice(idx) { const m = this.sliceMeta[idx] || {}; return !!this.follow && m.handle === this.follow; }
  // sendet gerade unser Bedien-Client (oder die Logprogramme über ihn)?
  txOurs() { return !!this.state.tx && (!this.txHandle || this.txHandle === this.follow || this.txHandle === this.handle); }
  // Befehl des Bedien-Clients vorab übernehmen: Zwischen Drehen und Senden darf keine Lücke in der Bandprüfung sein
  peek(cmd) {
    let m;
    if ((m = /^slice t(?:une)? (\d+) ([\d.]+)/i.exec(cmd))) { if (this.state.slices.some(x => x.idx === +m[1])) { this.setSlice(+m[1], { freq: Math.round(parseFloat(m[2]) * 1e6) }); this.readBack('slice'); } return; }
    if (/^slice m(?:ove)? /i.test(cmd)) return this.readBack('slice');
    if ((m = /^slice s(?:et)? (\d+) (.*)$/i.exec(cmd)) && /\b(tx|active|mode|txant|rxant)=/i.test(m[2])) {
      const i = +m[1]; if (!this.state.slices.some(x => x.idx === i)) return;
      if (/\btx=1\b/.test(m[2])) for (const x of this.state.slices) if (x.tx !== (x.idx === i)) this.setSlice(x.idx, { tx: x.idx === i });
      this.readBack('slice');
    }
  }
  ptt(on) { if (on && this.progAudio && this.daxTx) this.send('transmit set dax=1'); this.send(on ? 'xmit 1' : 'xmit 0'); if (!on && this.progAudio) { this.progAudio = false; if (this.daxTx) setTimeout(() => this.send('transmit set dax=0'), 300); } }
  // Ton aus dem Logprogramm: eigener DAX-Sendestrom, erst wenn er gebraucht wird
  async programAudio(on) {
    if (on && !this.daxTx) { const t = await this.cmd('stream create type=dax_tx').catch((e) => { this.log('DAX-TX: ' + e.message); return ''; }); this.daxTx = t ? hexId(t) : 0; if (!this.daxTx) throw new Error('Das Radio nimmt keinen Ton aus dem Logprogramm an'); }
    this.progAudio = !!on;
  }
  snapshot() { return null; }
  async restore() {}
  setWfLine() {}
  setPan() {}
  onUdp() {}
  bridgeMeters(payload) { this.lastRx = Date.now(); this.onMeter(payload); }
}
module.exports = FlexGuest;
