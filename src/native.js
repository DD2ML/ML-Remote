'use strict';
// Lädt Module mit nativen Teilen (serialport, audify).
// In der gepackten EXE liegen sie im Ordner node_modules neben der EXE.
const path = require('path');
const { createRequire } = require('module');

function nativeRequire(name) {
  if (process.pkg) {
    const req = createRequire(path.join(path.dirname(process.execPath), 'node_modules', '_'));
    return req(name);
  }
  return require(name);
}

module.exports = { nativeRequire };
