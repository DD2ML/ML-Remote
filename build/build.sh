#!/bin/sh
# Baut die Installer von ML-Remote und ML-Remote Link (Linux, siehe README). NODE_EXE = node.exe von Node.js 22 für Windows x64
set -e
: "${NODE_EXE:?Pfad zu node.exe angeben}"
cd "$(dirname "$0")/.."; ROOT=$PWD; S=$ROOT/build/stage; A=$S/app
for f in ftx/mlr-ftx ft710/mlr-ft710 rade/mlr-rade; do [ -f "native/$f.exe" ] || { echo "native/$f.exe fehlt"; exit 1; }; done
rm -rf "$S"; mkdir -p "$A/native" "$S/node"
cp -r src public package.json package-lock.json LICENSE THIRD-PARTY-NOTICES.md licenses "$A/"
for d in ftx ft710 rade; do mkdir "$A/native/$d"; cp native/$d/*.exe "$A/native/$d/"; for l in native/$d/LICENSE-*; do [ -f "$l" ] && cp "$l" "$A/native/$d/"; done; done
(cd "$A" && npm ci --omit=dev --ignore-scripts && cd node_modules/audify && node ../prebuild-install/bin.js -r napi --platform win32 --arch x64)
# nur mitnehmen, was unter Windows gebraucht wird
rm -rf "$A/node_modules/audify/src" "$A/node_modules/audify/vendor"; find "$A/node_modules/@serialport/bindings-cpp/prebuilds" -mindepth 1 -maxdepth 1 ! -name win32-x64 -exec rm -rf {} +
cp "$NODE_EXE" "$S/node/node.exe"; cp LIESMICH.md build/tray/ml-remote.ico "$S/"
(cd build/tray && mcs -target:winexe -platform:anycpu -sdk:4.5 -langversion:6 -win32icon:ml-remote.ico -r:System.Windows.Forms.dll -r:System.Drawing.dll -out:"$S/ML-Remote.exe" Tray.cs)
(cd build && makensis -V2 installer.nsi)
(cd link/src && mcs -target:winexe -platform:anycpu -sdk:4.5 -langversion:6 -win32icon:ml-remote.ico -resource:ml-remote.ico,ml-remote.ico -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Web.Extensions.dll -r:System.Security.dll -out:../ML-Remote-Link.exe Program.cs Gateway.cs Ports.cs WinKey.cs FlexCat.cs UsbSerial.cs Audio.cs)
cp LICENSE link/LICENSE.txt; (cd link && makensis -V2 installer.nsi)
