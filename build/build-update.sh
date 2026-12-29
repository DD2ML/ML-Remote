#!/bin/bash
# Update-Installer bauen: build-update.sh <Version> [Suffix]. Bricht ab, wenn sich seit update-base.txt mehr als src, public und Anleitung geändert hat.
set -e; cd "$(dirname "$0")"; V=$1; [ "$1" = base ] || MIN=$(head -1 update-base.txt)
sums() { (cd stage; find . -type f ! -path './app/src/*' ! -path './app/public/*' ! -name LIESMICH.md ! -path './Node-RED/*' -print0 | sort -z | xargs -0 sha256sum); }
[ "$1" = base ] && { { echo "$2"; sums; } > update-base.txt; echo "Basis $2 gemerkt"; exit; }
if ! diff <(tail -n +2 update-base.txt) <(sums) >/dev/null; then echo "Laufzeitdateien seit $MIN geändert: nur voller Installer möglich"; exit 1; fi
makensis -V2 -INPUTCHARSET UTF8 -DVERSION=$V -DMINVER=$MIN -DSUFFIX="$2" update.nsi; ls -l ML-Remote-Update-$V$2.exe
