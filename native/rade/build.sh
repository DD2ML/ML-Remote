#!/bin/sh
# Baut mlr-rade für Linux (Tests) und Windows (Installer).
# RADE = Quelltext von github.com/freedv/rade_c (v2.0.0), RL/RW = dessen Bauverzeichnisse für Linux und Windows (mit opus-1.6.1)
set -e
cd "$(dirname "$0")"
: "${RADE:?Pfad zu rade_c}" "${RL:?Linux-Bauverzeichnis}" "${RW:?Windows-Bauverzeichnis}"
F="-O2 -std=c++17 -I. -I$RADE/src mlr-rade.cpp text/rade_text.cpp -DIS_BUILDING_RADE_API=1"
OP=build_opus-prefix/src/build_opus/.libs/libopus.a
g++ $F -o mlr-rade $RL/src/librade_internal.a $RL/$OP -lm
x86_64-w64-mingw32-g++-posix $F -D_USE_MATH_DEFINES -static -o mlr-rade.exe $RW/src/librade_internal.a $RW/$OP -lssp -lm
strip mlr-rade; x86_64-w64-mingw32-strip mlr-rade.exe
