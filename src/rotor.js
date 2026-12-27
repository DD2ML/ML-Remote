'use strict';
// Rotorsteuerung über Yaesu-GS-232-Protokoll, wahlweise TCP (z.B. microHAM ARCO) oder seriell.
// Zusätzlich Hamlib rotctld (TCP, Befehle p/P/S) und Node-RED (HTTP, Tab "ML-Remote Rotor-API").
const net = require('net');
const EventEmitter = require('events');
const { nativeRequire } = require('./native');

class Rotor extends EventEmitter {
  constructor(dev) {
    super(); this.c = dev; this.id = dev.id; this.az = null; this.target = null; this.connected = false; this.buf = '';
  }
  start() {
    if (this.c.type === 'none') return;
    this.stopped = false;
    if (this.c.type === 'nodered') { this.nrPoll(); this.poll = setInterval(() => this.nrPoll(), 1000); return; }
    this.open();
    this.poll = setInterval(() => this.query(), 1000);
  }
  open() {
    const t = this.c.type;
    if (t === 'gs232-tcp' || t === 'rotctld') {
      const s = net.connect(+this.c.port, this.c.host);
      this.io = s;
      s.on('connect', () => this.setConn(true));
      s.on('data', (d) => this.onData(d.toString('latin1')));
      const fail = () => { if (this.io !== s) return; this.io = null; this.setConn(false); if (!this.stopped) setTimeout(() => this.open(), 5000); };
      s.on('error', fail); s.on('close', fail);
    } else if (t === 'gs232-serial') {
      let SerialPort; try { ({ SerialPort } = nativeRequire('serialport')); } catch (e) { this.emit('log', 'Rotor: ' + e.message); return; }
      const p = new SerialPort({ path: this.c.serial, baudRate: +this.c.baud, autoOpen: false });
      this.io = p;
      p.open((err) => { if (err) { this.emit('log', 'Rotor: ' + err.message); this.io = null; if (!this.stopped) setTimeout(() => this.open(), 5000); } else this.setConn(true); });
      p.on('data', (d) => this.onData(d.toString('latin1')));
      p.on('close', () => { this.io = null; this.setConn(false); if (!this.stopped) setTimeout(() => this.open(), 5000); });
      p.on('error', () => {});
    }
  }
  // ----- Node-RED -----
  static async nrRequest(c, path, body, api = { path: '/mlremote/rotors', tab: 'ML-Remote Rotor-API' }) {
    const base = String(c.url || '').trim().replace(/\/+$/, '');
    if (!/^https?:\/\//i.test(base)) throw new Error('Node-RED-Adresse fehlt (z. B. http://192.168.1.10:1880)');
    const headers = { 'X-MLR-Token': c.token || '' };
    if (c.user) headers.Authorization = 'Basic ' + Buffer.from(c.user + ':' + (c.pass || '')).toString('base64');
    if (body) headers['Content-Type'] = 'application/json';
    let r;
    try { r = await fetch(base + api.path + path, { method: body ? 'POST' : 'GET', headers, body: body ? JSON.stringify(body) : undefined, signal: AbortSignal.timeout(3000) }); }
    catch (e) { throw new Error('Node-RED nicht erreichbar (' + (e.cause?.code || e.name) + ')'); }
    let j = null; try { j = await r.json(); } catch {}
    if (r.status === 404 && !(j && j.error)) throw new Error(`Tab "${api.tab}" in Node-RED nicht gefunden`);
    if (!r.ok) throw new Error((j && j.error) || ('Node-RED HTTP ' + r.status));
    return j;
  }
  async nrPoll() {
    if (this.nrBusy) return; this.nrBusy = true;
    try {
      const j = await Rotor.nrRequest(this.c, '/' + encodeURIComponent(this.c.remoteId || ''));
      const was = JSON.stringify(this.status());
      this.nrErr = '';
      this.connected = !!j.online; this.az = j.az == null ? null : ((Math.round(j.az) % 360) + 360) % 360;
      this.target = j.target == null ? null : j.target; this.moving = !!j.moving;
      this.info = j.online ? (j.info || '') : 'Rotor in Node-RED offline';
      if (JSON.stringify(this.status()) !== was) this.emit('state', this.status());
    } catch (e) {
      if (this.nrErr !== e.message) { this.nrErr = e.message; this.emit('log', e.message); }
      if (this.connected || this.info !== e.message) { this.connected = false; this.moving = false; this.info = e.message; this.emit('state', this.status()); }
    } finally { this.nrBusy = false; }
  }
  nrCmd(action, body) {
    Rotor.nrRequest(this.c, '/' + encodeURIComponent(this.c.remoteId || '') + '/' + action, body || {})
      .then(() => this.nrPoll()).catch((e) => { this.info = e.message; this.emit('log', e.message); this.emit('state', this.status()); });
  }

  setConn(v) { this.connected = v; this.emit('state', this.status()); }
  write(s) { try { this.io && this.io.write(s); } catch {} }
  query() { this.write(this.c.type === 'rotctld' ? 'p\n' : 'C\r'); }
  onData(d) {
    this.buf += d;
    const lines = this.buf.split(/[\r\n]+/); this.buf = lines.pop();
    for (const l of lines) {
      let m;
      if (this.c.type === 'rotctld') { m = l.match(/^\s*(-?\d+(\.\d+)?)\s*$/); if (m && this.expectAz !== false) { this.update(+m[1]); this.expectAz = false; } continue; }
      m = l.match(/(?:AZ\s*=\s*|\+0?)(\d{1,3})/i) || l.match(/^\s*(\d{1,3})\s*$/);
      if (m) this.update(+m[1]);
    }
    if (this.c.type !== 'rotctld') { const m = this.buf.match(/(?:AZ\s*=\s*|\+0?)(\d{3})/i); if (m) { this.update(+m[1]); this.buf = ''; } }
    if (this.c.type === 'rotctld') this.expectAz = true;
  }
  update(az) {
    az = ((Math.round(az) % 360) + 360) % 360;
    if (this.target !== null && Math.abs(az - this.target) <= 2) this.target = null;
    if (az !== this.az) { this.az = az; this.emit('state', this.status()); }
  }
  turn(deg) {
    deg = ((Math.round(+deg) % 360) + 360) % 360; this.target = deg;
    if (this.c.type === 'nodered') { this.nrCmd('turn', { deg }); this.emit('state', this.status()); return; }
    if (this.c.type === 'rotctld') this.write(`P ${deg} 0\n`); else this.write(`M${String(deg).padStart(3, '0')}\r`);
    this.emit('state', this.status());
  }
  stopMotion() { this.target = null; if (this.c.type === 'nodered') { this.nrCmd('stop'); this.emit('state', this.status()); return; } this.write(this.c.type === 'rotctld' ? 'S\n' : 'S\r'); this.emit('state', this.status()); }
  status() { return { id: this.id, name: this.c.name || '', type: this.c.type, connected: this.connected, az: this.az, target: this.target, moving: this.c.type === 'nodered' ? !!this.moving : this.target !== null, info: this.info || '', antennas: Array.isArray(this.c.antennas) ? this.c.antennas : [], presets: this.c.presets && this.c.presets.length ? this.c.presets : [0, 45, 90, 135, 180, 225, 270, 315] }; }
  stop() { this.stopped = true; clearInterval(this.poll); try { this.io && (this.io.destroy ? this.io.destroy() : this.io.close()); } catch {} this.io = null; }
}

module.exports = Rotor;
