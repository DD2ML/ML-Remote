'use strict';
// Holt LibFT4222-64.dll 1.4.8 (FTDI, für das Scope des FT-710), falls sie fehlt. FTDIs Webseite sperrt Abrufe durch Programme,
// deshalb kommt sie aus dem PyPI-Paket ft4222 1.14.0. Paket und Datei sind über ihre SHA-256-Prüfsummen festgelegt:
// Stimmt eine nicht, wird nichts gespeichert.
const fs = require('fs');
const path = require('path');
const zlib = require('zlib');
const crypto = require('crypto');

const NAME = 'LibFT4222-64.dll', ENTRY = 'ft4222/' + NAME, MAX = 5e6;
const PKG = {
  url: 'https://files.pythonhosted.org/packages/37/e7/0ce6994b43b45cfaf20865ede2d2315b034e8d0d5101a6421e7c58769700/ft4222-1.14.0-cp312-cp312-win_amd64.whl',
  sha: 'dca2c1585825e87ffd4dc7d3045c9438fd4c9a6dcdaa52d469f370b2df1302e0', dll: '9b9e381e87b44084e03eb9d22d1c87a5f9edbaaeed897e749031506307c390b5'
};
const sha = (b) => crypto.createHash('sha256').update(b).digest('hex');

// Eine Datei aus einem ZIP-Archiv (ein Wheel ist ein ZIP) über das Inhaltsverzeichnis am Ende
function unzip(z, name) {
  const e = z.lastIndexOf(Buffer.from([0x50, 0x4b, 5, 6])); if (e < 0) throw new Error('Paket ist kein ZIP');
  let p = z.readUInt32LE(e + 16);
  for (let n = z.readUInt16LE(e + 10); n > 0; n--) {
    const nl = z.readUInt16LE(p + 28);
    if (z.toString('utf8', p + 46, p + 46 + nl) === name) {
      const o = z.readUInt32LE(p + 42), s = o + 30 + z.readUInt16LE(o + 26) + z.readUInt16LE(o + 28), d = z.subarray(s, s + z.readUInt32LE(p + 20));
      return z.readUInt16LE(p + 10) === 8 ? zlib.inflateRawSync(d, { maxOutputLength: MAX }) : d;
    }
    p += 46 + nl + z.readUInt16LE(p + 30) + z.readUInt16LE(p + 32);
  }
  throw new Error(name + ' nicht im Paket');
}

async function load(dir, pkg) {
  const r = await fetch(pkg.url, { signal: AbortSignal.timeout(60000) });
  if (!r.ok) throw new Error('HTTP ' + r.status);
  const z = Buffer.from(await r.arrayBuffer());
  if (sha(z) !== pkg.sha) throw new Error('Prüfsumme des Pakets stimmt nicht');
  const d = unzip(z, ENTRY);
  if (sha(d) !== pkg.dll) throw new Error('Prüfsumme der Datei stimmt nicht');
  const f = path.join(dir, NAME), t = f + '.neu';
  fs.writeFileSync(t, d);
  try { fs.renameSync(t, f); } catch (e) { try { fs.unlinkSync(t); } catch {} throw e; }
}

let busy = null;   // auch bei mehreren FT-710 nur ein Download zugleich
function fetchLib(dir, pkg = PKG) { return busy || (busy = load(dir, pkg).finally(() => { busy = null; })); }

module.exports = { fetchLib, NAME, PKG };
