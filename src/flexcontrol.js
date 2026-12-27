'use strict';
// FlexControl (USB-Knopf) als VFO-Knopf – übernommen aus ML-Control (FlexControl.cs).
// Das Gerät ist eine serielle Schnittstelle (9600 8N1) und sendet Text: U;/D; (Rastung), U02;…D06; (Beschleunigung),
// X1S/X1C/X1L … X3L (AUX-Tasten kurz/doppelt/lang). Anschluss lokal (COMx) oder per tcp:host:port (z. B. SerialLoom).
const net = require('net');
const EventEmitter = require('events');
const { nativeRequire } = require('./native');

const DEFAULT_MAP = 'X1S=step,X2S=target,X3S=split,X1C=ab,X2C=ritclr,X3C=atob,X1L=bandup,X2L=banddn,X3L=rit';
const ACTIONS = ['none', 'step', 'target', 'targetA', 'targetB', 'targetRit', 'ab', 'atob', 'split', 'rit', 'ritclr', 'bandup', 'banddn', 'mode', 'filter', 'nb', 'nr', 'rxant'];
const CODES = ['X1S', 'X1C', 'X1L', 'X2S', 'X2C', 'X2L', 'X3S', 'X3C', 'X3L'];
function parseMap(s) { const m = {}; for (const part of String(s || DEFAULT_MAP).split(',')) { const [k, v] = part.split('='); if (CODES.includes(k) && ACTIONS.includes(v)) m[k] = v; } return m; }
function turnSteps(t, accel) {
  const c = t[0]; if (c !== 'U' && c !== 'D') return 0;
  let level = 1; if (t.length > 1) { level = parseInt(t.slice(1), 10); if (isNaN(level)) return 0; }
  const steps = !accel ? 1 : level <= 1 ? 1 : level === 2 ? 2 : level === 3 ? 4 : level === 4 ? 8 : level === 5 ? 12 : 20;
  return c === 'U' ? steps : -steps;
}

class FlexControl extends EventEmitter {
  constructor(port) { super(); this.portName = port; this.link = 'stopped'; this.error = ''; }
  setLink(l, e) { const ch = l !== this.link || (e !== undefined && e !== this.error); this.link = l; if (e !== undefined) this.error = e; if (ch) this.emit('status', { link: this.link, error: this.error, port: this.portName }); }
  start() { this.running = true; this.open(); }
  stop() { this.running = false; clearTimeout(this.rt); try { this.conn && (this.conn.destroy ? this.conn.destroy() : this.conn.close()); } catch {} this.conn = null; this.setLink('stopped'); }
  retry(e) { this.conn = null; if (!this.running) return; this.setLink('error', e || this.error); this.rt = setTimeout(() => this.open(), 2000); }
  onData(d) {
    this.buf = (this.buf || '') + d.toString('latin1'); let i;
    while ((i = this.buf.indexOf(';')) >= 0) { const t = this.buf.slice(0, i).replace(/[^\x20-\x7e]/g, '').trim(); this.buf = this.buf.slice(i + 1); if (t) this.emit('token', t); }
    if (this.buf.length > 64) this.buf = '';
  }
  open() {
    if (!this.running) return;
    const p = String(this.portName || '').trim(); this.buf = '';
    if (!p) return this.setLink('error', 'Kein Anschluss eingestellt');
    this.setLink('connecting');
    if (/^tcp:/i.test(p)) {
      const m = p.match(/^tcp:(.+):(\d+)$/i); if (!m) return this.setLink('error', 'TCP-Adresse bitte als tcp:host:port angeben');
      const s = net.connect({ host: m[1], port: +m[2] }); this.conn = s;
      s.on('connect', () => this.setLink('connected', ''));
      s.on('data', (d) => this.onData(d));
      s.on('error', (e) => { this.error = e.message; });
      s.on('close', () => this.retry());
      return;
    }
    let SerialPort; try { ({ SerialPort } = nativeRequire('serialport')); } catch (e) { return this.setLink('error', 'serialport nicht ladbar: ' + e.message); }
    const sp = new SerialPort({ path: p, baudRate: 9600, autoOpen: false, rtscts: false }); this.conn = sp;
    sp.open((err) => { if (err) return this.retry(err.message); try { sp.set({ rts: false, dtr: false }); } catch {} this.setLink('connected', ''); });
    sp.on('data', (d) => this.onData(d));
    sp.on('close', () => this.retry());
    sp.on('error', (e) => { this.error = e.message; });
  }
}

FlexControl.parseMap = parseMap; FlexControl.turnSteps = turnSteps; FlexControl.DEFAULT_MAP = DEFAULT_MAP; FlexControl.ACTIONS = ACTIONS; FlexControl.CODES = CODES;
module.exports = FlexControl;
