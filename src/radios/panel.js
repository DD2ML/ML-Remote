'use strict';
// Gerätereiter für die Radios ohne SmartSDR (K3S, FT-2000, IC-7300, FT-710): welche Einstellungen es gibt und welche Werte erlaubt sind.
// Der Treiber meldet die Werte in state.x und setzt sie in xCmd(). Gruppen: rx Empfang, fil Filter, tx Senden, cw CW.
// t: sel = Auswahl, tog = Taste, sl = Regler, btn = Taste ohne Zustand, ro = nur Anzeige, note = Hinweis. m = nur in diesen Betriebsarten wirksam (Muster)
const HZ = ' Hz';
const pct = (g, k, de, en, m) => ({ g, k, t: 'sl', n: [de, en], min: 0, max: 100, step: 1, u: ' %', m });
const VOICE = '^(LSB|USB|AM|FM)';
const TUNE = { g: 'tx', k: 'atuTune', t: 'btn', n: ['Abstimmen', 'Tune'], row: 'atu' };
const K3S = [
  { g: 'rx', k: 'pre', t: 'sel', n: ['Preamp', 'Preamp'], o: [[0, ['aus', 'off']], [1, 'PRE 1'], [2, ['PRE 2 (12/10/6 m)', 'PRE 2 (12/10/6 m)']]] },
  { g: 'rx', k: 'att', t: 'sel', n: ['Abschwächer', 'Attenuator'], o: [[0, ['aus', 'off']], [5, '5 dB'], [10, '10 dB'], [15, '15 dB']] },
  { g: 'rx', k: 'sql', t: 'sl', n: ['Squelch', 'Squelch'], min: 0, max: 29, step: 1 },
  { g: 'rx', k: 'nbDsp', t: 'sl', n: ['NB DSP', 'NB DSP'], min: 0, max: 21, step: 1 },
  { g: 'rx', k: 'nbIf', t: 'sl', n: ['NB ZF', 'NB IF'], min: 0, max: 21, step: 1 },
  { g: 'rx', t: 'note', n: ['NR-Stärke: nur am Gerät einstellbar', 'NR level: only adjustable at the radio'] },
  { g: 'fil', k: 'xfil', t: 'ro', n: ['Filter', 'Filter'], p: 'FL', b: ['nächster', 'next'] },
  { g: 'fil', k: 'shift', t: 'sl', n: ['Lage', 'Shift'], min: 200, max: 3000, step: 10, u: HZ, c: ['Mitte', 'Center'], c0: 9999, m: '^(?!FM)' },
  { g: 'fil', k: 'anotch', t: 'tog', n: ['Notch', 'Notch'], l: ['Automatisch', 'Auto'], m: '^(LSB|USB)$' },
  { g: 'fil', k: 'mnotch', t: 'tog', n: ['', ''], l: ['Von Hand', 'Manual'], row: 'anotch' },
  { g: 'fil', t: 'note', n: ['Frequenz des Notch von Hand: nur am Gerät einstellbar', 'Manual notch frequency: only adjustable at the radio'] },
  { g: 'tx', k: 'mic', t: 'sl', n: ['Mikrofon', 'Mic gain'], min: 0, max: 60, step: 1 },
  { g: 'tx', k: 'cmpL', t: 'sl', n: ['Kompressor', 'Compressor'], min: 0, max: 40, step: 1, m: VOICE },
  { g: 'tx', k: 'atu', t: 'tog', n: ['Tuner', 'Tuner'], l: ['ATU', 'ATU'] }, TUNE,
  { g: 'cw', k: 'pitch', t: 'ro', n: ['Tonhöhe', 'Pitch'], u: HZ },
  { g: 'cw', k: 'qsk', t: 'tog', n: ['BK-IN', 'BK-IN'], l: ['QSK', 'QSK'] },
  { g: 'cw', k: 'bkd', t: 'ro', n: ['Verzögerung', 'Delay'], u: ' ms' }
];
const PRE_Y = { g: 'rx', k: 'pre', t: 'sel', n: ['Preamp', 'Preamp'], o: [[0, 'IPO'], [1, 'AMP 1'], [2, 'AMP 2']] };
const ATT_Y = { g: 'rx', k: 'att', t: 'sel', n: ['Abschwächer', 'Attenuator'], o: [[0, ['aus', 'off']], [1, '6 dB'], [2, '12 dB'], [3, '18 dB']] };
const NOTCH = (max, step) => [
  { g: 'fil', k: 'anotch', t: 'tog', n: ['Notch', 'Notch'], l: ['Automatisch', 'Auto'] },
  { g: 'fil', k: 'mnotch', t: 'tog', n: ['', ''], l: ['Von Hand', 'Manual'], row: 'anotch' },
  { g: 'fil', k: 'mnf', t: 'sl', n: ['Notch-Frequenz', 'Notch frequency'], min: step, max, step, u: HZ }];
const COMP = [{ g: 'tx', k: 'cmpOn', t: 'tog', n: ['Kompressor', 'Compressor'], l: ['PROC', 'PROC'], m: VOICE }, pct('tx', 'cmpL', '', '', VOICE)];
const ATU = [{ g: 'tx', k: 'atu', t: 'tog', n: ['Tuner', 'Tuner'], l: ['ATU', 'ATU'] }, TUNE];
const FT2000 = [
  PRE_Y, ATT_Y, pct('rx', 'sql', 'Squelch', 'Squelch'), pct('rx', 'nbL', 'NB-Stärke', 'NB level'),
  { g: 'rx', k: 'nrL', t: 'sl', n: ['NR-Stärke', 'NR level'], min: 1, max: 15, step: 1 },
  { g: 'rx', k: 'roof', t: 'sel', n: ['Roofing-Filter', 'Roofing filter'], o: [[0, 'AUTO'], [1, '15 kHz'], [2, '6 kHz'], [3, '3 kHz']] },
  { g: 'fil', k: 'shift', t: 'sl', n: ['Lage', 'Shift'], min: -1000, max: 1000, step: 20, u: HZ, c: ['Mitte', 'Center'], c0: 0, sg: 1 },
  ...NOTCH(4000, 10),
  { g: 'fil', k: 'cont', t: 'tog', n: ['Contour', 'Contour'], l: ['Contour', 'Contour'] },
  { g: 'fil', k: 'contF', t: 'sl', n: ['', ''], min: 100, max: 4000, step: 100, u: HZ },
  pct('tx', 'mic', 'Mikrofon', 'Mic gain'), ...COMP, ...ATU,
  { g: 'cw', k: 'pitch', t: 'sl', n: ['Tonhöhe', 'Pitch'], min: 300, max: 1050, step: 50, u: HZ },
  { g: 'cw', k: 'qsk', t: 'tog', n: ['BK-IN', 'BK-IN'], l: ['BK-IN', 'BK-IN'] },
  { g: 'cw', k: 'bkd', t: 'sl', n: ['Verzögerung', 'Delay'], min: 0, max: 5000, step: 10, u: ' ms' }
];
const FT710 = [
  PRE_Y, ATT_Y, pct('rx', 'sql', 'Squelch', 'Squelch'),
  { g: 'rx', k: 'nbL', t: 'sl', n: ['NB-Stärke', 'NB level'], min: 0, max: 10, step: 1 },
  { g: 'rx', k: 'nrL', t: 'sl', n: ['NR-Stärke', 'NR level'], min: 1, max: 15, step: 1 },
  { g: 'fil', k: 'shift', t: 'sl', n: ['Lage', 'Shift'], min: -1200, max: 1200, step: 20, u: HZ, c: ['Mitte', 'Center'], c0: 0, sg: 1 },
  ...NOTCH(3200, 10),
  { g: 'fil', k: 'cont', t: 'tog', n: ['Contour', 'Contour'], l: ['Contour', 'Contour'] },
  { g: 'fil', k: 'contF', t: 'sl', n: ['', ''], min: 10, max: 3200, step: 10, u: HZ },
  { g: 'fil', k: 'apf', t: 'tog', n: ['APF', 'APF'], l: ['APF', 'APF'], m: '^CW' },
  { g: 'fil', k: 'apfF', t: 'sl', n: ['', ''], min: -250, max: 250, step: 10, u: HZ, sg: 1, m: '^CW' },
  pct('tx', 'mic', 'Mikrofon', 'Mic gain'), ...COMP, ...ATU,
  { g: 'cw', k: 'pitch', t: 'sl', n: ['Tonhöhe', 'Pitch'], min: 300, max: 1050, step: 10, u: HZ },
  { g: 'cw', k: 'qsk', t: 'tog', n: ['BK-IN', 'BK-IN'], l: ['BK-IN', 'BK-IN'] },
  { g: 'cw', k: 'bkd', t: 'sel', n: ['Verzögerung', 'Delay'], o: [30, 50, 100, 150, 200, 250, ...Array.from({ length: 28 }, (_, i) => 300 + i * 100)].map(v => [v, v + ' ms']) }
];
const IC7300 = [
  { g: 'rx', k: 'pre', t: 'sel', n: ['Preamp', 'Preamp'], o: [[0, ['aus', 'off']], [1, 'P.AMP 1'], [2, 'P.AMP 2']] },
  { g: 'rx', k: 'att', t: 'sel', n: ['Abschwächer', 'Attenuator'], o: [[0, ['aus', 'off']], [20, '20 dB']] },
  { g: 'rx', k: 'ip', t: 'tog', n: ['IP+', 'IP+'], l: ['IP+', 'IP+'] },
  pct('rx', 'sql', 'Squelch', 'Squelch'), pct('rx', 'nbL', 'NB-Stärke', 'NB level'), pct('rx', 'nrL', 'NR-Stärke', 'NR level'),
  { g: 'fil', k: 'pbtI', t: 'sl', n: ['Twin PBT innen', 'Twin PBT inner'], min: -100, max: 100, step: 1, u: ' %', c: ['Mitte', 'Center'], c0: 0, sg: 1, m: '^(?!FM)' },
  { g: 'fil', k: 'pbtO', t: 'sl', n: ['Twin PBT außen', 'Twin PBT outer'], min: -100, max: 100, step: 1, u: ' %', c: ['Mitte', 'Center'], c0: 0, sg: 1, m: '^(?!FM)' },
  { g: 'fil', k: 'anotch', t: 'tog', n: ['Notch', 'Notch'], l: ['Automatisch', 'Auto'] },
  { g: 'fil', k: 'mnotch', t: 'tog', n: ['', ''], l: ['Von Hand', 'Manual'], row: 'anotch' },
  pct('fil', 'mnf', 'Notch-Lage', 'Notch position'),
  { g: 'fil', k: 'mnw', t: 'sel', n: ['Notch-Breite', 'Notch width'], o: [[0, ['breit', 'wide']], [1, ['mittel', 'mid']], [2, ['schmal', 'narrow']]] },
  pct('tx', 'mic', 'Mikrofon', 'Mic gain'), { ...COMP[0], l: ['COMP', 'COMP'] }, COMP[1], ...ATU,
  { g: 'cw', k: 'pitch', t: 'sl', n: ['Tonhöhe', 'Pitch'], min: 300, max: 900, step: 5, u: HZ },
  { g: 'cw', k: 'bk', t: 'sel', n: ['BK-IN', 'BK-IN'], o: [[0, ['aus', 'off']], [1, 'SEMI'], [2, 'FULL']] },
  { g: 'cw', k: 'bkd', t: 'sl', n: ['Verzögerung', 'Delay'], min: 2, max: 13, step: 0.1, u: ' d' }
];
const PANELS = { k3s: { title: 'K3S', items: K3S }, ft2000: { title: 'FT-2000', items: FT2000 }, ft710: { title: 'FT-710', items: FT710 }, ic7300: { title: 'IC-7300', items: IC7300 } };

// Wert aus dem Browser prüfen und auf den erlaubten Bereich bringen; undefined = unbekannt oder ungültig
function clean(type, key, val) {
  const it = PANELS[type] && PANELS[type].items.find(i => i.k === key); if (!it) return undefined;
  if (it.t === 'tog') return !!val;
  if (it.t === 'sel') { const o = it.o.find(x => String(x[0]) === String(val)); return o && o[0]; }
  if (it.t === 'sl') { const v = +val; if (!Number.isFinite(v)) return undefined; if (it.c0 !== undefined && v === it.c0) return v; return Math.max(it.min, Math.min(it.max, Math.round(v / it.step * 1) * it.step)); }
  if (it.t === 'btn' || (it.t === 'ro' && it.b)) return true;
  return undefined;
}
module.exports = { PANELS, clean };
