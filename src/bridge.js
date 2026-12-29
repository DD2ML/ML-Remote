'use strict';
// Bridge für ML-Remote Link: Maestro oder AetherSDR im Netz des Link-PCs bedient ein Radio dieser Station.
// Link nimmt dort die Verbindungen an (TCP 4992, UDP) und leitet sie über eine eigene WebSocket-Verbindung hierher.
// Echtes Flex: Die Befehlsleitung geht zum Radio, Sendebefehle werden vorher geprüft. Andere Radios: Flex-Emulation (flexemu.js) ohne eigene IP.
// Sparen: Ton komprimiert, Spektrum und Wasserfall seltener und gepackt. Staut sich die Leitung, entfällt zuerst das Spektrum, dann der Wasserfall.
// Kurze Unterbrechung: Die Sitzung bleibt HOLD ms bestehen, Befehle werden danach nachgereicht. Gesendet wird in der Zeit nicht.
const net = require('net'), dgram = require('dgram'), zlib = require('zlib'), EventEmitter = require('events');
const auth = require('./auth');

const HOLD = 30000, BEAT = 2000, READY = 9000, GRACE = 2000, MAXBUF = 512 * 1024, MIC_MS = 120;
const T = { TCP: 1, OPEN: 2, CLOSE: 3, UDP: 4, OPUS: 5, FFT: 6, WF: 7, METER: 8, ACK: 10, OPUSF: 11, REFUSE: 12 };
const PCC = { METER: 0x8002, FFT: 0x8003, WF: 0x8004, OPUS: 0x8005, F32: 0x03E3, I16: 0x0123 };
const MODES = new Set(['eco', 'audio', 'full']), KINDS = new Set(['flex', 'k3s', 'ic7300', 'ft2000', 'ft710']);
const OWN = 0x70000000, FLEX_PORT = () => +process.env.MLR_FLEX_PORT || 4992;
const RANK = { listener: 0, operator: 1, admin: 2 };
const pccOf = (b) => b.length >= 28 ? b.readUInt16BE(14) : 0;

// ----- Packen: Unterschied zum Nachbarn, dann Deflate -----
function pack(v) {
  const o = Buffer.alloc(v.length * 3); let n = 0, p = 0;
  for (let i = 0; i < v.length; i++) { const d = v[i] - p; p = v[i]; const z = d >= 0 ? d * 2 : -d * 2 - 1; if (z < 255) o[n++] = z; else { o[n++] = 255; o.writeInt16BE(v[i], n); n += 2; } }
  return zlib.deflateRawSync(o.subarray(0, n), { level: 6, strategy: zlib.constants.Z_FILTERED });
}
const frame = (type, ...parts) => { let n = 0; for (const p of parts) n += p.length; const h = Buffer.alloc(3); h[0] = type; h.writeUInt16BE(n, 1); return Buffer.concat([h, ...parts]); };
const u8 = (v) => Buffer.from([v & 255]), u32 = (v) => { const b = Buffer.alloc(4); b.writeUInt32BE(v >>> 0); return b; };

// Verbindung eines Programms zur Emulation: verhält sich für flexemu.js wie eine TCP-Verbindung
class EmuSock extends EventEmitter {
  constructor(c) { super(); this.c = c; this.remoteAddress = c.ip; this.radioIp = c.s.pcIp; this.bridge = true; }
  setNoDelay() {}
  write(t) { if (this.dead) return true; const l = String(t).split('\n').filter(Boolean).map(x => this.c.fromLine(x)); if (l.length) this.c.down(Buffer.from(l.join('\n') + '\n', 'latin1')); return true; }
  end() { this.destroy(); }
  destroy() { if (this.dead) return; this.dead = true; this.emit('close'); this.c.radioGone(); }
  udp(b) { this.c.fromRadio(b); }
  label(program) { return this.c.s.label(program); }
}

// Eine Verbindung des Programms (TCP) mit ihren UDP-Daten
class Conn {
  constructor(s, id, ip) {
    this.s = s; this.id = id; this.ip = ip; this.buf = ''; this.rbuf = ''; this.gui = false; this.program = ''; this.port = 0; this.handle = 0;
    this.unpack = new Set(); this.wait = new Map(); this.fft = new Map(); this.wf = new Map(); this.meters = new Map(); this.mic = []; this.hold = []; this.lastUp = Date.now(); this.own = OWN;
  }
  get flex() { return this.s.rig.dev.type === 'flex'; }
  open() {
    if (!this.flex) { this.es = new EmuSock(this); this.s.rig.emu.onConn(this.es); return; }
    const ip = this.s.st.flexIpOf(this.s.rig);
    this.udp = dgram.createSocket('udp4'); this.udp.on('error', (e) => this.s.log('UDP: ' + e.message)); this.udp.on('message', (b, ri) => { if (ri.address === ip) this.fromRadio(b); });
    this.udp.bind(0, () => { if (this.dead) return; this.uport = this.udp.address().port; if (!this.tcp) return; this.kick(); });
    const t = this.tcp = net.connect({ host: ip, port: FLEX_PORT() }); this.radioIp = ip; t.setNoDelay(true); t.setTimeout(6000, () => { if (!this.handle) t.destroy(); });
    t.on('connect', () => this.kick()); t.on('data', (d) => this.fromFlex(d)); t.on('error', (e) => this.s.log('Flex: ' + e.message)); t.on('close', () => this.radioGone());
  }
  // erst wenn UDP-Port und TCP stehen, gehen die gesammelten Befehle zum Radio
  kick() { if (this.ready || !this.uport || !this.tcp || this.tcp.connecting) return; this.ready = true; const l = this.hold; this.hold = []; for (const x of l) this.line(x); }
  close(tell) {
    if (this.dead) return; this.dead = true; clearInterval(this.mt); this.s.conns.delete(this.id);
    if (this.es) { const e = this.es; if (!e.dead) { e.dead = true; e.emit('close'); } }
    if (this.tcp) { this.force(); this.tcp.end(); const t = this.tcp; setTimeout(() => t.destroy(), 300).unref(); } if (this.udp) try { this.udp.close(); } catch {}
    if (tell) this.s.rel(frame(T.CLOSE, u8(this.id)));
  }
  radioGone() { if (!this.dead) { this.close(true); this.s.connGone(); } }
  down(b) { if (!this.dead) for (let i = 0; i < b.length; i += 16000) this.s.rel(frame(T.TCP, u8(this.id), b.subarray(i, i + 16000))); }
  raw(t) { if (this.tcp && !this.tcp.destroyed && this.ready) this.tcp.write(t + '\n', 'latin1'); }
  force() { if (this.gui) this.raw(`C${this.own++}|xmit 0`); }

  // ----- Programm → Radio -----
  up(b) {
    this.lastUp = Date.now(); this.buf += b.toString('latin1'); let i; while ((i = this.buf.search(/[\r\n]/)) >= 0) { const l = this.buf.slice(0, i); this.buf = this.buf.slice(i + 1); if (l) this.push(l); } if (this.buf.length > 65536) this.buf = '';
  }
  // Der Mikrofonton läuft über einen kurzen Puffer. PTT aus wartet, bis er ausgegeben ist, sonst fehlt das letzte Wort.
  push(l) {
    if (this.held || (/\|xmit 0\s*$/.test(l) && this.mic.length && this.s.rig.tx)) { if (!this.held) { this.held = []; this.heldAt = Date.now(); this.heldN = this.mic.length; } this.held.push(l); return; }
    this.line(l);
  }
  unhold() { const h = this.held; this.held = null; if (h) for (const l of h) this.line(l); }
  refuse(n, why) { this.s.notice(why); this.down(Buffer.from(`R${n}|50001000|transmit not available\n`, 'latin1')); }
  line(l) {
    if (!this.flex) { this.es.emit('data', Buffer.from(this.emuLine(l) + '\n', 'latin1')); return; }
    if (!this.ready) { if (this.hold.length < 500) this.hold.push(l); return; }
    const m = /^(C[D]?)(\d+)\|(.*)$/i.exec(l); if (!m) return this.raw(l);
    const [, c, n] = m; let cmd = m[3].trim(); const low = cmd.toLowerCase(), rig = this.s.rig, eco = this.s.mode !== 'full';
    if (low.startsWith('client program ')) { this.program = cmd.slice(15).trim(); this.s.name(this.program); }
    else if (low.startsWith('client gui')) this.wait.set(+n, 'gui');
    else if (low.startsWith('client udpport ')) { const p = parseInt(cmd.split(/\s+/)[2], 10); if (p > 0 && p < 65536) this.s.port(this, p); cmd = 'client udpport ' + this.uport; }
    else if (low === 'client ip') this.wait.set(+n, 'ip');
    else if (low.startsWith('stream create')) {
      if (eco && /type=(dax|iq)/.test(low)) { this.down(Buffer.from(`R${n}|50000016|stream type not supported\n`, 'latin1')); this.s.notice('dax'); return; }
      if (eco && low.includes('remote_audio_rx') && !/compression=opus/.test(low)) { cmd = /compression=\S+/i.test(cmd) ? cmd.replace(/compression=\S+/i, 'compression=opus') : cmd + ' compression=opus'; this.wait.set(+n, 'unpack'); }
    }
    // ----- Senden: dieselben Prüfungen wie im Browser -----
    let why = '', key = '';
    if (/^xmit 1\b/.test(low)) key = 'voice'; else if (/^transmit t(une)? 1\b/.test(low)) key = 'tune'; else if (/^(cwx (send|macro send)|cw (key|ptt) (immediate )?1)/.test(low)) key = 'cw';
    else if (/^atu start/.test(low)) why = rig.emuTxAllowed();
    if (key) why = !this.gui ? 'Nur der Bedien-Client darf senden' : rig.bridgeKey(key);
    if (why) return this.refuse(n, why);
    if (/^transmit s(et)? /.test(low)) { const L = rig.pwrLimit(); if (L) cmd = cmd.replace(/\b(rfpower|tunepower)=(\d+)/gi, (x, k, v) => `${k}=${Math.min(L, +v)}`); }
    if (rig.radio && rig.radio.peek && this.gui) rig.radio.peek(cmd);
    this.raw(`${c}${n}|${cmd}`);
    if (/^xmit 0\b/.test(low)) rig.bridgeUnkey('voice'); else if (/^transmit t(une)? 0\b/.test(low)) rig.bridgeUnkey('tune');
  }
  // Emulation: Ton immer als Opus anfordern, wenn gespart wird
  emuLine(l) {
    const m = /^(C[D]?)(\d+)\|(.*)$/i.exec(l); if (!m) return l; const low = m[3].toLowerCase();
    if (low.startsWith('client program ')) { this.program = m[3].slice(15).trim(); }
    if (low.startsWith('client gui')) this.gui = true;
    if (low.startsWith('client udpport ')) { const p = parseInt(m[3].split(/\s+/)[2], 10); if (p > 0 && p < 65536) this.s.port(this, p); }
    if (this.s.mode !== 'full' && low.startsWith('stream create') && low.includes('remote_audio_rx') && !low.includes('compression=opus')) { this.wait.set(+m[2], 'unpack'); return `${m[1]}${m[2]}|stream create type=remote_audio_rx compression=opus`; }
    return l;
  }
  // UDP des Programms: Mikrofon gleichmäßig ausgeben, Rest sofort
  udpUp(b) {
    if (this.flex && !this.gui) return;
    const p = pccOf(b);
    if (this.flex) {
      const t = b.length > 28 && p !== PCC.OPUS ? b.toString('latin1', 28, Math.min(b.length, 60)) : '';
      if (/^cw (key|ptt) (immediate )?1/.test(t)) { const why = this.s.rig.bridgeKey('cw'); if (why) return this.s.notice(why); }
      if (!this.s.rig.tx && (p === PCC.F32 || p === PCC.I16)) return;
    }
    if (p !== PCC.OPUS) return this.sendUp(b);
    this.mic.push(b); if (this.mic.length > 60) this.mic.splice(0, this.mic.length - 20);
    if (!this.mt) { this.micAt = Date.now() + MIC_MS; this.mt = setInterval(() => this.micTick(), 5); }
  }
  micTick() {
    const now = Date.now();
    while (this.mic.length && now >= this.micAt) { this.sendUp(this.mic.shift()); this.micAt += 10; if (this.held && --this.heldN <= 0) this.unhold(); }
    if (!this.mic.length && now > this.micAt) { if (this.held) this.unhold(); if (now > this.micAt + 40) { clearInterval(this.mt); this.mt = null; } }
    if (this.held && now - this.heldAt > 500) { this.mic = []; this.unhold(); }
  }
  sendUp(b) { if (this.dead) return; if (this.es) this.s.rig.emu.txUdp(b, { address: this.ip }); else if (this.udp) this.udp.send(b, 4991, this.radioIp); }

  // ----- Radio → Programm -----
  fromFlex(d) {
    this.rbuf += d.toString('latin1'); const i = this.rbuf.lastIndexOf('\n'); if (i < 0) return; const l = this.rbuf.slice(0, i).split('\n'); this.rbuf = this.rbuf.slice(i + 1);
    const out = []; for (const x of l) { const y = this.fromLine(x.replace(/\r$/, '')); if (y !== null) out.push(y); } if (out.length) this.down(Buffer.from(out.join('\n') + '\n', 'latin1'));
  }
  fromLine(l) {
    if (l[0] === 'H' && !this.handle) { this.handle = parseInt(l.slice(1), 16) >>> 0; if (this.tcp) this.tcp.setTimeout(0); return l; }
    if (l[0] === 'R') {
      const m = /^R(\d+)\|([0-9A-Fa-f]+)(?:\|(.*))?$/.exec(l); if (!m) return l; const n = +m[1]; if (n >= OWN) return null;
      const w = this.wait.get(n); if (!w) return l; this.wait.delete(n); if (parseInt(m[2], 16)) return l;
      if (w === 'gui') { this.gui = true; this.s.guiOn(this); } else if (w === 'ip') return `R${n}|${m[2]}|${this.ip}`; else if (w === 'unpack') this.unpack.add(parseInt(String(m[3]).replace(/^0x/i, ''), 16) >>> 0);
      return l;
    }
    if (l[0] === 'S' && this.unpack.size) { const m = /\|stream (0x[0-9a-f]+) /i.exec(l); if (m && this.unpack.has(parseInt(m[1], 16) >>> 0)) return l.replace(/compression=OPUS/i, 'compression=NONE'); }
    return l;
  }
  fromRadio(b) {
    const s = this.s, p = pccOf(b); if (this.dead || !p) return;
    if (p === PCC.METER && this.flex && this.gui && s.rig.radio && s.rig.radio.bridgeMeters) try { s.rig.radio.bridgeMeters(b.subarray(28)); } catch {}
    if (!s.ws) return; const lag = s.lag(), eco = s.mode !== 'full';
    if (p === PCC.FFT || p === PCC.WF) {
      if (s.mode === 'audio') return; if (lag > (p === PCC.FFT ? 250 : 600)) return void s.dropped[p === PCC.FFT ? 'fft' : 'wf']++;
      if (!eco) return s.vol(frame(T.UDP, u8(this.id), b)); return p === PCC.FFT ? this.onFft(b) : this.onWf(b);
    }
    if (lag > 1500) { s.dropped.audio++; return; }
    if (p === PCC.OPUS) { const id = b.readUInt32BE(4); return s.vol(frame(this.unpack.has(id) ? T.OPUSF : T.OPUS, u8(this.id), b.subarray(4, 8), b.subarray(28))); }
    if (!eco) return s.vol(frame(T.UDP, u8(this.id), b));
    if (p === PCC.METER) { for (let o = 28; o + 4 <= b.length; o += 4) { const id = b.readUInt16BE(o), v = b.readInt16BE(o + 2), m = this.meters.get(id); if (!m) this.meters.set(id, { v, sent: null, at: 0 }); else m.v = v; } this.mStream = b.readUInt32BE(4); return; }
    s.vol(frame(T.UDP, u8(this.id), b));
  }
  // Messwerte: alle 100 ms, was sich geändert hat, einmal je Sekunde jeder Wert
  flushMeters(now) {
    const l = []; for (const [id, m] of this.meters) if (m.v !== null && (m.v !== m.sent && Math.abs(m.v - (m.sent ?? 99999)) > 8 || now - m.at > 1000)) { l.push([id, m.v]); m.sent = m.v; m.at = now; }
    if (!l.length) return; const b = Buffer.alloc(l.length * 4); l.forEach(([id, v], i) => { b.writeUInt16BE(id, i * 4); b.writeInt16BE(v, i * 4 + 2); }); this.s.vol(frame(T.METER, u8(this.id), u32(this.mStream), b));
  }
  onFft(b) {
    const st = b.readUInt32BE(4), o = 28; if (b.length < o + 12) return; const start = b.readUInt16BE(o), num = b.readUInt16BE(o + 2), bs = b.readUInt16BE(o + 4), total = b.readUInt16BE(o + 6), fr = b.readUInt32BE(o + 8);
    let f = this.fft.get(st); if (!f) this.fft.set(st, f = { fr: -1, at: 0 });
    if (f.fr !== fr || f.raw.length !== total) { f.fr = fr; f.raw = new Uint16Array(total); f.got = 0; f.skip = Date.now() - f.at < 92; }
    if (f.skip) return; const n = Math.min(num, total - start, (b.length - o - 12) >> 1); for (let i = 0; i < n; i++) f.raw[start + i] = b.readUInt16BE(o + 12 + i * 2); f.got += n; if (f.got < total) return;
    f.skip = true; f.at = Date.now(); let hi = 0; for (const v of f.raw) if (v > hi) hi = v; f.hi = Math.max(hi, (f.hi || 0) * 0.98);
    const k = Math.ceil(total / 1024), m = Math.ceil(total / k), q = Math.max(1, Math.round(f.hi / 180)), v = new Array(m);
    for (let i = 0; i < m; i++) { let x = 65535; for (let j = i * k; j < Math.min(total, (i + 1) * k); j++) if (f.raw[j] < x) x = f.raw[j]; v[i] = Math.round(x / q); }
    const h = Buffer.alloc(18); h[0] = this.id; h.writeUInt32BE(st, 1); h.writeUInt32BE(fr, 5); h.writeUInt16BE(bs, 9); h.writeUInt16BE(total, 11); h[13] = k; h.writeUInt16BE(q, 14); h.writeUInt16BE(m, 16); this.s.vol(frame(T.FFT, h, pack(v)));
  }
  onWf(b) {
    const st = b.readUInt32BE(4), o = 28; if (b.length < o + 36) return; const w = b.readUInt16BE(o + 20), hgt = b.readUInt16BE(o + 22), tc = b.readUInt32BE(o + 24), total = b.readUInt16BE(o + 32) || w, first = b.readUInt16BE(o + 34);
    if (hgt !== 1) return this.s.vol(frame(T.UDP, u8(this.id), b));
    let f = this.wf.get(st); if (!f) this.wf.set(st, f = { tc: -1, at: 0, reps: 0 });
    if (f.tc !== tc || f.raw.length !== total) { f.tc = tc; f.raw = new Int16Array(total); f.got = 0; f.reps = Math.min(20, f.reps + 1); f.skip = Date.now() - f.at < 190; f.low = b.readBigInt64BE(o) - BigInt(first) * b.readBigInt64BE(o + 8); f.hd = Buffer.from(b.subarray(o + 8, o + 32)); }
    if (f.skip) return; const n = Math.min(w, total - first, (b.length - o - 36) >> 1); for (let i = 0; i < n; i++) f.raw[first + i] = b.readInt16BE(o + 36 + i * 2); f.got += n; if (f.got < total) return;
    f.skip = true; f.at = Date.now(); const k = Math.ceil(total / 1024), m = Math.ceil(total / k), v = new Array(m), Q = 64;
    for (let i = 0; i < m; i++) { let x = -32768; for (let j = i * k; j < Math.min(total, (i + 1) * k); j++) if (f.raw[j] > x) x = f.raw[j]; v[i] = Math.round(x / Q); }
    const h = Buffer.alloc(18); h[0] = this.id; h.writeUInt32BE(st, 1); h[5] = f.reps; h.writeBigInt64BE(f.low, 6); h[14] = k; h[15] = Q; h.writeUInt16BE(m, 16); f.reps = 0;
    this.s.vol(frame(T.WF, h, f.hd, Buffer.from([total >> 8, total & 255]), pack(v)));
  }
}

// Eine Sitzung: ein Link-PC an einem Radio
class Session {
  constructor(hub, id, user, rig, m) {
    this.hub = hub; this.st = hub.st; this.id = id; this.user = user; this.rig = rig; this.mode = MODES.has(m.mode) ? m.mode : 'eco'; this.pcIp = net.isIPv4(String(m.pc)) ? m.pc : '127.0.0.1';
    this.conns = new Map(); this.ws = null; this.sent = 0; this.out = []; this.outN = 0; this.rx = 0; this.tx = 0; this.keep = []; this.keepN = 0; this.marks = []; this.rtt = Infinity; this.dropped = { fft: 0, wf: 0, audio: 0 }; this.pending = [];
    this.program = ''; this.timer = setInterval(() => this.tick(), 20); this.at = Date.now();
  }
  log(t) { this.rig.log('Bridge: ' + t); }
  label(p) { p = p || this.program || 'Maestro/AetherSDR'; return `${String(p).replace(/[^\w .\-/]/g, '').slice(0, 30)} (${this.user.name})`; }
  name(p) { this.program = p; }
  can() { const u = auth.getUser(this.user.name); return u && RANK[u.role] >= 1 ? u : null; }
  mayTx() { const u = this.can(); return !!(u && u.tx); }
  notice(why) { const now = Date.now(); if (why === this.nWhy && now - this.nAt < 5000) return; this.nWhy = why; this.nAt = now; if (why !== 'dax') this.log('Senden abgelehnt: ' + why); this.json({ t: 'notice', text: why }); }
  json(o) { if (this.ws && this.ws.readyState === 1) this.ws.send(JSON.stringify(o)); }
  port(c, p) { this.json({ t: 'port', conn: c.id, port: p }); }
  // ----- Verbindung zu Link -----
  attach(ws, rx) {
    if (this.ws && this.ws !== ws) { const o = this.ws; this.ws = null; o.close(4000, 'ersetzt'); }
    this.ws = ws; this.last = Date.now(); this.lost = 0; this.marks = []; this.sent = 0; this.out = []; this.outN = 0; this.rtt = Infinity;
    const back = this.keep.filter(f => f.seq > rx); this.keep = back; this.json({ t: 'open', ok: true, rx: this.rx, radio: this.rig.dev.name, mode: this.mode }); for (const f of back) this.put(f.b); this.flush();
  }
  detach(ws) {
    if (this.ws !== ws || this.ended) return; this.ws = null; this.lost = Date.now(); this.out = []; this.outN = 0;
    this.stopTx('Leitung zu ML-Remote Link unterbrochen'); for (const c of this.conns.values()) { c.mic = []; c.held = null; }
    this.log(`Leitung zu ${this.user.name} unterbrochen, ${HOLD / 1000} s reserviert`);
  }
  // zuverlässige Rahmen (Befehle): laufende Nummer, werden nach einer Unterbrechung wiederholt
  rel(f) { const b = Buffer.concat([f.subarray(0, 3), u32(++this.tx), f.subarray(3)]); b.writeUInt16BE(f.length - 3 + 4, 1); this.keep.push({ seq: this.tx, b }); this.keepN += b.length; if (this.keepN > MAXBUF) { this.log('zu viel Rückstand'); return this.end('Rückstand'); } if (this.ws) { this.put(b); if (!this.fl) { this.fl = true; setImmediate(() => { this.fl = false; this.flush(); }); } } }
  vol(f) { this.put(f); if (this.outN > 12000) this.flush(); }
  put(b) { if (!this.ws) return; this.out.push(b); this.outN += b.length; }
  flush() {
    if (!this.ws || !this.outN || this.ws.readyState !== 1) return; const b = Buffer.concat(this.out); this.out = []; this.outN = 0; this.sent += b.length; this.marks.push([this.sent, Date.now()]); if (this.marks.length > 5000) this.marks.shift(); this.lastOut = Date.now(); this.ws.send(b);
  }
  // Rückstand in ms über der normalen Laufzeit
  lag() { if (!this.marks.length) return 0; return Math.max(0, Date.now() - this.marks[0][1] - (this.rtt === Infinity ? 400 : this.rtt)); }
  onAck(bytes, seq) {
    const now = Date.now(); let t = 0; while (this.marks.length && this.marks[0][0] <= bytes) t = this.marks.shift()[1]; if (t) { const r = now - t; this.rtt = Math.min(this.rtt === Infinity ? r : this.rtt + 0.5, r); }
    while (this.keep.length && this.keep[0].seq <= seq) this.keepN -= this.keep.shift().b.length;
  }
  onBin(d) {
    this.last = Date.now(); if (this.rig.tx && this.rig.tx.ext) this.rig.tx.lastBeat = this.last;
    for (let o = 0; o + 3 <= d.length;) {
      const type = d[o], n = d.readUInt16BE(o + 1), p = d.subarray(o + 3, o + 3 + n); if (p.length < n) return; o += 3 + n;
      if (type === T.ACK) { if (n >= 8) this.onAck(p.readUInt32BE(0) + 4294967296 * Math.round((this.sent - p.readUInt32BE(0)) / 4294967296), p.readUInt32BE(4)); continue; }
      if (type === T.UDP) { const c = this.conns.get(p[0]); if (c && n > 28) c.udpUp(Buffer.from(p.subarray(1))); continue; }
      if (n < 5) continue; const seq = p.readUInt32BE(0); if (seq <= this.rx) continue; this.rx = seq; const id = p[4], c = this.conns.get(id), x = p.subarray(5);
      if (type === T.OPEN) this.openConn(id, x.toString('latin1')); else if (type === T.TCP) { if (c) c.up(x); else { const q = this.pending.find(y => y.id === id); if (q) q.d.push(Buffer.from(x)); } } else if (type === T.CLOSE) { this.pending = this.pending.filter(y => y.id !== id); if (c) { c.close(false); this.connGone(); } }
    }
  }
  openConn(id, ip) { if (this.conns.size + this.pending.length >= 4) return this.rel(frame(T.CLOSE, u8(id))); this.empty = 0; if (!this.ready) { this.pending.push({ id, ip, d: [] }); return; } this.addConn({ id, ip, d: [] }); }
  addConn(q) { const c = new Conn(this, q.id, net.isIPv4(q.ip) ? q.ip : '127.0.0.1'); this.conns.set(q.id, c); try { c.open(); } catch (e) { this.log(e.message); return c.close(true); } for (const d of q.d) c.up(d); }
  guiOn(c) {
    const g = this.rig.radio; if (g && g.setFollow) g.setFollow(c.handle); this.rig.setEmuOwner(this.label(c.program));
  }
  // echtes Flex: letzter Bedien-Client weg → Radio wieder ohne Bediener, die Sitzung endet kurz darauf
  connGone() { if (this.rig.dev.type === 'flex' && ![...this.conns.values()].some(c => c.gui)) { this.stopTx('Bedien-Client getrennt'); this.rig.setEmuOwner(null); if (this.rig.radio && this.rig.radio.setFollow) this.rig.radio.follow = 0; } if (!this.conns.size && !this.pending.length) this.empty = Date.now(); }
  stopTx(why) { if (this.rig.tx && (this.rig.tx.emu || this.rig.tx.link)) this.rig.unkey(why); for (const c of this.conns.values()) if (c.flex) c.force(); }
  forceRx() { for (const c of this.conns.values()) if (c.flex) c.force(); }
  tick() {
    const now = Date.now(); if (this.ended) return;
    if (!this.ready) {
      const r = this.rig.radio, ok = this.rig.dev.type === 'flex' ? this.rig.running && r && r.setFollow && r.sock && r.handle : this.rig.emu && r && r.state.connected && this.rig.radioSrc().freqA > 0;
      if (ok) { this.ready = true; const l = this.pending; this.pending = []; for (const q of l) this.addConn(q); } else if (now - this.at > READY) { this.json({ t: 'open', ok: false, code: 'offline' }); return this.end('Radio nicht erreichbar'); }
    }
    if (!(this.n = ((this.n || 0) + 1) % 2)) this.flush();                                    // Ton und Spektrum gebündelt alle 40 ms
    if (this.ws && this.mode !== 'full' && now - (this.mAt || 0) >= 100) { this.mAt = now; if (this.lag() < 600) for (const c of this.conns.values()) c.flushMeters(now); }
    if (this.ws && (this.rx !== this.rxTold || now - (this.lastOut || 0) > 1000)) { this.rxTold = this.rx; this.put(frame(T.ACK, u32(this.rx))); if (now - (this.lastOut || 0) > 1000) this.flush(); }
    if (this.ws && now - this.last > BEAT) { if (this.rig.tx && (this.rig.tx.ext || this.rig.tx.emu)) this.stopTx('Kein Lebenszeichen von ML-Remote Link'); if (now - this.last > 6000) { const w = this.ws; this.detach(w); w.terminate(); } }
    if (!this.ws && this.lost && now - this.lost > HOLD) return this.end('Leitung nicht wiederhergestellt'); if (!this.ws && !this.lost && now - this.at > HOLD) return this.end('keine Leitung');
    // Solange Link nicht verbunden ist, hält ML-Remote die Verbindung zum Radio
    if (now - (this.kAt || 0) > 1000) { this.kAt = now; for (const c of this.conns.values()) if (c.flex && now - c.lastUp > 1500) c.raw(`C${c.own++}|ping`); if (!this.can()) return this.end('Benutzer gesperrt'); }
    if (this.empty && now - this.empty > GRACE) this.end('Programm getrennt');
    if (now - (this.sAt || now) > 60000) { this.sAt = now; const d = this.dropped; if (d.fft + d.wf + d.audio) this.log(`Leitung zu langsam, ausgelassen: ${d.fft} Spektrum-, ${d.wf} Wasserfall-, ${d.audio} Tonpakete`); this.dropped = { fft: 0, wf: 0, audio: 0 }; } else if (!this.sAt) this.sAt = now;
  }
  end(why) {
    if (this.ended) return; this.stopTx(why); this.ended = true; clearInterval(this.timer); this.log(`beendet (${why})`);
    for (const c of [...this.conns.values()]) c.close(false); if (this.ws) { this.flush(); this.json({ t: 'end', text: why }); const w = this.ws; this.ws = null; setTimeout(() => w.close(), 50); }
    this.hub.sessions.delete(this.id); this.rig.bridgeOff(this);
  }
}

class BridgeHub {
  constructor(st) { this.st = st; this.sessions = new Map(); }
  // Radios, die Link anbieten kann, mit Belegung
  list() {
    return [...this.st.rigs.values()].filter(r => KINDS.has(r.dev.type)).map(r => ({ id: r.id, name: r.dev.name, off: !!r.off, by: this.busy(r) }));
  }
  // Eine Reservierung nach Leitungsabriss gilt dem Benutzer, auch wenn er Link neu gestartet hat
  busy(r, id, name) {
    if (r.bridge) return r.bridge.id === id || !r.bridge.ws && r.bridge.lost && r.bridge.user.name === name ? '' : r.bridge.label(); if (r.emuOwner) return r.emuOwner; if (r.controller) return r.controller; if (r.tx) return r.tx.user;
    if (r.dev.type === 'flex' && r.radio && r.running && r.state().tx) return r.dev.name; return '';
  }
  // Meldung im Netz des Link-PCs: beim echten Flex die des Radios, sonst die der Emulation. Die IP setzt Link ein.
  discovery(r) {
    if (r.dev.type === 'flex') { const e = this.st.flexSeen.get(this.st.flexIpOf(r)); return e && e.raw || ''; }
    return r.emuText();
  }
  add(ws, user, ip) {
    let s = null; ws.on('error', () => {});
    const deny = (code, by) => { if (ws.readyState === 1) ws.send(JSON.stringify({ t: 'open', ok: false, code, by })); setTimeout(() => ws.close(), 100); };
    ws.on('message', (d, bin) => {
      try {
        if (bin) { if (s && s.ws === ws) s.onBin(d); return; }
        const m = JSON.parse(d.toString()); if (m.t === 'bye' && s && s.ws === ws) return s.end('Bridge ausgeschaltet'); if (m.t !== 'open' || s) return; const id = String(m.id || '').slice(0, 60); if (id.length < 8) return deny('error');
        let old = this.sessions.get(id); if (old && !+m.tx && old.rx) { old.end('neu begonnen'); old = null; } if (old && !old.ended && old.user.name === user.name && old.rig.id === m.radio ) { s = old; if (MODES.has(m.mode)) s.mode = m.mode; s.log(`Leitung zu ${user.name} wieder da`); return s.attach(ws, +m.rx || 0); }
        if (old) return deny('busy', old.label()); if (+m.rx || +m.tx) return deny('gone');
        const r = this.st.rigs.get(String(m.radio || '')); if (!r || !KINDS.has(r.dev.type)) return deny('radio'); if (RANK[user.role] < 1) return deny('rights'); if (r.off) return deny('offline');
        if (r.dev.type === 'flex' && !this.st.flexIpOf(r)) return deny('offline');
        const by = this.busy(r, '', user.name); if (by) return deny('busy', by); if (r.bridge) r.bridge.end('neu begonnen');
        s = new Session(this, id, user, r, m); this.sessions.set(id, s); r.bridgeOn(s); s.log(`${user.name} verbunden (${ip}), Datenmenge ${{ eco: 'Sparsam', audio: 'Nur Ton', full: 'Voll' }[s.mode]}`); s.attach(ws, 0);
      } catch (e) { this.st.log('Bridge: ' + e.message); if (!s) deny('error'); }
    });
    ws.on('close', () => { if (s) s.detach(ws); });
  }
  stop() { for (const s of [...this.sessions.values()]) s.end('Gateway beendet'); }
  refresh(name, u) { for (const s of [...this.sessions.values()]) if (s.user.name === name) { if (!u) s.end('Benutzer entfernt'); else s.user = u; } }
}
module.exports = { BridgeHub, pack, T };
